using Microsoft.EntityFrameworkCore;
using OpenBook.Application.Payroll;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Payroll;
using OpenBook.Domain.Purchases;

namespace OpenBook.Infrastructure.Persistence;

internal sealed class EfPayrollStore(OpenBookDbContext db) : IPayrollStore
{
    public async Task<IReadOnlyList<Employee>> ListEmployeesAsync(CancellationToken ct) => await db.Employees.ToListAsync(ct);

    public Task<Employee?> GetEmployeeAsync(Guid id, CancellationToken ct) => db.Employees.SingleOrDefaultAsync(e => e.Id == id, ct);

    // SQLite can't order by a DateTimeOffset: the pay date orders here, the rest in memory.
    public async Task<IReadOnlyList<Paycheck>> ListPaychecksAsync(Guid? employeeId, CancellationToken ct) =>
        (await db.Paychecks.Where(p => employeeId == null || p.EmployeeId == employeeId).ToListAsync(ct))
            .OrderByDescending(p => p.PayDate).ThenByDescending(p => p.Number).ThenByDescending(p => p.CreatedAt.UtcTicks).ToList();

    public async Task<IReadOnlyList<Paycheck>> ReadPaychecksAsync(PaycheckFilter filter, CancellationToken ct)
    {
        var query = db.Paychecks.AsNoTracking();
        if (filter.EmployeeId is { } employee)
            query = query.Where(p => p.EmployeeId == employee);
        if (filter.Status is { } status)
            query = query.Where(p => p.Status == status);
        if (filter.PaidFrom is { } from)
            query = query.Where(p => p.PayDate >= from);
        if (filter.PaidTo is { } to)
            query = query.Where(p => p.PayDate <= to);
        if (filter.PeriodFrom is { } start)
            query = query.Where(p => p.PeriodEnd >= start);
        if (filter.PeriodTo is { } end)
            query = query.Where(p => p.PeriodStart <= end);
        if (filter.NoBankFile)
            query = query.Where(p => p.PaidBy == PaidBy.DirectDeposit && p.AchBatchId == null);
        return (await query.ToListAsync(ct)).OrderByDescending(p => p.PayDate).ThenByDescending(p => p.Number).ThenByDescending(p => p.CreatedAt.UtcTicks).ToList();
    }

    public Task<Paycheck?> GetPaycheckAsync(Guid id, CancellationToken ct) => db.Paychecks.SingleOrDefaultAsync(p => p.Id == id, ct);

    public async Task<int> LastPaycheckNumberAsync(CancellationToken ct) => await db.Paychecks.MaxAsync(p => (int?)p.Number, ct) ?? 0;

    public Task<PayrollSettings?> GetSettingsAsync(CancellationToken ct) => db.PayrollSettings.FirstOrDefaultAsync(ct);

    // SQLite can't order by a DateTimeOffset: the period orders here.
    public async Task<IReadOnlyList<PayRun>> ListRunsAsync(CancellationToken ct) =>
        await db.PayRuns.OrderByDescending(r => r.PeriodEnd).ThenByDescending(r => r.PeriodStart).ToListAsync(ct);

    public Task<PayRun?> GetRunAsync(Guid id, CancellationToken ct) => db.PayRuns.SingleOrDefaultAsync(r => r.Id == id, ct);

    public async Task<IReadOnlyList<Paycheck>> ListRunPaychecksAsync(Guid runId, CancellationToken ct) =>
        await db.Paychecks.Where(p => p.PayRunId == runId).ToListAsync(ct);

    public async Task<IReadOnlyList<PayrollPayment>> ListPaymentsAsync(CancellationToken ct) =>
        (await db.PayrollPayments.ToListAsync(ct)).OrderByDescending(p => p.Date).ThenByDescending(p => p.CreatedAt.UtcTicks).ToList();

    public Task<PayrollPayment?> GetPaymentAsync(Guid id, CancellationToken ct) => db.PayrollPayments.SingleOrDefaultAsync(p => p.Id == id, ct);

    public async Task<IReadOnlyList<PayrollFiling>> ListFilingsAsync(CancellationToken ct) => await db.PayrollFilings.ToListAsync(ct);

    public Task<PayrollFiling?> GetFilingAsync(Guid id, CancellationToken ct) => db.PayrollFilings.SingleOrDefaultAsync(f => f.Id == id, ct);

    public async Task<IReadOnlyList<EmployeeBankAccount>> ListBankAccountsAsync(Guid? employeeId, CancellationToken ct) =>
        await db.EmployeeBankAccounts.Where(a => employeeId == null || a.EmployeeId == employeeId).ToListAsync(ct);

    public Task<EmployeeBankAccount?> GetBankAccountAsync(Guid id, CancellationToken ct) => db.EmployeeBankAccounts.SingleOrDefaultAsync(a => a.Id == id, ct);

    // SQLite can't order by a DateTimeOffset: newest first in memory.
    public async Task<IReadOnlyList<PayRegisterImport>> ListImportsAsync(CancellationToken ct) =>
        (await db.PayRegisterImports.ToListAsync(ct)).OrderByDescending(i => i.ImportedAt.UtcTicks).ToList();

