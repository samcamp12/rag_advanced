using Pgvector;

namespace FinancialRag.Domain.Entities;

public enum FilingType
{
    TenK,
    TenQ,
    TwentyF,
    SixK,
    Other,
}

public enum DocumentVersionStatus
{
    /// <summary>Metadata found a conflict; nothing is indexed until a user confirms it.</summary>
    NeedsReview,
    Pending,
    Indexing,
    Ready,
    Failed,
}

public enum IngestionJobStatus
{
    Pending,
    Running,
    Completed,
    Failed,
}

public class Document
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }

    /// <summary>Null only while the document is waiting for review and its company is still unresolved.</summary>
    public Guid? CompanyId { get; set; }

    public Company? Company { get; set; }
    public required string Title { get; set; }
    public FilingType FilingType { get; set; }

    /// <summary>Fiscal year is named after the calendar year in which it ends.</summary>
    public int? FiscalYear { get; set; }

    /// <summary>1-4 for quarterly filings; null for annual reports.</summary>
    public int? FiscalQuarter { get; set; }

    /// <summary>The period the numbers describe (e.g. 2026-09-30).</summary>
    public DateOnly? PeriodEnd { get; set; }

    /// <summary>The date the filing became public (EDGAR filing date).</summary>
    public DateOnly? FilingDate { get; set; }

    public string? AccessionNumber { get; set; }

    /// <summary>Ticker and registrant name exactly as printed on the filing; they can differ from the current company.</summary>
    public string? TickerAsFiled { get; set; }

    public string? CompanyNameAsFiled { get; set; }
    public string? SourceUrl { get; set; }

    /// <summary>JSON object: metadata field name -> where the value came from.</summary>
    public string? MetadataSources { get; set; }

    /// <summary>JSON: the issues found while resolving metadata and the values proposed for review.</summary>
    public string? MetadataReview { get; set; }

    public DateTimeOffset? MetadataConfirmedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public List<DocumentVersion> Versions { get; set; } = [];
}

public class DocumentVersion
{
    public Guid Id { get; set; }
    public Guid DocumentId { get; set; }
    public Document? Document { get; set; }

    /// <summary>Denormalized so SHA-256 uniqueness can be enforced per organization by an index.</summary>
    public Guid OrganizationId { get; set; }

    public int VersionNumber { get; set; }
    public required string Sha256 { get; set; }
    public required string Filename { get; set; }

    /// <summary>Path relative to the configured storage root.</summary>
    public required string StoragePath { get; set; }

    public required string ContentType { get; set; }
    public int? PageCount { get; set; }
    public bool IsCurrent { get; set; }
    public DateTimeOffset UploadedAt { get; set; }
    public DocumentVersionStatus Status { get; set; }
    public List<IngestionJob> Jobs { get; set; } = [];
}

public class IngestionJob
{
    public Guid Id { get; set; }
    public Guid DocumentVersionId { get; set; }
    public DocumentVersion? DocumentVersion { get; set; }
    public IngestionJobStatus Status { get; set; }
    public string? Stage { get; set; }
    public int Attempts { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public string? LastError { get; set; }
    public string? LeaseOwner { get; set; }
    public DateTimeOffset? LeaseExpiresAt { get; set; }
}

/// <summary>Immutable description of how chunks were produced; any change creates a new profile.</summary>
public class IndexProfile
{
    public Guid Id { get; set; }
    public required string ParserVersion { get; set; }
    public required string ChunkStrategy { get; set; }
    public int ChunkSize { get; set; }
    public int Overlap { get; set; }
    public required string EmbeddingModel { get; set; }
    public int EmbeddingDimensions { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public required string Status { get; set; }
}

public class DocumentChunk
{
    public const int EmbeddingDimensions = 1536;

    public Guid Id { get; set; }
    public Guid DocumentVersionId { get; set; }
    public Guid IndexProfileId { get; set; }
    public int ChunkNumber { get; set; }
    public string? SectionPath { get; set; }

    /// <summary>Company/filing/period line that was embedded and indexed together with <see cref="Text"/>; never shown as evidence.</summary>
    public string? ContextHeader { get; set; }

    /// <summary>Null when page provenance is unknown (always the case for Markdown).</summary>
    public int? PageStart { get; set; }

    public int? PageEnd { get; set; }
    public required string Text { get; set; }
    public int TokenCount { get; set; }
    public required Vector Embedding { get; set; }
}
