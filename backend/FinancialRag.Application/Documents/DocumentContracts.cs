using FinancialRag.Domain.Entities;

namespace FinancialRag.Application.Documents;

public sealed record UploadDocumentRequest(
    Guid OrganizationId,
    string Filename,
    byte[] Content,
    UploadMetadata Metadata);

public abstract record UploadOutcome
{
    /// <summary>Queued for indexing; <paramref name="Issues"/> holds non-blocking notes about the detected metadata.</summary>
    public sealed record Accepted(Guid DocumentId, Guid VersionId, Guid JobId, IReadOnlyList<MetadataIssue>? Issues = null) : UploadOutcome;

    /// <summary>Stored but not queued: the metadata conflicts and a user must confirm it first.</summary>
    public sealed record NeedsReview(Guid DocumentId, Guid VersionId, IReadOnlyList<MetadataIssue> Issues) : UploadOutcome;

    /// <summary>Identical content (SHA-256) already uploaded in this organization; nothing new was created.</summary>
    public sealed record Duplicate(Guid DocumentId, Guid VersionId, Guid? JobId) : UploadOutcome;

    public sealed record Invalid(IReadOnlyDictionary<string, string[]> Errors) : UploadOutcome;
    public sealed record NotFound : UploadOutcome;
    public sealed record Conflict(string Message) : UploadOutcome;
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

public sealed record DocumentMetadataView(
    IReadOnlyDictionary<string, string> Sources,
    IReadOnlyList<MetadataIssue> Issues,
    string? ProposedTicker,
    string? ProposedCompanyName,
    DateTimeOffset? ConfirmedAt);

public sealed record DocumentSummary(
    Guid DocumentId,
    string Title,
    string? Ticker,
    string? CompanyName,
    string FilingType,
    int? FiscalYear,
    int? FiscalQuarter,
    DateOnly? FilingDate,
    DateOnly? PeriodEnd,
    string? AccessionNumber,
    string? TickerAsFiled,
    string? CompanyNameAsFiled,
    string? SourceUrl,
    DateTimeOffset CreatedAt,
    DocumentMetadataView Metadata,
    VersionView? CurrentVersion);

public sealed record DocumentDetail(DocumentSummary Summary, IReadOnlyList<VersionView> Versions);

/// <summary>What a user decides when resolving a document that is waiting for review; null fields keep the stored value.</summary>
public sealed record ConfirmMetadataRequest(
    string? Ticker,
    string? CompanyName,
    string? FilingType,
    DateOnly? FilingDate,
    DateOnly? PeriodEnd,
    int? FiscalYear);

public abstract record ConfirmOutcome
{
    public sealed record Confirmed(Guid DocumentId, Guid VersionId, Guid JobId) : ConfirmOutcome;

    public sealed record NotFound : ConfirmOutcome;

    public sealed record NotInReview : ConfirmOutcome;

    public sealed record Invalid(IReadOnlyDictionary<string, string[]> Errors) : ConfirmOutcome;
}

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

public enum DeleteDocumentOutcome
{
    Deleted,
    NotFound,
    InProgress,
}

public interface IDocumentService
{
    Task<UploadOutcome> UploadAsync(UploadDocumentRequest request, CancellationToken cancellationToken);
    Task<UploadOutcome> ReplaceAsync(Guid documentId, UploadDocumentRequest request, CancellationToken cancellationToken);

    Task<PagedResult<DocumentSummary>> ListAsync(DocumentListQuery query, CancellationToken cancellationToken);

    Task<DocumentDetail?> GetAsync(Guid organizationId, Guid documentId, CancellationToken cancellationToken);

    /// <summary>Deletes all versions, chunks, jobs and original files; active ingestion must finish first.</summary>
    Task<DeleteDocumentOutcome> DeleteAsync(Guid organizationId, Guid documentId, CancellationToken cancellationToken);

    Task<StoredFile?> OpenFileAsync(Guid organizationId, Guid documentId, Guid? versionId, CancellationToken cancellationToken);

    Task<PagedResult<ChunkView>?> ListChunksAsync(
        Guid organizationId, Guid documentId, Guid? versionId, int page, int pageSize, CancellationToken cancellationToken);

    Task<JobView?> GetJobAsync(Guid organizationId, Guid jobId, CancellationToken cancellationToken);

    /// <summary>Applies the user's decision to a document in <c>needs_review</c> and queues it for indexing.</summary>
    Task<ConfirmOutcome> ConfirmMetadataAsync(
        Guid organizationId, Guid documentId, ConfirmMetadataRequest request, CancellationToken cancellationToken);

    /// <summary>Re-queues a failed job; jobs in any other state are returned unchanged. Null when not found.</summary>
    Task<JobView?> RetryJobAsync(Guid organizationId, Guid jobId, CancellationToken cancellationToken);
}

public static class StatusNames
{
    public static string ToApi(DocumentVersionStatus s) => ToSnake(s.ToString());

    public static string ToApi(IngestionJobStatus s) => ToSnake(s.ToString());

    /// <summary>Accepts "needs_review", "needsreview" and "NeedsReview".</summary>
    public static bool TryParse(string? value, out DocumentVersionStatus status) =>
        Enum.TryParse(value?.Replace("_", ""), true, out status);

    public static string ToSnake(string pascal) =>
        string.Concat(pascal.Select((c, i) => i > 0 && char.IsUpper(c) ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));
}
