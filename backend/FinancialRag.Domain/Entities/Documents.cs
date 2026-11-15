using Pgvector;

namespace FinancialRag.Domain.Entities;

public enum FilingType
{
    TenK,
    TenQ,
    Other,
}

public enum DocumentVersionStatus
{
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
    public Guid CompanyId { get; set; }
    public Company? Company { get; set; }
    public required string Title { get; set; }
    public FilingType FilingType { get; set; }
    public int? FiscalYear { get; set; }
    public DateOnly? PeriodEnd { get; set; }
    public string? SourceUrl { get; set; }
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

    /// <summary>Null when page provenance is unknown (always the case for Markdown).</summary>
    public int? PageStart { get; set; }

    public int? PageEnd { get; set; }
    public required string Text { get; set; }
    public int TokenCount { get; set; }
    public required Vector Embedding { get; set; }
}
