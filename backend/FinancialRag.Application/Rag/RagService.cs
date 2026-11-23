using System.Diagnostics;
using FinancialRag.Application.Ingestion;
using FinancialRag.Domain.Abstractions;
using Microsoft.Extensions.Options;

namespace FinancialRag.Application.Rag;

public sealed class RagService(IRetriever retriever, IChatModel model, IRagStore store, IEmbeddingProvider embeddings,
    ITextTokenizer tokenizer, IOptions<RagOptions> options, TimeProvider clock)
{
    private readonly RagOptions _options = options.Value;

    public async Task ValidateAsync(Guid organizationId, AskRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Question) || request.Question.Length > 4000)
            throw new RagRequestException("Question must contain 1–4000 characters.");
        if (request.Mode != "rag" || request.ConfigProfileId is not null)
            throw new RagRequestException("M2 supports mode 'rag' and the server's baseline configuration only.");
        if (request.DocumentIds?.Length > 100 || request.DocumentIds?.Contains(Guid.Empty) == true)
            throw new RagRequestException("Select at most 100 valid document IDs.");
        if (request.Ticker?.Length > 16 || request.FiscalYear is < 1900 or > 2200)
            throw new RagRequestException("Ticker must be at most 16 characters; fiscal year must be 1900–2200.");
        if (request.ConversationId is { } conversation && !await store.ConversationExistsAsync(organizationId, conversation, ct))
            throw new RagRequestException("Conversation not found.", true);
        if (request.DocumentIds is { Length: > 0 } ids && !await store.DocumentsExistAsync(organizationId, ids, ct))
            throw new RagRequestException("One or more selected documents were not found.", true);
    }

    public async Task<RetrievalTrace> DebugAsync(Guid organizationId, AskRequest request, CancellationToken ct)
    {
        await ValidateAsync(organizationId, request, ct);
        var timer = Stopwatch.StartNew();
        var companies = request.RetrievalEnabled ? await store.GetSearchCompaniesAsync(organizationId, ct) : [];
        var analysis = FinancialQuery.Analyze(request, companies);
        var retrieval = new RetrievalRequest(organizationId, analysis.SearchText, request.DocumentIds,
            _options.CandidateK, analysis.Ticker, analysis.FiscalYear, analysis.FilingDate,
            KeywordQuery: string.Join(' ', analysis.Keywords));
        var hits = new List<RetrievalHit>();
        if (request.RetrievalEnabled)
        {
            // Search each explicitly requested filing month so one report cannot crowd out the other.
            if (analysis.FilingMonths is { Count: > 0 } months)
                foreach (var month in months)
                    hits.AddRange(await retriever.RetrieveAsync(retrieval with { FilingMonth = month }, ct));
            else hits.AddRange(await retriever.RetrieveAsync(retrieval, ct));
        }
        hits = hits.DistinctBy(h => h.ChunkId).OrderByDescending(h => h.Score)
            .Select((h, i) => h with { Rank = i + 1 }).ToList();
        var ranked = QueryReranker.Rank(hits, analysis.FilingMonths is { Count: > 0 }
            ? analysis.SearchText + " " + string.Join(' ', analysis.Keywords) : analysis.SearchText,
            focused: analysis.FilingMonths is { Count: > 0 });
        if (analysis.FilingMonths is { Count: > 1 })
            ranked = ranked.GroupBy(h => h.DocumentId).SelectMany(g => g.Select((hit, index) => (hit, index)))
                .OrderBy(x => x.index).Select(x => x.hit).ToArray();
        var elapsed = timer.Elapsed.TotalMilliseconds;
        var context = Grounding.Assemble(ranked, tokenizer, _options.FinalK, _options.ContextBudgetTokens);
        return new RetrievalTrace(hits, context.Sources, context.Text, context.Tokens, _options.ContextBudgetTokens,
            elapsed, embeddings.Model, embeddings.Dimensions, Grounding.PromptVersion,
            CandidateK: _options.CandidateK, FinalK: _options.FinalK, MaxOutputTokens: _options.MaxOutputTokens,
            FilingDate: analysis.FilingDate, RetrievalStrategy: analysis.FilingMonths is { Count: > 0 }
                ? "hybrid_with_bm25_rerank" : QueryReranker.Strategy, QueryAnalysis: analysis);
    }

    public async Task<AskResponse> AskAsync(Guid organizationId, AskRequest request, CancellationToken ct)
    {
        await ValidateAsync(organizationId, request, ct);
        request = request with { Question = request.Question.Trim() };
        var timer = Stopwatch.StartNew();
        var run = new RagRunView(Guid.NewGuid(), request.ConversationId ?? Guid.NewGuid(), request.Question,
            clock.GetUtcNow(), request, null, null, 0, 0, null, null);
        try
        {
            var trace = await DebugAsync(organizationId, request, ct);
            run = run with { Retrieval = trace };
            var claims = (IReadOnlyList<AnswerClaim>)[];
            var citations = (IReadOnlyList<Citation>)[];
            string? reason = request.RetrievalEnabled ? "no_context" : "retrieval_disabled";
            var completion = new ChatCompletion("", 0, 0);
            if (trace.Context.Count > 0)
            {
                var generation = Stopwatch.StartNew();
                try
                {
                    completion = await model.CompleteAsync(new ChatRequest(Grounding.SystemPrompt,
                        System.Text.Json.JsonSerializer.Serialize(new { question = request.Question })
                        + "\nSOURCES (JSON lines):\n" + trace.ContextText, _options.MaxOutputTokens), ct);
                    run = run with { ProviderResponseId = completion.ResponseId };
                    var authorized = await store.AuthorizedChunksAsync(organizationId, trace.Context.Select(e => e.Hit.ChunkId).ToArray(), ct);
                    var validation = Grounding.ValidateDetailed(completion.Text, trace.Context, authorized);
                    (claims, citations, reason) = (validation.Claims, validation.Citations, validation.Rejection);
                    run = run with { Generation = new(completion.Text, validation.Failure) };
                    if (reason is null)
                    {
                        var check = await model.CompleteAsync(new ChatRequest(Grounding.VerificationPrompt,
                            System.Text.Json.JsonSerializer.Serialize(new { question = request.Question, claims,
                                citations = citations.Select(c => new { c.Number, c.Filename,
                                    FilingDate = trace.Context.First(e => e.Hit.ChunkId == c.ChunkId).Hit.FilingDate,
                                    QuotedExcerpt = c.QuotedExcerpt.Replace("\u200B", "").Replace("\uFEFF", "") }) })
                            + "\nSOURCES (JSON lines):\n" + trace.ContextText, _options.MaxOutputTokens, VerifyEvidence: true), ct);
                        var supported = Grounding.IsSupported(check.Text);
                        run = run with { Generation = run.Generation! with {
                            EvidenceCheck = new(check.Text, check.ResponseId, supported)
                        } };
                        completion = completion with {
                            InputTokens = completion.InputTokens + check.InputTokens,
                            OutputTokens = completion.OutputTokens + check.OutputTokens
                        };
                        if (!supported) (claims, citations, reason) = ([], [], "unsupported_claims");
                    }
                }
                finally { run = run with { GenerationMs = generation.Elapsed.TotalMilliseconds }; }
            }
            var actualModel = completion.ActualModel ?? model.Model;
            var priced = actualModel == _options.PricedModel;
            var embeddingQueries = trace.QueryAnalysis?.FilingMonths is { Count: > 0 } months
                ? months.Count(month => trace.Candidates.Any(h => h.FilingDate >= month && h.FilingDate < month.AddMonths(1))) : 1;
            var usage = new RagUsage(actualModel, completion.InputTokens, completion.OutputTokens,
                priced ? (completion.InputTokens * _options.InputUsdPerMillion + completion.OutputTokens * _options.OutputUsdPerMillion) / 1_000_000m : null,
                priced ? _options.PricingVersion : null,
                request.RetrievalEnabled && trace.Candidates.Count > 0
                    ? embeddingQueries * tokenizer.CountTokens(trace.QueryAnalysis?.SearchText ?? request.Question) : 0);
            var answer = reason is null
                ? string.Join("\n\n", claims.Select(c => c.Text + " " + string.Join(" ", c.CitationNumbers.Select(n => $"[{n}]"))))
                : Grounding.AbstentionMessage(reason);
            var result = new AskResponse(run.ConversationId, run.Id, answer, reason is not null, reason, claims, citations, usage);
            await store.SaveAsync(organizationId, run with { Response = result, TotalMs = timer.Elapsed.TotalMilliseconds }, ct);
            return result;
        }
        catch (Exception ex) when (ex is ChatModelException or EmbeddingProviderException)
        {
            await store.SaveAsync(organizationId, run with { Error = ex.Message, TotalMs = timer.Elapsed.TotalMilliseconds }, ct);
            throw;
        }
    }
}
