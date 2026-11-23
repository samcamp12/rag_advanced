using FinancialRag.Domain.Abstractions;

namespace FinancialRag.Application.Rag;

public sealed record AskRequest(string Question, Guid? ConversationId = null, Guid[]? DocumentIds = null,
    string Mode = "rag", Guid? ConfigProfileId = null, bool RetrievalEnabled = true,
    string? Ticker = null, int? FiscalYear = null);

public sealed record Citation(int Number, Guid DocumentId, Guid DocumentVersionId, Guid ChunkId,
    int? PageStart, int? PageEnd, string QuotedExcerpt, string Title, string Filename, int VersionNumber, string? SectionPath);
public sealed record AnswerClaim(string Text, IReadOnlyList<int> CitationNumbers);
public sealed record RagUsage(string Model, int InputTokens, int OutputTokens, decimal? EstimatedGenerationCostUsd,
    string? PricingVersion, int QueryEmbeddingTokensEstimated);
public sealed record AskResponse(Guid ConversationId, Guid RetrievalTraceId, string Answer, bool Abstained,
    string? AbstentionReason, IReadOnlyList<AnswerClaim> Claims, IReadOnlyList<Citation> Citations, RagUsage Usage);
public sealed record EvidenceExcerpt(string EvidenceId, string Text);
public sealed record ContextEvidence(RetrievalHit Hit, string SerializedSource, int Tokens,
    IReadOnlyList<EvidenceExcerpt>? Excerpts = null);
public sealed record CitationValidationFailure(string Code, int? ClaimIndex = null, int? CitationIndex = null);
public sealed record EvidenceCheckDiagnostics(string Verdict, string? ProviderResponseId, bool Supported);
public sealed record GenerationDiagnostics(string Draft, CitationValidationFailure? ValidationFailure,
    EvidenceCheckDiagnostics? EvidenceCheck = null);
public sealed record GroundingValidation(IReadOnlyList<AnswerClaim> Claims, IReadOnlyList<Citation> Citations,
    string? Rejection, CitationValidationFailure? Failure = null);
public sealed record RetrievalTrace(IReadOnlyList<RetrievalHit> Candidates, IReadOnlyList<ContextEvidence> Context,
    string ContextText, int ContextTokens, int ContextBudgetTokens, double RetrievalMs, string EmbeddingModel,
    int EmbeddingDimensions, string PromptVersion, string ScoreMetric = "cosine_similarity",
    int CandidateK = 20, int FinalK = 5, int MaxOutputTokens = 1800, string Tokenizer = "cl100k_base",
    DateOnly? FilingDate = null, string RetrievalStrategy = "vector", QueryAnalysis? QueryAnalysis = null);
public sealed record RagRunView(Guid Id, Guid ConversationId, string Question, DateTimeOffset CreatedAt,
    AskRequest Request, AskResponse? Response, RetrievalTrace? Retrieval, double GenerationMs, double TotalMs,
    string? ProviderResponseId, string? Error, GenerationDiagnostics? Generation = null);
public sealed record ConversationView(Guid Id, string Title, DateTimeOffset CreatedAt);

public interface IRagStore
{
    Task<IReadOnlyList<SearchCompany>> GetSearchCompaniesAsync(Guid organizationId, CancellationToken ct);
    Task<bool> ConversationExistsAsync(Guid organizationId, Guid conversationId, CancellationToken ct);
    Task<bool> DocumentsExistAsync(Guid organizationId, IReadOnlyList<Guid> documentIds, CancellationToken ct);
    Task<IReadOnlySet<Guid>> AuthorizedChunksAsync(Guid organizationId, IReadOnlyList<Guid> chunkIds, CancellationToken ct);
    Task SaveAsync(Guid organizationId, RagRunView run, CancellationToken ct);
    Task<RagRunView?> GetRunAsync(Guid organizationId, Guid id, CancellationToken ct);
    Task<IReadOnlyList<ConversationView>> ListConversationsAsync(Guid organizationId, CancellationToken ct);
    Task<IReadOnlyList<RagRunView>?> GetConversationAsync(Guid organizationId, Guid id, CancellationToken ct);
    Task<RetrievalHit?> GetChunkAsync(Guid organizationId, Guid chunkId, CancellationToken ct);
}

public sealed class RagRequestException(string message, bool notFound = false) : Exception(message)
{
    public bool NotFound { get; } = notFound;
}
