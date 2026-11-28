using FinancialRag.Domain.Abstractions;
using FinancialRag.Application.Rag;
using FinancialRag.Domain.Entities;
using FinancialRag.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Pgvector;
using Pgvector.EntityFrameworkCore;
using NpgsqlTypes;

namespace FinancialRag.Infrastructure.Rag;

public sealed class VectorRetriever(AppDbContext db, IEmbeddingProvider embeddings) : IRetriever
{
    // Exposed for offline SQL translation tests. Filtering precedes ordering/limit in PostgreSQL.
    public IQueryable<RetrievalHit> Search(RetrievalRequest request, Vector queryVector, bool keyword = false)
    {
        var ids = request.DocumentIds?.ToArray();
        var ticker = request.Ticker?.Trim().ToUpperInvariant();
        var monthEnd = request.FilingMonth?.AddMonths(1);
        var terms = string.Join(" | ", QueryReranker.Keywords(request.KeywordQuery ?? request.Query));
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
                        && (request.FilingMonth == null || (document.FilingDate >= request.FilingMonth && document.FilingDate < monthEnd))
                        && (!keyword || EF.Property<NpgsqlTsVector>(chunk, "SearchVector").Matches(EF.Functions.ToTsQuery("english", terms)))
                    orderby (keyword ? EF.Property<NpgsqlTsVector>(chunk, "SearchVector").Rank(EF.Functions.ToTsQuery("english", terms))
                        : -chunk.Embedding.CosineDistance(queryVector)) descending, chunk.Id
                    select new RetrievalHit(chunk.Id, version.Id, chunk.PageStart, chunk.PageEnd, chunk.Text, 0,
                        1 - chunk.Embedding.CosineDistance(queryVector), document.Id, profile.Id, document.Title,
                        version.Filename, version.VersionNumber, chunk.SectionPath, chunk.ContextHeader, null, document.FilingDate);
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
        // Exact financial rows can be absent from the semantic top K. Include lexical
        // candidates for ordinary questions too, within the identical authorization scope.
        if (QueryReranker.Keywords(request.KeywordQuery ?? request.Query).Length > 0)
            rows.AddRange(await Search(request, vector, keyword: true).ToListAsync(ct));
        return rows.DistinctBy(h => h.ChunkId).OrderByDescending(h => h.Score).ThenBy(h => h.ChunkId)
            .Select((h, index) => h with { Rank = index + 1 }).ToList();
    }
}
