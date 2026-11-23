using System.Text.Json;
using FinancialRag.Application.Configuration;
using FinancialRag.Application.Rag;
using FinancialRag.Domain.Abstractions;
using FinancialRag.Infrastructure.Ingestion;
using FinancialRag.Infrastructure.Persistence;
using FinancialRag.Infrastructure.Rag;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pgvector;

namespace FinancialRag.Tests.Unit;

public class RagTests
{
    internal sealed class FakeRetriever(IReadOnlyList<RetrievalHit> hits) : IRetriever
    {
        public int Calls { get; private set; }
        public RetrievalRequest? Last { get; private set; }
        public Task<IReadOnlyList<RetrievalHit>> RetrieveAsync(RetrievalRequest request, CancellationToken ct)
        { Calls++; Last = request; return Task.FromResult(hits); }
    }
    internal sealed class FakeModel(string json, string verdict = "{\"reason\":\"Supported by the supplied evidence.\",\"supported\":true}") : IChatModel
    {
        public string Model => OpenAiOptions.DefaultGenerationModel;
        public int Calls { get; private set; }
        public ChatRequest? Last { get; private set; }
        public Task<ChatCompletion> CompleteAsync(ChatRequest request, CancellationToken ct)
        { Calls++; Last = request; return Task.FromResult(new ChatCompletion(request.VerifyEvidence ? verdict : json, 200, 60, "resp-test", Model)); }
    }
    internal sealed class FakeEmbeddings : IEmbeddingProvider
    {
        public string Model => "text-embedding-3-small";
        public int Dimensions => 1536;
        public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> input, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<float[]>>(input.Select(_ => Enumerable.Repeat(0.01f, Dimensions).ToArray()).ToArray());
    }
    internal sealed class FakeStore : IRagStore
    {
        public bool Allowed { get; set; } = true;
        public bool DocumentsExist { get; set; } = true;
        public bool ConversationExists { get; set; } = true;
        public IReadOnlyList<SearchCompany> SearchCompanies { get; set; } = [];
        public List<RagRunView> Runs { get; } = [];
        public Guid LastOrganization { get; private set; }
        public Task<IReadOnlyList<SearchCompany>> GetSearchCompaniesAsync(Guid org, CancellationToken ct) => Task.FromResult(SearchCompanies);
        public Task<bool> ConversationExistsAsync(Guid org, Guid id, CancellationToken ct) => Task.FromResult(ConversationExists);
        public Task<bool> DocumentsExistAsync(Guid org, IReadOnlyList<Guid> ids, CancellationToken ct) => Task.FromResult(DocumentsExist);
        public Task<IReadOnlySet<Guid>> AuthorizedChunksAsync(Guid org, IReadOnlyList<Guid> ids, CancellationToken ct) =>
            Task.FromResult<IReadOnlySet<Guid>>(Allowed ? ids.ToHashSet() : new HashSet<Guid>());
        public Task SaveAsync(Guid org, RagRunView run, CancellationToken ct) { LastOrganization = org; Runs.Add(run); return Task.CompletedTask; }
        public Task<RagRunView?> GetRunAsync(Guid org, Guid id, CancellationToken ct) => Task.FromResult(Runs.Find(r => r.Id == id));
        public Task<IReadOnlyList<ConversationView>> ListConversationsAsync(Guid org, CancellationToken ct) => Task.FromResult<IReadOnlyList<ConversationView>>([]);
        public Task<IReadOnlyList<RagRunView>?> GetConversationAsync(Guid org, Guid id, CancellationToken ct) => Task.FromResult<IReadOnlyList<RagRunView>?>(Runs);
        public Task<RetrievalHit?> GetChunkAsync(Guid org, Guid id, CancellationToken ct) => Task.FromResult<RetrievalHit?>(null);
    }

