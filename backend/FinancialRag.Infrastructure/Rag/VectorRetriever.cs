using FinancialRag.Domain.Abstractions;
using FinancialRag.Domain.Entities;
using FinancialRag.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Pgvector;
using Pgvector.EntityFrameworkCore;

namespace FinancialRag.Infrastructure.Rag;

public sealed class VectorRetriever(AppDbContext db, IEmbeddingProvider embeddings) : IRetriever
{
    // Exposed for offline SQL translation tests. Filtering precedes ordering/limit in PostgreSQL.
    public IQueryable<RetrievalHit> Search(RetrievalRequest request, Vector queryVector)
    {
        var ids = request.DocumentIds?.ToArray();
        var ticker = request.Ticker?.Trim().ToUpperInvariant();
        var query = from chunk in db.DocumentChunks.AsNoTracking()
                    join version in db.DocumentVersions on chunk.DocumentVersionId equals version.Id
                    join document in db.Documents on version.DocumentId equals document.Id
                    join profile in db.IndexProfiles on chunk.IndexProfileId equals profile.Id
                    where document.OrganizationId == request.OrganizationId && version.OrganizationId == request.OrganizationId
                        && version.IsCurrent && version.Status == DocumentVersionStatus.Ready
                        && profile.EmbeddingModel == embeddings.Model && profile.EmbeddingDimensions == embeddings.Dimensions
                        && (ids == null || ids.Length == 0 || ids.Contains(document.Id))
                        && (ticker == null || ticker == "" || document.Company!.Ticker == ticker)
                        && (request.FiscalYear == null || document.FiscalYear == request.FiscalYear)
                        && (request.FilingDate == null || document.FilingDate == request.FilingDate)
                    orderby chunk.Embedding.CosineDistance(queryVector), chunk.Id
                    select new RetrievalHit(chunk.Id, version.Id, chunk.PageStart, chunk.PageEnd, chunk.Text, 0,
                        1 - chunk.Embedding.CosineDistance(queryVector), document.Id, profile.Id, document.Title,
                        version.Filename, version.VersionNumber, chunk.SectionPath, chunk.ContextHeader);
        return query.Take(Math.Clamp(request.TopK, 1, 100));
    }

    public async Task<IReadOnlyList<RetrievalHit>> RetrieveAsync(RetrievalRequest request, CancellationToken ct)
    {
        // Do not call OpenAI when there is no compatible, ready corpus within scope.
        var probe = Search(request, new Vector(Enumerable.Repeat(1f, embeddings.Dimensions).ToArray()));
        if (!await probe.AnyAsync(ct)) return [];
        var vectors = await embeddings.EmbedAsync([request.Query], ct);
        if (vectors.Count != 1 || vectors[0].Length != embeddings.Dimensions || vectors[0].Any(v => !float.IsFinite(v))
            || vectors[0].All(v => v == 0))
            throw new EmbeddingProviderException("The query embedding is invalid or has incompatible dimensions.");
        var vector = new Vector(vectors[0]);
        var rows = await Search(request, vector).ToListAsync(ct);
        return rows.Select((h, index) => h with { Rank = index + 1 }).ToList();
    }
}
