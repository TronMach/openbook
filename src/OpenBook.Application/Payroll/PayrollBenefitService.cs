using System.Text.Json;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Payroll;

namespace OpenBook.Application.Payroll;

/// <summary>
/// Employees' deductions and the employer's contributions (L10 P6), the tipped occupation code the W-2 needs once tips
/// are reported, and whether W-2s show the cost of health coverage. Each change is audited on the employee (or payroll's
/// settings); paychecks already worked out keep their amounts until they're worked out again.
/// </summary>
public sealed class PayrollBenefitService(IPayrollStore store, PayrollService payroll, IClock clock, ICurrentUser user)
{
    public const string BenefitEntity = "employee_benefit";

    public async Task<IReadOnlyList<EmployeeBenefit>> ListAsync(Guid employeeId, CancellationToken ct = default) =>
        [.. (await store.ListBenefitsAsync(employeeId, ct)).OrderBy(b => PayLineKinds.IsEmployerContribution(b.Kind)).ThenBy(b => b.Kind).ThenBy(b => b.StartsOn)];

    public Task<EmployeeBenefit?> GetAsync(Guid id, CancellationToken ct = default) => store.GetBenefitAsync(id, ct);

    /// <summary>Adds a deduction or contribution (<paramref name="benefitId"/> null) or changes one.</summary>
    public async Task<EmployeeBenefit> SaveAsync(Guid employeeId, Guid? benefitId, EmployeeBenefitCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        await payroll.EnsureOnAsync(ct);
        var employee = await store.GetEmployeeAsync(employeeId, ct) ?? throw new EntityNotFoundException(PayrollService.EmployeeEntity, employeeId);
        var theirs = (await store.ListBenefitsAsync(employee.Id, ct)).ToList();
        var before = Snapshot(theirs);
        EmployeeBenefit benefit;
        if (benefitId is { } id)
        {
            benefit = theirs.SingleOrDefault(b => b.Id == id) ?? throw new EntityNotFoundException(BenefitEntity, id);
            benefit.Update(command, clock.UtcNow);
        }
        else
        {
            if (theirs.Count >= MaxPerEmployee)
                throw new DomainException("benefit.too_many", $"An employee can have up to {MaxPerEmployee} deductions and contributions. End or remove one first.");
            benefit = EmployeeBenefit.Create(employee.Id, command, clock.UtcNow);
            store.Add(benefit);
            theirs.Add(benefit);
        }

        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, PayrollService.EmployeeEntity, employee.Id, before, Snapshot(theirs)));
        await store.SaveChangesAsync(ct);
        return benefit;
    }

    public const int MaxPerEmployee = 20;

    /// <summary>Removes one; paychecks it was already on keep their amounts.</summary>
    public async Task RemoveAsync(Guid benefitId, CancellationToken ct = default)
    {
        await payroll.EnsureOnAsync(ct);
        var benefit = await store.GetBenefitAsync(benefitId, ct) ?? throw new EntityNotFoundException(BenefitEntity, benefitId);
        var theirs = (await store.ListBenefitsAsync(benefit.EmployeeId, ct)).ToList();
        var before = Snapshot(theirs);
        theirs.Remove(benefit);
        store.Remove(benefit);
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, PayrollService.EmployeeEntity, benefit.EmployeeId, before, Snapshot(theirs)));
        await store.SaveChangesAsync(ct);
    }

    /// <summary>Sets or clears the employee's tipped occupation code (W-2 box 14b).</summary>
    public async Task<Employee> SetTipOccupationAsync(Guid employeeId, string? code, CancellationToken ct = default)
    {
        await payroll.EnsureOnAsync(ct);
        var employee = await store.GetEmployeeAsync(employeeId, ct) ?? throw new EntityNotFoundException(PayrollService.EmployeeEntity, employeeId);
        var before = JsonSerializer.Serialize(new { employee.TipOccupationCode });
        employee.SetTipOccupation(code);
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, PayrollService.EmployeeEntity, employee.Id, before,
            JsonSerializer.Serialize(new { employee.TipOccupationCode })));
        await store.SaveChangesAsync(ct);
        return employee;
    }

    /// <summary>Whether W-2s show the cost of health coverage (box 12 DD).</summary>
    public async Task<PayrollSettings> SetReportHealthCoverageAsync(bool report, CancellationToken ct = default)
    {
        await payroll.EnsureOnAsync(ct);
        var settings = await store.GetSettingsAsync(ct);
        if (settings is null)
        {
            settings = PayrollSettings.Create();
            store.Add(settings);
        }

        var before = JsonSerializer.Serialize(new { settings.ReportHealthCoverage });
        settings.SetReportHealthCoverage(report);
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, PayrollService.SettingsEntity, settings.Id, before,
            JsonSerializer.Serialize(new { settings.ReportHealthCoverage })));
        await store.SaveChangesAsync(ct);
        return settings;
    }

    /// <summary>What the employee's history shows: kinds, how they're worked out and their dates.</summary>
    internal static string Snapshot(IEnumerable<EmployeeBenefit> benefits) => JsonSerializer.Serialize(new
    {
        Deductions = benefits.OrderBy(b => b.Kind).Select(b => new
        {
            Kind = PayLineKinds.Label(b.Kind), b.Method, b.Value, b.MatchUpToPercent, b.Description, b.StartsOn, b.EndsOn, b.HsaFamily,
        }).ToList(),
    });
}
