using System.Security.Cryptography;
using System.Text;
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

        var accession = FilenameMetadataParser.Parse(filename)?.AccessionNumber;
        if (accession is not null)
        {
            var sameFiling = await FindDuplicateByAccessionAsync(request.OrganizationId, accession, ct);
            if (sameFiling is not null) return sameFiling;
        }

        var markdown = new UTF8Encoding(false).GetString(request.Content).TrimStart('\uFEFF');
        var resolved = MetadataResolver.Resolve(filename, markdown, meta, await LoadKnownCompaniesAsync(ct));
        var needsReview = resolved.NeedsReview;

        var now = clock.GetUtcNow();
        var documentId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        var jobId = Guid.NewGuid();
        var relativePath = Path.Combine(request.OrganizationId.ToString("N"), versionId.ToString("N") + ".md");

        // A document that needs review keeps its proposed company but is not indexed, so it can never answer a question.
        var companyId = needsReview ? resolved.Company?.Id : await ApplyCompanyAsync(resolved, ct);
        var review = new MetadataReviewData(
            resolved.Issues, resolved.Ticker, resolved.CompanyName ?? resolved.Company?.Name);

        db.Documents.Add(new Document
        {
            Id = documentId,
            OrganizationId = request.OrganizationId,
            CompanyId = companyId,
            Title = meta.Title ?? Path.GetFileNameWithoutExtension(filename),
            FilingType = resolved.FilingType,
            FiscalYear = resolved.FiscalYear,
            FiscalQuarter = resolved.FiscalQuarter,
            PeriodEnd = resolved.PeriodEnd,
            FilingDate = resolved.FilingDate,
            AccessionNumber = resolved.AccessionNumber,
            TickerAsFiled = resolved.TickerAsFiled,
            CompanyNameAsFiled = resolved.CompanyNameAsFiled,
            SourceUrl = meta.SourceUrl,
            MetadataSources = MetadataJson.Serialize(resolved.Sources),
            MetadataReview = MetadataJson.Serialize(review),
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
                    Status = needsReview ? DocumentVersionStatus.NeedsReview : DocumentVersionStatus.Pending,
                    Jobs = needsReview ? [] : [new IngestionJob { Id = jobId, Status = IngestionJobStatus.Pending, CreatedAt = now }],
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
            var raced = await FindDuplicateAsync(request.OrganizationId, sha256, ct)
                ?? (accession is null ? null : await FindDuplicateByAccessionAsync(request.OrganizationId, accession, ct));
            if (raced is not null) return raced;
            throw;
        }
        catch
        {
            File.Delete(fullPath);
            throw;
        }

        return needsReview
            ? new UploadOutcome.NeedsReview(documentId, versionId, resolved.Issues)
            : new UploadOutcome.Accepted(documentId, versionId, jobId, resolved.Issues);
    }

    public async Task<UploadOutcome> ReplaceAsync(Guid documentId, UploadDocumentRequest request, CancellationToken ct)
    {
        var filename = UploadValidator.SanitizeFilename(request.Filename);
        if (UploadValidator.ValidateMarkdownFile(filename, request.Content, ingestion.Value.MaxUploadBytes) is { } error)
            return new UploadOutcome.Invalid(new Dictionary<string, string[]> { ["file"] = [error] });
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var document = await db.Documents.FromSqlInterpolated(
                $"SELECT * FROM documents WHERE id = {documentId} AND organization_id = {request.OrganizationId} FOR UPDATE")
            .SingleOrDefaultAsync(ct);
        if (document is null) return new UploadOutcome.NotFound();
        var versions = await db.DocumentVersions.Where(v => v.DocumentId == documentId).ToListAsync(ct);
        if (document.CompanyId is null || versions.Any(v => v.Status is DocumentVersionStatus.Pending or DocumentVersionStatus.Indexing or DocumentVersionStatus.NeedsReview))
            return new UploadOutcome.Conflict("Finish indexing or metadata review before replacing this document.");
        var sha256 = Convert.ToHexString(SHA256.HashData(request.Content)).ToLowerInvariant();
        var duplicate = await FindDuplicateAsync(request.OrganizationId, sha256, ct);
        if (duplicate is not null)
        {
            if (duplicate.DocumentId == documentId && versions.Any(v => v.Id == duplicate.VersionId && v.IsCurrent)) return duplicate;
            return new UploadOutcome.Conflict("This content already exists in another document or an older version. No new version was created.");
        }
        var company = await db.Companies.SingleAsync(c => c.Id == document.CompanyId, ct);
        var metadata = new UploadMetadata(company.Ticker, company.Name, document.Title,
            UploadValidator.FilingTypeToString(document.FilingType), document.FiscalYear, document.PeriodEnd, document.SourceUrl, document.FilingDate);
        var resolved = MetadataResolver.Resolve(filename, Encoding.UTF8.GetString(request.Content).TrimStart('\uFEFF'),
            UploadValidator.ValidateMetadata(metadata).Value!, await LoadKnownCompaniesAsync(ct));
        var accession = FilenameMetadataParser.Parse(filename)?.AccessionNumber;
        if (resolved.NeedsReview || (accession is not null && document.AccessionNumber is not null && accession != document.AccessionNumber))
            return new UploadOutcome.Invalid(new Dictionary<string, string[]> { ["file"] =
                ["A replacement must describe the same company and filing period. Upload a different filing as a separate document.",
                    .. resolved.Issues.Where(i => i.Severity == IssueSeverity.Blocking).Select(i => i.Message)] });

        var now = clock.GetUtcNow();
        var versionId = Guid.NewGuid();
        var jobId = Guid.NewGuid();
        var relativePath = Path.Combine(request.OrganizationId.ToString("N"), versionId.ToString("N") + ".md");
        var fullPath = ResolvePath(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        try
        {
            await File.WriteAllBytesAsync(fullPath, request.Content, ct);
            foreach (var version in versions) version.IsCurrent = false;
            // Release the partial unique index before inserting the new current version, within the same transaction.
            await db.SaveChangesAsync(ct);
            db.DocumentVersions.Add(new DocumentVersion
            {
                Id = versionId, DocumentId = documentId, OrganizationId = request.OrganizationId,
                VersionNumber = versions.Select(v => v.VersionNumber).DefaultIfEmpty(0).Max() + 1,
                Sha256 = sha256, Filename = filename, StoragePath = relativePath, ContentType = UploadValidator.MarkdownContentType,
                IsCurrent = true, UploadedAt = now, Status = DocumentVersionStatus.Pending,
                Jobs = [new IngestionJob { Id = jobId, Status = IngestionJobStatus.Pending, CreatedAt = now }],
            });
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            File.Delete(fullPath);
            return new UploadOutcome.Conflict("The content was uploaded concurrently. Refresh the library before retrying.");
        }
        catch { File.Delete(fullPath); throw; }
        return new UploadOutcome.Accepted(documentId, versionId, jobId, resolved.Issues);
    }

    public async Task<ConfirmOutcome> ConfirmMetadataAsync(
        Guid organizationId, Guid documentId, ConfirmMetadataRequest request, CancellationToken ct)
    {
        var document = await db.Documents.Include(d => d.Versions)
            .FirstOrDefaultAsync(d => d.Id == documentId && d.OrganizationId == organizationId, ct);
        if (document is null) return new ConfirmOutcome.NotFound();

        var version = document.Versions.FirstOrDefault(v => v.IsCurrent);
        if (version is null || version.Status != DocumentVersionStatus.NeedsReview) return new ConfirmOutcome.NotInReview();

        var typed = UploadValidator.ValidateMetadata(new UploadMetadata(
            request.Ticker, request.CompanyName, null, request.FilingType, request.FiscalYear, request.PeriodEnd, null, request.FilingDate));
        if (!typed.IsValid) return new ConfirmOutcome.Invalid(typed.Errors);

        var review = MetadataJson.Deserialize<MetadataReviewData>(document.MetadataReview);
        var known = await LoadKnownCompaniesAsync(ct);
        var filingType = typed.Value!.FilingType ?? document.FilingType;
        var filingDate = typed.Value.FilingDate ?? document.FilingDate;
        var periodEnd = typed.Value.PeriodEnd ?? document.PeriodEnd;

        var ticker = typed.Value.Ticker ?? review?.ProposedTicker
            ?? known.FirstOrDefault(c => c.Id == document.CompanyId)?.Ticker;
        if (ticker is null)
            return new ConfirmOutcome.Invalid(new Dictionary<string, string[]> { ["ticker"] = ["A ticker is required to confirm this document."] });

        var existing = MetadataResolver.FindByTicker(known, ticker, filingDate);
        Company company;
        if (existing is not null)
        {
            company = await db.Companies.Include(c => c.Identifiers).SingleAsync(c => c.Id == existing.Id, ct);
        }
        else
        {
            var name = typed.Value.CompanyName ?? review?.ProposedCompanyName ?? document.CompanyNameAsFiled;
            if (name is null)
                return new ConfirmOutcome.Invalid(new Dictionary<string, string[]>
                {
                    ["companyName"] = [$"{ticker} is not a known company; enter the company name to add it."],
                });
            company = new Company { Id = Guid.NewGuid(), Name = name, Ticker = ticker };
            db.Companies.Add(company);
        }

        var aliases = new List<AliasToRecord>();
        if (document.TickerAsFiled is { } filedTicker
            && !string.Equals(filedTicker, company.Ticker, StringComparison.OrdinalIgnoreCase))
        {
            var owner = MetadataResolver.FindByTicker(known, filedTicker, filingDate);
            if (owner is null || owner.Id == company.Id) aliases.Add(new(CompanyIdentifierKind.Ticker, filedTicker));
        }

        if (document.CompanyNameAsFiled is { } filedName)
            aliases.Add(new(CompanyIdentifierKind.Name, filedName));
        AddAliases(company, aliases, "confirmed");

        var text = await ReadStoredTextAsync(version, ct);
        var sources = MetadataJson.Deserialize<Dictionary<string, string>>(document.MetadataSources) ?? [];
        if (typed.Value.PeriodEnd is not null) sources["periodEnd"] = MetadataSource.Confirmed;
        var knownCompany = known.FirstOrDefault(c => c.Id == company.Id);
        var fiscal = MetadataResolver.ResolveFiscal(
            new ValidatedMetadata(null, null, null, null, request.FiscalYear, null, null),
            CoverPageParser.Parse(text), knownCompany, filingType, periodEnd, sources, []);

        foreach (var field in (review?.Issues ?? []).Where(i => i.Severity == IssueSeverity.Blocking).Select(i => i.Field))
            sources[field] = MetadataSource.Confirmed;
        if (typed.Value.Ticker is not null) sources["ticker"] = MetadataSource.Confirmed;
        if (typed.Value.FilingType is not null) sources["filingType"] = MetadataSource.Confirmed;
        if (typed.Value.FilingDate is not null) sources["filingDate"] = MetadataSource.Confirmed;
        if (typed.Value.CompanyName is not null) sources["companyName"] = MetadataSource.Confirmed;
        if (request.FiscalYear is not null) sources["fiscalYear"] = MetadataSource.Confirmed;

        LearnFiscalYearEnd(company, filingType, fiscal.Fye);

        var now = clock.GetUtcNow();
        var jobId = Guid.NewGuid();
        document.CompanyId = company.Id;
        document.FilingType = filingType;
        document.FilingDate = filingDate;
        document.PeriodEnd = periodEnd;
        document.FiscalYear = fiscal.Year;
        document.FiscalQuarter = fiscal.Quarter;
        document.MetadataSources = MetadataJson.Serialize(sources);
        document.MetadataConfirmedAt = now;
        version.Status = DocumentVersionStatus.Pending;
        db.IngestionJobs.Add(new IngestionJob
        {
            Id = jobId, DocumentVersionId = version.Id, Status = IngestionJobStatus.Pending, CreatedAt = now,
        });

        await db.SaveChangesAsync(ct);
        return new ConfirmOutcome.Confirmed(documentId, version.Id, jobId);
    }

    private async Task<List<KnownCompany>> LoadKnownCompaniesAsync(CancellationToken ct)
    {
        var companies = await db.Companies.AsNoTracking().Include(c => c.Identifiers).ToListAsync(ct);
        return companies.Select(c => new KnownCompany(
            c.Id,
            c.Name,
            c.Ticker,
            c.FiscalYearEndMonth is { } month && c.FiscalYearEndDay is { } day ? new FiscalYearEnd(month, day) : null,
            c.Identifiers.Select(i => new KnownIdentifier(i.Kind, i.Value, i.ValidFrom, i.ValidTo)).ToList())).ToList();
    }

    /// <summary>Loads or creates the resolved company, records aliases and learns the fiscal year end from annual reports.</summary>
    private async Task<Guid> ApplyCompanyAsync(ResolvedMetadata resolved, CancellationToken ct)
    {
        Company company;
        if (resolved.Company is { } known)
        {
            company = await db.Companies.Include(c => c.Identifiers).SingleAsync(c => c.Id == known.Id, ct);
        }
        else
        {
            company = new Company { Id = Guid.NewGuid(), Name = resolved.CompanyName!, Ticker = resolved.Ticker! };
            db.Companies.Add(company);
        }

        AddAliases(company, resolved.Aliases, "auto");
        LearnFiscalYearEnd(company, resolved.FilingType, resolved.FiscalYearEnd);
        return company.Id;
    }

    private void AddAliases(Company company, IEnumerable<AliasToRecord> aliases, string source)
    {
        foreach (var alias in aliases)
        {
            var known = alias.Kind == CompanyIdentifierKind.Ticker
                ? string.Equals(alias.Value, company.Ticker, StringComparison.OrdinalIgnoreCase)
                    || company.Identifiers.Any(i => i.Kind == alias.Kind && string.Equals(i.Value, alias.Value, StringComparison.OrdinalIgnoreCase))
                : CompanyNames.AreSame(alias.Value, company.Name)
                    || company.Identifiers.Any(i => i.Kind == alias.Kind && CompanyNames.AreSame(i.Value, alias.Value));
            if (known) continue;

            // Added through the set: a client-generated key on an entity reached via a tracked parent would be treated as an update.
            db.CompanyIdentifiers.Add(new CompanyIdentifier
            {
                Id = Guid.NewGuid(), CompanyId = company.Id, Kind = alias.Kind, Value = alias.Value, Source = source,
            });
        }
    }

    private static void LearnFiscalYearEnd(Company company, FilingType type, FiscalYearEnd? fiscalYearEnd)
    {
        if (!FiscalCalendar.IsAnnual(type) || fiscalYearEnd is not { } fye || company.FiscalYearEndMonth is not null) return;
        company.FiscalYearEndMonth = fye.Month;
        company.FiscalYearEndDay = fye.Day;
    }

    private async Task<string> ReadStoredTextAsync(DocumentVersion version, CancellationToken ct)
    {
        var path = ResolvePath(version.StoragePath);
        return File.Exists(path) ? await File.ReadAllTextAsync(path, ct) : "";
    }

    private async Task<UploadOutcome.Duplicate?> FindDuplicateByAccessionAsync(Guid organizationId, string accession, CancellationToken ct)
    {
        var existing = await db.Documents.AsNoTracking()
            .Where(d => d.OrganizationId == organizationId && d.AccessionNumber == accession)
            .Select(d => new
            {
                DocumentId = d.Id,
                Version = d.Versions.Where(v => v.IsCurrent).Select(v => new
                {
                    v.Id,
                    JobId = v.Jobs.OrderByDescending(j => j.CreatedAt).Select(j => (Guid?)j.Id).FirstOrDefault(),
                }).FirstOrDefault(),
            })
            .FirstOrDefaultAsync(ct);
        return existing?.Version is null ? null : new UploadOutcome.Duplicate(existing.DocumentId, existing.Version.Id, existing.Version.JobId);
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

        if (!string.IsNullOrWhiteSpace(query.Status) && StatusNames.TryParse(query.Status, out var status))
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

    public async Task<DeleteDocumentOutcome> DeleteAsync(Guid organizationId, Guid documentId, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Lock the parent against concurrent removal/metadata confirmation, and jobs against claims/retries.
        var document = await db.Documents.FromSqlInterpolated(
                $"SELECT * FROM documents WHERE id = {documentId} AND organization_id = {organizationId} FOR UPDATE")
            .SingleOrDefaultAsync(ct);
        if (document is null) return DeleteDocumentOutcome.NotFound;

        var jobs = await db.IngestionJobs.FromSqlInterpolated($"""
            SELECT j.* FROM ingestion_jobs j
            JOIN document_versions v ON v.id = j.document_version_id
            WHERE v.document_id = {documentId} AND v.organization_id = {organizationId}
            FOR UPDATE OF j
            """).AsNoTracking().ToListAsync(ct);
        var versions = await db.DocumentVersions.AsNoTracking()
            .Where(v => v.DocumentId == documentId).ToListAsync(ct);
        if (versions.Any(v => v.Status is DocumentVersionStatus.Pending or DocumentVersionStatus.Indexing)
            || jobs.Any(j => j.Status is IngestionJobStatus.Pending or IngestionJobStatus.Running))
            return DeleteDocumentOutcome.InProgress;

        var paths = versions.Select(v => ResolvePath(v.StoragePath)).Distinct().ToList();
        // Database cascades remove every version, ingestion job, and indexed chunk (including vectors).
        db.Documents.Remove(document);
        await db.SaveChangesAsync(ct);
        foreach (var path in paths) File.Delete(path); // Missing originals do not prevent removing the index.
        await tx.CommitAsync(ct);
        return DeleteDocumentOutcome.Deleted;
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
        var review = MetadataJson.Deserialize<MetadataReviewData>(d.MetadataReview);
        return new DocumentSummary(
            d.Id,
            d.Title,
            d.Company?.Ticker,
            d.Company?.Name,
            UploadValidator.FilingTypeToString(d.FilingType),
            d.FiscalYear,
            d.FiscalQuarter,
            d.FilingDate,
            d.PeriodEnd,
            d.AccessionNumber,
            d.TickerAsFiled,
            d.CompanyNameAsFiled,
            d.SourceUrl,
            d.CreatedAt,
            new DocumentMetadataView(
                MetadataJson.Deserialize<Dictionary<string, string>>(d.MetadataSources) ?? [],
                review?.Issues ?? [],
                review?.ProposedTicker,
                review?.ProposedCompanyName,
                d.MetadataConfirmedAt),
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
