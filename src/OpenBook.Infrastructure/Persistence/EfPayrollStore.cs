using Microsoft.EntityFrameworkCore;
using OpenBook.Application.Payroll;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Payroll;

namespace OpenBook.Infrastructure.Persistence;

internal sealed class EfPayrollStore(OpenBookDbContext db) : IPayrollStore
{
    public async Task<IReadOnlyList<Employee>> ListEmployeesAsync(CancellationToken ct) => await db.Employees.ToListAsync(ct);

    public Task<Employee?> GetEmployeeAsync(Guid id, CancellationToken ct) => db.Employees.SingleOrDefaultAsync(e => e.Id == id, ct);

    // SQLite can't order by a DateTimeOffset: the pay date orders here, the rest in memory.
    public async Task<IReadOnlyList<Paycheck>> ListPaychecksAsync(Guid? employeeId, CancellationToken ct) =>
        (await db.Paychecks.Where(p => employeeId == null || p.EmployeeId == employeeId).ToListAsync(ct))
            .OrderByDescending(p => p.PayDate).ThenByDescending(p => p.Number).ThenByDescending(p => p.CreatedAt.UtcTicks).ToList();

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
