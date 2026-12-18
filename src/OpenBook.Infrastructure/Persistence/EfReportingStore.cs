using Microsoft.EntityFrameworkCore;
using OpenBook.Application.Reporting;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Banking;
using OpenBook.Domain.Nonprofit;
using OpenBook.Domain.Purchases;
using OpenBook.Domain.Reporting;
using OpenBook.Domain.Sales;
using OpenBook.Domain.Settlements;

namespace OpenBook.Infrastructure.Persistence;

internal sealed class EfReportingStore(OpenBookDbContext db) : IReportingStore
{
    private sealed record PartyRow(Guid Id, Guid? CustomerId, Guid? VendorId, string? Payee, Guid? CarrierId);

    public async Task<IReadOnlyDictionary<(string Source, Guid Id), DocumentParty>> PartiesOfAsync(IEnumerable<(string Source, Guid Id)> documents, CancellationToken ct)
    {
        var bySource = documents.GroupBy(d => d.Source).ToDictionary(g => g.Key, g => g.Select(d => d.Id).ToHashSet());
        var found = new Dictionary<(string Source, Guid Id), DocumentParty>();

        // One query per table, of the ids that the given sources of that table name, reading only the party columns
        // (no lines, no tracking). The customer filter still applies, as it does to the document lists.
        async Task ReadAsync<T>(IQueryable<T> set, string[] sources, Func<IQueryable<T>, List<Guid>, IQueryable<PartyRow>> query) where T : class
        {
            var ids = sources.Where(bySource.ContainsKey).SelectMany(s => bySource[s]).Distinct().ToList();
            if (ids.Count == 0)
                return;
            foreach (var row in await query(set.AsNoTracking(), ids).ToListAsync(ct))
            {
                foreach (var source in sources)
                {
                    if (bySource.TryGetValue(source, out var wanted) && wanted.Contains(row.Id))
                        found[(source, row.Id)] = new DocumentParty(row.CustomerId, row.VendorId, row.Payee, row.CarrierId);
                }
            }
        }

        await ReadAsync(db.Invoices, [Invoice.Source], (q, ids) => q.Where(d => ids.Contains(d.Id)).Select(d => new PartyRow(d.Id, d.CustomerId, null, null, null)));
        await ReadAsync(db.SalesReceipts, [SalesReceipt.Source], (q, ids) => q.Where(d => ids.Contains(d.Id)).Select(d => new PartyRow(d.Id, d.CustomerId, null, null, null)));
        await ReadAsync(db.CreditMemos, [CreditMemo.Source], (q, ids) => q.Where(d => ids.Contains(d.Id)).Select(d => new PartyRow(d.Id, d.CustomerId, null, null, null)));
        await ReadAsync(db.CustomerPayments, [CustomerPayment.Source], (q, ids) => q.Where(d => ids.Contains(d.Id)).Select(d => new PartyRow(d.Id, d.CustomerId, null, null, null)));
        await ReadAsync(db.CustomerRefunds, [CustomerRefund.Source], (q, ids) => q.Where(d => ids.Contains(d.Id)).Select(d => new PartyRow(d.Id, d.CustomerId, null, null, null)));
        await ReadAsync(db.BadDebtWriteOffs, [BadDebtWriteOff.Source], (q, ids) => q.Where(d => ids.Contains(d.Id)).Select(d => new PartyRow(d.Id, d.CustomerId, null, null, null)));
        await ReadAsync(db.Retainers, [Retainer.Source, Retainer.ApplicationSource, Retainer.RefundSource],
            (q, ids) => q.Where(d => ids.Contains(d.Id)).Select(d => new PartyRow(d.Id, d.CustomerId, null, null, null)));
        await ReadAsync(db.Donations, [Donation.Source, Donation.ReturnSource], (q, ids) => q.Where(d => ids.Contains(d.Id)).Select(d => new PartyRow(d.Id, d.DonorId, null, null, null)));
        await ReadAsync(db.Pledges, [Pledge.Source, Pledge.CancelSource], (q, ids) => q.Where(d => ids.Contains(d.Id)).Select(d => new PartyRow(d.Id, d.DonorId, null, null, null)));
        await ReadAsync(db.Grants, [Grant.AwardSource, Grant.ReceiptSource, Grant.RecognitionSource, Grant.AdjustmentSource],
            (q, ids) => q.Where(d => ids.Contains(d.Id)).Select(d => new PartyRow(d.Id, d.FunderId, null, null, null)));

        await ReadAsync(db.Bills, [Bill.Source], (q, ids) => q.Where(d => ids.Contains(d.Id)).Select(d => new PartyRow(d.Id, null, d.VendorId, null, null)));
        await ReadAsync(db.VendorCredits, [VendorCredit.Source], (q, ids) => q.Where(d => ids.Contains(d.Id)).Select(d => new PartyRow(d.Id, null, d.VendorId, null, null)));
        await ReadAsync(db.BillPayments, [BillPayment.Source], (q, ids) => q.Where(d => ids.Contains(d.Id)).Select(d => new PartyRow(d.Id, null, d.VendorId, null, null)));
        await ReadAsync(db.VendorRefunds, [VendorRefund.Source], (q, ids) => q.Where(d => ids.Contains(d.Id)).Select(d => new PartyRow(d.Id, null, d.VendorId, null, null)));
        await ReadAsync(db.VendorDeposits, [VendorDeposit.Source, VendorDeposit.RefundSource],
            (q, ids) => q.Where(d => ids.Contains(d.Id)).Select(d => new PartyRow(d.Id, null, d.VendorId, null, null)));
        await ReadAsync(db.BankTransactions, [BankTransaction.SpendSource],
            (q, ids) => q.Where(d => d.Kind == BankTransactionKind.Spend && ids.Contains(d.Id)).Select(d => new PartyRow(d.Id, null, d.VendorId, d.Payee, null)));
        await ReadAsync(db.Settlements, [Settlement.Source], (q, ids) => q.Where(d => ids.Contains(d.Id)).Select(d => new PartyRow(d.Id, null, null, null, d.CarrierId)));
        return found;
    }

