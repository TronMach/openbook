using System.Text.Json;
using OpenBook.Application.Companies;
using OpenBook.Application.Forms;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Companies;
using OpenBook.Domain.Payroll;

namespace OpenBook.Application.Payroll;

/// <summary>What an employee sees of their own pay.</summary>
/// <param name="Paychecks">Approved, not voided, from their payday on; newest first. Past pay brought in from another service has no stub and isn't here.</param>
/// <param name="W2Years">Years whose W-2 they can open, newest first.</param>
public sealed record OwnPay(Employee Employee, IReadOnlyList<Paycheck> Paychecks, IReadOnlyList<TimeOffAccount> TimeOff, IReadOnlyList<int> W2Years);

/// <summary>
/// Employees seeing their own pay (2026-12-26): off until an admin turns it on. Everything here starts from the user's id
/// and reads which employee they are from the database each time, never from the address, a form or the sign-in cookie; a
/// paycheck or W-2 that isn't theirs is "not found", the same as one that doesn't exist.
/// </summary>
public sealed class OwnPayService(
    ICompanyStore companies, IPayrollStore store, PayrollService payroll, PayStubs stubs, PayrollYearService years, TimeOffService timeOff, IClock clock, ICurrentUser user)
{
    private DateOnly Today => CompanyTime.TodayAt(clock.UtcNow, CompanyTime.Zone);

    /// <summary>Whether employees can see their own pay now: turned on, in a company that runs payroll.</summary>
    public async Task<bool> IsOnAsync(CancellationToken ct = default) =>
        await payroll.IsOnAsync(ct) && await store.GetSettingsAsync(ct) is { OwnPayOn: true };

    /// <summary>The user's own pay; null when it's off, or nobody said which employee they are.</summary>
    public async Task<OwnPay?> MineAsync(Guid userId, CancellationToken ct = default)
    {
        if (await EmployeeOfAsync(userId, ct) is not { } employee)
            return null;
        var checks = (await store.ListPaychecksAsync(employee.Id, ct)).Where(p => IsTheirs(p, employee)).OrderByDescending(p => p.PayDate).ThenByDescending(p => p.Number).ToList();
        var balances = (await timeOff.AccountsAsync(employee.Id, ct));
        return new OwnPay(employee, checks, balances, await W2YearsAsync(employee, ct));
    }

    /// <summary>One of their own pay stubs.</summary>
    public async Task<RenderedForm> StubAsync(Guid userId, Guid paycheckId, CancellationToken ct = default)
    {
        var employee = await EmployeeOfAsync(userId, ct);
        if (employee is null || await store.GetPaycheckAsync(paycheckId, ct) is not { } paycheck || !IsTheirs(paycheck, employee))
            throw new EntityNotFoundException(PayrollService.PaycheckEntity, paycheckId);
        return await stubs.RenderAsync(paycheck.Id, ct);
    }

    /// <summary>Their own W-2 for a year whose W-2s the company shows.</summary>
    public async Task<(string FileName, byte[] Content)> W2Async(Guid userId, int year, CancellationToken ct = default)
    {
        if (await EmployeeOfAsync(userId, ct) is not { } employee || !(await W2YearsAsync(employee, ct)).Contains(year))
            throw new DomainException("ownpay.no_w2", $"There's no W-2 for {year} here. Ask whoever runs your payroll.");
        return await years.W2CopiesAsync(year, employee.Id, ct);
    }

    public async Task<PayrollSettings> SetOnAsync(bool on, CancellationToken ct = default)
    {
        await payroll.EnsureOnAsync(ct);
        return await ChangeAsync(s => s.SetOwnPay(on), ct);
    }

    /// <summary>Shows employees their W-2s for a year and those before it, once it's over; or, with <paramref name="show"/> off, hides that year's again.</summary>
    public async Task<PayrollSettings> ShowW2sAsync(int year, bool show, CancellationToken ct = default)
    {
        await payroll.EnsureOnAsync(ct);
        if (show && new DateOnly(year, 12, 31) >= Today)
            throw new DomainException("formw2.year_not_over", $"W-2s for {year} can be shown once the year is over.");
        return await ChangeAsync(s => s.ShowW2s(show ? Math.Max(year, s.W2sShownThrough ?? year) : year - 1), ct);
    }

    private async Task<PayrollSettings> ChangeAsync(Action<PayrollSettings> change, CancellationToken ct)
    {
        var settings = await store.GetSettingsAsync(ct);
        var before = settings is null ? null : Snapshot(settings);
        if (settings is null)
        {
            settings = PayrollSettings.Create();
            store.Add(settings);
        }

        change(settings);
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, before is null ? AuditAction.Created : AuditAction.Updated, PayrollService.SettingsEntity, settings.Id, before, Snapshot(settings)));
        await store.SaveChangesAsync(ct);
        return settings;
    }

    private static string Snapshot(PayrollSettings s) => JsonSerializer.Serialize(new { EmployeesSeeOwnPay = s.OwnPayOn, W2sShownThrough = s.W2sShownThrough });

    private async Task<Employee?> EmployeeOfAsync(Guid userId, CancellationToken ct) =>
        await companies.GetUserAsync(userId, ct) is { IsActive: true, EmployeeId: { } id } signedIn && !signedIn.AccessEnded(Today) && await IsOnAsync(ct)
            ? await store.GetEmployeeAsync(id, ct) : null;

    private bool IsTheirs(Paycheck p, Employee employee) =>
        p.EmployeeId == employee.Id && p is { Status: PaycheckStatus.Approved, IsHistory: false } && p.PayDate <= Today;

    private async Task<IReadOnlyList<int>> W2YearsAsync(Employee employee, CancellationToken ct) =>
        await store.GetSettingsAsync(ct) is { W2sShownThrough: { } through }
            ? [.. (await store.ListPaychecksAsync(employee.Id, ct)).Where(p => p.Status == PaycheckStatus.Approved && p.PayDate.Year <= through && years.HasW2For(p.PayDate.Year))
                .Select(p => p.PayDate.Year).Distinct().OrderDescending()]
            : [];
}
