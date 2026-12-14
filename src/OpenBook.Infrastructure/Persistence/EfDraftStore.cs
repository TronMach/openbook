using Microsoft.EntityFrameworkCore;
using OpenBook.Application.Drafts;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Drafts;

namespace OpenBook.Infrastructure.Persistence;

internal sealed class EfDraftStore(OpenBookDbContext db) : IDraftStore
{
    public Task<DocumentDraft?> GetAsync(Guid id, CancellationToken ct) => db.DocumentDrafts.SingleOrDefaultAsync(d => d.Id == id, ct);

    // DateTimeOffsets can't be ordered in SQLite: ordered here.
    public async Task<IReadOnlyList<DocumentDraft>> ListAsync(string? owner, CancellationToken ct) =>
        (await db.DocumentDrafts.Where(d => owner == null || d.Owner == owner).ToListAsync(ct)).OrderByDescending(d => d.ChangedAt).ToList();

    public async Task<IReadOnlyDictionary<string, int>> CountLiveAsync(CancellationToken ct) =>
        await db.DocumentDrafts.Where(d => d.DiscardedAt == null && d.BecameAt == null).GroupBy(d => d.Owner)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, StringComparer.Ordinal, ct);

    public async Task<int> RemoveEndedAsync(DateTimeOffset before, CancellationToken ct)
    {
        var ended = (await db.DocumentDrafts.Where(d => d.DiscardedAt != null || d.BecameAt != null).Select(d => new { d.Id, d.DiscardedAt, d.BecameAt }).ToListAsync(ct))
            .Where(d => (d.BecameAt ?? d.DiscardedAt) < before).Select(d => d.Id).ToList();
        return ended.Count == 0 ? 0 : await db.DocumentDrafts.Where(d => ended.Contains(d.Id)).ExecuteDeleteAsync(ct);
    }

    public void Add(DocumentDraft draft) => db.DocumentDrafts.Add(draft);

    public void Remove(DocumentDraft draft) => db.DocumentDrafts.Remove(draft);

    public void Add(AuditRecord record) => db.AuditRecords.Add(record);

    public Task SaveChangesAsync(CancellationToken ct) => db.SaveChangesAsync(ct);
}