    internal static RetrievalHit Hit(string text = "The approved Aurora budget is $47.83 million.", int version = 1) =>
        new(Guid.NewGuid(), Guid.NewGuid(), null, null, text, 1, 0.9, Guid.NewGuid(), Guid.NewGuid(), "Aurora", "aurora.md", version, "Budget");
    internal static string Draft(RetrievalHit hit, string? excerpt = null) => JsonSerializer.Serialize(new { answerable = true,
        claims = new[] { new { text = "Aurora's approved budget is $47.83 million.", citations = new[] { new { chunkId = hit.ChunkId, quotedExcerpt = excerpt ?? hit.Text } } } } });
    internal static string SelectedDraft(string evidenceId = "S1E1") => JsonSerializer.Serialize(new { answerable = true,
        claims = new[] { new { text = "The filing reports the company's revenue.", citations = new[] { new { evidenceId } } } } });
    internal static RagService Service(FakeRetriever retriever, IChatModel model, FakeStore store, RagOptions? options = null) =>
        new(retriever, model, store, new FakeEmbeddings(), new TiktokenTextTokenizer(), Options.Create(options ?? new RagOptions()), TimeProvider.System);

    [Fact]
    public async Task Grounded_answer_records_exact_context_usage_and_server_resolved_version_citations()
    {
        var hit = Hit(); var retriever = new FakeRetriever([hit]); var model = new FakeModel(Draft(hit)); var store = new FakeStore();
        var org = Guid.NewGuid();
        var result = await Service(retriever, model, store).AskAsync(org, new AskRequest("What is Aurora's budget?", DocumentIds: [hit.DocumentId]), default);
        Assert.False(result.Abstained);
        Assert.Contains("$47.83 million", result.Answer);
        Assert.Contains("[1]", result.Answer);
        Assert.Equal(hit.DocumentVersionId, Assert.Single(result.Citations).DocumentVersionId);
        Assert.Null(result.Citations[0].PageStart);
        Assert.Equal(org, retriever.Last!.OrganizationId);
        Assert.Equal(org, store.LastOrganization);
        var trace = Assert.Single(store.Runs).Retrieval!;
        Assert.Contains(trace.ContextText, model.Last!.UserPrompt);
        Assert.Equal(hit.ChunkId, Assert.Single(trace.Context).Hit.ChunkId);
        Assert.Equal(400, result.Usage.InputTokens);
        Assert.NotNull(result.Usage.EstimatedGenerationCostUsd);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Disabled_or_empty_retrieval_abstains_without_generation(bool enabled)
    {
        var retriever = new FakeRetriever(enabled ? [] : [Hit()]); var model = new FakeModel("{}"); var store = new FakeStore();
        var result = await Service(retriever, model, store).AskAsync(Guid.NewGuid(), new AskRequest("Budget?", RetrievalEnabled: enabled), default);
        Assert.True(result.Abstained);
        Assert.Empty(result.Citations);
        Assert.Equal(0, model.Calls);
        Assert.Equal(enabled ? 1 : 0, retriever.Calls);
        Assert.Equal(0, result.Usage.InputTokens);
    }

    [Theory]
    [InlineData("{\"reason\":\"The amount belongs to a different report.\",\"supported\":false}")]
    [InlineData("invalid verdict")]
    public async Task Evidence_checker_rejection_or_malformed_verdict_still_withholds_the_answer(string verdict)
    {
        var hit = Hit() with { FilingDate = new DateOnly(2027, 4, 1) };
        var model = new FakeModel(SelectedDraft(), verdict);
        var store = new FakeStore();
        var answer = await Service(new FakeRetriever([hit]), model, store)
            .AskAsync(Guid.NewGuid(), new AskRequest("Revenue?"), default);
        Assert.True(answer.Abstained);
        Assert.Equal("unsupported_claims", answer.AbstentionReason);
        Assert.Empty(answer.Citations);
        Assert.Equal(verdict, store.Runs[0].Generation!.EvidenceCheck!.Verdict);
        using var input = JsonDocument.Parse(model.Last!.UserPrompt.Split("\nSOURCES")[0]);
        Assert.True(input.RootElement.TryGetProperty("claims", out _));
        Assert.Equal("2027-04-01", input.RootElement.GetProperty("citations")[0].GetProperty("FilingDate").GetString());
    }

    [Theory]
    [InlineData("invented quote")]
    [InlineData("")]
    [InlineData("$47")]
    public async Task Fabricated_or_invalid_quotes_reject_the_entire_answer(string quote)
    {
        var hit = Hit(); var store = new FakeStore();
        var result = await Service(new FakeRetriever([hit]), new FakeModel(Draft(hit, quote)), store)
            .AskAsync(Guid.NewGuid(), new AskRequest("Budget?"), default);
        Assert.True(result.Abstained);
        Assert.Equal("invalid_citations", result.AbstentionReason);
        Assert.Empty(result.Claims);
        Assert.Empty(result.Citations);
        Assert.Contains("couldn't verify", result.Answer);
        Assert.Equal(Draft(hit, quote), Assert.Single(store.Runs).Generation!.Draft);
    }

    [Fact]
    public async Task Selected_excerpts_resolve_to_original_quotes_with_invisible_characters_without_reindexing()
    {
        var hit = Hit("| Revenues | \u200B | $529.8 million |\nNebius\u2019s Class A shares trade as \u201cNBIS\u201d.");
        var store = new FakeStore(); var model = new FakeModel(SelectedDraft());
        var answer = await Service(new FakeRetriever([hit]), model, store).AskAsync(Guid.NewGuid(), new AskRequest("Revenue?"), default);
        Assert.False(answer.Abstained);
        Assert.Equal(hit.Text, Assert.Single(answer.Citations).QuotedExcerpt);
        Assert.Equal(hit.ChunkId, answer.Citations[0].ChunkId);
        Assert.DoesNotContain("\\u200B", model.Last!.UserPrompt);
        Assert.Contains("S1E1", model.Last.UserPrompt);
        Assert.Null(Assert.Single(store.Runs).Generation!.ValidationFailure);
    }

    [Theory]
    [InlineData("S9E1")]
    [InlineData("S1E99")]
    [InlineData("s1e1")]
    public async Task Invented_excerpt_ids_are_rejected_with_persisted_failure_details(string id)
    {
        var store = new FakeStore();
        var answer = await Service(new FakeRetriever([Hit()]), new FakeModel(SelectedDraft(id)), store)
            .AskAsync(Guid.NewGuid(), new AskRequest("Revenue?"), default);
        Assert.True(answer.Abstained);
        Assert.Empty(answer.Claims);
        Assert.Empty(answer.Citations);
        Assert.Equal(new CitationValidationFailure("unknown_evidence_id", 0, 0), Assert.Single(store.Runs).Generation!.ValidationFailure);
    }

    [Fact]
    public async Task Selected_excerpt_cannot_bypass_chunk_authorization()
    {
        var store = new FakeStore { Allowed = false };
        var answer = await Service(new FakeRetriever([Hit()]), new FakeModel(SelectedDraft()), store)
            .AskAsync(Guid.NewGuid(), new AskRequest("Revenue?"), default);
        Assert.True(answer.Abstained);
        Assert.Empty(answer.Citations);
        Assert.Equal("unauthorized_chunk", Assert.Single(store.Runs).Generation!.ValidationFailure!.Code);
    }

    [Fact]
    public void Excerpts_are_bounded_original_spans_and_ids_are_unique_across_context_chunks()
    {
        var hits = new[] { Hit(string.Join("\n", Enumerable.Repeat("Revenue is $529.8 million. \u200B", 60))), Hit() };
        var assembled = Grounding.Assemble(hits, new TiktokenTextTokenizer(), 5, 5000);
        Assert.Equal(2, assembled.Sources.Count);
        var ids = assembled.Sources.SelectMany(s => s.Excerpts!).Select(e => e.EvidenceId).ToArray();
        Assert.Equal(ids.Length, ids.Distinct().Count());
        Assert.All(assembled.Sources, s => Assert.All(s.Excerpts!, e => {
            Assert.InRange(e.Text.Length, 6, 1000);
            Assert.Contains(e.Text, s.Hit.Text);
        }));
        var selected = assembled.Sources[1].Excerpts![0];
        var validation = Grounding.ValidateDetailed(SelectedDraft(selected.EvidenceId), assembled.Sources, hits.Select(h => h.ChunkId).ToHashSet());
        Assert.Null(validation.Rejection);
        Assert.Equal(hits[1].ChunkId, Assert.Single(validation.Citations).ChunkId);
    }

    [Fact]
    public void Invisible_character_substitution_and_changed_financial_values_are_still_rejected_in_legacy_quotes()
    {
        var hit = Hit("| Revenue | \u200B | $529.8 million |");
        var context = Grounding.Assemble([hit], new TiktokenTextTokenizer(), 5, 5000).Sources;
        foreach (var quote in new[] { hit.Text.Replace('\u200B', '\u000B'), hit.Text.Replace("529.8", "529.9") })
        {
            var result = Grounding.ValidateDetailed(Draft(hit, quote), context, new HashSet<Guid> { hit.ChunkId });
            Assert.Equal("quote_not_found", result.Failure!.Code);
            Assert.Empty(result.Citations);
        }
    }

    [Fact]
    public async Task Unretrieved_or_no_longer_authorized_chunks_cannot_be_cited()
    {
        var hit = Hit(); var store = new FakeStore { Allowed = false };
        var result = await Service(new FakeRetriever([hit]), new FakeModel(Draft(hit)), store)
            .AskAsync(Guid.NewGuid(), new AskRequest("Budget?"), default);
        Assert.True(result.Abstained);
        store.Allowed = true;
        result = await Service(new FakeRetriever([hit]), new FakeModel(Draft(Hit())), store)
            .AskAsync(Guid.NewGuid(), new AskRequest("Budget?"), default);
        Assert.True(result.Abstained);
    }

    [Theory]
    [InlineData("garbage")]
    [InlineData("{\"answerable\":true,\"claims\":[null]}")]
    [InlineData("{\"answerable\":true,\"claims\":[{\"text\":\"a\",\"citations\":[null]}]}")]
    [InlineData("{\"answerable\":false,\"claims\":[]}")]
    public async Task Malformed_or_unanswerable_model_output_abstains(string json)
    {
        var result = await Service(new FakeRetriever([Hit()]), new FakeModel(json), new FakeStore())
            .AskAsync(Guid.NewGuid(), new AskRequest("Budget?"), default);
        Assert.True(result.Abstained);
    }

    [Fact]
    public async Task Selected_documents_and_conversations_are_checked_before_any_model_call()
    {
        var retriever = new FakeRetriever([Hit()]); var model = new FakeModel("{}"); var store = new FakeStore { DocumentsExist = false };
        var service = Service(retriever, model, store);
        Assert.True((await Assert.ThrowsAsync<RagRequestException>(() => service.AskAsync(Guid.NewGuid(),
            new AskRequest("Budget?", DocumentIds: [Guid.NewGuid()]), default))).NotFound);
        store.ConversationExists = false;
        await Assert.ThrowsAsync<RagRequestException>(() => service.AskAsync(Guid.NewGuid(), new AskRequest("Budget?", Guid.NewGuid()), default));
        Assert.Equal(0, retriever.Calls);
        Assert.Equal(0, model.Calls);
    }

    [Fact]
    public void Context_budget_counts_serialization_metadata_and_skips_oversized_chunks()
    {
        var tokenizer = new TiktokenTextTokenizer();
        var huge = Hit(string.Join(" ", Enumerable.Repeat("budget", 1000)));
        var small = Hit();
        var one = Grounding.Assemble([small], tokenizer, 5, 5000);
        var context = Grounding.Assemble([huge, small], tokenizer, 5, one.Tokens);
        Assert.Equal(small.ChunkId, Assert.Single(context.Sources).Hit.ChunkId);
        Assert.Equal(tokenizer.CountTokens(context.Text), context.Tokens);
        Assert.True(context.Tokens <= one.Tokens);
        Assert.Empty(Grounding.Assemble([small], tokenizer, 5, one.Tokens - 1).Sources);
    }

    [Fact]
    public void Vector_SQL_enforces_org_current_ready_profile_and_document_filters_before_limit()
    {
        using var db = new AppDbContextFactory().CreateDbContext([]);
        var retriever = new VectorRetriever(db, new FakeEmbeddings());
        var sql = retriever.Search(new RetrievalRequest(Guid.NewGuid(), "consolidated revenues", [Guid.NewGuid()], 20, "CRCL", 2027,
            new DateOnly(2028, 4, 20), new DateOnly(2028, 4, 1)), new Vector(Enumerable.Repeat(0.01f, 1536).ToArray())).ToQueryString();
        Assert.Contains("organization_id", sql);
        Assert.Contains("is_current", sql);
        Assert.Contains("ready", sql);
        Assert.Contains("embedding_model", sql);
        Assert.Contains("embedding_dimensions", sql);
        Assert.Contains("<=>", sql);
        Assert.Contains("fiscal_year", sql);
        Assert.Contains("filing_date", sql);
        Assert.Contains("filing_date >=", sql);
        Assert.Contains("filing_date <", sql);
        Assert.Contains("LIMIT", sql);
    }
}