    public async Task<IReadOnlyList<Paycheck>> ListImportPaychecksAsync(Guid importId, CancellationToken ct) =>
        await db.Paychecks.Where(p => p.PayRegisterImportId == importId).ToListAsync(ct);

    public void Add(PayRegisterImport import) => db.PayRegisterImports.Add(import);

    public void Add(EmployeeBankAccount account) => db.EmployeeBankAccounts.Add(account);

    public void Remove(EmployeeBankAccount account) => db.EmployeeBankAccounts.Remove(account);

    public async Task<IReadOnlyList<EmployeeBenefit>> ListBenefitsAsync(Guid? employeeId, CancellationToken ct) =>
        await db.EmployeeBenefits.Where(b => employeeId == null || b.EmployeeId == employeeId).ToListAsync(ct);

    public Task<EmployeeBenefit?> GetBenefitAsync(Guid id, CancellationToken ct) => db.EmployeeBenefits.SingleOrDefaultAsync(b => b.Id == id, ct);

    public void Add(EmployeeBenefit benefit) => db.EmployeeBenefits.Add(benefit);

    public void Remove(EmployeeBenefit benefit) => db.EmployeeBenefits.Remove(benefit);

    // SQLite can't order by a DateTimeOffset: ordered here.
    public async Task<IReadOnlyList<AchBatch>> ListBankFilesAsync(CancellationToken ct) =>
        (await db.AchBatches.AsNoTracking().Where(b => b.Purpose != AchPurpose.Bills).ToListAsync(ct)).OrderByDescending(b => b.CreatedAt.UtcTicks).ToList();

    public Task<AchBatch?> GetBankFileForChangeAsync(Guid id, CancellationToken ct) =>
        db.AchBatches.SingleOrDefaultAsync(b => b.Id == id && b.Purpose != AchPurpose.Bills, ct);

    public async Task<IReadOnlyList<StatePayrollSetup>> ListStateSetupsAsync(CancellationToken ct) => await db.StatePayrollSetups.ToListAsync(ct);

    public void Add(StatePayrollSetup setup) => db.StatePayrollSetups.Add(setup);

    public async Task<IReadOnlyList<TimeOffPolicy>> ListTimeOffPoliciesAsync(CancellationToken ct) => await db.TimeOffPolicies.OrderBy(p => p.Name).ToListAsync(ct);

    public async Task<IReadOnlyList<EmployeeTimeOff>> ListTimeOffPlacesAsync(Guid? employeeId, CancellationToken ct) =>
        await db.EmployeeTimeOff.Where(p => employeeId == null || p.EmployeeId == employeeId).ToListAsync(ct);

    public async Task<IReadOnlyList<TimeOffEntry>> ListTimeOffEntriesAsync(Guid? employeeId, CancellationToken ct) =>
        await db.TimeOffEntries.Where(e => employeeId == null || e.EmployeeId == employeeId).ToListAsync(ct);

    public async Task<IReadOnlyList<TimeOffTaken>> ListTimeOffWaitingAsync(Guid? employeeId, CancellationToken ct) =>
        await db.TimeOffTaken.Where(t => t.PaycheckId == null && (employeeId == null || t.EmployeeId == employeeId)).OrderBy(t => t.Date).ToListAsync(ct);

    public async Task<IReadOnlyList<TimeOffTaken>> ListTimeOffBetweenAsync(DateOnly first, DateOnly last, CancellationToken ct) =>
        await db.TimeOffTaken.Where(t => t.Date >= first && t.Date <= last).ToListAsync(ct);

    public async Task<IReadOnlyList<TimeOffTaken>> ListTimeOffPaidOnAsync(Guid paycheckId, CancellationToken ct) =>
        await db.TimeOffTaken.Where(t => t.PaycheckId == paycheckId).ToListAsync(ct);

    public void Add(TimeOffPolicy policy) => db.TimeOffPolicies.Add(policy);

    public void Add(EmployeeTimeOff place) => db.EmployeeTimeOff.Add(place);

    public void Remove(EmployeeTimeOff place) => db.EmployeeTimeOff.Remove(place);

    public void Add(TimeOffEntry entry) => db.TimeOffEntries.Add(entry);

    public void Add(TimeOffTaken taken) => db.TimeOffTaken.Add(taken);

    public void Remove(TimeOffTaken taken) => db.TimeOffTaken.Remove(taken);

    public void Add(PayrollPayment payment) => db.PayrollPayments.Add(payment);

    public void Add(PayrollFiling filing) => db.PayrollFilings.Add(filing);

    public void Remove(PayrollFiling filing) => db.PayrollFilings.Remove(filing);

    public void Add(Employee employee) => db.Employees.Add(employee);

    public void Add(PayRun run) => db.PayRuns.Add(run);

    public void Add(Paycheck paycheck) => db.Paychecks.Add(paycheck);

    public void Add(PayrollSettings settings) => db.PayrollSettings.Add(settings);

    public void Add(AuditRecord record) => db.AuditRecords.Add(record);

    public Task SaveChangesAsync(CancellationToken ct) => db.SaveChangesAsync(ct);
}
