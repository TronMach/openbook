using Microsoft.EntityFrameworkCore;
using OpenBook.Application;
using OpenBook.Application.Payroll;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Banking;
using OpenBook.Domain.Ledger;
using OpenBook.Domain.Payroll;
using OpenBook.Domain.Segments;

namespace OpenBook.Infrastructure.Persistence;

internal sealed class EfLedgerStore(OpenBookDbContext db) : ILedgerStore
{
    public async Task<IReadOnlyList<Account>> ListAccountsAsync(CancellationToken ct) =>
        await db.Accounts.ToListAsync(ct);

    public async Task<IReadOnlyDictionary<Guid, Account>> GetAccountsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
        await db.Accounts.Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);

    public Task<bool> HasPostingsAsync(Guid accountId, CancellationToken ct) =>
        db.Set<JournalLine>().AnyAsync(l => l.AccountId == accountId, ct);

    public Task<DateOnly?> FirstPostingDateAsync(Guid accountId, CancellationToken ct) =>
        db.JournalEntries.Where(e => e.Lines.Any(l => l.AccountId == accountId)).OrderBy(e => e.Date).Select(e => (DateOnly?)e.Date).FirstOrDefaultAsync(ct);

    public Task<JournalEntry?> GetEntryAsync(Guid id, CancellationToken ct) =>
        db.JournalEntries.Include(e => e.Lines).SingleOrDefaultAsync(e => e.Id == id, ct);

    public async Task<JournalEntry?> GetEntryToShowAsync(Guid id, CancellationToken ct) =>
        await GetEntryAsync(id, ct) is { } entry && !(db.HidesPay && HiddenPay.Is(entry.Source)) ? entry : null;

    /// <summary>Entries someone may read: without the paychecks' when pay is hidden.</summary>
    private IQueryable<JournalEntry> Shown => db.HidesPay ? db.JournalEntries.Where(e => e.Source != Paycheck.Source) : db.JournalEntries;

    /// <summary>
    /// The lines as someone without payroll access sees them: a pay day's paychecks as one line for each account (and class,
    /// location and tags, which reports filter by), under the first of their entries' ids. Every sum by account, date,
    /// class, location and tag is as before.
    /// </summary>
    private async Task<IReadOnlyList<LedgerLine>> ShownAsync(List<LedgerLine> lines, CancellationToken ct)
    {
        if (!db.HidesPay || !lines.Any(l => HiddenPay.Is(l.Source)))
            return lines;
        var tags = (await (from t in db.EntryTags join e in db.JournalEntries on t.JournalEntryId equals e.Id where e.Source == Paycheck.Source select new { t.JournalEntryId, t.TagId })
            .ToListAsync(ct)).ToLookup(t => t.JournalEntryId, t => t.TagId);
        var tagged = lines.Where(l => HiddenPay.Is(l.Source)).Select(l => l.JournalEntryId).Distinct().ToDictionary(id => id, id => string.Join(',', tags[id].Order()));
        var days = lines.Where(l => HiddenPay.Is(l.Source)).GroupBy(l => (l.Date, Tags: tagged[l.JournalEntryId]))
            .ToDictionary(g => g.Key, g => (First: g.MinBy(l => l.EntryNumber)!, Paychecks: g.Select(l => l.SourceId ?? l.JournalEntryId).Distinct().Count()));
        var shown = new List<LedgerLine>(lines.Count);
        var folded = new Dictionary<(DateOnly, string, Guid, Guid?, Guid?, EntryBasis), int>();
        foreach (var line in lines)
        {
            if (!HiddenPay.Is(line.Source))
            {
                shown.Add(line);
                continue;
            }

            var mark = tagged[line.JournalEntryId];
            var key = (line.Date, mark, line.AccountId, line.ClassId, line.LocationId, line.Basis);
            if (folded.TryGetValue(key, out var at))
            {
                shown[at] = shown[at] with { Amount = shown[at].Amount + line.Amount };
                continue;
            }

            var (first, paychecks) = days[(line.Date, mark)];
            folded[key] = shown.Count;
            shown.Add(line with { JournalLineId = Guid.Empty, JournalEntryId = first.JournalEntryId, EntryNumber = first.EntryNumber, LineMemo = null, EntryMemo = HiddenPay.Memo(paychecks), SourceId = null });
        }

        return shown;
    }

    public async Task<IReadOnlyList<JournalEntry>> GetEntriesAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0)
            return [];
        var wanted = ids.Distinct().ToList();
        return await Shown.AsNoTracking().Include(e => e.Lines).Where(e => wanted.Contains(e.Id)).ToListAsync(ct);
    }

    public Task<Guid?> FindReversalIdAsync(Guid originalEntryId, CancellationToken ct) =>
        db.JournalEntries.Where(e => e.ReversesEntryId == originalEntryId).Select(e => (Guid?)e.Id).SingleOrDefaultAsync(ct);

    public async Task<(IReadOnlyList<JournalEntry> Entries, int Total)> ListEntriesAsync(JournalEntryFilter filter, CancellationToken ct)
    {
        var query = Shown.AsNoTracking();
        if (filter.From is { } from)
            query = query.Where(e => e.Date >= from);
        if (filter.To is { } to)
            query = query.Where(e => e.Date <= to);
        if (filter.Source is { } source)
            query = query.Where(e => e.Source == source);
        if (filter.SourceId is { } sourceId)
            query = query.Where(e => e.SourceId == sourceId);

        var total = await query.CountAsync(ct);
        var entries = await query
            .OrderByDescending(e => e.Date)
            .ThenByDescending(e => e.Number)
            .Skip(filter.Skip)
            .Take(filter.Take)
            .Include(e => e.Lines)
            .AsSplitQuery()
            .ToListAsync(ct);
        return (entries, total);
    }

    // Counts entries added but not yet saved, so one save can hold several (an import, a void).
    public async Task<long> NextEntryNumberAsync(CancellationToken ct)
    {
        // Remembered as they're added: asking the change tracker each time makes a large import take the square of its size.
        var saved = await db.JournalEntries.IgnoreQueryFilters().MaxAsync(e => (long?)e.Number, ct) ?? 0;
        return Math.Max(saved, db.HighestStagedEntry) + 1;
    }

    public Task<bool> IsInReconciliationAsync(Guid entryId, CancellationToken ct) =>
        db.Set<ReconciliationLine>().AnyAsync(
            r => db.Set<JournalLine>().Any(l => l.Id == r.JournalLineId && EF.Property<Guid>(l, "JournalEntryId") == entryId), ct);

    public async Task<bool> HasBankingRecordsAsync(Guid accountId, CancellationToken ct) =>
        await db.BankTransactions.AnyAsync(t => t.AccountId == accountId || t.TransferAccountId == accountId, ct)
        || await db.Reconciliations.AnyAsync(r => r.AccountId == accountId, ct)
        || await db.BillPayments.AnyAsync(p => p.PaymentAccountId == accountId, ct)
        || await db.CustomerPayments.AnyAsync(p => p.DepositAccountId == accountId, ct)
        || await db.SalesReceipts.AnyAsync(r => r.DepositAccountId == accountId, ct)
        || await db.CustomerRefunds.AnyAsync(r => r.PaymentAccountId == accountId, ct);

    public async Task<IReadOnlyDictionary<Guid, (decimal Before, decimal Through)>> GetAccrualTotalsAsync(DateOnly splitAt, DateOnly toDate, CancellationToken ct) =>
        (await (
            from l in db.Set<JournalLine>()
            join e in db.JournalEntries on EF.Property<Guid>(l, "JournalEntryId") equals e.Id
            where e.Date <= toDate && e.Basis != EntryBasis.CashOnly
            group new { l.AccountId, l.Amount, e.Date } by l.AccountId into g
            select new { AccountId = g.Key, Before = g.Sum(x => x.Date < splitAt ? x.Amount : 0m), Through = g.Sum(x => x.Amount) })
            .ToListAsync(ct))
            .Where(t => t.Before != 0m || t.Through != 0m)
            .ToDictionary(t => t.AccountId, t => (t.Before, t.Through));

    public async Task<IReadOnlyList<(DateOnly Date, Guid AccountId, decimal Amount)>> GetAccrualDailyTotalsAsync(DateOnly fromDate, DateOnly toDate, CancellationToken ct) =>
        [.. (await (
            from l in db.Set<JournalLine>()
            join e in db.JournalEntries on EF.Property<Guid>(l, "JournalEntryId") equals e.Id
            where e.Date >= fromDate && e.Date <= toDate && e.Basis != EntryBasis.CashOnly
            group l.Amount by new { e.Date, l.AccountId } into g
            select new { g.Key.Date, g.Key.AccountId, Amount = g.Sum() })
            .ToListAsync(ct))
            .Where(t => t.Amount != 0m)
            .Select(t => (t.Date, t.AccountId, t.Amount))];

    public async Task<IReadOnlyDictionary<Guid, decimal>> GetAccrualBalancesAsync(IReadOnlyCollection<Guid> accountIds, DateOnly toDate, CancellationToken ct)
    {
        if (accountIds.Count == 0)
            return new Dictionary<Guid, decimal>();
        var ids = accountIds.Distinct().ToList();
        return (await (
            from l in db.Set<JournalLine>()
            join e in db.JournalEntries on EF.Property<Guid>(l, "JournalEntryId") equals e.Id
            where ids.Contains(l.AccountId) && e.Date <= toDate && e.Basis != EntryBasis.CashOnly
            group l.Amount by l.AccountId into g
            select new { AccountId = g.Key, Balance = g.Sum() })
            .ToListAsync(ct))
            .ToDictionary(t => t.AccountId, t => t.Balance);
    }

    public async Task<IReadOnlyList<(Guid AccountId, DateOnly Date, string Source, decimal Amount)>> GetAccrualSourceTotalsAsync(
        IReadOnlyCollection<Guid> accountIds, DateOnly fromDate, DateOnly toDate, CancellationToken ct)
    {
        if (accountIds.Count == 0)
            return [];
        var ids = accountIds.Distinct().ToList();
        return [.. (await (
            from l in db.Set<JournalLine>()
            join e in db.JournalEntries on EF.Property<Guid>(l, "JournalEntryId") equals e.Id
            where ids.Contains(l.AccountId) && e.Date >= fromDate && e.Date <= toDate && e.Basis != EntryBasis.CashOnly
            group l.Amount by new { l.AccountId, e.Date, e.Source } into g
            select new { g.Key.AccountId, g.Key.Date, g.Key.Source, Amount = g.Sum() })
            .ToListAsync(ct))
            .Where(t => t.Amount != 0m)
            .Select(t => (t.AccountId, t.Date, t.Source, t.Amount))];
    }

