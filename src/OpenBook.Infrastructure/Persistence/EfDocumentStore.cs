using Microsoft.EntityFrameworkCore;
using OpenBook.Application.Documents;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Documents;

namespace OpenBook.Infrastructure.Persistence;

// SQLite can't ORDER BY DateTimeOffset, so newest-first ordering happens in memory.
internal sealed class EfDocumentStore(OpenBookDbContext db) : IDocumentStore
{
    public Task<BillsMailbox?> GetBillsMailboxAsync(CancellationToken ct) => db.BillsMailboxes.SingleOrDefaultAsync(ct);

    public Task<BillsMailboxProgress?> GetBillsMailboxProgressAsync(CancellationToken ct) => db.BillsMailboxProgress.SingleOrDefaultAsync(ct);

    public void Add(BillsMailbox mailbox) => db.BillsMailboxes.Add(mailbox);

    public void Add(BillsMailboxProgress progress) => db.BillsMailboxProgress.Add(progress);

    public Task<CapturedDocument?> GetDocumentAsync(Guid id, CancellationToken ct) => db.CapturedDocuments.SingleOrDefaultAsync(d => d.Id == id, ct);

    public Task<CapturedDocument?> GetCheckForAsync(string resultType, Guid resultId, CancellationToken ct) =>
        db.CapturedDocuments.AsNoTracking()
            .Where(d => d.Kind == DocumentKind.CustomerCheck && d.ResultType == resultType && d.ResultId == resultId)
            .FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<CapturedDocument>> ListChecksForAsync(IReadOnlyCollection<Guid> resultIds, CancellationToken ct) =>
        resultIds.Count == 0 ? [] : await db.CapturedDocuments.AsNoTracking()
            .Where(d => d.Kind == DocumentKind.CustomerCheck && d.ResultId != null && resultIds.Contains(d.ResultId.Value))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<CapturedDocument>> ListChecksByAccountAsync(string accountHash, CancellationToken ct) =>
        (await db.CapturedDocuments.AsNoTracking()
            .Where(d => d.Kind == DocumentKind.CustomerCheck && d.PayerAccountHash == accountHash)
            .ToListAsync(ct)).OrderBy(d => d.CreatedAt).ThenBy(d => d.StackIndex).ToList();

    public Task<int> CountNewDocumentsAsync(CancellationToken ct) => db.CapturedDocuments.CountAsync(d => d.Status == CapturedDocumentStatus.New, ct);

    public async Task<IReadOnlyList<CapturedDocument>> ListDocumentsAsync(CancellationToken ct) =>
        (await db.CapturedDocuments.AsNoTracking().ToListAsync(ct)).OrderByDescending(d => d.CreatedAt).ToList();

    public async Task<IReadOnlyList<CapturedDocument>> ListDocumentsByFileHashAsync(string hash, CancellationToken ct) =>
        (await db.CapturedDocuments.AsNoTracking().Where(d => d.FileHash == hash).ToListAsync(ct)).OrderBy(d => d.CreatedAt).ToList();

    public async Task<IReadOnlyList<CapturedDocument>> ListStackAsync(Guid stackId, CancellationToken ct) =>
        (await db.CapturedDocuments.AsNoTracking().Where(d => d.StackId == stackId).ToListAsync(ct)).OrderBy(d => d.StackIndex).ToList();

    public Task<DocumentReadingSettings?> GetReadingSettingsAsync(CancellationToken ct) => db.DocumentReadingSettings.SingleOrDefaultAsync(ct);

    public async Task<IReadOnlyList<DocumentItemCode>> ListItemCodesAsync(Guid partyId, CancellationToken ct) =>
        await db.DocumentItemCodes.Where(c => c.PartyId == partyId).ToListAsync(ct);

    public async Task<IReadOnlyList<VendorFileLayout>> ListFileLayoutsAsync(CancellationToken ct) => await db.VendorFileLayouts.ToListAsync(ct);

    public void Add(VendorFileLayout layout) => db.VendorFileLayouts.Add(layout);

    public void Add(CapturedDocument document) => db.CapturedDocuments.Add(document);

    public void Add(DocumentItemCode code) => db.DocumentItemCodes.Add(code);

    public Task<DocumentItemCode?> GetItemCodeAsync(Guid id, CancellationToken ct) => db.DocumentItemCodes.SingleOrDefaultAsync(c => c.Id == id, ct);

    public void Remove(DocumentItemCode code) => db.DocumentItemCodes.Remove(code);

    public void Add(DocumentReadingSettings settings) => db.DocumentReadingSettings.Add(settings);

    public void Add(AuditRecord record) => db.AuditRecords.Add(record);

    public Task SaveChangesAsync(CancellationToken ct) => db.SaveChangesAsync(ct);

    public async Task<string?> GetHashKeyAsync(string purpose, CancellationToken ct) =>
        await db.HashKeys.AsNoTracking().Where(k => k.Purpose == purpose).Select(k => k.ProtectedKey).SingleOrDefaultAsync(ct);

    public async Task<IReadOnlyList<Domain.Documents.CheckPayerLink>> ListPayerLinksAsync(string accountHash, CancellationToken ct) =>
        await db.CheckPayerLinks.Where(l => l.AccountHash == accountHash).ToListAsync(ct);

    public void Add(Domain.Documents.CheckPayerLink link) => db.CheckPayerLinks.Add(link);

    public async Task<bool> TryAddHashKeyAsync(Domain.Common.HashKey key, AuditRecord audit, CancellationToken ct)
    {
        var added = db.HashKeys.Add(key);
        var record = db.AuditRecords.Add(audit);
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (Domain.Common.ConcurrencyConflictException)
        {
            // Another save made the key first: forget this one, and use theirs.
            added.State = EntityState.Detached;
            record.State = EntityState.Detached;
            return false;
        }
    }
}
