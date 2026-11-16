using FinancialRag.Application.Ingestion;
using FinancialRag.Domain.Abstractions;
using FinancialRag.Domain.Entities;
using FinancialRag.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using Pgvector;

namespace FinancialRag.Infrastructure.Ingestion;

/// <summary>A failure whose message is safe to show to users and store on the job.</summary>
public sealed class IngestionException(string message) : Exception(message);

/// <summary>
/// Claims one job at a time using a lease (FOR UPDATE SKIP LOCKED), parses, chunks, embeds, then writes
/// all chunks and the "ready" status in a single transaction so a failure never leaves a half-built index.
/// </summary>
public sealed class IngestionProcessor(
    AppDbContext db,
    IDocumentParser parser,
    ITextTokenizer tokenizer,
    IEmbeddingProvider embeddings,
    IOptions<IngestionOptions> ingestionOptions,
    IOptions<StorageOptions> storageOptions,
    TimeProvider clock,
    ILogger<IngestionProcessor> logger)
{
    private readonly IngestionOptions _options = ingestionOptions.Value;

    /// <summary>Processes at most one job. Returns false when the queue was empty.</summary>
    public async Task<bool> ProcessNextAsync(string workerId, CancellationToken ct)
    {
        var jobId = await ClaimAsync(workerId, ct);
        if (jobId is null) return false;

        db.ChangeTracker.Clear();
        var job = await db.IngestionJobs
            .Include(j => j.DocumentVersion).ThenInclude(v => v!.Document).ThenInclude(d => d!.Company)
            .SingleAsync(j => j.Id == jobId, ct);
        logger.LogInformation("Processing ingestion job {JobId} (attempt {Attempt}).", job.Id, job.Attempts);

        try
        {
            job.DocumentVersion!.Status = DocumentVersionStatus.Indexing;
            await SetStageAsync(job, "parsing", ct);
            var parsed = await parser.ParseAsync(ResolvePath(job.DocumentVersion.StoragePath), ct);

            await SetStageAsync(job, "chunking", ct);
            var chunks = FixedTokenChunker.Chunk(parsed, tokenizer, _options.ChunkSizeTokens, _options.ChunkOverlapTokens);
            if (chunks.Count == 0) throw new IngestionException("The document contains no indexable text.");

            var info = HeaderInfo(job.DocumentVersion.Document!);
            var headers = chunks.Select(c => ContextHeader.Build(info, c.SectionPath)).ToList();

            await SetStageAsync(job, "embedding", ct);
            var vectors = new List<float[]>(chunks.Count);
            foreach (var batch in Enumerable.Range(0, chunks.Count).Chunk(_options.EmbeddingBatchSize))
            {
                vectors.AddRange(await embeddings.EmbedAsync(batch.Select(i => headers[i] + "\n\n" + chunks[i].Text).ToList(), ct));
                await ExtendLeaseAsync(job, ct);
            }

            await SetStageAsync(job, "saving", ct);
            await SaveIndexAsync(job, parsed, chunks, headers, vectors, ct);
            logger.LogInformation("Ingestion job {JobId} completed with {Count} chunks.", job.Id, chunks.Count);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Shutdown: leave the lease to expire so another worker retries.
            throw;
        }
        catch (Exception ex)
        {
            await FailAsync(job.Id, ex, ct);
        }

        return true;
    }

    private async Task<Guid?> ClaimAsync(string workerId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open) await connection.OpenAsync(ct);

        // Jobs whose lease expired after the final attempt can never be claimed again: fail them visibly.
        await using (var expire = new NpgsqlCommand(
            """
            WITH dead AS (
                UPDATE ingestion_jobs
                SET status = 'failed', completed_at = @now, lease_owner = NULL, lease_expires_at = NULL,
                    last_error = 'The worker stopped responding and the maximum number of attempts was reached.'
                WHERE status = 'running' AND lease_expires_at < @now AND attempts >= @max
                RETURNING document_version_id)
            UPDATE document_versions SET status = 'failed' WHERE id IN (SELECT document_version_id FROM dead)
            """, connection))
        {
            expire.Parameters.AddWithValue("now", now);
            expire.Parameters.AddWithValue("max", _options.MaxAttempts);
            await expire.ExecuteNonQueryAsync(ct);
        }

        await using var claim = new NpgsqlCommand(
            """
            UPDATE ingestion_jobs
            SET status = 'running', lease_owner = @owner, lease_expires_at = @lease, attempts = attempts + 1,
                started_at = COALESCE(started_at, @now), stage = 'starting', last_error = NULL
            WHERE id = (
                SELECT id FROM ingestion_jobs
                WHERE attempts < @max AND (status = 'pending' OR (status = 'running' AND lease_expires_at < @now))
                ORDER BY created_at
                FOR UPDATE SKIP LOCKED
                LIMIT 1)
            RETURNING id
            """, connection);
        claim.Parameters.AddWithValue("owner", workerId);
        claim.Parameters.AddWithValue("lease", now.AddSeconds(_options.LeaseSeconds));
        claim.Parameters.AddWithValue("now", now);
        claim.Parameters.AddWithValue("max", _options.MaxAttempts);
        return await claim.ExecuteScalarAsync(ct) as Guid?;
    }

    private async Task SetStageAsync(IngestionJob job, string stage, CancellationToken ct)
    {
        job.Stage = stage;
        await ExtendLeaseAsync(job, ct);
    }

    private async Task ExtendLeaseAsync(IngestionJob job, CancellationToken ct)
    {
        job.LeaseExpiresAt = clock.GetUtcNow().AddSeconds(_options.LeaseSeconds);
        await db.SaveChangesAsync(ct);
    }

    private static ContextHeaderInfo HeaderInfo(Document d) => new(
        d.Company?.Name, d.Company?.Ticker, d.CompanyNameAsFiled, d.TickerAsFiled,
        d.FilingType, d.PeriodEnd, d.FiscalYear, d.FiscalQuarter, d.FilingDate);

    private async Task SaveIndexAsync(
        IngestionJob job, ParsedDocument parsed, IReadOnlyList<TextChunk> chunks, List<string> headers, List<float[]> vectors, CancellationToken ct)
    {
        var profile = await GetOrCreateProfileAsync(ct);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.DocumentChunks
            .Where(c => c.DocumentVersionId == job.DocumentVersionId && c.IndexProfileId == profile.Id)
            .ExecuteDeleteAsync(ct);

        for (var i = 0; i < chunks.Count; i++)
        {
            var c = chunks[i];
            db.DocumentChunks.Add(new DocumentChunk
            {
                Id = Guid.NewGuid(),
                DocumentVersionId = job.DocumentVersionId,
                IndexProfileId = profile.Id,
                ChunkNumber = c.Number,
                SectionPath = c.SectionPath is { Length: > 1000 } p ? p[..1000] : c.SectionPath,
                ContextHeader = headers[i] is { Length: > 2000 } h ? h[..2000] : headers[i],
                PageStart = c.PageStart,
                PageEnd = c.PageEnd,
                Text = c.Text,
                TokenCount = c.TokenCount,
                Embedding = new Vector(vectors[i]),
            });
        }

        var now = clock.GetUtcNow();
        job.DocumentVersion!.Status = DocumentVersionStatus.Ready;
        job.DocumentVersion.PageCount = parsed.PageCount > 0 ? parsed.PageCount : null;
        job.Status = IngestionJobStatus.Completed;
        job.Stage = "completed";
        job.CompletedAt = now;
        job.LeaseOwner = null;
        job.LeaseExpiresAt = null;
        job.LastError = null;

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>Chunk strategy as stored on the index profile; the header version makes pre-header indexes a distinct profile.</summary>
    private static readonly string ChunkStrategy = $"{FixedTokenChunker.Strategy}+{ContextHeader.Version}";

    private async Task<IndexProfile> GetOrCreateProfileAsync(CancellationToken ct)
    {
        Task<IndexProfile?> Find() => db.IndexProfiles.FirstOrDefaultAsync(p =>
            p.ParserVersion == parser.ParserVersion && p.ChunkStrategy == ChunkStrategy
            && p.ChunkSize == _options.ChunkSizeTokens && p.Overlap == _options.ChunkOverlapTokens
            && p.EmbeddingModel == embeddings.Model && p.EmbeddingDimensions == embeddings.Dimensions, ct);

        var profile = await Find();
        if (profile is not null) return profile;

        profile = new IndexProfile
        {
            Id = Guid.NewGuid(),
            ParserVersion = parser.ParserVersion,
            ChunkStrategy = ChunkStrategy,
            ChunkSize = _options.ChunkSizeTokens,
            Overlap = _options.ChunkOverlapTokens,
            EmbeddingModel = embeddings.Model,
            EmbeddingDimensions = embeddings.Dimensions,
            CreatedAt = clock.GetUtcNow(),
            Status = "active",
        };
        db.IndexProfiles.Add(profile);
        try
        {
            await db.SaveChangesAsync(ct);
            return profile;
        }
        catch (DbUpdateException)
        {
            db.Entry(profile).State = EntityState.Detached;
            return await Find() ?? throw new IngestionException("Could not create the index profile.");
        }
    }

    private async Task FailAsync(Guid jobId, Exception ex, CancellationToken ct)
    {
        logger.LogError(ex, "Ingestion job {JobId} failed.", jobId);
        db.ChangeTracker.Clear();

        var job = await db.IngestionJobs.Include(j => j.DocumentVersion).SingleAsync(j => j.Id == jobId, ct);
        var message = ex switch
        {
            IngestionException or EmbeddingProviderException => ex.Message,
            _ => $"Unexpected error ({ex.GetType().Name}). See worker logs.",
        };
        var permanent = ex is IngestionException || ex is EmbeddingProviderException { IsConfigurationError: true }
            || job.Attempts >= _options.MaxAttempts;

        job.LastError = message.Length > 1900 ? message[..1900] : message;
        job.LeaseOwner = null;
        job.LeaseExpiresAt = null;
        if (permanent)
        {
            job.Status = IngestionJobStatus.Failed;
            job.CompletedAt = clock.GetUtcNow();
            job.DocumentVersion!.Status = DocumentVersionStatus.Failed;
        }
        else
        {
            job.Status = IngestionJobStatus.Pending;
            job.DocumentVersion!.Status = DocumentVersionStatus.Pending;
        }

        await db.SaveChangesAsync(ct);
    }

    private string ResolvePath(string relativePath)
    {
        var root = Path.GetFullPath(storageOptions.Value.ResolvedRoot);
        var full = Path.GetFullPath(Path.Combine(root, relativePath));
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IngestionException("Stored file path is invalid.");
        if (!File.Exists(full)) throw new IngestionException("The stored original file is missing.");
        return full;
    }
}
