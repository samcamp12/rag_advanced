using FinancialRag.Application.Documents;
using FinancialRag.Application.Ingestion;
using FinancialRag.Domain.Abstractions;
using FinancialRag.Domain.Entities;
using FinancialRag.Infrastructure.Documents;
using FinancialRag.Infrastructure.Ingestion;
using FinancialRag.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace FinancialRag.Tests.Unit;

/// <summary>Needs a migrated PostgreSQL with pgvector: set RUN_LIVE_TESTS=1 and ConnectionStrings__Postgres.</summary>
public class IngestionLiveTests : IDisposable
{
    private sealed class FakeEmbedder(bool fail = false) : IEmbeddingProvider
    {
        public string Model => "fake-embedding";
        public int Dimensions => DocumentChunk.EmbeddingDimensions;

        public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> inputs, CancellationToken ct) =>
            fail
                ? throw new EmbeddingProviderException("OpenAI API key is not configured.", isConfigurationError: true)
                : Task.FromResult<IReadOnlyList<float[]>>(inputs.Select(_ => Enumerable.Repeat(0.01f, Dimensions).ToArray()).ToList());
    }

    private readonly string _storage = Path.Combine(Path.GetTempPath(), "rag-live-" + Guid.NewGuid().ToString("N"));
    private readonly AppDbContext _db = new AppDbContextFactory().CreateDbContext([]);

    public void Dispose()
    {
        _db.Dispose();
        if (Directory.Exists(_storage)) Directory.Delete(_storage, recursive: true);
    }

    private DocumentService Service() => new(
        _db, Options.Create(new StorageOptions { RootPath = _storage }), Options.Create(new IngestionOptions()), TimeProvider.System);

    private IngestionProcessor Processor(IEmbeddingProvider embedder) => new(
        _db, new MarkdownDocumentParser(), new TiktokenTextTokenizer(), embedder,
        Options.Create(new IngestionOptions()), Options.Create(new StorageOptions { RootPath = _storage }),
        TimeProvider.System, NullLogger<IngestionProcessor>.Instance);

    private static UploadDocumentRequest Request(string markdown) => new(
        AppDbContext.DevelopmentOrganizationId, "aurora.md", System.Text.Encoding.UTF8.GetBytes(markdown),
        new UploadMetadata("CRCL", null, "Aurora", "10-K", 2027, null, null));

    private static UploadDocumentRequest Edgar(string filename, string markdown, string? ticker = null) => new(
        AppDbContext.DevelopmentOrganizationId, filename, System.Text.Encoding.UTF8.GetBytes(markdown),
        new UploadMetadata(ticker, null, null, null, null, null, null));

    /// <summary>An IREN-style 10-Q (June fiscal year) with a unique accession number and unique text.</summary>
    private static (string Filename, string Markdown) IrenFiling(int sequence) => (
        $"20261105-10-Q-IREN Ltd-0001878848-26-{sequence}.md",
        "### FORM 10-Q\n\n### For the quarterly period ended September 30, 2026\n\n### IREN Limited\n\n"
        + "### (Exact name of registrant as specified in its charter)\n\n"
        + "| Title of each class | Trading Symbol(s) | Name of each exchange |\n| --- | --- | --- |\n"
        + "| Ordinary shares | IREN | Nasdaq |\n\n"
        + $"Statements for the year ended June 30, 2026 and the year ended June 30, 2025.\n\n## Revenue\n\nRevenue was $1,234 million ({Guid.NewGuid()}).");

    [LiveFact]
    public async Task Delete_removes_original_versions_jobs_and_index_and_allows_reupload()
    {
        var service = Service();
        var request = Request($"# Removal {Guid.NewGuid()}\n\nRevenue was $47 million.");
        var accepted = Assert.IsType<UploadOutcome.Accepted>(await service.UploadAsync(request, default));
        var organizationId = request.OrganizationId;

        Assert.Equal(DeleteDocumentOutcome.NotFound, await service.DeleteAsync(Guid.NewGuid(), accepted.DocumentId, default));
        Assert.Equal(DeleteDocumentOutcome.InProgress, await service.DeleteAsync(organizationId, accepted.DocumentId, default));
        Assert.NotNull(await service.GetAsync(organizationId, accepted.DocumentId, default));

        var processor = Processor(new FakeEmbedder());
        while (await processor.ProcessNextAsync("delete-test", default)) { }
        Assert.True(await _db.DocumentChunks.AnyAsync(c => c.DocumentVersionId == accepted.VersionId));
        var path = await _db.DocumentVersions.Where(v => v.Id == accepted.VersionId).Select(v => v.StoragePath).SingleAsync();
        Assert.True(File.Exists(Path.Combine(_storage, path)));

        _db.ChangeTracker.Clear();
        Assert.Equal(DeleteDocumentOutcome.Deleted, await service.DeleteAsync(organizationId, accepted.DocumentId, default));
        Assert.Null(await service.GetAsync(organizationId, accepted.DocumentId, default));
        Assert.Null(await service.OpenFileAsync(organizationId, accepted.DocumentId, null, default));
        Assert.False(await _db.DocumentVersions.AnyAsync(v => v.DocumentId == accepted.DocumentId));
        Assert.False(await _db.IngestionJobs.AnyAsync(j => j.DocumentVersionId == accepted.VersionId));
        Assert.False(await _db.DocumentChunks.AnyAsync(c => c.DocumentVersionId == accepted.VersionId));
        Assert.False(File.Exists(Path.Combine(_storage, path)));
        Assert.Equal(DeleteDocumentOutcome.NotFound, await service.DeleteAsync(organizationId, accepted.DocumentId, default));

        var uploadedAgain = Assert.IsType<UploadOutcome.Accepted>(await service.UploadAsync(request, default));
        Assert.NotEqual(accepted.DocumentId, uploadedAgain.DocumentId);
        await processor.ProcessNextAsync("delete-test", default);
        _db.ChangeTracker.Clear();
        Assert.Equal(DeleteDocumentOutcome.Deleted, await service.DeleteAsync(organizationId, uploadedAgain.DocumentId, default));
    }

    [LiveFact]
    public async Task Upload_dedupes_indexes_and_exposes_chunks()
    {
        var markdown = $"# Aurora {Guid.NewGuid()}\n\nThe approved budget is $47.83 million.\n\n## Risks\n\nSupply constraints.";
        var service = Service();

        var accepted = Assert.IsType<UploadOutcome.Accepted>(await service.UploadAsync(Request(markdown), default));
        var duplicate = Assert.IsType<UploadOutcome.Duplicate>(await service.UploadAsync(Request(markdown), default));
        Assert.Equal(accepted.VersionId, duplicate.VersionId);

        var processor = Processor(new FakeEmbedder());
        while (await processor.ProcessNextAsync("test", default)) { }

        var job = await service.GetJobAsync(AppDbContext.DevelopmentOrganizationId, accepted.JobId, default);
        Assert.Equal("completed", job!.Status);

        var chunks = await service.ListChunksAsync(AppDbContext.DevelopmentOrganizationId, accepted.DocumentId, null, 1, 50, default);
        Assert.NotEmpty(chunks!.Items);
        Assert.All(chunks.Items, c => Assert.Null(c.PageStart));
        Assert.Contains(chunks.Items, c => c.Text.Contains("47.83"));

        var file = await service.OpenFileAsync(AppDbContext.DevelopmentOrganizationId, accepted.DocumentId, null, default);
        using var reader = new StreamReader(file!.Content);
        Assert.Equal(markdown, await reader.ReadToEndAsync());
    }

    [LiveFact]
    public async Task Edgar_named_file_has_its_ticker_period_and_fiscal_quarter_detected_and_indexed_with_a_time_header()
    {
        var service = Service();
        var (filename, markdown) = IrenFiling(Random.Shared.Next(100_000, 999_999));

        var accepted = Assert.IsType<UploadOutcome.Accepted>(await service.UploadAsync(Edgar(filename, markdown), default));

        var detail = await service.GetAsync(AppDbContext.DevelopmentOrganizationId, accepted.DocumentId, default);
        var summary = detail!.Summary;
        Assert.Equal("IREN", summary.Ticker);
        Assert.Equal("10-Q", summary.FilingType);
        Assert.Equal(new DateOnly(2026, 11, 5), summary.FilingDate);
        Assert.Equal(new DateOnly(2026, 9, 30), summary.PeriodEnd);
        Assert.Equal((2027, 1), (summary.FiscalYear, summary.FiscalQuarter));

        var processor = Processor(new FakeEmbedder());
        while (await processor.ProcessNextAsync("test", default)) { }

        var header = await _db.DocumentChunks.Where(c => c.DocumentVersionId == accepted.VersionId)
            .Select(c => c.ContextHeader).FirstAsync();
        Assert.StartsWith("IREN Limited (IREN) | 10-Q | Quarter ended 2026-09-30 (Q1 FY2027) | Filed 2026-11-05", header);

        // Same accession number, different bytes: still the same filing.
        var again = await service.UploadAsync(Edgar(filename, markdown + "\n\nA late edit."), default);
        Assert.IsType<UploadOutcome.Duplicate>(again);
    }

    [LiveFact]
    public async Task Conflicting_ticker_is_not_indexed_until_the_user_confirms()
    {
        var service = Service();
        var (filename, markdown) = IrenFiling(Random.Shared.Next(100_000, 999_999));

        var review = Assert.IsType<UploadOutcome.NeedsReview>(await service.UploadAsync(Edgar(filename, markdown, ticker: "CRCL"), default));
        Assert.Contains(review.Issues, i => i.Code == "ticker_mismatch" && i.Severity == IssueSeverity.Blocking);

        var processor = Processor(new FakeEmbedder());
        while (await processor.ProcessNextAsync("test", default)) { }
        Assert.Equal(0, await _db.IngestionJobs.CountAsync(j => j.DocumentVersionId == review.VersionId));
        Assert.Equal(0, await _db.DocumentChunks.CountAsync(c => c.DocumentVersionId == review.VersionId));
        var waiting = await service.GetAsync(AppDbContext.DevelopmentOrganizationId, review.DocumentId, default);
        Assert.Equal("needs_review", waiting!.Versions.Single().Status);
        Assert.Equal("IREN", waiting.Summary.TickerAsFiled);

        var confirmed = await service.ConfirmMetadataAsync(
            AppDbContext.DevelopmentOrganizationId, review.DocumentId, new ConfirmMetadataRequest("IREN", null, null, null, null, null), default);
        Assert.IsType<ConfirmOutcome.Confirmed>(confirmed);

        while (await processor.ProcessNextAsync("test", default)) { }
        var done = await service.GetAsync(AppDbContext.DevelopmentOrganizationId, review.DocumentId, default);
        Assert.Equal("ready", done!.Versions.Single().Status);
        Assert.Equal("IREN", done.Summary.Ticker);
        Assert.Equal("user-confirmed", done.Summary.Metadata.Sources["ticker"]);

        var again = await service.ConfirmMetadataAsync(
            AppDbContext.DevelopmentOrganizationId, review.DocumentId, new ConfirmMetadataRequest("IREN", null, null, null, null, null), default);
        Assert.IsType<ConfirmOutcome.NotInReview>(again);
    }

    [LiveFact]
    public async Task Ticker_change_records_an_alias_and_the_learned_fiscal_year_end_labels_later_quarters()
    {
        var service = Service();
        var tag = Random.Shared.Next(1000, 9999);
        var (former, current, name) = ($"ZP{tag}", $"ZQ{tag}", $"Zorb {tag} Holdings");
        var sequence = Random.Shared.Next(100_000, 999_990);

        static string Cover(string name, string ticker, string form, string period) =>
            $"### FORM {form}\n\n### For the {(form == "10-K" ? "fiscal year" : "quarterly period")} ended {period}\n\n### {name} Inc.\n\n"
            + "### (Exact name of registrant as specified in its charter)\n\n"
            + $"| Title of each class | Trading Symbol(s) | Name of each exchange |\n| --- | --- | --- |\n| Common stock | {ticker} | NYSE |\n\n"
            + $"Unique text {Guid.NewGuid()}.";

        try
        {
            var annual = Assert.IsType<UploadOutcome.Accepted>(await service.UploadAsync(
                Edgar($"20250515-10-K-{name} Inc.-0001234567-25-{sequence}.md", Cover(name, former, "10-K", "March 31, 2025")), default));
            var renamed = Assert.IsType<UploadOutcome.Accepted>(await service.UploadAsync(
                Edgar($"20250815-10-Q-{name} Inc.-0001234567-25-{sequence + 1}.md", Cover(name, current, "10-Q", "June 30, 2025")), default));

            Assert.Contains(renamed.Issues!, i => i.Code == "ticker_changed");
            var company = await _db.Companies.Include(c => c.Identifiers).SingleAsync(c => c.Ticker == former);
            Assert.Equal((3, 31), (company.FiscalYearEndMonth, company.FiscalYearEndDay));
            Assert.Contains(company.Identifiers, i => i.Kind == CompanyIdentifierKind.Ticker && i.Value == current);

            var quarter = (await service.GetAsync(AppDbContext.DevelopmentOrganizationId, renamed.DocumentId, default))!.Summary;
            Assert.Equal((2026, 1), (quarter.FiscalYear, quarter.FiscalQuarter));
            Assert.Equal("company-record", quarter.Metadata.Sources["fiscalYear"]);
            Assert.Equal(former, quarter.Ticker);
        }
        finally
        {
            var company = await _db.Companies.FirstOrDefaultAsync(c => c.Ticker == former);
            if (company is not null)
            {
                await _db.Documents.Where(d => d.CompanyId == company.Id).ExecuteDeleteAsync();
                await _db.Companies.Where(c => c.Id == company.Id).ExecuteDeleteAsync();
            }
        }
    }

    [LiveFact]
    public async Task Embedding_failure_fails_the_job_without_leaving_chunks_and_can_be_retried()
    {
        var service = Service();
        var accepted = Assert.IsType<UploadOutcome.Accepted>(
            await service.UploadAsync(Request($"# Fail {Guid.NewGuid()}\n\nSome text."), default));

        var failing = Processor(new FakeEmbedder(fail: true));
        while (await failing.ProcessNextAsync("test", default)) { }

        var failed = await service.GetJobAsync(AppDbContext.DevelopmentOrganizationId, accepted.JobId, default);
        Assert.Equal("failed", failed!.Status);
        Assert.Contains("not configured", failed.LastError);
        Assert.Equal(0, await _db.DocumentChunks.CountAsync(c => c.DocumentVersionId == accepted.VersionId));

        await service.RetryJobAsync(AppDbContext.DevelopmentOrganizationId, accepted.JobId, default);
        var working = Processor(new FakeEmbedder());
        while (await working.ProcessNextAsync("test", default)) { }

        var done = await service.GetJobAsync(AppDbContext.DevelopmentOrganizationId, accepted.JobId, default);
        Assert.Equal("completed", done!.Status);
    }
}
