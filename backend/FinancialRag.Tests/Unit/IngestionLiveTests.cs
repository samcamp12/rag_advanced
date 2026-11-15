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
