using System.Globalization;
using System.Text.Json;
using OpenBook.Application.Accounts;
using OpenBook.Application.Companies;
using OpenBook.Application.Forms;
using OpenBook.Application.Ledger;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Ledger;
using OpenBook.Domain.Payroll;

namespace OpenBook.Application.Payroll;

public interface IPayrollStore
{
    /// <summary>Tracked.</summary>
    Task<IReadOnlyList<Employee>> ListEmployeesAsync(CancellationToken ct);

    Task<Employee?> GetEmployeeAsync(Guid id, CancellationToken ct);

    /// <summary>Tracked, with their lines, newest pay date first; every employee's when <paramref name="employeeId"/> is null.</summary>
    Task<IReadOnlyList<Paycheck>> ListPaychecksAsync(Guid? employeeId, CancellationToken ct);

    /// <summary>
    /// Untracked, with their lines, newest pay date first: only the paychecks asked for, read in the database. For figures;
    /// a paycheck that will be changed comes from <see cref="GetPaycheckAsync"/> or <see cref="ListPaychecksAsync"/>.
    /// </summary>
    Task<IReadOnlyList<Paycheck>> ReadPaychecksAsync(PaycheckFilter filter, CancellationToken ct);

    Task<Paycheck?> GetPaycheckAsync(Guid id, CancellationToken ct);

    /// <summary>The highest paycheck number, 0 before the first.</summary>
    Task<int> LastPaycheckNumberAsync(CancellationToken ct);

    Task<PayrollSettings?> GetSettingsAsync(CancellationToken ct);

    /// <summary>Tracked, newest period first.</summary>
    Task<IReadOnlyList<PayRun>> ListRunsAsync(CancellationToken ct);

    Task<PayRun?> GetRunAsync(Guid id, CancellationToken ct);

    /// <summary>Tracked, with their lines.</summary>
    Task<IReadOnlyList<Paycheck>> ListRunPaychecksAsync(Guid runId, CancellationToken ct);

    /// <summary>Tracked, every payment to every agency, voided ones too.</summary>
    Task<IReadOnlyList<PayrollPayment>> ListPaymentsAsync(CancellationToken ct);

    Task<PayrollPayment?> GetPaymentAsync(Guid id, CancellationToken ct);

    /// <summary>Tracked, every quarter's filing notes.</summary>
    Task<IReadOnlyList<PayrollFiling>> ListFilingsAsync(CancellationToken ct);

    Task<PayrollFiling?> GetFilingAsync(Guid id, CancellationToken ct);

    /// <summary>Tracked, every employee's direct deposit accounts when <paramref name="employeeId"/> is null.</summary>
    Task<IReadOnlyList<EmployeeBankAccount>> ListBankAccountsAsync(Guid? employeeId, CancellationToken ct);

    Task<EmployeeBankAccount?> GetBankAccountAsync(Guid id, CancellationToken ct);

    void Add(EmployeeBankAccount account);

    void Remove(EmployeeBankAccount account);

    /// <summary>Employees' deductions and employer contributions (L10 P6); every employee's when <paramref name="employeeId"/> is null.</summary>
    Task<IReadOnlyList<EmployeeBenefit>> ListBenefitsAsync(Guid? employeeId, CancellationToken ct);

    Task<EmployeeBenefit?> GetBenefitAsync(Guid id, CancellationToken ct);

    void Add(EmployeeBenefit benefit);

    void Remove(EmployeeBenefit benefit);

    /// <summary>Untracked, payroll's bank files (pay and prenotes), newest first.</summary>
    Task<IReadOnlyList<Domain.Purchases.AchBatch>> ListBankFilesAsync(CancellationToken ct);

    /// <summary>Tracked; null for a file that isn't payroll's.</summary>
    Task<Domain.Purchases.AchBatch?> GetBankFileForChangeAsync(Guid id, CancellationToken ct);

    /// <summary>Tracked, the company's figures for the states with no income tax (L10 P7).</summary>
    Task<IReadOnlyList<StatePayrollSetup>> ListStateSetupsAsync(CancellationToken ct);

    void Add(StatePayrollSetup setup);

    /// <summary>Time off (2026-12-26), tracked: the policies, by name.</summary>
    Task<IReadOnlyList<TimeOffPolicy>> ListTimeOffPoliciesAsync(CancellationToken ct);

    /// <summary>Tracked, who is on which policy; everyone's when <paramref name="employeeId"/> is null.</summary>
    Task<IReadOnlyList<EmployeeTimeOff>> ListTimeOffPlacesAsync(Guid? employeeId, CancellationToken ct);

    /// <summary>Corrections and kept year turns; everyone's when <paramref name="employeeId"/> is null.</summary>
    Task<IReadOnlyList<TimeOffEntry>> ListTimeOffEntriesAsync(Guid? employeeId, CancellationToken ct);

    /// <summary>Tracked, recorded days off no paycheck has paid yet, oldest first; everyone's when <paramref name="employeeId"/> is null.</summary>
    Task<IReadOnlyList<TimeOffTaken>> ListTimeOffWaitingAsync(Guid? employeeId, CancellationToken ct);

    /// <summary>Everyone's days off from one day to another, paid or waiting.</summary>
    Task<IReadOnlyList<TimeOffTaken>> ListTimeOffBetweenAsync(DateOnly first, DateOnly last, CancellationToken ct);

    /// <summary>Tracked, the recorded days off one paycheck paid.</summary>
    Task<IReadOnlyList<TimeOffTaken>> ListTimeOffPaidOnAsync(Guid paycheckId, CancellationToken ct);

    void Add(TimeOffPolicy policy);

    void Add(EmployeeTimeOff place);

    void Remove(EmployeeTimeOff place);

    void Add(TimeOffEntry entry);

    void Add(TimeOffTaken taken);

    void Remove(TimeOffTaken taken);

    void Add(PayrollPayment payment);

    /// <summary>The pay registers brought in, taken back ones too, newest first.</summary>
    Task<IReadOnlyList<PayRegisterImport>> ListImportsAsync(CancellationToken ct);

    /// <summary>The paychecks one pay register made, tracked for changes.</summary>
    Task<IReadOnlyList<Paycheck>> ListImportPaychecksAsync(Guid importId, CancellationToken ct);

    void Add(PayRegisterImport import);

    void Add(PayrollFiling filing);

    void Remove(PayrollFiling filing);

    void Add(Employee employee);

    void Add(PayRun run);

    void Add(Paycheck paycheck);

    void Add(PayrollSettings settings);

    void Add(AuditRecord record);

    Task SaveChangesAsync(CancellationToken ct);
}

/// <summary>Which paychecks to read; what's null isn't asked for.</summary>
/// <param name="PaidFrom">Pay dates from this day.</param>
/// <param name="PaidTo">Pay dates to this day.</param>
/// <param name="PeriodFrom">With <paramref name="PeriodTo"/>, pay periods that have a day in this range.</param>
/// <param name="NoBankFile">Only those paid by direct deposit and not in a bank file yet.</param>
public sealed record PaycheckFilter(Guid? EmployeeId = null, PaycheckStatus? Status = null, DateOnly? PaidFrom = null, DateOnly? PaidTo = null,
    DateOnly? PeriodFrom = null, DateOnly? PeriodTo = null, bool NoBankFile = false)
{
    /// <summary>Approved ones paid in a calendar year (<c>Paycheck.Counts</c>, from before OpenBook too).</summary>
    public static PaycheckFilter Year(int year, Guid? employeeId = null) =>
        new(employeeId, PaycheckStatus.Approved, new DateOnly(year, 1, 1), new DateOnly(year, 12, 31));
}

/// <summary>What a paycheck form sends: the period, the hours and extra pay, and any amounts typed over the calculated ones.</summary>
/// <param name="SalaryAmount">This check's salary when it isn't the usual share (a first or last check); null for the usual.</param>
/// <param name="RegularAmount">An hourly employee's regular pay when it isn't the hours at the rate (a raise inside the period, another rate for some hours); null for hours × rate.</param>
/// <param name="OvertimeAmount">Overtime pay when it isn't the hours at half again the rate (worked out week by week with a bonus in it); null for the usual.</param>
/// <param name="Typed">Taxes typed over the calculation. A paycheck from before OpenBook types every tax it withheld.</param>
/// <param name="IsHistory">From before OpenBook: counted in the year's totals, posts nothing.</param>
/// <param name="CashTips">Cash tips the employee reported for the period: taxed, not paid again.</param>
/// <param name="ChargedTips">Tips added to customers' card payments, paid on this paycheck.</param>
/// <param name="TimeOff">Sick, vacation and holiday hours: paid at the hourly rate, or as the part of the salary for those hours.</param>
/// <remarks>A deduction or employer contribution in <see cref="Typed"/> replaces the employee's usual amount of that kind on this paycheck.</remarks>
public sealed record PaycheckDraft(
    Guid EmployeeId, DateOnly PeriodStart, DateOnly PeriodEnd, DateOnly PayDate, decimal? RegularHours = null, decimal? OvertimeHours = null,
    decimal? SalaryAmount = null, decimal Bonus = 0m, decimal Commission = 0m, IReadOnlyDictionary<PayLineKind, decimal>? Typed = null, bool IsHistory = false,
    string? Memo = null, decimal CashTips = 0m, decimal ChargedTips = 0m, decimal? RegularAmount = null, decimal? OvertimeAmount = null,
    TimeOffHours? TimeOff = null);

/// <summary>A paycheck with its employee's name, for lists and the paycheck page.</summary>
public sealed record PaycheckView(Paycheck Paycheck, string EmployeeName);

/// <summary>An employee's year so far, from their approved paychecks. <c>GeorgiaIncomeTax</c> holds every state's income tax withheld (Georgia's and, since L10 P9, the others').</summary>
public sealed record EmployeeYear(Employee Employee, int Year, int Paychecks, decimal Gross, decimal FederalIncomeTax, decimal SocialSecurity, decimal Medicare,
    decimal GeorgiaIncomeTax, decimal Net);

