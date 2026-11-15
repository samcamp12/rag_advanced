using FinancialRag.Domain.Entities;

namespace FinancialRag.Application.Documents;

public sealed record UploadDocumentRequest(
    Guid OrganizationId,
    string Filename,
    byte[] Content,
    UploadMetadata Metadata);

public abstract record UploadOutcome
{
    public sealed record Accepted(Guid DocumentId, Guid VersionId, Guid JobId) : UploadOutcome;

    /// <summary>Identical content (SHA-256) already uploaded in this organization; nothing new was created.</summary>
    public sealed record Duplicate(Guid DocumentId, Guid VersionId, Guid? JobId) : UploadOutcome;

    public sealed record Invalid(IReadOnlyDictionary<string, string[]> Errors) : UploadOutcome;
}

public sealed record JobView(
    Guid JobId,
    Guid DocumentVersionId,
    string Status,
    string? Stage,
    int Attempts,
    DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    string? LastError);

public sealed record VersionView(
    Guid VersionId,
    int VersionNumber,
    string Filename,
    string Sha256,
    string ContentType,
    string Status,
    bool IsCurrent,
    DateTimeOffset UploadedAt,
    int ChunkCount,
    JobView? LatestJob);

public sealed record DocumentSummary(
    Guid DocumentId,
    string Title,
    string Ticker,
    string CompanyName,
    string FilingType,
    int? FiscalYear,
    DateOnly? PeriodEnd,
    string? SourceUrl,
    DateTimeOffset CreatedAt,
    VersionView? CurrentVersion);

public sealed record DocumentDetail(DocumentSummary Summary, IReadOnlyList<VersionView> Versions);

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount);

public sealed record DocumentListQuery(
    Guid OrganizationId,
    string? Ticker,
    string? Status,
    string? FilingType,
    int? FiscalYear,
    int Page,
    int PageSize);

public sealed record ChunkView(
    Guid ChunkId,
    int ChunkNumber,
    string? SectionPath,
    int? PageStart,
    int? PageEnd,
    int TokenCount,
    string Text);

public sealed record StoredFile(Stream Content, string Filename, string ContentType);

public interface IDocumentService
{
    Task<UploadOutcome> UploadAsync(UploadDocumentRequest request, CancellationToken cancellationToken);

    Task<PagedResult<DocumentSummary>> ListAsync(DocumentListQuery query, CancellationToken cancellationToken);

    Task<DocumentDetail?> GetAsync(Guid organizationId, Guid documentId, CancellationToken cancellationToken);

    Task<StoredFile?> OpenFileAsync(Guid organizationId, Guid documentId, Guid? versionId, CancellationToken cancellationToken);

    Task<PagedResult<ChunkView>?> ListChunksAsync(
        Guid organizationId, Guid documentId, Guid? versionId, int page, int pageSize, CancellationToken cancellationToken);

    Task<JobView?> GetJobAsync(Guid organizationId, Guid jobId, CancellationToken cancellationToken);

    /// <summary>Re-queues a failed job; jobs in any other state are returned unchanged. Null when not found.</summary>
    Task<JobView?> RetryJobAsync(Guid organizationId, Guid jobId, CancellationToken cancellationToken);
}

public static class StatusNames
{
    public static string ToApi(DocumentVersionStatus s) => s.ToString().ToLowerInvariant();

    public static string ToApi(IngestionJobStatus s) => s.ToString().ToLowerInvariant();
}
