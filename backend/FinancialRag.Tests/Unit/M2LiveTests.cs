using System.Text;
using FinancialRag.Application.Configuration;
using FinancialRag.Application.Documents;
using FinancialRag.Application.Ingestion;
using FinancialRag.Application.Rag;
using FinancialRag.Domain.Abstractions;
using FinancialRag.Domain.Entities;
using FinancialRag.Infrastructure.Documents;
using FinancialRag.Infrastructure.Ingestion;
using FinancialRag.Infrastructure.Persistence;
using FinancialRag.Infrastructure.Rag;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using Pgvector;

namespace FinancialRag.Tests.Unit;

public class OpenAiLiveFactAttribute : FactAttribute
{
    public OpenAiLiveFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("RUN_OPENAI_TESTS") != "1" || string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OpenAI__ApiKey")))
            Skip = "Opt-in billed API test: set RUN_OPENAI_TESTS=1 and OpenAI__ApiKey, plus the PostgreSQL connection string.";
    }
}

/// <summary>Every test uses its own schema and storage directory, never the running app's corpus or queue.</summary>
public class M2LiveTests
{
    private sealed class Fixture : IAsyncDisposable
    {
        private readonly string _schema = "m2_test_" + Guid.NewGuid().ToString("N");
        private readonly string _connection = Environment.GetEnvironmentVariable("ConnectionStrings__Postgres")
            ?? "Host=localhost;Database=financial_rag;Username=postgres";
        public string Storage { get; } = Path.Combine(Path.GetTempPath(), "rag-m2-" + Guid.NewGuid().ToString("N"));
        public AppDbContext Db { get; private set; } = null!;
        public async Task InitializeAsync()
        {
            await using var connection = new NpgsqlConnection(_connection);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"CREATE SCHEMA {_schema}", connection);
            await command.ExecuteNonQueryAsync();
            var scoped = new NpgsqlConnectionStringBuilder(_connection) { SearchPath = _schema + ",public" };
            Db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(scoped.ConnectionString, o =>
                { o.UseVector(); o.MigrationsHistoryTable("__EFMigrationsHistory", _schema); }).UseSnakeCaseNamingConvention().Options);
            await Db.Database.MigrateAsync();
        }
        public async ValueTask DisposeAsync()
        {
            if (Db is not null) await Db.DisposeAsync();
            await using var connection = new NpgsqlConnection(_connection);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"DROP SCHEMA IF EXISTS {_schema} CASCADE", connection);
            await command.ExecuteNonQueryAsync();
            var resolved = Path.GetFullPath(Storage);
            if (resolved.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase)
                && Path.GetFileName(resolved).StartsWith("rag-m2-", StringComparison.Ordinal) && Directory.Exists(resolved))
                Directory.Delete(resolved, recursive: true);
        }
        public DocumentService Documents => new(Db, Options.Create(new StorageOptions { RootPath = Storage }), Options.Create(new IngestionOptions()), TimeProvider.System);
        public IngestionProcessor Processor(IEmbeddingProvider embeddings) => new(Db, new MarkdownDocumentParser(), new TiktokenTextTokenizer(), embeddings,
            Options.Create(new IngestionOptions()), Options.Create(new StorageOptions { RootPath = Storage }), TimeProvider.System, NullLogger<IngestionProcessor>.Instance);
        public RagService Rag(IEmbeddingProvider embeddings, IChatModel model) => new(new VectorRetriever(Db, embeddings), model, new RagStore(Db), embeddings,
            new TiktokenTextTokenizer(), Options.Create(new RagOptions()), TimeProvider.System);
    }
    private static UploadDocumentRequest Request(string amount) => new(AppDbContext.DevelopmentOrganizationId, "aurora.md",
        Encoding.UTF8.GetBytes($"# Project Aurora-ZX71\n\n## Approved budget\n\nThe approved budget for Project Aurora-ZX71 is ${amount} million."),
        new UploadMetadata("CRCL", null, "Fictional Aurora budget", "OTHER", 2027, null, null));

    [LiveFact]
    public async Task Version_replacement_changes_retrieval_preserves_old_evidence_and_persists_conversations()
    {
        await using var fixture = new Fixture(); await fixture.InitializeAsync();
        var db = fixture.Db; var org = AppDbContext.DevelopmentOrganizationId; var embeddings = new RagTests.FakeEmbeddings();
        var service = fixture.Documents;
        var accepted = Assert.IsType<UploadOutcome.Accepted>(await service.UploadAsync(Request("47.83"), default));
        Assert.IsType<UploadOutcome.Conflict>(await service.ReplaceAsync(accepted.DocumentId, Request("62.15"), default));
        Assert.True(await fixture.Processor(embeddings).ProcessNextAsync("m2-test", default));
        var retriever = new VectorRetriever(db, embeddings);
        var request = new RetrievalRequest(org, "Aurora-ZX71 budget?", [accepted.DocumentId], 20, "CRCL", 2027);
        var originalHit = Assert.Single(await retriever.RetrieveAsync(request, default));
        var oldAnswer = await fixture.Rag(embeddings, new RagTests.FakeModel(RagTests.Draft(originalHit)))
            .AskAsync(org, new AskRequest(request.Query, DocumentIds: [accepted.DocumentId]), default);
        Assert.False(oldAnswer.Abstained);

        db.ChangeTracker.Clear();
        Assert.IsType<UploadOutcome.NotFound>(await service.ReplaceAsync(Guid.NewGuid(), Request("62.15"), default));
        var replacement = Assert.IsType<UploadOutcome.Accepted>(await service.ReplaceAsync(accepted.DocumentId, Request("62.15"), default));
        Assert.Empty(await retriever.RetrieveAsync(request, default)); // No stale fallback while the new version is pending.
        Assert.True(await fixture.Processor(embeddings).ProcessNextAsync("m2-test", default));
        var updatedHit = Assert.Single(await retriever.RetrieveAsync(request, default));
        Assert.Equal(replacement.VersionId, updatedHit.DocumentVersionId);
        Assert.Equal(2, updatedHit.VersionNumber);
        Assert.Contains("62.15", updatedHit.Text);
        Assert.DoesNotContain("47.83", updatedHit.Text);
        var newAnswer = await fixture.Rag(embeddings, new RagTests.FakeModel(RagTests.Draft(updatedHit).Replace("47.83", "62.15")))
            .AskAsync(org, new AskRequest(request.Query, oldAnswer.ConversationId, [accepted.DocumentId]), default);
        Assert.Contains("62.15", newAnswer.Answer);
        Assert.NotEqual(oldAnswer.Citations[0].DocumentVersionId, newAnswer.Citations[0].DocumentVersionId);
        var store = new RagStore(db);
        Assert.Equal(originalHit.Text, (await store.GetChunkAsync(org, originalHit.ChunkId, default))!.Text);
        var stored = (await store.GetRunAsync(org, oldAnswer.RetrievalTraceId, default))!;
        Assert.Equal(accepted.VersionId, stored.Response!.Citations[0].DocumentVersionId);
        Assert.Equal(2, (await store.GetConversationAsync(org, oldAnswer.ConversationId, default))!.Count);
        Assert.Null(await store.GetRunAsync(Guid.NewGuid(), oldAnswer.RetrievalTraceId, default));
        Assert.Null(await store.GetChunkAsync(Guid.NewGuid(), originalHit.ChunkId, default));
        Assert.Empty(await retriever.RetrieveAsync(request with { OrganizationId = Guid.NewGuid() }, default));
        Assert.Empty(await retriever.RetrieveAsync(request with { FiscalYear = 2026 }, default));
        Assert.Empty(await retriever.RetrieveAsync(request with { Ticker = "IREN" }, default));
        var oldFile = (await service.OpenFileAsync(org, accepted.DocumentId, accepted.VersionId, default))!;
        using (var reader = new StreamReader(oldFile.Content)) Assert.Contains("47.83", await reader.ReadToEndAsync());
        Assert.IsType<UploadOutcome.Duplicate>(await service.ReplaceAsync(accepted.DocumentId, Request("62.15"), default));

        // A different embedding model with the same dimensions must still be excluded.
        var profile = await db.IndexProfiles.SingleAsync(p => p.Id == updatedHit.IndexProfileId);
        profile.EmbeddingModel = "incompatible-test-model";
        await db.SaveChangesAsync();
        Assert.Empty(await retriever.RetrieveAsync(request, default));
        var noEvidence = await fixture.Rag(embeddings, new RagTests.FakeModel("{}")).AskAsync(org, new AskRequest(request.Query), default);
        Assert.True(noEvidence.Abstained);
    }

    [OpenAiLiveFact]
    public async Task Real_OpenAI_answers_fictional_amount_then_changed_version_and_abstains_without_retrieval()
    {
        await using var fixture = new Fixture(); await fixture.InitializeAsync();
        var configuration = Options.Create(new OpenAiOptions { ApiKey = Environment.GetEnvironmentVariable("OpenAI__ApiKey"),
            GenerationModel = Environment.GetEnvironmentVariable("OpenAI__GenerationModel") });
        using var embeddingHttp = new HttpClient { BaseAddress = new Uri("https://api.openai.com/"), Timeout = TimeSpan.FromSeconds(120) };
        using var generationHttp = new HttpClient { BaseAddress = new Uri("https://api.openai.com/"), Timeout = TimeSpan.FromSeconds(120) };
        var embeddings = new OpenAiEmbeddingProvider(embeddingHttp, configuration, NullLogger<OpenAiEmbeddingProvider>.Instance);
        var model = new OpenAiChatModel(generationHttp, configuration);
        var documents = fixture.Documents; var org = AppDbContext.DevelopmentOrganizationId;
        var accepted = Assert.IsType<UploadOutcome.Accepted>(await documents.UploadAsync(Request("47.83"), default));
        Assert.True(await fixture.Processor(embeddings).ProcessNextAsync("openai-test", default));
        var rag = fixture.Rag(embeddings, model);
        var question = new AskRequest("What is the approved budget for Project Aurora-ZX71? Include its amount and unit.", DocumentIds: [accepted.DocumentId]);
        var first = await rag.AskAsync(org, question, default);
        Assert.False(first.Abstained); Assert.Contains("47.83", first.Answer); Assert.NotEmpty(first.Citations);
        fixture.Db.ChangeTracker.Clear();
        var next = Assert.IsType<UploadOutcome.Accepted>(await documents.ReplaceAsync(accepted.DocumentId, Request("62.15"), default));
        Assert.True(await fixture.Processor(embeddings).ProcessNextAsync("openai-test", default));
        var second = await rag.AskAsync(org, question with { ConversationId = first.ConversationId }, default);
        Assert.False(second.Abstained); Assert.Contains("62.15", second.Answer); Assert.DoesNotContain("47.83", second.Answer);
        Assert.All(second.Citations, c => Assert.Equal(next.VersionId, c.DocumentVersionId));
        var off = await rag.AskAsync(org, question with { RetrievalEnabled = false }, default);
        Assert.True(off.Abstained); Assert.Empty(off.Citations); Assert.Equal(0, off.Usage.InputTokens);
        var unsupported = await rag.AskAsync(org, question with { Question = "Who is Project Aurora-ZX71's director and what is their personal telephone number?" }, default);
        Assert.True(unsupported.Abstained);
    }

    [LiveFact]
    public async Task Query_analysis_applies_company_year_and_filing_filters_without_special_metric_ranking()
    {
        await using var fixture = new Fixture(); await fixture.InitializeAsync();
        var embeddings = new RagTests.FakeEmbeddings();
        var accepted = Assert.IsType<UploadOutcome.Accepted>(await fixture.Documents.UploadAsync(Request("47.83"), default));
        Assert.True(await fixture.Processor(embeddings).ProcessNextAsync("revenue-test", default));
        var db = fixture.Db;
        var document = await db.Documents.SingleAsync(d => d.Id == accepted.DocumentId);
        document.FilingDate = new DateOnly(2028, 4, 20);
        var gold = await db.DocumentChunks.SingleAsync(c => c.DocumentVersionId == accepted.VersionId);
        gold.Text = "| Year | 2026 | 2027 |\n| Units | millions of RUB | millions of RUB |\n"
            + "| Total segment revenues | 220 | 390 |\n| Eliminations | (20) | (30) |\n| Total revenues | 200 | 360 |";
        gold.Embedding = new Vector(Enumerable.Repeat(0.01f, embeddings.Dimensions).ToArray());
        for (var i = 1; i <= 25; i++) db.DocumentChunks.Add(new DocumentChunk {
            Id = Guid.NewGuid(), DocumentVersionId = accepted.VersionId, IndexProfileId = gold.IndexProfileId,
            ChunkNumber = i, Text = "The marketplace segment generated RUB 35 million, or 9.9% of total revenues.",
            TokenCount = 25, Embedding = new Vector(Enumerable.Range(0, embeddings.Dimensions).Select(j => j == 0 ? 1f : 0f).ToArray()) });
        await db.SaveChangesAsync();
        var other = Request("62.15");
        other = other with { Metadata = other.Metadata with { FiscalYear = 2026 } };
        var older = Assert.IsType<UploadOutcome.Accepted>(await fixture.Documents.UploadAsync(other, default));
        Assert.True(await fixture.Processor(embeddings).ProcessNextAsync("older-revenue-test", default));
        var trace = await fixture.Rag(embeddings, new RagTests.FakeModel("{}"))
            .DebugAsync(AppDbContext.DevelopmentOrganizationId, new AskRequest(
                "According to the annual report filed on April 20, 2028, what were CRCL's total consolidated revenues for fiscal year 2027?"), default);
        Assert.Equal("CRCL", trace.QueryAnalysis!.Ticker);
        Assert.Equal(2027, trace.QueryAnalysis.FiscalYear);
        Assert.Equal(new DateOnly(2028, 4, 20), trace.QueryAnalysis.FilingDate);
        Assert.Equal("total consolidated revenues", trace.QueryAnalysis.SearchText);
        Assert.Equal(QueryReranker.Strategy, trace.RetrievalStrategy);
        Assert.All(trace.Candidates, h => Assert.Equal(accepted.DocumentId, h.DocumentId));
        Assert.DoesNotContain(trace.Candidates, h => h.DocumentId == older.DocumentId);
        Assert.Equal(gold.Id, trace.Context[0].Hit.ChunkId);
        Assert.All(trace.Candidates, h => Assert.Null(h.SelectionReason));
        Assert.Equal(trace.Candidates.OrderByDescending(h => h.Score).Select(h => h.ChunkId), trace.Candidates.Select(h => h.ChunkId));
        Assert.Empty(await new RagStore(db).GetSearchCompaniesAsync(Guid.NewGuid(), default));
        var request = new RetrievalRequest(AppDbContext.DevelopmentOrganizationId, "What were total consolidated revenues?",
            [accepted.DocumentId], 20, "CRCL", 2027, document.FilingDate);
        var retriever = new VectorRetriever(db, embeddings);
        var hits = await retriever.RetrieveAsync(request, default);
        Assert.Equal(20, hits.Count);
        Assert.Equal(gold.Id, hits[0].ChunkId);
        Assert.Null(hits[0].SelectionReason);
        Assert.True(hits[0].Score > hits[1].Score);
        Assert.Equal(gold.Id, Grounding.Assemble(hits, new TiktokenTextTokenizer(), 5, 5000).Sources[0].Hit.ChunkId);
        Assert.Empty(await retriever.RetrieveAsync(request with { OrganizationId = Guid.NewGuid() }, default));
        Assert.Empty(await retriever.RetrieveAsync(request with { FilingDate = new DateOnly(2029, 4, 20) }, default));
        Assert.NotEmpty(await retriever.RetrieveAsync(request with { FilingDate = null, FilingMonth = new DateOnly(2028, 4, 1) }, default));
        Assert.Empty(await retriever.RetrieveAsync(request with { FilingDate = null, FilingMonth = new DateOnly(2028, 5, 1) }, default));
        Assert.Empty(await retriever.RetrieveAsync(request with { DocumentIds = [Guid.NewGuid()] }, default));
        Assert.Empty(await retriever.RetrieveAsync(request with { FiscalYear = 2026 }, default));
        Assert.Empty(await retriever.RetrieveAsync(request with { Ticker = "NBIS" }, default));
        var version = await db.DocumentVersions.SingleAsync(v => v.Id == accepted.VersionId);
        version.Status = DocumentVersionStatus.Failed;
        await db.SaveChangesAsync();
        Assert.Empty(await retriever.RetrieveAsync(request, default));
        version.Status = DocumentVersionStatus.Ready; version.IsCurrent = false;
        await db.SaveChangesAsync();
        Assert.Empty(await retriever.RetrieveAsync(request, default));
        version.IsCurrent = true;
        (await db.IndexProfiles.SingleAsync(p => p.Id == gold.IndexProfileId)).EmbeddingModel = "incompatible-model";
        await db.SaveChangesAsync();
        Assert.Empty(await retriever.RetrieveAsync(request, default));
    }

    [OpenAiLiveFact]
    public async Task Real_OpenAI_declines_segment_only_evidence_for_a_consolidated_revenue_question()
    {
        var configuration = Options.Create(new OpenAiOptions { ApiKey = Environment.GetEnvironmentVariable("OpenAI__ApiKey"),
            GenerationModel = Environment.GetEnvironmentVariable("OpenAI__GenerationModel") });
        using var http = new HttpClient { BaseAddress = new Uri("https://api.openai.com/"), Timeout = TimeSpan.FromSeconds(120) };
        var model = new OpenAiChatModel(http, configuration);
        var question = new AskRequest("According to the annual report filed on April 20, 2022, what were Yandex's total consolidated revenues for fiscal year 2021?");
        var segment = RagTests.Hit("Our revenues attributable to the Yandex Market segment amounted to RUB 35,288 million in 2021, "
            + "and accounted for approximately 9.9% of total revenues in 2021.") with {
                Title = "Yandex N.V. FY2021 annual report", Filename = "20220420-20-F-Yandex.md",
                ContextHeader = "Yandex N.V. | Fiscal year ended 2021-12-31 | Filed 2022-04-20" };
        var unsupported = await RagTests.Service(new RagTests.FakeRetriever([segment]), model, new RagTests.FakeStore())
            .AskAsync(Guid.NewGuid(), question, default);
        Assert.True(unsupported.Abstained);
        Assert.Equal("insufficient_evidence", unsupported.AbstentionReason);
        Assert.Empty(unsupported.Citations);
        var table = RagTests.Hit("| Year | 2019 | 2020 | 2021 |\n| Units | millions of RUB | millions of RUB | millions of RUB |\n"
            + "| Total segment revenues | 183,700 | 232,357 | 387,126 |\n| Eliminations | (8,309) | (14,013) | (30,955) |\n"
            + "| Total revenues | 175,391 | 218,344 | 356,171 |") with {
                Title = segment.Title, Filename = segment.Filename, ContextHeader = segment.ContextHeader };
        var supportedStore = new RagTests.FakeStore();
        var supported = await RagTests.Service(new RagTests.FakeRetriever([table, segment]), model, supportedStore)
            .AskAsync(Guid.NewGuid(), question, default);
        Assert.False(supported.Abstained, supported.AbstentionReason + ": " + supportedStore.Runs[0].Generation?.Draft);
        Assert.Contains("356,171", supported.Answer);
        Assert.DoesNotContain("35,288", supported.Answer);
        Assert.Contains(supported.Citations, c => c.ChunkId == table.ChunkId);
    }
}
