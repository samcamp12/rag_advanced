namespace FinancialRag.Domain.Abstractions;

public interface IRetriever
{
    Task<IReadOnlyList<RetrievalHit>> RetrieveAsync(RetrievalRequest request, CancellationToken cancellationToken);
}

/// <summary>Every request is scoped to an organization; document filtering is never left to the model.</summary>
public sealed record RetrievalRequest(
    Guid OrganizationId,
    string Query,
    IReadOnlyList<Guid>? DocumentIds,
    int TopK,
    string? Ticker = null,
    int? FiscalYear = null,
    DateOnly? FilingDate = null,
    DateOnly? FilingMonth = null,
    string? KeywordQuery = null);

public sealed record RetrievalHit(
    Guid ChunkId,
    Guid DocumentVersionId,
    int? PageStart,
    int? PageEnd,
    string Text,
    int Rank,
    double Score,
    Guid DocumentId = default,
    Guid IndexProfileId = default,
    string Title = "",
    string Filename = "",
    int VersionNumber = 1,
    string? SectionPath = null,
    string? ContextHeader = null,
    string? SelectionReason = null,
    DateOnly? FilingDate = null);
