using Microsoft.EntityFrameworkCore;
using OpenBook.Application.Inventory;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Inventory;

namespace OpenBook.Infrastructure.Persistence;

internal sealed class EfScanStore(OpenBookDbContext db) : IScanStore
{
    public Task<ScanSession?> GetAsync(Guid id, CancellationToken ct) => db.ScanSessions.SingleOrDefaultAsync(s => s.Id == id, ct);

    // DateTimeOffsets can't be ordered in SQLite: ordered here.
    public async Task<IReadOnlyList<ScanSession>> ListActiveAsync(CancellationToken ct) =>
        (await db.ScanSessions.Where(s => s.Status == ScanSessionStatus.Open || s.Status == ScanSessionStatus.Ready).ToListAsync(ct))
            .OrderByDescending(s => s.StartedAt).ToList();

    public async Task<IReadOnlyList<ScanEntry>> ListEntriesAsync(Guid sessionId, CancellationToken ct) =>
        (await db.ScanEntries.AsNoTracking().Where(e => e.SessionId == sessionId).ToListAsync(ct)).OrderBy(e => e.At).ToList();

    public Task<ScanEntry?> GetEntryAsync(Guid id, CancellationToken ct) => db.ScanEntries.AsNoTracking().SingleOrDefaultAsync(e => e.Id == id, ct);

    public Task<int> CountEntriesAsync(Guid sessionId, CancellationToken ct) => db.ScanEntries.CountAsync(e => e.SessionId == sessionId, ct);

    public async Task<int> RemoveDroppedAsync(DateTimeOffset before, CancellationToken ct)
    {
        var old = (await db.ScanSessions.Where(s => s.Status == ScanSessionStatus.Dropped).Select(s => new { s.Id, s.EndedAt }).ToListAsync(ct))
            .Where(s => s.EndedAt < before).Select(s => s.Id).ToList();
        if (old.Count == 0)
            return 0;
        await db.ScanEntries.Where(e => old.Contains(e.SessionId)).ExecuteDeleteAsync(ct);
        return await db.ScanSessions.Where(s => old.Contains(s.Id)).ExecuteDeleteAsync(ct);
    }

    public void Add(ScanSession session) => db.ScanSessions.Add(session);

    public void Add(ScanEntry entry) => db.ScanEntries.Add(entry);

    public void Add(AuditRecord record) => db.AuditRecords.Add(record);

    public Task SaveChangesAsync(CancellationToken ct) => db.SaveChangesAsync(ct);
}