#pragma warning disable CA1304, CA1311, CA1862 // Translated to SQL lower(): the culture overloads these rules suggest don't translate.
    public async Task<IReadOnlyList<JournalEntry>> SearchManualEntriesAsync(DocumentSearch search, long? number, CancellationToken ct)
    {
        var (text, hasAmount, amount, wanted) = (search.Text, search.Amount is not null, search.Amount ?? 0m, number ?? -1L);
        // Entries made in the journal, including history moved in and opening balances: documents' are found through them.
        string[] sources = [JournalEntry.ManualSource, JournalEntry.ImportSource, JournalEntry.OpeningBalanceSource, JournalEntry.RecurringSource];
        return await db.JournalEntries.AsNoTracking().Include(e => e.Lines)
            .Where(e => sources.Contains(e.Source) && (e.Number == wanted || (e.Memo != null && e.Memo.ToLower().Contains(text))
                || e.Lines.Any(l => (l.Memo != null && l.Memo.ToLower().Contains(text)) || (hasAmount && (l.Amount == amount || l.Amount == -amount)))))
            .OrderByDescending(e => e.Date).ThenByDescending(e => e.Number).Take(search.Take)
            .AsSplitQuery()
            .ToListAsync(ct);
    }
#pragma warning restore CA1304, CA1311, CA1862

    public async Task<IReadOnlyList<EntryHeader>> ListEntryHeadersAsync(CancellationToken ct) =>
        await db.JournalEntries.IgnoreQueryFilters().AsNoTracking()
            .Select(e => new EntryHeader(e.Id, e.Number, e.Date, e.Source, e.SourceId, e.Status, e.Kind,
                EF.Property<bool>(e, OpenBookDbContext.IsSealed)))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<LedgerLine>> GetLinesAsync(DateOnly? fromDate, DateOnly toDate, CancellationToken ct) =>
        await ShownAsync(await (
            from l in db.Set<JournalLine>()
            join e in db.JournalEntries on EF.Property<Guid>(l, "JournalEntryId") equals e.Id
            from s in db.LineSegments.Where(s => s.JournalLineId == l.Id).DefaultIfEmpty()
            where e.Date <= toDate && (fromDate == null || e.Date >= fromDate)
            orderby e.Date, e.Number, l.LineNumber
            select new LedgerLine(l.Id, e.Id, e.Number, e.Date, l.AccountId, l.Amount, l.Memo, e.Memo, e.Source, e.SourceId, e.Basis,
                s == null ? null : s.ClassId, s == null ? null : s.LocationId, l.LineNumber))
            .AsNoTracking()
            .ToListAsync(ct), ct);

    public async Task<IReadOnlyList<LedgerLine>> GetAccountLinesAsync(IReadOnlyCollection<Guid> accountIds, DateOnly fromDate, DateOnly toDate, CancellationToken ct)
    {
        var ids = accountIds.Distinct().ToList();
        return await ShownAsync(await (
            from l in db.Set<JournalLine>()
            join e in db.JournalEntries on EF.Property<Guid>(l, "JournalEntryId") equals e.Id
            from s in db.LineSegments.Where(s => s.JournalLineId == l.Id).DefaultIfEmpty()
            where ids.Contains(l.AccountId) && e.Date >= fromDate && e.Date <= toDate
            orderby e.Date, e.Number, l.LineNumber
            select new LedgerLine(l.Id, e.Id, e.Number, e.Date, l.AccountId, l.Amount, l.Memo, e.Memo, e.Source, e.SourceId, e.Basis,
                s == null ? null : s.ClassId, s == null ? null : s.LocationId, l.LineNumber))
            .AsNoTracking()
            .ToListAsync(ct), ct);
    }

    public async Task<IReadOnlyList<LedgerLine>> GetLinesByIdAsync(IReadOnlyCollection<Guid> lineIds, CancellationToken ct)
    {
        if (lineIds.Count == 0)
            return [];
        var ids = lineIds.Distinct().ToList();
        var hidden = db.HidesPay;
        return await (
            from l in db.Set<JournalLine>()
            join e in db.JournalEntries on EF.Property<Guid>(l, "JournalEntryId") equals e.Id
            from s in db.LineSegments.Where(s => s.JournalLineId == l.Id).DefaultIfEmpty()
            where ids.Contains(l.Id) && !(hidden && e.Source == Paycheck.Source)
            orderby e.Date, e.Number, l.LineNumber
            select new LedgerLine(l.Id, e.Id, e.Number, e.Date, l.AccountId, l.Amount, l.Memo, e.Memo, e.Source, e.SourceId, e.Basis,
                s == null ? null : s.ClassId, s == null ? null : s.LocationId, l.LineNumber))
            .AsNoTracking()
            .ToListAsync(ct);
    }

    public async Task<DateOnly?> FirstEntryDateAsync(CancellationToken ct) =>
        await db.JournalEntries.MinAsync(e => (DateOnly?)e.Date, ct);

    /// <summary>Ids this close to the highest are counted, for transactions that took their ids before others committed.</summary>
    private const long StampWindow = 10_000;

    public async Task<string?> ChangeStampAsync(CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.HasChanges())
            return null;
        var company = await db.Companies.Select(c => c.Id).FirstOrDefaultAsync(ct);
        // The newest record itself too: after a backup is restored, new work can reach the same highest id with other records.
        var newest = await db.AuditRecords.OrderByDescending(r => r.Id).Select(r => new { r.Id, r.EntityId, r.OccurredAt }).FirstOrDefaultAsync(ct);
        var highest = newest?.Id ?? 0;
        var floor = highest - StampWindow;
        var latest = await db.AuditRecords.CountAsync(r => r.Id > floor, ct);
        return $"{company}:{highest}:{latest}:{newest?.EntityId}:{newest?.OccurredAt.UtcTicks}";
    }

    public async Task<IReadOnlyList<RecurringEntry>> ListRecurringAsync(CancellationToken ct) =>
        (await db.RecurringEntries.ToListAsync(ct)).OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    public Task<RecurringEntry?> GetRecurringAsync(Guid id, CancellationToken ct) =>
        db.RecurringEntries.SingleOrDefaultAsync(r => r.Id == id, ct);

    public async Task<(IReadOnlyList<AuditRecord> Page, int Total)> PageAuditAsync(
        string? entityType, Guid? entityId, string? actor, Func<DateTimeOffset, bool>? occurredOn, int skip, int take,
        IReadOnlyCollection<string> leftOut, CancellationToken ct)
    {
        var matching = db.AuditRecords.AsNoTracking()
            .Where(r => (entityType == null || r.EntityType == entityType)
                && (entityId == null || r.EntityId == entityId)
                && (actor == null || r.Actor == actor));
        if (leftOut.Count > 0)
        {
            var types = leftOut.ToArray();
            matching = matching.Where(r => !types.Contains(r.EntityType));
            // The entries paychecks posted say as much: their records name the person and every amount.
            if (types.Contains(PayrollService.PaycheckEntity))
                matching = matching.Where(r => r.EntityType != "journal_entry" || !db.JournalEntries.Any(e => e.Id == r.EntityId && e.Source == Paycheck.Source));
        }

        if (occurredOn is null)
        {
            var total = await matching.CountAsync(ct);
            var page = await matching.OrderByDescending(r => r.Id).Skip(skip).Take(take).ToListAsync(ct);
            return (page, total);
        }

        // SQLite can't compare the DateTimeOffset timestamp, so the dates are checked here, on the id and time only.
        var ids = (await matching.Select(r => new { r.Id, r.OccurredAt }).ToListAsync(ct))
            .Where(r => occurredOn(r.OccurredAt)).Select(r => r.Id).OrderDescending().ToList();
        var chosen = ids.Skip(skip).Take(take).ToList();
        var rows = chosen.Count == 0 ? [] : await db.AuditRecords.AsNoTracking().Where(r => chosen.Contains(r.Id)).ToListAsync(ct);
        return ([.. rows.OrderByDescending(r => r.Id)], ids.Count);
    }

    public async Task<(IReadOnlyList<string> EntityTypes, IReadOnlyList<string> Actors)> AuditChoicesAsync(IReadOnlyCollection<string> leftOut, CancellationToken ct) =>
        ((await db.AuditRecords.Select(r => r.EntityType).Distinct().ToListAsync(ct)).Where(t => !leftOut.Contains(t)).Order().ToList(),
         (await db.AuditRecords.Select(r => r.Actor).Distinct().ToListAsync(ct)).Order().ToList());

    // Ordered by the sequential id: SQLite can't ORDER BY the DateTimeOffset timestamp.
    public async Task<IReadOnlyList<AuditRecord>> ListAuditAsync(string? entityType, Guid? entityId, string? actor, CancellationToken ct) =>
        await db.AuditRecords.AsNoTracking()
            .Where(r => (entityType == null || r.EntityType == entityType)
                && (entityId == null || r.EntityId == entityId)
                && (actor == null || r.Actor == actor))
            .OrderByDescending(r => r.Id)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<Segment>> ListSegmentsAsync(CancellationToken ct) => await db.Segments.ToListAsync(ct);

    public async Task<IReadOnlyList<LineSegment>> GetLineSegmentsAsync(IReadOnlyCollection<Guid> entryIds, CancellationToken ct)
    {
        var saved = await db.LineSegments.Where(s => entryIds.Contains(s.JournalEntryId)).ToListAsync(ct);
        var added = db.ChangeTracker.Entries<LineSegment>().Where(e => e.State == EntityState.Added && entryIds.Contains(e.Entity.JournalEntryId)).Select(e => e.Entity);
        return [.. saved, .. added];
    }

    public async Task<IReadOnlyList<EntryTag>> GetEntryTagsAsync(IReadOnlyCollection<Guid>? entryIds, CancellationToken ct)
    {
        var saved = await db.EntryTags.Where(t => entryIds == null || entryIds.Contains(t.JournalEntryId)).ToListAsync(ct);
        var added = db.ChangeTracker.Entries<EntryTag>().Where(e => e.State == EntityState.Added && (entryIds == null || entryIds.Contains(e.Entity.JournalEntryId))).Select(e => e.Entity);
        return [.. saved.Where(t => db.Entry(t).State != EntityState.Deleted), .. added];
    }

    public void Add(Segment segment) => db.Segments.Add(segment);

    public void Add(LineSegment segment) => db.LineSegments.Add(segment);

    public void Add(EntryTag tag) => db.EntryTags.Add(tag);

    public void Remove(LineSegment segment) => db.LineSegments.Remove(segment);

    public void Remove(EntryTag tag) => db.EntryTags.Remove(tag);

    public void Add(Account account) => db.Accounts.Add(account);

    public void Add(RecurringEntry recurring) => db.RecurringEntries.Add(recurring);

    public void Add(JournalEntry entry)
    {
        db.HighestStagedEntry = Math.Max(db.HighestStagedEntry, entry.Number);
        db.JournalEntries.Add(entry);
    }

    public void Add(AuditRecord record) => db.AuditRecords.Add(record);

    public Task SaveChangesAsync(CancellationToken ct) => db.SaveChangesAsync(ct);
}
