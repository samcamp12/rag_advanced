using System.Text.Json;
using FinancialRag.Application.Rag;
using FinancialRag.Domain.Abstractions;
using FinancialRag.Domain.Entities;
using FinancialRag.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FinancialRag.Infrastructure.Rag;

public sealed class RagStore(AppDbContext db) : IRagStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<SearchCompany>> GetSearchCompaniesAsync(Guid organizationId, CancellationToken ct)
    {
        var companyIds = db.Documents.Where(d => d.OrganizationId == organizationId && d.CompanyId != null).Select(d => d.CompanyId);
        var companies = await db.Companies.AsNoTracking().Include(c => c.Identifiers).Where(c => companyIds.Contains(c.Id)).ToListAsync(ct);
        return companies.Select(c => new SearchCompany(c.Id, c.Ticker, c.Name,
            c.Identifiers.Where(i => i.Kind == CompanyIdentifierKind.Ticker).Select(i => i.Value).ToArray(),
            c.Identifiers.Where(i => i.Kind == CompanyIdentifierKind.Name).Select(i => i.Value).ToArray())).ToArray();
    }

    public Task<bool> ConversationExistsAsync(Guid organizationId, Guid id, CancellationToken ct) =>
        db.Conversations.AnyAsync(c => c.Id == id && c.OrganizationId == organizationId, ct);

    public async Task<bool> DocumentsExistAsync(Guid organizationId, IReadOnlyList<Guid> ids, CancellationToken ct) =>
        await db.Documents.CountAsync(d => d.OrganizationId == organizationId && ids.Contains(d.Id), ct) == ids.Distinct().Count();

    public async Task<IReadOnlySet<Guid>> AuthorizedChunksAsync(Guid organizationId, IReadOnlyList<Guid> ids, CancellationToken ct) =>
        (await (from c in db.DocumentChunks
                join v in db.DocumentVersions on c.DocumentVersionId equals v.Id
                join d in db.Documents on v.DocumentId equals d.Id
                where ids.Contains(c.Id) && d.OrganizationId == organizationId && v.OrganizationId == organizationId
                select c.Id).ToListAsync(ct)).ToHashSet();

    public async Task SaveAsync(Guid organizationId, RagRunView run, CancellationToken ct)
    {
        var conversation = await db.Conversations.SingleOrDefaultAsync(c => c.Id == run.ConversationId, ct);
        if (conversation is null)
            db.Conversations.Add(new Conversation { Id = run.ConversationId, OrganizationId = organizationId,
                Title = run.Question[..Math.Min(200, run.Question.Length)], CreatedAt = run.CreatedAt });
        else if (conversation.OrganizationId != organizationId) throw new RagRequestException("Conversation not found.", true);
        db.RagRuns.Add(new RagRun { Id = run.Id, ConversationId = run.ConversationId, OrganizationId = organizationId,
            CreatedAt = run.CreatedAt, Snapshot = JsonSerializer.Serialize(run, Json) });
        await db.SaveChangesAsync(ct);
    }

    public async Task<RagRunView?> GetRunAsync(Guid organizationId, Guid id, CancellationToken ct)
    {
        var snapshot = await db.RagRuns.AsNoTracking().Where(r => r.Id == id && r.OrganizationId == organizationId)
            .Select(r => r.Snapshot).SingleOrDefaultAsync(ct);
        return snapshot is null ? null : JsonSerializer.Deserialize<RagRunView>(snapshot, Json);
    }

    public async Task<IReadOnlyList<ConversationView>> ListConversationsAsync(Guid organizationId, CancellationToken ct) =>
        await db.Conversations.AsNoTracking().Where(c => c.OrganizationId == organizationId).OrderByDescending(c => c.CreatedAt)
            .Take(50).Select(c => new ConversationView(c.Id, c.Title, c.CreatedAt)).ToListAsync(ct);

    public async Task<IReadOnlyList<RagRunView>?> GetConversationAsync(Guid organizationId, Guid id, CancellationToken ct)
    {
        if (!await ConversationExistsAsync(organizationId, id, ct)) return null;
        var snapshots = await db.RagRuns.AsNoTracking().Where(r => r.OrganizationId == organizationId && r.ConversationId == id)
            .OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id).Take(100).Select(r => r.Snapshot).ToListAsync(ct);
        return snapshots.Select(s => JsonSerializer.Deserialize<RagRunView>(s, Json)!).Reverse().ToList();
    }

    public Task<RetrievalHit?> GetChunkAsync(Guid organizationId, Guid chunkId, CancellationToken ct) =>
        (from c in db.DocumentChunks.AsNoTracking()
         join v in db.DocumentVersions on c.DocumentVersionId equals v.Id
         join d in db.Documents on v.DocumentId equals d.Id
         where c.Id == chunkId && d.OrganizationId == organizationId && v.OrganizationId == organizationId
         select new RetrievalHit(c.Id, v.Id, c.PageStart, c.PageEnd, c.Text, 0, 0, d.Id, c.IndexProfileId,
             d.Title, v.Filename, v.VersionNumber, c.SectionPath, c.ContextHeader)).SingleOrDefaultAsync(ct);
}