/// <summary>
/// Payroll (L10 P1 and P2): employees, and paychecks calculated for federal and Georgia taxes, typed, or carried over from
/// before OpenBook. Approving posts one journal entry per paycheck through the posting engine (wages and the employer's
/// taxes as expenses, every tax owed as a liability, net pay out of the bank). OpenBook calculates and records; the
/// business deposits the taxes and files the returns. Everything here refuses to run until payroll is turned on.
/// </summary>
public sealed class PayrollService(
    IPayrollStore store, ICompanyStore companies, AccountService accounts, PostingEngine engine, ISecretProtector protector,
    IUnitOfWork unitOfWork, IClock clock, ICurrentUser user, Projects.IProjectStore projects)
{
    public const string EmployeeEntity = "employee";
    public const string PaycheckEntity = "paycheck";
    public const string SettingsEntity = "payroll_settings";

    /// <summary>The accounts payroll makes when it first needs them: names, type, and the names it takes as already being one.</summary>
    internal static readonly (string Name, AccountType Type, string[] Also, string Description)[] AccountNames =
    [
        ("Salaries and Wages", AccountType.Expense, ["Wages", "Payroll Expense", "Payroll Expenses"], "Gross pay on paychecks."),
        ("Payroll Taxes", AccountType.Expense, ["Employer Payroll Taxes", "Payroll Taxes and Benefits"], "The employer's own Social Security, Medicare, FUTA and Georgia unemployment."),
        ("Federal Withholding Payable", AccountType.OtherCurrentLiability, [], "Federal income tax withheld from paychecks, owed to the IRS with Form 941."),
        ("FICA Payable", AccountType.OtherCurrentLiability, [], "Social Security and Medicare, the employee's and the employer's, owed to the IRS with Form 941."),
        ("Federal Unemployment Payable", AccountType.OtherCurrentLiability, [], "FUTA owed to the IRS with Form 940."),
        ("Georgia Withholding Payable", AccountType.OtherCurrentLiability, [], "Georgia income tax withheld, owed to the Department of Revenue with Form G-7."),
        ("Georgia Unemployment Payable", AccountType.OtherCurrentLiability, [], "Georgia unemployment and the administrative assessment, owed to the Department of Labor with the DOL-4."),
    ];

    /// <summary>Where Georgia's two payables start in <see cref="AccountNames"/>.</summary>
    private const int FirstGeorgiaAccount = 5;

    public async Task<bool> IsOnAsync(CancellationToken ct = default) => (await companies.GetCompanyAsync(ct))?.UsesPayroll == true;

    /// <summary>Turns payroll on or off. Off hides it and stops new paychecks; nothing made is changed.</summary>
    public async Task SetOnAsync(bool on, CancellationToken ct = default)
    {
        var company = await companies.GetRequiredCompanyAsync(ct);
        if (company.UsesPayroll == on)
            return;
        company.SetUsesPayroll(on);
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, "company", company.Id,
            JsonSerializer.Serialize(new { UsesPayroll = !on }), JsonSerializer.Serialize(new { UsesPayroll = on })));
        await store.SaveChangesAsync(ct);
    }

    public async Task<PayrollSettings> GetSettingsAsync(CancellationToken ct = default) =>
        await store.GetSettingsAsync(ct) ?? PayrollSettings.Create();

    public async Task<PayrollSettings> SetSutaAsync(decimal percent, int? year, CancellationToken ct = default)
    {
        await EnsureOnAsync(ct);
        var settings = await store.GetSettingsAsync(ct);
        if (settings is null)
        {
            settings = PayrollSettings.Create();
            store.Add(settings);
        }

        var before = settings.SutaPercent;
        // A typed rate always has its year: without one it couldn't be told from the new employer rate, which changes by law.
        settings.SetSuta(percent, year ?? CompanyTime.TodayAt(clock.UtcNow, CompanyTime.Zone).Year);
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, SettingsEntity, settings.Id,
            JsonSerializer.Serialize(new { SutaPercent = before }), JsonSerializer.Serialize(new { settings.SutaPercent, settings.SutaYear })));
        await store.SaveChangesAsync(ct);
        return settings;
    }

    /// <summary>The day the FLSA workweek starts, for overtime on pay runs.</summary>
    public async Task<PayrollSettings> SetWorkweekAsync(DayOfWeek start, CancellationToken ct = default)
    {
        await EnsureOnAsync(ct);
        var settings = await store.GetSettingsAsync(ct);
        if (settings is null)
        {
            settings = PayrollSettings.Create();
            store.Add(settings);
        }

        var before = settings.WorkweekStart;
        settings.SetWorkweek(start);
        if (before != settings.WorkweekStart)
        {
            store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, SettingsEntity, settings.Id,
                JsonSerializer.Serialize(new { WorkweekStart = before.ToString() }), JsonSerializer.Serialize(new { WorkweekStart = settings.WorkweekStart.ToString() })));
        }

        await store.SaveChangesAsync(ct);
        return settings;
    }

    /// <summary>
    /// Facts about the business that change what it owes and files: a 501(c)(3) (no FUTA, no 940), hiring only for a season,
    /// and the last day wages were paid once it stopped paying them.
    /// </summary>
    public Task<PayrollSettings> SetEmployerFactsAsync(bool futaExempt, bool seasonal, DateOnly? wagesStoppedOn, CancellationToken ct = default) =>
        ChangeSettingsAsync(s => s.SetEmployerFacts(futaExempt, seasonal, wagesStoppedOn), s => new { s.FutaExempt, s.SeasonalEmployer, s.WagesStoppedOn }, ct);

    /// <summary>Notes the day someone accepted the comparison with the old payroll service, or clears it.</summary>
    internal Task<PayrollSettings> SetComparedAsync(DateOnly? on, string by, CancellationToken ct) =>
        ChangeSettingsAsync(s => s.SetCompared(on, by), s => new { s.ComparedOn, s.ComparedBy }, ct);

    /// <summary>Changes payroll's settings, with an audit record of what's in <paramref name="shown"/> when it changed.</summary>
    private async Task<PayrollSettings> ChangeSettingsAsync(Action<PayrollSettings> change, Func<PayrollSettings, object> shown, CancellationToken ct)
    {
        await EnsureOnAsync(ct);
        var settings = await store.GetSettingsAsync(ct);
        if (settings is null)
        {
            settings = PayrollSettings.Create();
            store.Add(settings);
        }

        var before = JsonSerializer.Serialize(shown(settings));
        change(settings);
        var after = JsonSerializer.Serialize(shown(settings));
        if (after != before)
            store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, SettingsEntity, settings.Id, before, after));
        await store.SaveChangesAsync(ct);
        return settings;
    }

    // Employees.

    public async Task<IReadOnlyList<Employee>> ListEmployeesAsync(CancellationToken ct = default) =>
        [.. (await store.ListEmployeesAsync(ct)).OrderBy(e => e.IsActive ? 0 : 1).ThenBy(e => e.LastName, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.FirstName, StringComparer.OrdinalIgnoreCase)];

    public Task<Employee?> GetEmployeeAsync(Guid id, CancellationToken ct = default) => store.GetEmployeeAsync(id, ct);

    /// <param name="ssn">The full number; null or blank leaves it empty.</param>
    /// <param name="stateW4">The certificate of a work state with income tax other than Georgia (NC-4, L10 P9).</param>
    public async Task<Employee> CreateEmployeeAsync(EmployeeDetails details, string? ssn, W4Details? w4, G4Details? g4, StateW4Details? stateW4 = null,
        CancellationToken ct = default)
    {
        await EnsureOnAsync(ct);
        var employee = Employee.Create(details);
        employee.SetSsn(ssn, protector.Protect);
        employee.SetW4(w4);
        employee.SetG4(g4);
        employee.SetStateW4(stateW4);
        store.Add(employee);
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Created, EmployeeEntity, employee.Id, null, Snapshot(employee)));
        await store.SaveChangesAsync(ct);
        return employee;
    }

    /// <param name="ssn">A new number; null or blank keeps the one on file.</param>
    public async Task<Employee> UpdateEmployeeAsync(Guid id, EmployeeDetails details, string? ssn, W4Details? w4, G4Details? g4, StateW4Details? stateW4 = null,
        CancellationToken ct = default)
    {
        await EnsureOnAsync(ct);
        var employee = await store.GetEmployeeAsync(id, ct) ?? throw new EntityNotFoundException(EmployeeEntity, id);
        var before = Snapshot(employee);
        var (address, birthDate, memo) = (employee.Address, employee.BirthDate, employee.Memo);
        employee.Update(details);
        // Typing the number on file again changes nothing, so it isn't recorded as a change.
        var newSsn = !string.IsNullOrWhiteSpace(ssn) && (employee.ProtectedSsn is not { } stored || protector.Unprotect(stored) != string.Concat(ssn.Where(char.IsAsciiDigit)));
        if (newSsn)
            employee.SetSsn(ssn, protector.Protect);
        employee.SetW4(w4);
        employee.SetG4(g4);
        employee.SetStateW4(stateW4);
        List<string> changed =
        [
            .. address != employee.Address ? ["Address"] : Array.Empty<string>(),
            .. birthDate != employee.BirthDate ? ["Date of birth"] : Array.Empty<string>(),
            .. newSsn ? ["Social Security number"] : Array.Empty<string>(),
            .. memo != employee.Memo ? ["Note"] : Array.Empty<string>(),
        ];
        var after = Snapshot(employee, changed);
        if (after != before)
            store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, EmployeeEntity, employee.Id, before, after));
        // Always saved: what the audit log leaves out must never decide whether a change is kept.
        await store.SaveChangesAsync(ct);
        return employee;
    }

    /// <summary>Changes an employee's pay rate from a date (a raise), keeping the old rate for paychecks before it.</summary>
    public async Task<Employee> ChangeRateAsync(Guid id, DateOnly from, decimal rate, CancellationToken ct = default)
    {
        await EnsureOnAsync(ct);
        var employee = await store.GetEmployeeAsync(id, ct) ?? throw new EntityNotFoundException(EmployeeEntity, id);
        var before = Snapshot(employee);
        employee.ChangeRate(from, rate);
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, EmployeeEntity, employee.Id, before, Snapshot(employee)));
        await store.SaveChangesAsync(ct);
        return employee;
    }

    /// <summary>Takes back the employee's latest change of pay.</summary>
    public async Task<Employee> UndoRateChangeAsync(Guid id, CancellationToken ct = default)
    {
        await EnsureOnAsync(ct);
        var employee = await store.GetEmployeeAsync(id, ct) ?? throw new EntityNotFoundException(EmployeeEntity, id);
        var before = Snapshot(employee);
        employee.UndoLastRateChange();
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, EmployeeEntity, employee.Id, before, Snapshot(employee)));
        await store.SaveChangesAsync(ct);
        return employee;
    }

    /// <summary>The full number, for an accountant who needs it for a form; null when none is on file or it can't be read here.</summary>
    public string? RevealSsn(Employee employee)
    {
        ArgumentNullException.ThrowIfNull(employee);
        return employee.ProtectedSsn is { } stored ? protector.Unprotect(stored) : null;
    }

    // Paychecks.

    public async Task<IReadOnlyList<PaycheckView>> ListPaychecksAsync(Guid? employeeId = null, CancellationToken ct = default)
    {
        var names = (await store.ListEmployeesAsync(ct)).ToDictionary(e => e.Id, e => e.Name);
        return [.. (await store.ListPaychecksAsync(employeeId, ct)).Select(p => new PaycheckView(p, names.GetValueOrDefault(p.EmployeeId) ?? "?"))];
    }

    /// <summary>The paychecks waiting to be approved, on a pay run or on their own.</summary>
    public async Task<IReadOnlyList<PaycheckView>> ListDraftsAsync(CancellationToken ct = default)
    {
        var drafts = await store.ReadPaychecksAsync(new PaycheckFilter(Status: PaycheckStatus.Draft), ct);
        if (drafts.Count == 0)
            return [];
        var names = (await store.ListEmployeesAsync(ct)).ToDictionary(e => e.Id, e => e.Name);
        return [.. drafts.Select(p => new PaycheckView(p, names.GetValueOrDefault(p.EmployeeId) ?? "?"))];
    }

    public async Task<PaycheckView?> GetPaycheckAsync(Guid id, CancellationToken ct = default) =>
        await store.GetPaycheckAsync(id, ct) is not { } paycheck ? null
            : new PaycheckView(paycheck, (await store.GetEmployeeAsync(paycheck.EmployeeId, ct))?.Name ?? "?");

    /// <summary>Each employee's totals for the year, from approved paychecks (from before OpenBook too).</summary>
    public async Task<IReadOnlyList<EmployeeYear>> YearAsync(int year, CancellationToken ct = default)
    {
        var checks = await store.ReadPaychecksAsync(PaycheckFilter.Year(year), ct);
        return [.. (await ListEmployeesAsync(ct)).Select(e =>
        {
            var mine = checks.Where(p => p.EmployeeId == e.Id).ToList();
            return new EmployeeYear(e, year, mine.Count, mine.Sum(p => p.Gross), mine.Sum(p => p.Amount(PayLineKind.FederalIncomeTax)),
                mine.Sum(p => p.Amount(PayLineKind.SocialSecurity)), mine.Sum(p => p.Amount(PayLineKind.Medicare) + p.Amount(PayLineKind.AdditionalMedicare)),
                mine.Sum(p => p.Amount(PayLineKind.GeorgiaIncomeTax) + p.Amount(PayLineKind.StateIncomeTax)), mine.Sum(p => p.Net));
        }).Where(y => y.Paychecks > 0 || y.Employee.IsActive)];
    }

    /// <summary>A new draft paycheck, worked out from the employee's setup and their year so far.</summary>
    public async Task<Paycheck> CreateDraftAsync(PaycheckDraft draft, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        await EnsureOnAsync(ct);
        var employee = await store.GetEmployeeAsync(draft.EmployeeId, ct) ?? throw new EntityNotFoundException(EmployeeEntity, draft.EmployeeId);
        EnsureEmployed(employee, draft.PeriodStart, draft.PayDate);
        var paycheck = Paycheck.Create(employee.Id, draft.PeriodStart, draft.PeriodEnd, draft.PayDate, draft.IsHistory, draft.Memo, clock.UtcNow, user.Actor);
        await FillAsync(paycheck, employee, draft, ct);
        await TakeTimeOffAsync(paycheck, ct);
        store.Add(paycheck);
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Created, PaycheckEntity, paycheck.Id, null, Snapshot(paycheck, employee.Name)));
        await store.SaveChangesAsync(ct);
        return paycheck;
    }

    /// <summary>Changes a draft and works it out again (amounts typed over the calculation stay typed).</summary>
    public async Task<Paycheck> UpdateDraftAsync(Guid id, PaycheckDraft draft, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        await EnsureOnAsync(ct);
        var paycheck = await store.GetPaycheckAsync(id, ct) ?? throw new EntityNotFoundException(PaycheckEntity, id);
        var employee = await store.GetEmployeeAsync(paycheck.EmployeeId, ct) ?? throw new EntityNotFoundException(EmployeeEntity, paycheck.EmployeeId);
        var before = Snapshot(paycheck, employee.Name);
        // A pay run's paycheck keeps the run's period and pay date; its hours, once changed here, are no longer the time sheets'.
        if (paycheck.PayRunId is { } runId && await store.GetRunAsync(runId, ct) is { } run)
        {
            run.EnsureDraft();
            draft = draft with { PeriodStart = run.PeriodStart, PeriodEnd = run.PeriodEnd, PayDate = run.PayDate };
        }

        EnsureEmployed(employee, draft.PeriodStart, draft.PayDate);
        var sameHours = SameHours(paycheck, draft);
        paycheck.SetPeriod(draft.PeriodStart, draft.PeriodEnd, draft.PayDate, draft.Memo);
        await FillAsync(paycheck, employee, draft, ct);
        await TakeTimeOffAsync(paycheck, ct);
        if (paycheck.FromTimeSheets && !sameHours)
            paycheck.HoursFrom(null);
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, PaycheckEntity, paycheck.Id, before, Snapshot(paycheck, employee.Name)));
        await store.SaveChangesAsync(ct);
        return paycheck;
    }

    /// <summary>
    /// Approves a draft: gives it the next number and posts its entry (nothing for one from before OpenBook). The net pay
    /// comes out of <paramref name="bankAccountId"/>; <paramref name="checkNumber"/> is the printed check's, if any.
    /// Refused, with nothing changed, when it would come to something else if it were worked out now
    /// (<see cref="HasChangedAsync"/>); one from before OpenBook is what its old service says, so it isn't looked at again.
    /// </summary>
    public async Task<Paycheck> ApproveAsync(Guid id, Guid? bankAccountId, string? checkNumber, CancellationToken ct = default)
    {
        await EnsureOnAsync(ct);
        var probe = await store.GetPaycheckAsync(id, ct) ?? throw new EntityNotFoundException(PaycheckEntity, id);
        // The accounts are made before the turn: making one saves at once.
        var settings = probe.IsHistory ? null : await EnsureAccountsAsync(ct);
        Account? bank = null;
        if (!probe.IsHistory)
        {
            var chart = await accounts.GetChartAsync(ct);
            bank = bankAccountId is { } b ? chart.Find(b) : null;
            if (bank is null || bank.Type != AccountType.Bank)
                throw new DomainException("paycheck.bank_required", "Choose the bank account the pay comes out of.");
            if (!bank.IsActive)
                throw new DomainException("account.inactive", $"'{bank.Name}' is inactive.");
        }

        if (!probe.IsHistory && (await store.ListBankAccountsAsync(probe.EmployeeId, ct)).Count > 0)
            settings = await EnsureClearingAccountAsync(ct);
        IReadOnlyList<StatePayrollSetup> states = [];
        if (!probe.IsHistory)
        {
            settings = await EnsureBenefitAccountsAsync([probe], ct);
            states = await EnsureStateAccountsAsync([probe], ct);
        }

        await PayrollQuarterService.EnsureQuarterOpenAsync(store, probe.PayDate, ct);
        await using var turn = await unitOfWork.BeginTurnAsync(ct);
        var paycheck = await store.GetPaycheckAsync(id, ct) ?? throw new EntityNotFoundException(PaycheckEntity, id);
        var employee = await store.GetEmployeeAsync(paycheck.EmployeeId, ct) ?? throw new EntityNotFoundException(EmployeeEntity, paycheck.EmployeeId);
        if (paycheck.Status != PaycheckStatus.Draft)
            throw new DomainException("paycheck.not_draft", "This paycheck isn't a draft any more.");
        if (paycheck.PayRunId is not null)
            throw new DomainException("paycheck.on_run", "This paycheck is on a pay run. Approve it with the run's Approve all.");
        if (!paycheck.IsHistory)
        {
            EnsureEmployed(employee, paycheck.PeriodStart, paycheck.PayDate);
            if (await HasChangedAsync(paycheck, employee, ct))
            {
                throw new DomainException("paycheck.changed",
                    $"This paycheck's amounts would be different now: another of {employee.Name}'s paychecks was approved, or something on their page, their deductions or Payroll settings changed since it was worked out. Press Work it out again, check it, then approve.");
            }

            if (await TimeOffChangedAsync(paycheck, ct))
                throw new DomainException("paycheck.time_off_changed", TimeOffChanged(employee.Name));
        }

        var before = Snapshot(paycheck, employee.Name);
        var number = await store.LastPaycheckNumberAsync(ct) + 1;
        var plan = DirectDepositService.Plan(paycheck, employee, await store.ListBankAccountsAsync(employee.Id, ct));
        Guid? entryId = null;
        if (!paycheck.IsHistory)
        {
            var memo = $"Paycheck {number} for {employee.Name}, {paycheck.PeriodStart:MMM d} to {paycheck.PeriodEnd:MMM d, yyyy}";
            var entry = await engine.StageAsync(new PostJournalEntryCommand(paycheck.PayDate, Postings(paycheck, settings!, NetPayAccount(plan, settings!, bank!.Id), employee.ClassId, states),
                JournalEntry.Fit(memo), Paycheck.Source, paycheck.Id), ct);
            entryId = entry.Id;
            await SettleTimeOffAsync(paycheck, employee, ct);
        }

        paycheck.Approve(number, entryId, bank?.Id, plan.PaidBy == PaidBy.DirectDeposit ? null : checkNumber, clock.UtcNow, user.Actor, plan.Deposits);
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, PaycheckEntity, paycheck.Id, before, Snapshot(paycheck, employee.Name)));
        await store.SaveChangesAsync(ct);
        await turn.CommitAsync(ct);
        return paycheck;
    }

    /// <summary>Voids a paycheck on its own date (its entry reversed), or discards a draft.</summary>
    public async Task<Paycheck> VoidAsync(Guid id, string? reason, CancellationToken ct = default)
    {
        var paycheck = await store.GetPaycheckAsync(id, ct) ?? throw new EntityNotFoundException(PaycheckEntity, id);
        var name = (await store.GetEmployeeAsync(paycheck.EmployeeId, ct))?.Name ?? "";
        if (paycheck.Status == PaycheckStatus.Approved)
            await PayrollQuarterService.EnsureQuarterOpenAsync(store, paycheck.PayDate, ct);
        await using var transaction = await unitOfWork.BeginAsync(ct);
        var before = Snapshot(paycheck, name);
        var wasApproved = paycheck.Status == PaycheckStatus.Approved;
        paycheck.Void(reason ?? "");
        if (paycheck.JournalEntryId is { } entryId)
            await engine.StageVoidAsync(entryId, paycheck.VoidReason ?? "Paycheck voided", fromDocument: true, ct);
        if (wasApproved)
        {
            await ReleaseTimeAsync(paycheck, ct);
            foreach (var taken in await store.ListTimeOffPaidOnAsync(paycheck.Id, ct))
                taken.Release();
        }

        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Voided, PaycheckEntity, paycheck.Id, before, Snapshot(paycheck, name)));
        await store.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return paycheck;
    }

    /// <summary>
    /// The yearly limits an employee's standing paychecks come up short of (<see cref="YearLimits"/>), as sentences: what a
    /// voided paycheck that had used a limit up leaves behind. Null <paramref name="employeeId"/> is everyone.
    /// </summary>
    public async Task<IReadOnlyList<string>> LimitGapsAsync(int year, Guid? employeeId = null, CancellationToken ct = default)
    {
        var settings = await GetSettingsAsync(ct);
        var gaps = YearLimits.Gaps(year, await store.ReadPaychecksAsync(PaycheckFilter.Year(year, employeeId), ct), settings.FutaExempt);
        if (gaps.Count == 0)
            return [];
        var names = (await store.ListEmployeesAsync(ct)).ToDictionary(e => e.Id, e => e.Name);
        return [.. gaps.Select(g => $"{names.GetValueOrDefault(g.EmployeeId) ?? "An employee"}: {g.Tax} was taken on {g.Taxed:N2} of {year}'s wages and is owed on {g.Expected:N2}, because a paycheck that had used up the year's limit was voided or typed in later. The next paycheck paid in {year} takes the {g.Missing:N2} by itself. If there won't be one, void the latest paycheck and make its replacement.")];
    }

    /// <summary>
    /// A voided paycheck's time sheets can be returned and changed again, unless another approved paycheck paid hours
    /// from them too (a week split between two pay periods).
    /// </summary>
    private async Task ReleaseTimeAsync(Paycheck voided, CancellationToken ct)
    {
        if (voided.TimeSheets.Count == 0)
            return;
        var stillPaid = (await store.ListPaychecksAsync(null, ct)).Where(p => p.Id != voided.Id && p.Status == PaycheckStatus.Approved)
            .SelectMany(p => p.TimeSheets).ToHashSet();
        foreach (var id in voided.TimeSheets.Where(id => !stillPaid.Contains(id)))
        {
            if (await projects.GetTimeSheetAsync(id, ct) is { Paid: true } sheet)
                sheet.ClearPaid();
        }
    }

    private static string TimeOffChanged(string name) =>
        $"Time off on this paycheck was removed, or paid on another one, since it was worked out. Check {name}'s time off hours, press Work it out again, then approve.";

    /// <summary>
    /// Notes which recorded days off a draft pays: those waiting, dated through its period's end, of the kinds it has hours
    /// of. Days off it doesn't take keep waiting for the next paycheck.
    /// </summary>
    internal async Task TakeTimeOffAsync(Paycheck paycheck, CancellationToken ct) =>
        paycheck.PaysTimeOff(paycheck.IsHistory || paycheck.TimeOff.Total == 0m ? []
            : [.. (await store.ListTimeOffWaitingAsync(paycheck.EmployeeId, ct)).Where(t => t.Date <= paycheck.PeriodEnd && paycheck.TimeOff.For(t.Kind) > 0m).Select(t => t.Id)]);

    /// <summary>Whether a day off the draft pays was removed or paid by another paycheck since.</summary>
    internal async Task<bool> TimeOffChangedAsync(Paycheck draft, CancellationToken ct)
    {
        if (draft.TimeOffTaken.Count == 0)
            return false;
        var waiting = (await store.ListTimeOffWaitingAsync(draft.EmployeeId, ct)).Select(t => t.Id).ToHashSet();
        return !draft.TimeOffTaken.All(waiting.Contains);
    }

    /// <summary>As a paycheck is approved, before its status changes: its recorded days off are paid, and the hours it earned are worked out and kept on it.</summary>
    internal async Task SettleTimeOffAsync(Paycheck paycheck, Employee employee, CancellationToken ct)
    {
        if (paycheck.TimeOffTaken.Count > 0)
        {
            var mine = paycheck.TimeOffTaken.ToHashSet();
            foreach (var taken in (await store.ListTimeOffWaitingAsync(employee.Id, ct)).Where(t => mine.Contains(t.Id)))
                taken.PaidOn(paycheck.Id);
        }

        decimal EarnedOf(TimeOffKind kind, IReadOnlyList<TimeOffAccount> theirs)
        {
            if (theirs.FirstOrDefault(a => a.Place.Kind == kind) is not { } account || paycheck.PayDate < account.Place.StartsOn)
                return 0m;
            var year = account.Pays.Where(p => p.PayDate.Year == paycheck.PayDate.Year && p.PayDate >= account.Place.StartsOn).Sum(p => p.Earned);
            return TimeOffMath.Earned(account.Policy, TimeOffMath.HoursWorked(employee, paycheck), HasRegularPay(paycheck),
                account.Balance(paycheck.PayDate).Hours - paycheck.TimeOff.For(kind), year);
        }

        var accounts = await TimeOffAccountsAsync([employee], paycheck.Id, ct);
        paycheck.EarnsTimeOff(EarnedOf(TimeOffKind.Sick, accounts), EarnedOf(TimeOffKind.Vacation, accounts));
    }

    /// <summary>The employees' places on policies, each with everything its balance is worked out from.</summary>
    /// <param name="excluding">A paycheck to leave out (the one being worked out).</param>
    internal async Task<IReadOnlyList<TimeOffAccount>> TimeOffAccountsAsync(IReadOnlyCollection<Employee> employees, Guid? excluding, CancellationToken ct)
    {
        var one = employees.Count == 1 ? employees.First().Id : (Guid?)null;
        var places = await store.ListTimeOffPlacesAsync(one, ct);
        if (places.Count == 0)
            return [];
        var policies = (await store.ListTimeOffPoliciesAsync(ct)).ToDictionary(p => p.Id);
        var entries = (await store.ListTimeOffEntriesAsync(one, ct)).ToLookup(e => e.EmployeeId);
        var paychecks = (await store.ReadPaychecksAsync(new PaycheckFilter(one, PaycheckStatus.Approved, PaidFrom: places.Min(p => p.StartsOn)), ct))
            .Where(p => !p.IsHistory && p.Id != excluding).ToLookup(p => p.EmployeeId);
        return [.. from employee in employees
                   from place in places.Where(p => p.EmployeeId == employee.Id).OrderBy(p => p.Kind)
                   select new TimeOffAccount(employee, place, policies[place.PolicyId], [.. entries[employee.Id]],
                       [.. paychecks[employee.Id].Select(p => new TimeOffPay(p.Id, p.PayDate, p.Number, p.Earned(place.Kind), p.TimeOff.For(place.Kind)))])];
    }

    /// <summary>What to say about time off on a draft that its balance doesn't cover, or that can't be used yet.</summary>
    private async Task<IEnumerable<string>> TimeOffWarningsAsync(Paycheck paycheck, Employee employee, TimeOffHours taken, CancellationToken ct)
    {
        if (taken.Sick + taken.Vacation == 0m)
            return [];
        var notes = new List<string>();
        foreach (var account in await TimeOffAccountsAsync([employee], paycheck.Id, ct))
        {
            var hours = taken.For(account.Place.Kind);
            if (hours == 0m)
                continue;
            var balance = account.Balance(paycheck.PayDate);
            if (hours > balance.Hours)
                notes.Add($"This paycheck takes {hours:0.##} hours of {account.Policy.Name}, and {employee.Name} has {balance.Hours:0.##}: the balance goes below zero.");
            if (paycheck.PeriodEnd < balance.UsableFrom)
                notes.Add($"{account.Policy.Name} can be used from {balance.UsableFrom:MMM d, yyyy}, {account.Policy.WaitingDays} days after {employee.Name} was hired.");
        }

        return notes;
    }

    /// <summary>The salary typed on a draft, its time off included; null when it's the usual one.</summary>
    /// <remarks>
    /// No salary line is a salary of nothing (a bonus on its own), not the usual share, unless it was worked out as hourly
    /// pay or time off took all of it. A salary that wasn't typed over isn't carried, so a raise entered since counts; one
    /// from before that was noted (no calculated amount) is taken as typed.
    /// </remarks>
    public static decimal? TypedSalary(Paycheck paycheck)
    {
        ArgumentNullException.ThrowIfNull(paycheck);
        var off = paycheck.Lines.Where(l => PayLineKinds.IsTimeOff(l.Kind)).ToList();
        var salary = paycheck.Lines.FirstOrDefault(l => l.Kind == PayLineKind.Salary);
        if (paycheck.Lines.Any(l => l.Kind == PayLineKind.Regular) || salary is { Calculated: not null, Overridden: false } || salary is null && off.Any(l => l.Calculated is not null))
            return null;
        return (salary?.Amount ?? 0m) + off.Sum(l => l.Amount);
    }

    /// <summary>The regular and overtime hours on a paycheck.</summary>
    public static (decimal Regular, decimal Overtime) HoursOn(Paycheck paycheck)
    {
        ArgumentNullException.ThrowIfNull(paycheck);
        return (paycheck.Lines.Where(l => l.Kind is PayLineKind.Regular or PayLineKind.Salary).Sum(l => l.Hours ?? 0m),
            paycheck.Lines.Where(l => l.Kind == PayLineKind.Overtime).Sum(l => l.Hours ?? 0m));
    }

    /// <summary>Employed by the period's first day, or hired soon enough after the pay date; the rule a paycheck is made, changed and approved by.</summary>
    internal static void EnsureEmployed(Employee employee, DateOnly periodStart, DateOnly payDate)
    {
        if (payDate < employee.HireDate.AddDays(-31) || employee.EndDate is { } end && periodStart > end)
            throw new DomainException("paycheck.not_employed", $"{employee.Name} wasn't employed in that pay period, by the hire date and last day on their page.");
    }

    /// <summary>
    /// What a draft is worked out again from: its own hours, salary, one-off pay and typed amounts. Its taxes and
    /// deductions that weren't typed over are left out, so they come from the employee's setup and year so far as they are now.
    /// </summary>
    /// <param name="hours">Its hours read again from the time sheets; null keeps its own.</param>
    /// <param name="timeOff">Its time off read again from what's recorded; null keeps its own.</param>
    internal static PaycheckDraft DraftOf(Paycheck paycheck, (decimal Regular, decimal Overtime)? hours = null, TimeOffHours? timeOff = null)
    {
        ArgumentNullException.ThrowIfNull(paycheck);
        var (regular, overtime) = hours ?? HoursOn(paycheck);
        var salary = TypedSalary(paycheck);
        decimal? TypedPay(PayLineKind kind) => paycheck.Lines.FirstOrDefault(l => l.Kind == kind) is { Overridden: true } line ? line.Amount : null;
        return new PaycheckDraft(paycheck.EmployeeId, paycheck.PeriodStart, paycheck.PeriodEnd, paycheck.PayDate, regular, overtime, salary,
            paycheck.Amount(PayLineKind.Bonus), paycheck.Amount(PayLineKind.Commission), paycheck.Lines.Where(l => l.Overridden && !PayLineKinds.IsEarning(l.Kind)).ToDictionary(l => l.Kind, l => l.Amount),
            paycheck.IsHistory, paycheck.Memo, paycheck.Amount(PayLineKind.CashTips), paycheck.Amount(PayLineKind.ChargedTips),
            TypedPay(PayLineKind.Regular), TypedPay(PayLineKind.Overtime), timeOff ?? paycheck.TimeOff);
    }

    /// <summary>
    /// Whether a draft would come to other amounts, or couldn't be worked out at all, if it were worked out now: its
    /// figures are as old as the draft, and paychecks approved since may have used up a yearly limit. It's worked out the
    /// way Work it out again does (<see cref="DraftOf"/>), so doing that is always enough, on a paycheck of its own that
    /// is never saved. Inside the turn that approves it, before anything is staged.
    /// </summary>
    internal async Task<bool> HasChangedAsync(Paycheck draft, Employee employee, CancellationToken ct)
    {
        var now = Paycheck.Create(draft.EmployeeId, draft.PeriodStart, draft.PeriodEnd, draft.PayDate, draft.IsHistory, null, clock.UtcNow, user.Actor);
        try
        {
            await FillAsync(now, employee, DraftOf(draft), ct);
        }
        catch (DomainException)
        {
            return true;
        }

        return !draft.SameFiguresAs(now);
    }

    /// <summary>
    /// The posted paychecks with regular pay (hours, a salary or time off, not only a bonus, commission or tips) for a period that has
    /// a day in this one, newest first. What was paid before OpenBook isn't among them.
    /// </summary>
    internal async Task<IReadOnlyList<Paycheck>> PaidForPeriodAsync(DateOnly start, DateOnly end, Guid? employeeId, CancellationToken ct) =>
        [.. (await store.ReadPaychecksAsync(new PaycheckFilter(employeeId, PaycheckStatus.Approved, PeriodFrom: start, PeriodTo: end), ct)).Where(p => !p.IsHistory && HasRegularPay(p))];

    internal static bool HasRegularPay(Paycheck paycheck) =>
        paycheck.Lines.Any(l => l.Kind is PayLineKind.Regular or PayLineKind.Salary or PayLineKind.Overtime || PayLineKinds.IsTimeOff(l.Kind));

    /// <summary>For a draft made by hand with regular pay: the paycheck its employee already has for that period, to say so. More pay for a period can be meant.</summary>
    public async Task<Paycheck?> AlreadyPaidAsync(Paycheck draft, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (draft.Status != PaycheckStatus.Draft || draft.IsHistory || !HasRegularPay(draft))
            return null;
        var paid = await PaidForPeriodAsync(draft.PeriodStart, draft.PeriodEnd, draft.EmployeeId, ct);
        return paid.Count > 0 ? paid[0] : null;
    }

    private static bool SameHours(Paycheck paycheck, PaycheckDraft draft) =>
        HoursOn(paycheck) == (draft.RegularHours ?? 0m, draft.OvertimeHours ?? 0m);

    /// <summary>The worksheet lines behind a calculated paycheck, for "Show the math".</summary>
    public static IReadOnlyList<PayStep> StepsOf(Paycheck paycheck)
    {
        ArgumentNullException.ThrowIfNull(paycheck);
        return paycheck.Steps is { } json ? JsonSerializer.Deserialize<List<PayStep>>(json) ?? [] : [];
    }

    /// <summary>The employee's figures from their other approved paychecks dated in the same year.</summary>
    /// <remarks>A state with no income tax's unemployment wages count only paychecks worked out for the same state (<paramref name="state"/>).</remarks>
    internal async Task<YearToDate> YearToDateAsync(Guid employeeId, DateOnly payDate, Guid excluding, CancellationToken ct, string? state = null)
    {
        return YearToDateOf((await store.ReadPaychecksAsync(PaycheckFilter.Year(payDate.Year, employeeId), ct)).Where(p => p.Id != excluding).ToList(), state);
    }

    /// <summary>What a set of paychecks (one employee's, one year's) comes to, for the caps and limits.</summary>
    internal static YearToDate YearToDateOf(IReadOnlyCollection<Paycheck> others, string? state)
    {
        var sameState = others.Where(p => p.WorkState == state).ToList();
        return new YearToDate(
            others.Sum(p => p.SocialSecurityWages), others.Sum(p => p.MedicareWages), others.Sum(p => p.FutaWages), others.Sum(p => p.GeorgiaSutaWages),
            others.Sum(p => p.Lines.Where(l => PayLineKinds.IsSupplemental(l.Kind)).Sum(l => l.Amount)), others.Sum(p => p.Amount(PayLineKind.FederalIncomeTax)),
            others.Sum(p => p.Lines.Where(l => PayLineKinds.IsElectiveDeferral(l.Kind)).Sum(l => l.Amount)),
            others.Sum(p => p.Lines.Where(l => PayLineKinds.IsHsa(l.Kind)).Sum(l => l.Amount)),
            sameState.Sum(p => p.StateUnemploymentWages), sameState.Sum(p => p.PaidLeaveWages), sameState.Sum(p => p.Amount(PayLineKind.StateIncomeTax)),
            others.Sum(p => p.Amount(PayLineKind.SocialSecurity) + p.UncollectedSocialSecurity));
    }

    internal Task FillAsync(Paycheck paycheck, Employee employee, PaycheckDraft draft, CancellationToken ct) => FillAsync(paycheck, employee, draft, null, ct);

    /// <param name="yearSoFar">The employee's year so far when the caller knows it (paychecks not saved yet, or only the earlier ones); null reads it.</param>
    internal async Task FillAsync(Paycheck paycheck, Employee employee, PaycheckDraft draft, YearToDate? yearSoFar, CancellationToken ct)
    {
        var (earnings, warnings, qualifiedOvertime, usualPay) = Earnings(employee, draft);
        var typed = new Dictionary<PayLineKind, decimal>(draft.Typed ?? new Dictionary<PayLineKind, decimal>());
        // A paycheck from before OpenBook withheld what its old service says: a tax left blank was none.
        if (draft.IsHistory)
        {
            foreach (var kind in Enum.GetValues<PayLineKind>().Where(PayLineKinds.IsEmployeeTax))
                typed.TryAdd(kind, 0m);
        }

        if (typed.Keys.Any(PayLineKinds.IsEarning))
            throw new DomainException("paycheck.typed_earning", "Earnings come from the hours and amounts, not typed over.");
        // State income tax other than Georgia's is owed in its state's payable (L10 P9), which only a calculated state has.
        if (employee.StateIncome is null && typed.GetValueOrDefault(PayLineKind.StateIncomeTax) != 0m)
            throw new DomainException("paycheck.state_tax",
                $"State income tax is kept for employees in {string.Join(" and ", PayrollStates.IncomeTax.Select(s => s.Name))}. For {PayrollStates.Name(employee.WorkState)}, record it outside payroll for now.");
        var setups = await store.ListBenefitsAsync(employee.Id, ct);
        var benefits = Benefits(setups, draft.PayDate, earnings, typed);
        var usual = setups.Where(b => b.Method == BenefitMethod.Amount && !b.IsEmployerContribution && b.RunsOn(draft.PayDate) && !typed.ContainsKey(b.Kind)).Sum(b => b.Value);
        if (usual > 0m && !draft.IsHistory && earnings.All(e => PayLineKinds.IsSupplemental(e.Kind)))
            warnings.Add($"This paycheck has only a bonus or commission, and takes the usual deductions of {usual:N2} as well. If the period's regular paycheck takes them, type 0 for them on this one.");
        if (!draft.IsHistory && draft.TimeOff is { Total: > 0m } off)
            warnings.AddRange(await TimeOffWarningsAsync(paycheck, employee, off, ct));
        var settings = await GetSettingsAsync(ct);
        paycheck.ForState(employee.WorkState);
        var ytd = yearSoFar ?? await YearToDateAsync(employee.Id, draft.PayDate, paycheck.Id, ct, employee.WorkState);
        var setup = (await store.ListStateSetupsAsync(ct)).FirstOrDefault(s => s.State == employee.WorkState);
        var state = employee.StateFor(setup);
        try
        {
            var result = PayCalculator.Calculate(new PayInput(employee.Frequency, draft.PayDate, [.. earnings.Select(e => (e.Kind, e.Amount))],
                employee.FederalOn(draft.PayDate), employee.Georgia, ytd, settings.SutaPercentFor(draft.PayDate.Year), benefits, employee.AgeAtEndOf(draft.PayDate.Year),
                benefits.Count > 0 && setups.Any(b => b.HsaFamily && b.RunsOn(draft.PayDate)), state, employee.StateIncome, settings.FutaExempt));
            if (!draft.IsHistory && draft.PayDate > employee.ExemptThrough)
                warnings.Add($"{employee.Name}'s exemption from federal income tax ended {employee.ExemptThrough:MMMM d, yyyy}, so tax is withheld as single with no adjustments. When you have a new W-4, type it on {employee.Name}'s page with the day you got it, and work this paycheck out again.");
            else if (!draft.IsHistory && employee is { HasW4: true, FederalExempt: true, W4ReceivedOn: null })
                warnings.Add($"{employee.Name}'s W-4 claims exemption but has no date. An exemption ends each February 15 unless a new W-4 comes: type the day you got it on {employee.Name}'s page.");
            // An unemployment rate for another year than the pay date's, while it still matters (wages under the wage base).
            if (result.Taxable.GeorgiaSuta > 0m && settings.SutaWarning(draft.PayDate.Year) is { } rateWarning)
                warnings.Add(rateWarning);
            if (result.Taxable.GeorgiaSuta > 0m && settings.SutaYear > draft.PayDate.Year)
                warnings.Add($"The Georgia unemployment rate in Payroll settings is for {settings.SutaYear}, and this paycheck is paid in {draft.PayDate.Year}. If your {draft.PayDate.Year} rate was different, type over this paycheck's Georgia unemployment.");
            if (result.Taxable.StateUnemployment > 0m && setup?.RateWarning(draft.PayDate.Year) is { } stateRateWarning)
                warnings.Add(stateRateWarning);
            if (warnings.Count > 0)
                result = result with { Warnings = [.. result.Warnings, .. warnings] };
            paycheck.Calculated(earnings, result, typed, JsonSerializer.Serialize(result.Steps), qualifiedOvertime, usualPay);
        }
        catch (DomainException ex) when (ex.Code == "payroll.no_federal_table" && draft.IsHistory)
        {
            // A paycheck from a year OpenBook has no tables for is typed whole; every wage is taken as taxable, less the deductions before tax.
            var gross = earnings.Sum(e => e.Amount);
            var tips = earnings.Where(e => PayLineKinds.IsTip(e.Kind)).Sum(e => e.Amount);
            var income = gross - benefits.Where(b => PayLineKinds.BeforeIncomeTax(b.Kind)).Sum(b => b.Amount);
            var fica = gross - benefits.Where(b => PayLineKinds.BeforeFica(b.Kind)).Sum(b => b.Amount);
            paycheck.Typed([.. earnings, .. typed.Where(t => !PayLineKinds.IsBenefit(t.Key)).Select(t => (t.Key, t.Value, (decimal?)null, (decimal?)null)),
                    .. benefits.Select(b => (b.Kind, b.Amount, (decimal?)null, (decimal?)null))],
                new TaxableWages(income, fica, fica, settings.FutaExempt ? 0m : fica, employee.WorksInGeorgia ? income : 0m, employee.WorksInGeorgia ? fica : 0m, Math.Min(tips, fica),
                    PayrollStates.Find(state?.Code)?.UnemploymentWages(gross, gross - fica) ?? 0m, state?.Code == PayrollStates.Washington ? fica - Math.Min(tips, fica) : 0m, employee.StateIncome is null ? 0m : income),
                qualifiedOvertime);
        }
    }

    /// <summary>
    /// The deductions and employer contributions running on the pay date, one line a kind, a typed amount replacing the
    /// usual one. Percents are of the pay without tips; a match follows the deferrals actually taken.
    /// </summary>
    internal static List<BenefitLine> Benefits(IReadOnlyList<EmployeeBenefit> setups, DateOnly payDate,
        IReadOnlyList<(PayLineKind Kind, decimal Amount, decimal? Hours, decimal? Rate)> earnings, IReadOnlyDictionary<PayLineKind, decimal> typed)
    {
        var pay = earnings.Where(e => !PayLineKinds.IsTip(e.Kind)).Sum(e => e.Amount);
        var running = setups.Where(b => b.RunsOn(payDate)).ToList();
        var lines = new List<BenefitLine>();
        decimal Line(PayLineKind kind, decimal deferrals)
        {
            var planned = running.Where(b => b.Kind == kind).Sum(b => b.AmountFor(pay, deferrals));
            var amount = typed.TryGetValue(kind, out var t) ? t : planned;
            if (amount != 0m || planned != 0m)
                lines.Add(new BenefitLine(kind, amount, planned));
            return amount;
        }

        var deferred = Enum.GetValues<PayLineKind>().Where(PayLineKinds.IsElectiveDeferral).Sum(k => Line(k, 0m));
        foreach (var kind in Enum.GetValues<PayLineKind>().Where(k => PayLineKinds.IsBenefit(k) && !PayLineKinds.IsElectiveDeferral(k)))
            Line(kind, deferred);
        return lines;
    }

    /// <summary>
    /// The paycheck's earnings from its hours and extra pay. Overtime is half again the FLSA regular rate: on a weekly
    /// check, the week's bonus and commission raise that rate (spread over every hour worked); on a check covering
    /// several workweeks that has to be worked out by week, so it's a warning.
    /// </summary>
    /// <remarks>
    /// Also gives the qualified overtime for W-2 box 12 TT: the premium the FLSA requires, half the regular rate for each
    /// overtime hour (with a weekly check's bonus and commission in that rate, whose overtime share is all premium).
    /// </remarks>
    /// <returns><c>Usual</c> holds what the hours at the rate, or the salary's share, come to, beside pay that was typed over.</returns>
    internal static (List<(PayLineKind Kind, decimal Amount, decimal? Hours, decimal? Rate)> Lines, List<string> Warnings, decimal QualifiedOvertime, Dictionary<PayLineKind, decimal> Usual) Earnings(
        Employee employee, PaycheckDraft draft)
    {
        var lines = new List<(PayLineKind, decimal, decimal?, decimal?)>();
        var usual = new Dictionary<PayLineKind, decimal>();
        var warnings = new List<string>();
        // One from before OpenBook may sum up a quarter or the year so far.
        var most = draft.IsHistory ? 5_000m : 400m;
        decimal Hours(decimal? hours, string what) =>
            hours is null ? 0m : hours >= 0m && hours <= most && decimal.Round(hours.Value, 2) == hours ? hours.Value
                : throw new DomainException("paycheck.hours", $"{what} are between 0 and {most:N0}, to two decimals.");
        static decimal Money2(decimal value, string what) =>
            value >= 0m && value <= Money.MaxAmount && decimal.Round(value, 2) == value ? value : throw new DomainException("paycheck.amount", $"{what}: enter zero or more, in cents.");
        var regularHours = Hours(draft.RegularHours, "Regular hours");
        var overtimeHours = Hours(draft.OvertimeHours, "Overtime hours");
        var bonus = Money2(draft.Bonus, "Bonus");
        var commission = Money2(draft.Commission, "Commission");
        var cashTips = Money2(draft.CashTips, "Cash tips");
        var chargedTips = Money2(draft.ChargedTips, "Card tips");
        var off = TimeOffHours.Of(kind => Hours(draft.TimeOff?.For(kind), $"{PayLineKinds.Label(PayLineKinds.For(kind))} hours"));
        var qualifiedOvertime = 0m;
        if (overtimeHours > 0m && employee.OvertimeExempt)
            throw new DomainException("paycheck.overtime_exempt", $"{employee.Name} is exempt from overtime, so this paycheck can't have overtime hours.");
        // The rate on the period's last day (a change of pay that starts inside the period isn't split).
        var rate = employee.HourlyRateOn(draft.PeriodEnd);
        if (employee.RateChangeInside(draft.PeriodStart, draft.PeriodEnd) is { } change)
            warnings.Add($"{employee.Name}'s pay changed on {change.EffectiveFrom:d}, inside this pay period: the new rate is used for all of it. If part of the period is at the old rate, type the {(employee.PayType == PayType.Hourly ? "regular pay" : "salary")} for it.");
        if (employee.PayType == PayType.Hourly)
        {
            var worked = Round(regularHours * rate);
            var regular = draft.RegularAmount is { } typed ? Money2(typed, "Regular pay") : worked;
            if (regular > 0m)
                lines.Add((PayLineKind.Regular, regular, regularHours > 0m ? regularHours : null, regular == worked ? rate : null));
            if (!draft.IsHistory)
                usual[PayLineKind.Regular] = worked;
            foreach (var kind in Enum.GetValues<TimeOffKind>().Where(k => off.For(k) > 0m))
                lines.Add((PayLineKinds.For(kind), Round(off.For(kind) * rate), off.For(kind), rate));
        }
        else
        {
            var share = draft.IsHistory ? employee.SalaryPerPeriodOn(draft.PeriodEnd) : UsualSalary(employee, draft.PeriodStart, draft.PeriodEnd);
            if (draft.SalaryAmount is null && !draft.IsHistory && share != employee.SalaryPerPeriodOn(draft.PeriodEnd))
                warnings.Add($"{employee.Name} wasn't employed for the whole pay period, by the dates on their page, so the salary is the part for the weekdays they were: {share:N2}.");
            var salary = draft.SalaryAmount is { } typed ? Money2(typed, "Salary") : share;
            // Time off is the part of the salary for those hours (40 a week), not pay on top of it.
            var left = salary;
            var hourly = employee.SalaryPerPeriodOn(draft.PeriodEnd) / TimeOffMath.StandardHours(employee.Frequency);
            var timeOff = new List<(PayLineKind, decimal, decimal?, decimal?)>();
            foreach (var kind in Enum.GetValues<TimeOffKind>().Where(k => off.For(k) > 0m))
            {
                var part = Math.Min(left, Round(off.For(kind) * hourly));
                left -= part;
                if (part == 0m)
                    throw new DomainException("time_off.no_salary", $"{off.Total:0.##} hours of time off are more than this paycheck's salary pays for. Check the hours, or the salary.");
                timeOff.Add((PayLineKinds.For(kind), part, off.For(kind), null));
                if (!draft.IsHistory && salary == share)
                    usual[PayLineKinds.For(kind)] = part;
            }

            if (!draft.IsHistory)
                usual[PayLineKind.Salary] = share - (salary - left);
            if (left > 0m)
                lines.Add((PayLineKind.Salary, left, regularHours > 0m ? regularHours : null, null));
            lines.AddRange(timeOff);
        }

        if (draft.OvertimeAmount is { } typedOvertime && Money2(typedOvertime, "Overtime pay") > 0m && employee.OvertimeExempt)
            throw new DomainException("paycheck.overtime_exempt", $"{employee.Name} is exempt from overtime, so this paycheck can't have overtime pay.");
        if (overtimeHours > 0m || draft.OvertimeAmount > 0m)
        {
            var overtimeRate = rate * 1.5m;
            var amount = overtimeHours * overtimeRate;
            var premium = overtimeHours * rate * 0.5m;
            if (bonus + commission > 0m)
            {
                if (employee.Frequency == PayFrequency.Weekly && regularHours + overtimeHours > 0m)
                {
                    // A salary pays for 40 hours, so with no regular hours given the bonus is spread over those and the overtime (29 CFR 778.209).
                    var straightHours = employee.PayType == PayType.Salary && regularHours == 0m ? 40m : regularHours;
                    var extra = overtimeHours * 0.5m * (bonus + commission) / (straightHours + overtimeHours);
                    amount += extra;
                    premium += extra;
                }
                else if (draft.OvertimeAmount is null)
                    warnings.Add("A bonus or commission on a paycheck covering more than one workweek raises the overtime rate for the weeks it was earned in. Work out each week's overtime and type the overtime pay if it differs.");
            }

            var workedOvertime = Round(amount);
            if (!draft.IsHistory)
                usual[PayLineKind.Overtime] = workedOvertime;
            if (draft.OvertimeAmount is { } typed && typed != workedOvertime)
            {
                // Typed overtime is time and a half of whatever rate it was worked out at: a third of it is the premium.
                if (typed > 0m)
                    lines.Add((PayLineKind.Overtime, typed, overtimeHours > 0m ? overtimeHours : null, null));
                qualifiedOvertime = Round(typed / 3m);
            }
            else
            {
                lines.Add((PayLineKind.Overtime, workedOvertime, overtimeHours, decimal.Round(overtimeRate, 4)));
                qualifiedOvertime = Math.Min(Round(premium), workedOvertime);
            }
        }

        if (bonus > 0m)
            lines.Add((PayLineKind.Bonus, bonus, null, null));
        if (commission > 0m)
            lines.Add((PayLineKind.Commission, commission, null, null));
        if (cashTips > 0m)
            lines.Add((PayLineKind.CashTips, cashTips, null, null));
        if (chargedTips > 0m)
            lines.Add((PayLineKind.ChargedTips, chargedTips, null, null));
        if (lines.Count == 0)
            throw new DomainException("paycheck.nothing", "Enter the hours worked or the pay for this paycheck.");
        return (lines, warnings, qualifiedOvertime, usual);
    }

    /// <summary>A salary's share for a pay period, in part for someone who started or left in it; the whole share when the dates on their page miss the period altogether.</summary>
    public static decimal UsualSalary(Employee employee, DateOnly start, DateOnly end)
    {
        ArgumentNullException.ThrowIfNull(employee);
        return employee.SalaryFor(start, end) is var part && part > 0m ? part : employee.SalaryPerPeriodOn(end);
    }

    /// <summary>Where a paycheck's net pay is credited: Net Pay Clearing until its direct deposit file is made, else the bank.</summary>
    internal static Guid NetPayAccount(PayPlan plan, PayrollSettings settings, Guid bankAccountId) =>
        plan.PaidBy == PaidBy.DirectDeposit
            ? settings.NetPayClearingAccountId ?? throw new InvalidOperationException("Net Pay Clearing wasn't made before the paycheck was approved.")
            : bankAccountId;

    /// <summary>Debits for the wages and the employer's taxes; credits for each tax owed and the net pay (out of the bank, or to Net Pay Clearing).</summary>
    /// <param name="states">The company's state setups, with the accounts a state with no income tax's taxes are owed in (L10 P7).</param>
    internal static List<JournalLineDraft> Postings(Paycheck p, PayrollSettings s, Guid bankAccountId, Guid? classId, IReadOnlyCollection<StatePayrollSetup>? states = null)
    {
        var lines = new List<JournalLineDraft>();
        void Dr(Guid? account, decimal amount, string memo)
        {
            if (amount != 0m)
                lines.Add(JournalLineDraft.Dr(account!.Value, amount, memo, classId));
        }

        void Cr(Guid? account, decimal amount, string memo)
        {
            if (amount != 0m)
                lines.Add(JournalLineDraft.Cr(account!.Value, amount, memo));
        }

        // Cash tips are wages for the taxes, but the business never paid them; card tips come out of what it holds for the staff.
        Dr(s.WagesAccountId, p.Gross - p.Tips, "Gross pay");
        Dr(s.AccountFor(BenefitAccount.TipsOwed), p.Amount(PayLineKind.ChargedTips), "Card tips paid out");
        Dr(s.EmployerTaxesAccountId, p.EmployerTaxes, "Employer payroll taxes");
        Dr(s.AccountFor(BenefitAccount.BenefitsExpense), p.EmployerContributions, "Employer contributions to benefits");
        Cr(s.FederalWithholdingAccountId, p.Amount(PayLineKind.FederalIncomeTax), "Federal income tax withheld");
        Cr(s.FicaAccountId, p.Amount(PayLineKind.SocialSecurity) + p.Amount(PayLineKind.Medicare) + p.Amount(PayLineKind.AdditionalMedicare)
            + p.Amount(PayLineKind.EmployerSocialSecurity) + p.Amount(PayLineKind.EmployerMedicare), "Social Security and Medicare");
        Cr(s.FutaAccountId, p.Amount(PayLineKind.Futa), "FUTA");
        Cr(s.GeorgiaWithholdingAccountId, p.Amount(PayLineKind.GeorgiaIncomeTax), "Georgia income tax withheld");
        Cr(s.GeorgiaSutaAccountId, p.Amount(PayLineKind.GeorgiaSuta) + p.Amount(PayLineKind.GeorgiaSutaAssessment), "Georgia unemployment");
        var state = states?.FirstOrDefault(x => x.State == p.WorkState);
        Cr(state?.WithholdingAccountId, p.Amount(PayLineKind.StateIncomeTax), $"{PayrollStates.Name(p.WorkState ?? "")} income tax withheld");
        Cr(state?.UnemploymentAccountId, p.Amount(PayLineKind.StateUnemployment) + p.Amount(PayLineKind.StateUnemploymentAssessment)
            + p.Amount(PayLineKind.StateUnemploymentEmployee), $"{PayrollStates.Name(p.WorkState ?? "")} unemployment");
        Cr(state?.PaidLeaveAccountId, p.Amount(PayLineKind.WaPaidLeave) + p.Amount(PayLineKind.WaPaidLeaveEmployer), "Washington paid family and medical leave");
        Cr(state?.CaresAccountId, p.Amount(PayLineKind.WaCares), "WA Cares Fund");
        foreach (var group in p.Lines.Where(l => PayLineKinds.IsBenefit(l.Kind)).GroupBy(l => BenefitAccounts.PayableFor(l.Kind)).OrderBy(g => g.Key))
            Cr(s.AccountFor(group.Key), group.Sum(l => l.Amount), BenefitMemo(group.Key));
        Cr(bankAccountId, p.Net, bankAccountId == s.NetPayClearingAccountId ? "Net pay by direct deposit" : "Net pay");
        return lines;
    }

    private static string BenefitMemo(BenefitAccount account) => account switch
    {
        BenefitAccount.RetirementPayable => "Retirement plan contributions",
        BenefitAccount.HealthPayable => "Health premiums",
        BenefitAccount.HsaPayable => "HSA contributions",
        BenefitAccount.GarnishmentsPayable => "Garnishments withheld",
        _ => "Other deductions",
    };

    /// <summary>The accounts deductions, employer contributions and card tips post to: names, type, the names taken as already being one, and a description.</summary>
    internal static readonly IReadOnlyDictionary<BenefitAccount, (string Name, AccountType Type, string[] Also, string Description)> BenefitAccountNames =
        new Dictionary<BenefitAccount, (string, AccountType, string[], string)>
        {
            [BenefitAccount.BenefitsExpense] = ("Employee Benefits", AccountType.Expense, ["Employee Benefit Programs", "Employee Benefits Expense"],
                "The employer's own contributions to employees' retirement plans, HSAs and health premiums."),
            [BenefitAccount.RetirementPayable] = ("Retirement Plan Payable", AccountType.OtherCurrentLiability, ["401(k) Payable", "401k Payable"],
                "401(k) and 403(b) deferrals withheld and the employer's contributions, owed to the plan."),
            [BenefitAccount.HealthPayable] = ("Health Insurance Payable", AccountType.OtherCurrentLiability, ["Health Insurance Premiums Payable"],
                "Health premiums withheld and the employer's share, owed to the insurer."),
            [BenefitAccount.HsaPayable] = ("HSA Contributions Payable", AccountType.OtherCurrentLiability, ["HSA Payable"],
                "HSA contributions withheld and the employer's, owed to the HSA trustee."),
            [BenefitAccount.GarnishmentsPayable] = ("Garnishments Payable", AccountType.OtherCurrentLiability, ["Garnishment Payable", "Wage Garnishments Payable"],
                "Amounts withheld under garnishment orders, owed to whoever each order names."),
            [BenefitAccount.OtherDeductionsPayable] = ("Other Payroll Deductions Payable", AccountType.OtherCurrentLiability, ["Payroll Deductions Payable"],
                "Other deductions withheld from pay, owed to whoever they're for."),
            [BenefitAccount.TipsOwed] = ("Tips Owed to Employees", AccountType.OtherCurrentLiability, ["Tips Payable", "Tips Owed"],
                "Tips customers added to card payments, owed to the staff until paid on a paycheck."),
        };

    /// <summary>
    /// Finds or makes the accounts these paychecks' deductions, contributions and card tips post to, and remembers them,
    /// before any transaction as for the other accounts. Only the ones they need are made.
    /// </summary>
    internal async Task<PayrollSettings> EnsureBenefitAccountsAsync(IEnumerable<Paycheck> paychecks, CancellationToken ct)
    {
        var all = paychecks.ToList();
        var settings = await EnsureAccountsAsync(ct, georgia: all.Any(p => p.Amount(PayLineKind.GeorgiaIncomeTax) + p.Amount(PayLineKind.GeorgiaSuta) + p.Amount(PayLineKind.GeorgiaSutaAssessment) != 0m));
        var needed = new HashSet<BenefitAccount>();
        foreach (var p in all)
        {
            foreach (var line in p.Lines.Where(l => l.Amount != 0m && (PayLineKinds.IsBenefit(l.Kind) || l.Kind == PayLineKind.ChargedTips)))
            {
                needed.Add(BenefitAccounts.PayableFor(line.Kind));
                if (PayLineKinds.IsEmployerContribution(line.Kind))
                    needed.Add(BenefitAccount.BenefitsExpense);
            }
        }

        var chart = await accounts.GetChartAsync(ct);
        var made = new List<string>();
        foreach (var which in needed.Order())
        {
            if (settings.AccountFor(which) is { } id && chart.Find(id) is { IsActive: true })
                continue;
            var (name, type, also, description) = BenefitAccountNames[which];
            var found = chart.Ordered(includeInactive: false).Select(x => x.Account)
                .FirstOrDefault(a => a.Type == type && (string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase) || also.Contains(a.Name, StringComparer.OrdinalIgnoreCase)))
                ?? await accounts.CreateUsualAsync(new CreateAccountCommand(name, type, Description: description), ct);
            settings.SetAccount(which, found.Id);
            made.Add(found.Name);
            chart = await accounts.GetChartAsync(ct);
        }

        if (made.Count > 0)
        {
            store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, SettingsEntity, settings.Id, null, JsonSerializer.Serialize(new { Accounts = made })));
            await store.SaveChangesAsync(ct);
        }

        return settings;
    }

    /// <summary>
    /// The company's setups for the states with no income tax, each with the payables these paychecks' state taxes are
    /// owed in found or made and remembered (L10 P7): "Texas Unemployment Payable", and in Washington "Washington Paid
    /// Leave Payable" and "WA Cares Payable". Runs before any transaction, as for the other accounts; a setup the
    /// company hasn't saved yet is made with the state's usual figures.
    /// </summary>
    internal async Task<IReadOnlyList<StatePayrollSetup>> EnsureStateAccountsAsync(IEnumerable<Paycheck> paychecks, CancellationToken ct)
    {
        var setups = (await store.ListStateSetupsAsync(ct)).ToList();
        var needed = new List<(string State, string Which)>();
        foreach (var p in paychecks.Where(p => PayrollStates.Find(p.WorkState) is not null))
        {
            if (p.Amount(PayLineKind.StateUnemployment) + p.Amount(PayLineKind.StateUnemploymentAssessment) + p.Amount(PayLineKind.StateUnemploymentEmployee) != 0m)
                needed.Add((p.WorkState!, "unemployment"));
            if (p.Amount(PayLineKind.WaPaidLeave) + p.Amount(PayLineKind.WaPaidLeaveEmployer) != 0m)
                needed.Add((p.WorkState!, "paid leave"));
            if (p.Amount(PayLineKind.WaCares) != 0m)
                needed.Add((p.WorkState!, "cares"));
            if (p.Amount(PayLineKind.StateIncomeTax) != 0m)
                needed.Add((p.WorkState!, "withholding"));
        }

        if (needed.Count == 0)
            return setups;
        var chart = await accounts.GetChartAsync(ct);
        var made = new List<string>();
        foreach (var (code, which) in needed.Distinct().OrderBy(n => n.State).ThenBy(n => n.Which))
        {
            var setup = setups.FirstOrDefault(x => x.State == code);
            if (setup is null)
            {
                setup = StatePayrollSetup.Create(code);
                store.Add(setup);
                setups.Add(setup);
            }

            var current = which switch
            {
                "unemployment" => setup.UnemploymentAccountId,
                "paid leave" => setup.PaidLeaveAccountId,
                "withholding" => setup.WithholdingAccountId,
                _ => setup.CaresAccountId,
            };
            if (current is { } id && chart.Find(id) is { IsActive: true })
                continue;
            var stateName = PayrollStates.Name(code);
            var (name, description) = which switch
            {
                "unemployment" => ($"{stateName} Unemployment Payable", $"{stateName} unemployment tax, any assessment and employees' share, owed to the state with its quarterly report."),
                "withholding" => ($"{stateName} Withholding Payable",
                    $"{stateName} income tax withheld from employees, owed to the {PayrollStates.FindIncomeTax(code)?.Revenue ?? "state"} with its withholding returns."),
                "paid leave" => ("Washington Paid Leave Payable", "Washington Paid Family and Medical Leave premiums withheld and the employer's share, owed to ESD with the quarterly report."),
                _ => ("WA Cares Payable", "WA Cares Fund premiums withheld from employees, owed to ESD each quarter."),
            };
            var found = chart.Ordered(includeInactive: false).Select(x => x.Account)
                .FirstOrDefault(a => a.Type == AccountType.OtherCurrentLiability && string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase))
                ?? await accounts.CreateUsualAsync(new CreateAccountCommand(name, AccountType.OtherCurrentLiability, Description: description), ct);
            if (which == "withholding")
                setup.SetWithholdingAccount(found.Id);
            else
                setup.SetAccounts(which == "unemployment" ? found.Id : null, which == "paid leave" ? found.Id : null, which == "cares" ? found.Id : null);
            made.Add(found.Name);
            chart = await accounts.GetChartAsync(ct);
        }

        if (made.Count > 0)
        {
            var settings = await store.GetSettingsAsync(ct);
            store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, SettingsEntity, settings?.Id ?? Guid.Empty, null, JsonSerializer.Serialize(new { Accounts = made })));
        }

        await store.SaveChangesAsync(ct);
        return setups;
    }

    /// <summary>
    /// Saves the company's figures for a state with no income tax (L10 P7): its unemployment rate and the year it's for
    /// (null for the state's new employer rate), the assessment (null for the state's usual one), the account number,
    /// and for Washington whether it has 50 or more employees there.
    /// </summary>
    /// <param name="withholding">For a state with income tax (L10 P9): how often its withholding is paid and the company's withholding account number; null leaves them.</param>
    public async Task<StatePayrollSetup> SetStateAsync(string state, decimal? ratePercent, int? rateYear, decimal? assessmentPercent, string? accountNumber, bool largeEmployer,
        (StatePayer Payer, string? Number)? withholding = null, CancellationToken ct = default)
    {
        await EnsureOnAsync(ct);
        var code = (state ?? "").Trim().ToUpperInvariant();
        var setup = (await store.ListStateSetupsAsync(ct)).FirstOrDefault(x => x.State == code);
        string? before = null;
        if (setup is null)
        {
            setup = StatePayrollSetup.Create(code);
            store.Add(setup);
        }
        else
            before = Snapshot(setup);

        setup.Set(ratePercent, rateYear, assessmentPercent, accountNumber, largeEmployer);
        if (withholding is { } w)
            setup.SetWithholding(w.Payer, w.Number);
        var after = Snapshot(setup);
        if (after != before)
            store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, before is null ? AuditAction.Created : AuditAction.Updated, SettingsEntity, setup.Id, before, after));
        await store.SaveChangesAsync(ct);
        return setup;
    }

    public async Task<IReadOnlyList<StatePayrollSetup>> ListStateSetupsAsync(CancellationToken ct = default) => await store.ListStateSetupsAsync(ct);

    private static string Snapshot(StatePayrollSetup s) => JsonSerializer.Serialize(new
    {
        s.State,
        s.RatePercent,
        s.RateYear,
        s.AssessmentPercent,
        s.AccountNumber,
        s.LargeEmployer,
        WithholdingPayer = PayrollStates.FindIncomeTax(s.State) is null ? null : s.WithholdingPayer.ToString(),
        s.WithholdingNumber,
    });

    /// <summary>
    /// Finds or makes payroll's accounts and remembers them; each one made saves at once, so this runs before any
    /// transaction. Only one that's gone or was made inactive is looked for again: the others hold what's owed, whatever they're called now.
    /// </summary>
    /// <param name="georgia">Whether this work posts to Georgia's two payables. When it doesn't, they may have been put away.</param>
    internal async Task<PayrollSettings> EnsureAccountsAsync(CancellationToken ct, bool georgia = false)
    {
        var settings = await store.GetSettingsAsync(ct);
        var chart = await accounts.GetChartAsync(ct);
        var ids = new[] { settings?.WagesAccountId, settings?.EmployerTaxesAccountId, settings?.FederalWithholdingAccountId, settings?.FicaAccountId,
            settings?.FutaAccountId, settings?.GeorgiaWithholdingAccountId, settings?.GeorgiaSutaAccountId };
        var made = new List<string>();
        for (var i = 0; i < ids.Length; i++)
        {
            if (ids[i] is { } held && chart.Find(held) is { } account && (account.IsActive || !georgia && i >= FirstGeorgiaAccount))
                continue;
            var (name, type, also, description) = AccountNames[i];
            var found = chart.Ordered(includeInactive: false).Select(x => x.Account)
                .FirstOrDefault(a => a.Type == type && (string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase) || also.Contains(a.Name, StringComparer.OrdinalIgnoreCase)))
                ?? await accounts.CreateUsualAsync(new CreateAccountCommand(name, type, Description: description), ct);
            ids[i] = found.Id;
            made.Add(found.Name);
            chart = await accounts.GetChartAsync(ct);
        }

        if (settings is not null && made.Count == 0)
            return settings;
        if (settings is null)
        {
            settings = PayrollSettings.Create();
            store.Add(settings);
        }

        settings.SetAccounts(ids[0]!.Value, ids[1]!.Value, ids[2]!.Value, ids[3]!.Value, ids[4]!.Value, ids[5]!.Value, ids[6]!.Value);
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, SettingsEntity, settings.Id, null,
            JsonSerializer.Serialize(new { Accounts = made })));
        await store.SaveChangesAsync(ct);
        return settings;
    }

    /// <summary>The name payroll gives the account direct deposit's net pay waits in until its bank file is made.</summary>
    public const string NetPayClearingName = "Net Pay Clearing";

    /// <summary>Finds or makes Net Pay Clearing (an other current liability) and remembers it, before any transaction, as for the other accounts.</summary>
    internal async Task<PayrollSettings> EnsureClearingAccountAsync(CancellationToken ct)
    {
        var settings = await EnsureAccountsAsync(ct);
        var chart = await accounts.GetChartAsync(ct);
        if (settings.NetPayClearingAccountId is { } id && chart.Find(id) is { IsActive: true })
            return settings;
        var found = chart.Ordered(includeInactive: false).Select(x => x.Account)
            .FirstOrDefault(a => a.Type == AccountType.OtherCurrentLiability && string.Equals(a.Name, NetPayClearingName, StringComparison.OrdinalIgnoreCase))
            ?? await accounts.CreateUsualAsync(new CreateAccountCommand(NetPayClearingName, AccountType.OtherCurrentLiability,
                Description: "Net pay approved for direct deposit, until its bank file is made. It goes back to zero as files are made."), ct);
        settings.SetNetPayClearing(found.Id);
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, SettingsEntity, settings.Id, null,
            JsonSerializer.Serialize(new { NetPayClearing = found.Name })));
        await store.SaveChangesAsync(ct);
        return settings;
    }

    internal async Task EnsureOnAsync(CancellationToken ct)
    {
        if (!await IsOnAsync(ct))
            throw new DomainException("payroll.off", "Payroll is turned off. Turn it on from Payroll in the menu first.");
    }

    private static decimal Round(decimal amount) => decimal.Round(amount, 2, MidpointRounding.AwayFromZero);

    /// <summary>
    /// Pay, schedule and tax setup: never the Social Security number, the address, the date of birth or the note, which
    /// stay out of the audit log and webhooks. A change to one of those is recorded by its name alone (<paramref name="privateChanges"/>).
    /// </summary>
    internal static string Snapshot(Employee e, IReadOnlyCollection<string>? privateChanges = null) => JsonSerializer.Serialize(new
    {
        e.Name,
        e.HireDate,
        e.EndDate,
        e.WorkState,
        e.JobTitle,
        e.CaresExempt,
        PayType = e.PayType.ToString(),
        e.Rate,
        RateChanges = e.RateChanges.Count == 0 ? null : e.RateChanges.Select(c => $"{c.EffectiveFrom:yyyy-MM-dd}: {c.PreviousRate:0.####} to {c.NewRate:0.####}").ToList(),
        Frequency = e.Frequency.ToString(),
        e.OvertimeExempt,
        // As text, so 40 typed and 40.00 read back from the database are the same.
        DefaultHours = e.DefaultHours?.ToString("0.##", CultureInfo.InvariantCulture),
        e.ClassId,
        e.WorkerId,
        e.Email,
        SsnOnFile = e.ProtectedSsn is not null,
        e.NewHireReportedOn,
        W4 = e.HasW4 ? $"{e.W4Version} {e.FederalStatus}{(e.W4Step2 ? " step 2" : "")}{Of("step 3", e.W4Step3Credits)}{Of("step 4(a)", e.W4Step4aOtherIncome)}"
            + $"{Of("step 4(b)", e.W4Step4bDeductions)}{Of("extra", e.W4ExtraPerPeriod)}{Of("allowances", e.W4Allowances)}{(e.FederalExempt ? " exempt" : "")}{Received(e.W4ReceivedOn)}" : null,
        G4 = e.HasG4 ? $"{e.GeorgiaStatus} {e.GeorgiaDependentAllowances}+{e.GeorgiaAdditionalAllowances}{Of("extra", e.GeorgiaExtraPerPeriod)}{(e.GeorgiaExempt ? " exempt" : "")}{Received(e.G4ReceivedOn)}" : null,
        StateW4 = e.HasStateW4 ? $"{e.StateW4Status} {e.StateW4Allowances}{(e.StateW4OtherAllowances > 0 ? $" + {e.StateW4OtherAllowances}" : "")}{(e.StateW4Percent is { } sp ? $" {sp}%" : "")}{Of("extra", e.StateW4ExtraPerPeriod)}{(e.StateW4Exempt ? " exempt" : "")}{Received(e.StateW4ReceivedOn)}" : null,
        PrivateDetailsChanged = privateChanges is { Count: > 0 } ? privateChanges : null,
    });

    private static string Of(string what, decimal amount) => amount == 0m ? "" : FormattableString.Invariant($", {what} {amount:0.##}");

    private static string Received(DateOnly? on) => on is { } day ? FormattableString.Invariant($", received {day:yyyy-MM-dd}") : "";

    internal static string Snapshot(Paycheck p, string employee) => JsonSerializer.Serialize(new
    {
        Employee = employee,
        p.Number,
        p.PayDate,
        p.PeriodStart,
        p.PeriodEnd,
        Status = p.Status.ToString(),
        p.IsHistory,
        p.Gross,
        p.Net,
        Lines = p.Lines.Select(l => $"{l.Kind}: {l.Amount:0.00}{(l.Overridden ? $" (calculated {l.Calculated:0.00})" : "")}").ToList(),
        p.CheckNumber,
        PaidBy = p.Status == PaycheckStatus.Approved ? p.PaidBy.ToString() : null,
        p.CheckThisTime,
        Deposits = p.Deposits.Select(d => $"•••• {d.Last4}: {d.Amount:0.00}").ToList(),
        p.AchBatchId,
        p.JournalEntryId,
        p.PayRunId,
        TimeSheets = p.FromTimeSheets ? p.TimeSheets.Count : (int?)null,
        p.PrintedAt,
        p.VoidReason,
    });
}
