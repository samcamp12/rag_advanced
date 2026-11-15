using System.Security.Cryptography;
using FinancialRag.Application.Documents;
using FinancialRag.Application.Ingestion;
using FinancialRag.Domain.Entities;
using FinancialRag.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FinancialRag.Infrastructure.Documents;

public sealed class DocumentService(
    AppDbContext db,
    IOptions<StorageOptions> storage,
    IOptions<IngestionOptions> ingestion,
    TimeProvider clock) : IDocumentService
{
    public async Task<UploadOutcome> UploadAsync(UploadDocumentRequest request, CancellationToken ct)
    {
        var filename = UploadValidator.SanitizeFilename(request.Filename);
        var errors = new Dictionary<string, string[]>();

        var fileError = UploadValidator.ValidateMarkdownFile(filename, request.Content, ingestion.Value.MaxUploadBytes);
        if (fileError is not null) errors["file"] = [fileError];

        var metadata = UploadValidator.ValidateMetadata(request.Metadata);
        foreach (var (key, value) in metadata.Errors) errors[key] = value;
        if (errors.Count > 0) return new UploadOutcome.Invalid(errors);

        var meta = metadata.Value!;
        var sha256 = Convert.ToHexString(SHA256.HashData(request.Content)).ToLowerInvariant();

        var existing = await FindDuplicateAsync(request.OrganizationId, sha256, ct);
        if (existing is not null) return existing;

        var company = await db.Companies.FirstOrDefaultAsync(c => c.Ticker == meta.Ticker, ct);
        if (company is null)
        {
            if (meta.CompanyName is null)
                return new UploadOutcome.Invalid(new Dictionary<string, string[]>
                {
                    ["companyName"] = [$"Unknown ticker {meta.Ticker}; provide companyName to add it."],
                });
            company = new Company { Id = Guid.NewGuid(), Name = meta.CompanyName, Ticker = meta.Ticker };
            db.Companies.Add(company);
        }

        var now = clock.GetUtcNow();
        var documentId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        var jobId = Guid.NewGuid();
        var relativePath = Path.Combine(request.OrganizationId.ToString("N"), versionId.ToString("N") + ".md");

        db.Documents.Add(new Document
        {
            Id = documentId,
            OrganizationId = request.OrganizationId,
            CompanyId = company.Id,
            Title = meta.Title ?? Path.GetFileNameWithoutExtension(filename),
            FilingType = meta.FilingType,
            FiscalYear = meta.FiscalYear,
            PeriodEnd = meta.PeriodEnd,
            SourceUrl = meta.SourceUrl,
            CreatedAt = now,
            Versions =
            [
                new DocumentVersion
                {
                    Id = versionId,
                    OrganizationId = request.OrganizationId,
                    VersionNumber = 1,
                    Sha256 = sha256,
                    Filename = filename,
                    StoragePath = relativePath,
                    ContentType = UploadValidator.MarkdownContentType,
                    IsCurrent = true,
                    UploadedAt = now,
                    Status = DocumentVersionStatus.Pending,
                    Jobs = [new IngestionJob { Id = jobId, Status = IngestionJobStatus.Pending, CreatedAt = now }],
                },
            ],
        });

        // The original bytes are written untouched before the rows exist; the file is removed if the insert fails.
        var fullPath = ResolvePath(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        await File.WriteAllBytesAsync(fullPath, request.Content, ct);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            File.Delete(fullPath);
            db.ChangeTracker.Clear();
            var raced = await FindDuplicateAsync(request.OrganizationId, sha256, ct);
            if (raced is not null) return raced;
            throw;
        }
        catch
        {
            File.Delete(fullPath);
            throw;
        }

        return new UploadOutcome.Accepted(documentId, versionId, jobId);
    }

    private async Task<UploadOutcome.Duplicate?> FindDuplicateAsync(Guid organizationId, string sha256, CancellationToken ct)
    {
        var existing = await db.DocumentVersions.AsNoTracking()
            .Where(v => v.OrganizationId == organizationId && v.Sha256 == sha256)
            .Select(v => new
            {
                v.DocumentId,
                VersionId = v.Id,
                JobId = v.Jobs.OrderByDescending(j => j.CreatedAt).Select(j => (Guid?)j.Id).FirstOrDefault(),
            })
            .FirstOrDefaultAsync(ct);
        return existing is null ? null : new UploadOutcome.Duplicate(existing.DocumentId, existing.VersionId, existing.JobId);
    }

    public async Task<PagedResult<DocumentSummary>> ListAsync(DocumentListQuery query, CancellationToken ct)
    {
        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);

        var documents = db.Documents.AsNoTracking().Where(d => d.OrganizationId == query.OrganizationId);
        if (!string.IsNullOrWhiteSpace(query.Ticker))
        {
            var ticker = query.Ticker.Trim().ToUpperInvariant();
            documents = documents.Where(d => d.Company!.Ticker == ticker);
        }

        if (query.FiscalYear is { } year) documents = documents.Where(d => d.FiscalYear == year);

        if (!string.IsNullOrWhiteSpace(query.FilingType) && UploadValidator.TryParseFilingType(query.FilingType, out var filingType))
            documents = documents.Where(d => d.FilingType == filingType);

        if (!string.IsNullOrWhiteSpace(query.Status) && Enum.TryParse<DocumentVersionStatus>(query.Status, true, out var status))
            documents = documents.Where(d => d.Versions.Any(v => v.IsCurrent && v.Status == status));

        var total = await documents.CountAsync(ct);
        var rows = await documents
            .Include(d => d.Company)
            .Include(d => d.Versions.Where(v => v.IsCurrent)).ThenInclude(v => v.Jobs)
            .OrderByDescending(d => d.CreatedAt).ThenBy(d => d.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .AsSplitQuery()
            .ToListAsync(ct);

        var counts = await ChunkCountsAsync(rows.SelectMany(d => d.Versions).Select(v => v.Id), ct);
        var items = rows.Select(d => ToSummary(d, counts)).ToList();
        return new PagedResult<DocumentSummary>(items, page, pageSize, total);
    }

    public async Task<DocumentDetail?> GetAsync(Guid organizationId, Guid documentId, CancellationToken ct)
    {
        var document = await db.Documents.AsNoTracking()
            .Include(d => d.Company)
            .Include(d => d.Versions).ThenInclude(v => v.Jobs)
            .AsSplitQuery()
            .FirstOrDefaultAsync(d => d.Id == documentId && d.OrganizationId == organizationId, ct);
        if (document is null) return null;

        var counts = await ChunkCountsAsync(document.Versions.Select(v => v.Id), ct);
        var versions = document.Versions.OrderByDescending(v => v.VersionNumber).Select(v => ToVersion(v, counts)).ToList();
        return new DocumentDetail(ToSummary(document, counts), versions);
    }

    public async Task<StoredFile?> OpenFileAsync(Guid organizationId, Guid documentId, Guid? versionId, CancellationToken ct)
    {
        var version = await FindVersionAsync(organizationId, documentId, versionId, ct);
        if (version is null) return null;

        var path = ResolvePath(version.StoragePath);
        if (!File.Exists(path)) return null;
        return new StoredFile(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, true), version.Filename, version.ContentType);
    }

    public async Task<PagedResult<ChunkView>?> ListChunksAsync(
        Guid organizationId, Guid documentId, Guid? versionId, int page, int pageSize, CancellationToken ct)
    {
        var version = await FindVersionAsync(organizationId, documentId, versionId, ct);
        if (version is null) return null;

        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 200);
        var chunks = db.DocumentChunks.AsNoTracking().Where(c => c.DocumentVersionId == version.Id);
        var total = await chunks.CountAsync(ct);
        var items = await chunks.OrderBy(c => c.ChunkNumber)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(c => new ChunkView(c.Id, c.ChunkNumber, c.SectionPath, c.PageStart, c.PageEnd, c.TokenCount, c.Text))
            .ToListAsync(ct);
        return new PagedResult<ChunkView>(items, page, pageSize, total);
    }

    public async Task<JobView?> GetJobAsync(Guid organizationId, Guid jobId, CancellationToken ct)
    {
        var job = await db.IngestionJobs.AsNoTracking()
            .FirstOrDefaultAsync(j => j.Id == jobId && j.DocumentVersion!.OrganizationId == organizationId, ct);
        return job is null ? null : ToJob(job);
    }

    public async Task<JobView?> RetryJobAsync(Guid organizationId, Guid jobId, CancellationToken ct)
    {
        var job = await db.IngestionJobs.Include(j => j.DocumentVersion)
            .FirstOrDefaultAsync(j => j.Id == jobId && j.DocumentVersion!.OrganizationId == organizationId, ct);
        if (job is null) return null;

        if (job.Status == IngestionJobStatus.Failed)
        {
            job.Status = IngestionJobStatus.Pending;
            job.Stage = null;
            job.Attempts = 0;
            job.LastError = null;
            job.StartedAt = null;
            job.CompletedAt = null;
            job.LeaseOwner = null;
            job.LeaseExpiresAt = null;
            job.DocumentVersion!.Status = DocumentVersionStatus.Pending;
            await db.SaveChangesAsync(ct);
        }

        return ToJob(job);
    }

    private async Task<DocumentVersion?> FindVersionAsync(Guid organizationId, Guid documentId, Guid? versionId, CancellationToken ct) =>
        await db.DocumentVersions.AsNoTracking()
            .Where(v => v.DocumentId == documentId && v.OrganizationId == organizationId)
            .Where(v => versionId == null ? v.IsCurrent : v.Id == versionId)
            .FirstOrDefaultAsync(ct);

    private async Task<Dictionary<Guid, int>> ChunkCountsAsync(IEnumerable<Guid> versionIds, CancellationToken ct)
    {
        var ids = versionIds.ToList();
        if (ids.Count == 0) return [];
        return await db.DocumentChunks.AsNoTracking()
            .Where(c => ids.Contains(c.DocumentVersionId))
            .GroupBy(c => c.DocumentVersionId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, ct);
    }

    /// <summary>Resolves a stored relative path and refuses anything that escapes the storage root.</summary>
    private string ResolvePath(string relativePath)
    {
        var root = Path.GetFullPath(storage.Value.ResolvedRoot);
        var full = Path.GetFullPath(Path.Combine(root, relativePath));
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Storage path escapes the storage root.");
        return full;
    }

    private static DocumentSummary ToSummary(Document d, Dictionary<Guid, int> counts)
    {
        var current = d.Versions.FirstOrDefault(v => v.IsCurrent);
        return new DocumentSummary(
            d.Id,
            d.Title,
            d.Company!.Ticker,
            d.Company.Name,
            UploadValidator.FilingTypeToString(d.FilingType),
            d.FiscalYear,
            d.PeriodEnd,
            d.SourceUrl,
            d.CreatedAt,
            current is null ? null : ToVersion(current, counts));
    }

    private static VersionView ToVersion(DocumentVersion v, Dictionary<Guid, int> counts)
    {
        var job = v.Jobs.OrderByDescending(j => j.CreatedAt).FirstOrDefault();
        return new VersionView(
            v.Id,
            v.VersionNumber,
            v.Filename,
            v.Sha256,
            v.ContentType,
            StatusNames.ToApi(v.Status),
            v.IsCurrent,
            v.UploadedAt,
            counts.GetValueOrDefault(v.Id),
            job is null ? null : ToJob(job));
    }

    private static JobView ToJob(IngestionJob j) => new(
        j.Id, j.DocumentVersionId, StatusNames.ToApi(j.Status), j.Stage, j.Attempts, j.CreatedAt, j.StartedAt, j.CompletedAt, j.LastError);
}