    public async Task<IReadOnlyList<Budget>> ListBudgetsAsync(CancellationToken ct) => await db.Budgets.AsNoTracking().ToListAsync(ct);

    public Task<Budget?> GetBudgetAsync(Guid id, CancellationToken ct) => db.Budgets.SingleOrDefaultAsync(b => b.Id == id, ct);

    public async Task<IReadOnlyList<SavedReport>> ListSavedReportsAsync(CancellationToken ct) => await db.SavedReports.AsNoTracking().ToListAsync(ct);

    public Task<SavedReport?> GetSavedReportAsync(Guid id, CancellationToken ct) => db.SavedReports.SingleOrDefaultAsync(r => r.Id == id, ct);

    public async Task<IReadOnlyList<ReportSubscription>> ListSubscriptionsAsync(CancellationToken ct) => await db.ReportSubscriptions.ToListAsync(ct);

    public Task<ReportSubscription?> GetSubscriptionAsync(Guid id, CancellationToken ct) => db.ReportSubscriptions.SingleOrDefaultAsync(s => s.Id == id, ct);

    public Task<DashboardPreference?> GetDashboardPreferenceAsync(string username, CancellationToken ct) =>
        db.DashboardPreferences.SingleOrDefaultAsync(p => p.Username == username, ct);

    public async Task<IReadOnlyList<ForecastScenario>> ListScenariosAsync(CancellationToken ct) => await db.ForecastScenarios.ToListAsync(ct);

    public Task<ForecastScenario?> GetScenarioAsync(Guid id, CancellationToken ct) => db.ForecastScenarios.SingleOrDefaultAsync(s => s.Id == id, ct);

    public async Task<IReadOnlyList<AdjustingEntry>> ListAdjustingEntriesAsync(CancellationToken ct) => await db.AdjustingEntries.ToListAsync(ct);

    public async Task<IReadOnlyList<AuditRequest>> ListAuditRequestsAsync(int? year, CancellationToken ct) =>
        await (year is { } y ? db.AuditRequests.Where(r => r.Year == y) : db.AuditRequests).ToListAsync(ct);

    public Task<AuditRequest?> GetAuditRequestAsync(Guid id, CancellationToken ct) => db.AuditRequests.SingleOrDefaultAsync(r => r.Id == id, ct);

    public void Add(AuditRequest request) => db.AuditRequests.Add(request);

    public void Remove(AuditRequest request) => db.AuditRequests.Remove(request);

    public void Add(ForecastScenario scenario) => db.ForecastScenarios.Add(scenario);

    public void Remove(ForecastScenario scenario) => db.ForecastScenarios.Remove(scenario);

    public void Add(AdjustingEntry entry) => db.AdjustingEntries.Add(entry);

    public void Remove(AdjustingEntry entry) => db.AdjustingEntries.Remove(entry);

    public void Add(ReportSubscription subscription) => db.ReportSubscriptions.Add(subscription);

    public void Remove(ReportSubscription subscription) => db.ReportSubscriptions.Remove(subscription);

    public void Add(DashboardPreference preference) => db.DashboardPreferences.Add(preference);

    public void Add(Budget budget) => db.Budgets.Add(budget);

    public void Remove(Budget budget) => db.Budgets.Remove(budget);

    public void Add(SavedReport report) => db.SavedReports.Add(report);

    public void Remove(SavedReport report) => db.SavedReports.Remove(report);

    public void Add(AuditRecord record) => db.AuditRecords.Add(record);

    public Task SaveChangesAsync(CancellationToken ct) => db.SaveChangesAsync(ct);
}
