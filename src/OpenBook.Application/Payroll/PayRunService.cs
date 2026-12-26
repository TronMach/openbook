using System.Globalization;
using System.Text.Json;
using OpenBook.Application.Accounts;
using OpenBook.Application.Companies;
using OpenBook.Application.Ledger;
using OpenBook.Application.Projects;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Ledger;
using OpenBook.Domain.Payroll;
using OpenBook.Domain.Projects;

namespace OpenBook.Application.Payroll;

/// <summary>A pay run with its paychecks (discarded drafts left out).</summary>
public sealed record PayRunView(PayRun Run, IReadOnlyList<PaycheckView> Paychecks)
{
    private IEnumerable<Paycheck> Standing => Paychecks.Select(p => p.Paycheck).Where(p => p.Status != PaycheckStatus.Voided);

    public decimal Gross => Standing.Sum(p => p.Gross);

    public decimal EmployeeTaxes => Standing.Sum(p => p.EmployeeTaxes);

    public decimal EmployerTaxes => Standing.Sum(p => p.EmployerTaxes);

    public decimal Net => Standing.Sum(p => p.Net);

    /// <summary>What the run costs the business: gross pay and the employer's taxes.</summary>
    public decimal Cost => Gross + EmployerTaxes;

    public IReadOnlyList<string> Notes => Run.Notes?.Split('\n') ?? [];
}

/// <summary>What a pay run is started with.</summary>
public sealed record PayRunCommand(PayFrequency Frequency, DateOnly PeriodStart, DateOnly PeriodEnd, DateOnly PayDate, string? Memo = null);

/// <summary>An employee's hours for a pay period from their approved time sheets.</summary>
/// <param name="Sheets">The approved time sheets the period's hours came from.</param>
/// <param name="Notes">Weeks with time that isn't approved, so isn't counted.</param>
/// <param name="Late">Days before the period whose time was approved after their own period was paid: their hours are in these.</param>
public sealed record TimeSheetHours(decimal Regular, decimal Overtime, IReadOnlyList<Guid> Sheets, IReadOnlyList<string> Notes, IReadOnlyList<DateOnly> Late);

/// <summary>
/// Pay runs (L10 P3): everyone on a pay schedule paid for one period at once. Starting a run works out a draft paycheck
/// for each employee paid on that schedule and employed in the period: a salary's share for the period (part of it for
/// someone hired or leaving in it), or the hours of their approved time sheets, regular and overtime over 40 in each FLSA
/// workweek, or the usual hours when the employee isn't linked to Time. Each paycheck's own page changes its hours and
/// adds one-off pay; <b>Approve all</b> numbers and posts every paycheck in one save and locks the time sheets that fed them,
/// like billed time. Nothing is paid or sent: checks are printed, and pay stubs emailed, only when someone asks. One
/// person's problem never stops the others: whoever can't be on the run is left off it with a note saying why.
/// </summary>
public sealed class PayRunService(
    IPayrollStore store, IProjectStore projects, PayrollService payroll, AccountService accounts, PostingEngine engine, ILedgerStore ledger,
    IUnitOfWork unitOfWork, IClock clock, ICurrentUser user)
{
    public const string EntityType = "pay_run";

    public async Task<IReadOnlyList<PayRunView>> ListAsync(CancellationToken ct = default)
    {
        var runs = await store.ListRunsAsync(ct);
        var checks = (await payroll.ListPaychecksAsync(null, ct)).Where(p => p.Paycheck.PayRunId is not null).ToLookup(p => p.Paycheck.PayRunId!.Value);
        return [.. runs.Where(r => r.Status != PayRunStatus.Discarded).Select(r => new PayRunView(r, Ordered(checks[r.Id])))];
    }

    /// <summary>The runs waiting to be approved, with their paychecks still to approve.</summary>
    public async Task<IReadOnlyList<PayRunView>> ListDraftsAsync(CancellationToken ct = default)
    {
        var runs = (await store.ListRunsAsync(ct)).Where(r => r.Status == PayRunStatus.Draft).ToList();
        if (runs.Count == 0)
            return [];
        var checks = (await payroll.ListDraftsAsync(ct)).Where(p => p.Paycheck.PayRunId is not null).ToLookup(p => p.Paycheck.PayRunId!.Value);
        return [.. runs.Select(r => new PayRunView(r, Ordered(checks[r.Id])))];
    }

    public async Task<PayRunView?> GetAsync(Guid id, CancellationToken ct = default)
    {
        if (await store.GetRunAsync(id, ct) is not { } run)
            return null;
        var names = (await store.ListEmployeesAsync(ct)).ToDictionary(e => e.Id, e => e.SortName);
        var checks = (await store.ListRunPaychecksAsync(id, ct)).Select(p => new PaycheckView(p, Name(names, p.EmployeeId)));
        return new PayRunView(run, Ordered(checks));
    }

    /// <summary>
    /// The next period for a schedule: after its last run, else after the last payday brought in from before OpenBook, else
    /// the one holding today. It's paid as many days after the period's end as that last one was (on its last day the first time).
    /// </summary>
    public async Task<(DateOnly Start, DateOnly End, DateOnly PayDate)> SuggestAsync(PayFrequency frequency, CancellationToken ct = default)
    {
        var last = (await store.ListRunsAsync(ct)).Where(r => r.Frequency == frequency && r.Status != PayRunStatus.Discarded).MaxBy(r => r.PeriodEnd) is { } run
            ? (run.PeriodEnd, run.PayDate) : await LastBeforeOpenBookAsync(frequency, ct);
        if (last is not { } paid)
        {
            var (first, to) = PayPeriods.Holding(frequency, CompanyTime.TodayAt(clock.UtcNow, CompanyTime.Zone));
            return (first, to, to);
        }

        var (start, end) = PayPeriods.After(frequency, paid.PeriodEnd);
        return (start, end, end.AddDays(Math.Max(0, paid.PayDate.DayNumber - paid.PeriodEnd.DayNumber)));
    }

    /// <summary>The last pay period from before OpenBook on this schedule, when its paychecks cover one period and not a quarter or the year so far.</summary>
    private async Task<(DateOnly PeriodEnd, DateOnly PayDate)?> LastBeforeOpenBookAsync(PayFrequency frequency, CancellationToken ct)
    {
        var today = CompanyTime.TodayAt(clock.UtcNow, CompanyTime.Zone);
        var staff = (await store.ListEmployeesAsync(ct)).Where(e => e.Frequency == frequency).Select(e => e.Id).ToHashSet();
        var last = (await store.ReadPaychecksAsync(new PaycheckFilter(Status: PaycheckStatus.Approved, PaidFrom: today.AddDays(-62), PaidTo: today.AddDays(31)), ct))
            .Where(p => p.IsHistory && staff.Contains(p.EmployeeId) && PayCompare.IsOnePeriod(frequency, p.PeriodStart, p.PeriodEnd)).MaxBy(p => p.PeriodEnd);
        return last is null ? null : (last.PeriodEnd, last.PayDate);
    }

    /// <summary>What to notice about a pay date before anything is approved: a day the banks are closed, or another year than the period's.</summary>
    public static IReadOnlyList<string> PayDateNotes(DateOnly periodEnd, DateOnly payDate)
    {
        var notes = new List<string>();
        var day = payDate.ToString("D", CultureInfo.CurrentCulture);
        if (payDate.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            notes.Add($"The pay date, {day}, is on a weekend.");
        else if (!DirectDeposits.IsBankingDay(payDate))
            notes.Add($"The pay date, {day}, is a bank holiday.");
        if (payDate.Year != periodEnd.Year)
            notes.Add($"The pay period ends in {periodEnd.Year} and is paid in {payDate.Year}. The pay date decides the tax year, so this pay goes on {payDate.Year}'s W-2s, returns and limits.");
        return notes;
    }

    /// <summary>The schedules employees are paid on, with how many active employees each has.</summary>
    public async Task<IReadOnlyList<(PayFrequency Frequency, int Employees)>> SchedulesAsync(CancellationToken ct = default) =>
        [.. (await store.ListEmployeesAsync(ct)).Where(e => e.IsActive).GroupBy(e => e.Frequency).OrderByDescending(g => (int)g.Key).Select(g => (g.Key, g.Count()))];

    /// <summary>Starts a run and works out a draft paycheck for everyone on the schedule employed in the period.</summary>
    public async Task<PayRun> StartAsync(PayRunCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        await payroll.EnsureOnAsync(ct);
        var run = PayRun.Create(command.Frequency, command.PeriodStart, command.PeriodEnd, command.PayDate, command.Memo, clock.UtcNow, user.Actor);
        // In a turn, so two people starting the same run at the same moment make one: the second finds the first's waiting.
        await using var turn = await unitOfWork.BeginTurnAsync(ct);
        if ((await store.ListRunsAsync(ct)).FirstOrDefault(r => r.Status == PayRunStatus.Draft && r.Frequency == run.Frequency
                && r.PeriodStart <= run.PeriodEnd && r.PeriodEnd >= run.PeriodStart) is { } waiting)
            throw new DomainException("payrun.waiting", $"A pay run for {waiting.PeriodStart:MMM d} to {waiting.PeriodEnd:MMM d, yyyy} is waiting to be approved. Finish or discard it first.");
        store.Add(run);
        store.Add(Audit(AuditAction.Created, run, null));
        await FillAsync(run, [], ct);
        await store.SaveChangesAsync(ct);
        await turn.CommitAsync(ct);
        return run;
    }

    /// <summary>
    /// Works the run out again: hours from the time sheets as they are now (where they came from them), the year so far as
    /// it is now, and anyone on the schedule now eligible who isn't on it yet. Typed hours, one-off pay and typed taxes stay.
    /// Whoever <see cref="ApproveAllAsync"/> would refuse is taken off with a note, so it can be approved afterwards.
    /// </summary>
    public async Task<PayRun> RefreshAsync(Guid id, CancellationToken ct = default)
    {
        await payroll.EnsureOnAsync(ct);
        var run = await store.GetRunAsync(id, ct) ?? throw new EntityNotFoundException(EntityType, id);
        run.EnsureDraft();
        var drafts = (await store.ListRunPaychecksAsync(id, ct)).Where(p => p.Status == PaycheckStatus.Draft).ToList();
        var settings = await payroll.GetSettingsAsync(ct);
        var notes = new List<string>();
        var paid = (await payroll.PaidForPeriodAsync(run.PeriodStart, run.PeriodEnd, null, ct)).Select(p => p.EmployeeId).ToHashSet();
        var inactive = await InactiveClassesAsync(ct);
        var waiting = await TimeOffWaitingAsync(run, ct);
        void TakeOff(Paycheck paycheck, Employee employee, string before, string reason, string? note)
        {
            paycheck.Void(reason);
            store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Voided, PayrollService.PaycheckEntity, paycheck.Id, before, PayrollService.Snapshot(paycheck, employee.Name)));
            if (note is not null)
                notes.Add(note);
        }

        foreach (var paycheck in drafts)
        {
            var employee = await store.GetEmployeeAsync(paycheck.EmployeeId, ct) ?? throw new EntityNotFoundException(PayrollService.EmployeeEntity, paycheck.EmployeeId);
            var before = PayrollService.Snapshot(paycheck, employee.Name);
            if (!OnSchedule(run, employee))
            {
                TakeOff(paycheck, employee, before, "Not paid on this schedule in the period", employee.Frequency == run.Frequency
                    ? $"{employee.Name} wasn't employed in this period, by the dates on their page, so was taken off this run."
                    : $"{employee.Name} is paid on another schedule now, so was taken off this run.");
                continue;
            }

            if (paid.Contains(employee.Id))
            {
                // Said below, as for anyone who has a paycheck for the period.
                TakeOff(paycheck, employee, before, "Already paid for the period", null);
                continue;
            }

            if (employee.ClassId is { } classId && inactive.TryGetValue(classId, out var className))
            {
                TakeOff(paycheck, employee, before, "Class inactive", $"{employee.Name} was taken off this run: {ClassInactive(className)}");
                continue;
            }

            var (regular, overtime) = PayrollService.HoursOn(paycheck);
            var off = TimeOffAgain(run, paycheck, employee, waiting[employee.Id], notes);
            // Usual hours less the time off keep adding up to the usual hours when the time off changes.
            if (employee is { PayType: PayType.Hourly, WorkerId: null, DefaultHours: { } typical } && regular + paycheck.TimeOff.Total == typical)
                regular = Math.Max(0m, typical - off.Total);
            IReadOnlyCollection<Guid>? sheets = null;
            IReadOnlyList<DateOnly> late = [];
            if (paycheck.FromTimeSheets && employee.WorkerId is not null)
            {
                var hours = await HoursAsync(employee, run.PeriodStart, run.PeriodEnd, settings.WorkweekStart, run.Id, ct);
                (regular, overtime, sheets, late) = (hours.Regular, employee.OvertimeExempt ? 0m : hours.Overtime, hours.Sheets, hours.Late);
                notes.AddRange(hours.Notes);
                if (employee.PayType == PayType.Hourly && regular + overtime + off.Total == 0m && paycheck.Amount(PayLineKind.Bonus) + paycheck.Amount(PayLineKind.Commission) == 0m)
                {
                    TakeOff(paycheck, employee, before, "No approved hours any more", $"{employee.Name} has no approved hours in this period any more, so was taken off this run.");
                    continue;
                }
            }

            try
            {
                await payroll.FillAsync(paycheck, employee, PayrollService.DraftOf(paycheck, (regular, overtime), off), ct);
                await payroll.TakeTimeOffAsync(paycheck, ct);
            }
            catch (DomainException ex) when (IsTheirs(ex))
            {
                TakeOff(paycheck, employee, before, "Couldn't be worked out", $"{employee.Name} was taken off this run: {CantBeWorkedOut(ex)}");
                continue;
            }

            paycheck.HoursFrom(sheets, late);
            // A salary someone typed is kept; what it would be by their page now shows here.
            if (employee.PayType == PayType.Salary && PayrollService.TypedSalary(paycheck) is { } kept && employee.SalaryFor(run.PeriodStart, run.PeriodEnd) is var usual && kept != usual)
                notes.Add($"{employee.Name}'s paycheck keeps its salary of {kept:N2}. By their page it would be {usual:N2} for this period: change it on the paycheck if that's what they should get.");
            store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, PayrollService.PaycheckEntity, paycheck.Id, before, PayrollService.Snapshot(paycheck, employee.Name)));
        }

        await FillAsync(run, [.. drafts.Select(p => p.EmployeeId).Where(e => !paid.Contains(e))], ct, notes);
        await store.SaveChangesAsync(ct);
        return run;
    }

    /// <summary>Takes one employee off the run (their draft is discarded); working the run out again puts them back.</summary>
    public async Task RemoveLineAsync(Guid runId, Guid paycheckId, CancellationToken ct = default)
    {
        var run = await store.GetRunAsync(runId, ct) ?? throw new EntityNotFoundException(EntityType, runId);
        run.EnsureDraft();
        _ = await RunPaycheckAsync(run, paycheckId, ct);
        await payroll.VoidAsync(paycheckId, "Taken off the pay run", ct);
    }

    /// <summary>Throws the run away, with its draft paychecks.</summary>
    public async Task DiscardAsync(Guid id, CancellationToken ct = default)
    {
        var run = await store.GetRunAsync(id, ct) ?? throw new EntityNotFoundException(EntityType, id);
        var before = RunSnapshot(run);
        run.Discard();
        var names = (await store.ListEmployeesAsync(ct)).ToDictionary(e => e.Id, e => e.Name);
        foreach (var paycheck in (await store.ListRunPaychecksAsync(id, ct)).Where(p => p.Status == PaycheckStatus.Draft))
        {
            var was = PayrollService.Snapshot(paycheck, Name(names, paycheck.EmployeeId));
            paycheck.Void("Pay run discarded");
            store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Voided, PayrollService.PaycheckEntity, paycheck.Id, was, PayrollService.Snapshot(paycheck, Name(names, paycheck.EmployeeId))));
        }

        store.Add(Audit(AuditAction.Voided, run, before));
        await store.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Approves every draft paycheck on the run in one save: each gets the next number and posts its entry, the net pay out
    /// of <paramref name="bankAccountId"/>, and the time sheets its hours came from are locked. Refused, with nothing
    /// changed, if any of those time sheets changed since the run was worked out, or if anyone on it left, was paid for the
    /// period another way or would get other amounts now (<see cref="PayrollService.HasChangedAsync"/>): everyone it's
    /// about is named at once, and <see cref="RefreshAsync"/> is always enough to approve it.
    /// </summary>
    public async Task<PayRun> ApproveAllAsync(Guid id, Guid? bankAccountId, CancellationToken ct = default)
    {
        await payroll.EnsureOnAsync(ct);
        var probe = await store.GetRunAsync(id, ct) ?? throw new EntityNotFoundException(EntityType, id);
        probe.EnsureDraft();
        // The accounts are made before the turn: making one saves at once.
        var settings = await payroll.EnsureAccountsAsync(ct);
        var chart = await accounts.GetChartAsync(ct);
        var bank = bankAccountId is { } b ? chart.Find(b) : null;
        if (bank is null || bank.Type != AccountType.Bank)
            throw new DomainException("paycheck.bank_required", "Choose the bank account the pay comes out of.");
        if (!bank.IsActive)
            throw new DomainException("account.inactive", $"'{bank.Name}' is inactive.");

        if ((await store.ListBankAccountsAsync(null, ct)).Count > 0)
            settings = await payroll.EnsureClearingAccountAsync(ct);
        settings = await payroll.EnsureBenefitAccountsAsync((await store.ListRunPaychecksAsync(id, ct)).Where(p => p.Status == PaycheckStatus.Draft), ct);
        var states = await payroll.EnsureStateAccountsAsync((await store.ListRunPaychecksAsync(id, ct)).Where(p => p.Status == PaycheckStatus.Draft), ct);
        await PayrollQuarterService.EnsureQuarterOpenAsync(store, probe.PayDate, ct);
        await using var turn = await unitOfWork.BeginTurnAsync(ct);
        var run = await store.GetRunAsync(id, ct) ?? throw new EntityNotFoundException(EntityType, id);
        run.EnsureDraft();
        var before = RunSnapshot(run);
        var employees = (await store.ListEmployeesAsync(ct)).ToDictionary(e => e.Id);
        var drafts = (await store.ListRunPaychecksAsync(id, ct)).Where(p => p.Status == PaycheckStatus.Draft)
            .OrderBy(p => employees[p.EmployeeId].LastName, StringComparer.OrdinalIgnoreCase).ThenBy(p => employees[p.EmployeeId].FirstName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (drafts.Count == 0)
            throw new DomainException("payrun.nothing", "There's no paycheck on this run to approve.");

        foreach (var paycheck in drafts.Where(p => p.FromTimeSheets))
        {
            var employee = employees[paycheck.EmployeeId];
            if (employee.WorkerId is null)
                throw new DomainException("payrun.time_changed", $"{employee.Name} isn't linked to Time any more. Work the run out again, then approve.");
            var hours = await HoursAsync(employee, run.PeriodStart, run.PeriodEnd, settings.WorkweekStart, run.Id, ct);
            if (PayrollService.HoursOn(paycheck) != (hours.Regular, employee.OvertimeExempt ? 0m : hours.Overtime) || !hours.Late.SequenceEqual(paycheck.Late) || !hours.Sheets.Order().SequenceEqual(paycheck.TimeSheets))
                throw new DomainException("payrun.time_changed", $"{employee.Name}'s approved time changed since this run was worked out. Work it out again, then approve.");
        }

        await EnsureStillRightAsync(run, drafts, employees, ct);
        var number = await store.LastPaycheckNumberAsync(ct);
        var now = clock.UtcNow;
        var bankAccounts = await store.ListBankAccountsAsync(null, ct);
        foreach (var paycheck in drafts)
        {
            var employee = employees[paycheck.EmployeeId];
            var was = PayrollService.Snapshot(paycheck, employee.Name);
            number++;
            var plan = DirectDepositService.Plan(paycheck, employee, bankAccounts);
            var memo = $"Paycheck {number} for {employee.Name}, {paycheck.PeriodStart:MMM d} to {paycheck.PeriodEnd:MMM d, yyyy}";
            var entry = await engine.StageAsync(new PostJournalEntryCommand(paycheck.PayDate,
                PayrollService.Postings(paycheck, settings, PayrollService.NetPayAccount(plan, settings, bank.Id), employee.ClassId, states),
                JournalEntry.Fit(memo), Paycheck.Source, paycheck.Id), ct);
            await payroll.SettleTimeOffAsync(paycheck, employee, ct);
            paycheck.Approve(number, entry.Id, bank.Id, null, now, user.Actor, plan.Deposits);
            foreach (var sheetId in paycheck.TimeSheets)
            {
                var sheet = await projects.GetTimeSheetAsync(sheetId, ct) ?? throw new DomainException("payrun.time_changed",
                    $"A time sheet of {employee.Name}'s is gone. Work the run out again, then approve.");
                sheet.MarkPaid();
            }

            store.Add(AuditRecord.Create(now, user.Actor, AuditAction.Updated, PayrollService.PaycheckEntity, paycheck.Id, was, PayrollService.Snapshot(paycheck, employee.Name)));
        }

        run.Approve(bank.Id, now, user.Actor);
        store.Add(Audit(AuditAction.Updated, run, before));
        await store.SaveChangesAsync(ct);
        await turn.CommitAsync(ct);
        return run;
    }

    /// <summary>Looks at every draft again before anything is posted, and refuses with each problem and whose it is.</summary>
    private async Task EnsureStillRightAsync(PayRun run, IReadOnlyList<Paycheck> drafts, Dictionary<Guid, Employee> employees, CancellationToken ct)
    {
        var paid = (await payroll.PaidForPeriodAsync(run.PeriodStart, run.PeriodEnd, null, ct)).ToLookup(p => p.EmployeeId);
        var inactive = await InactiveClassesAsync(ct);
        List<string> gone = [], twice = [], changed = [], classless = [];
        foreach (var paycheck in drafts)
        {
            var employee = employees[paycheck.EmployeeId];
            if (!OnSchedule(run, employee))
                gone.Add(employee.Name);
            else if (paid[employee.Id].FirstOrDefault() is { } other)
                twice.Add($"{employee.Name} (paycheck {other.Number}, {other.PeriodStart:MMM d} to {other.PeriodEnd:MMM d})");
            else if (employee.ClassId is { } classId && inactive.TryGetValue(classId, out var className))
                classless.Add($"{employee.Name} ({className})");
            else if (await payroll.HasChangedAsync(paycheck, employee, ct) || await payroll.TimeOffChangedAsync(paycheck, ct))
                changed.Add(employee.Name);
        }

        var problems = new List<string>();
        if (gone.Count > 0)
            problems.Add($"Not employed, or not paid on this schedule, in this period any more: {Names(gone)}.");
        if (twice.Count > 0)
            problems.Add($"Already paid for this period: {Names(twice)}. If more is owed for it, take them off this run and make them a paycheck of their own.");
        if (changed.Count > 0)
            problems.Add($"The amounts would be different now, because another paycheck was approved, or something on their page, their deductions, their time off or Payroll settings changed since: {Names(changed)}.");
        if (classless.Count > 0)
            problems.Add($"Their class is inactive: {Names(classless)}. Choose another on their page, or make it active again.");
        if (problems.Count == 0)
            return;
        throw new DomainException(gone.Count > 0 ? "payrun.not_on_schedule" : twice.Count > 0 ? "payrun.already_paid" : changed.Count > 0 ? "payrun.changed" : "payrun.class_inactive",
            $"Nothing was approved. {string.Join(' ', problems)} Work it out again, check the run, then approve.");
    }

    /// <summary>The names, as many as fit in a message (it travels in the page's address).</summary>
    private static string Names(List<string> names) =>
        names.Count <= 40 ? string.Join(", ", names) : $"{string.Join(", ", names.Take(40))} and {names.Count - 40} more";

    /// <summary>Who a run is for: everyone paid on its schedule who was employed on a day of its period.</summary>
    private static bool OnSchedule(PayRun run, Employee employee) => employee.Frequency == run.Frequency && employee.EmployedDuring(run.PeriodStart, run.PeriodEnd);

    /// <summary>The names of the classes that were made inactive, which no paycheck's entry can carry.</summary>
    private async Task<Dictionary<Guid, string>> InactiveClassesAsync(CancellationToken ct) =>
        (await ledger.ListSegmentsAsync(ct)).Where(s => !s.IsActive).ToDictionary(s => s.Id, s => s.Name);

    private static string ClassInactive(string name) => $"their class, {name}, is inactive. Choose another on their page, or make it active again, then work this run out again.";

    /// <summary>Whether a paycheck couldn't be worked out because of something of that employee's: a year without tax tables stops everyone's.</summary>
    private static bool IsTheirs(DomainException ex) => ex.Code != "payroll.no_federal_table";

    private static string CantBeWorkedOut(DomainException ex) => $"{ex.Message} Pay them on a paycheck of their own, or put it right and work this run out again.";

    /// <summary>
    /// An employee's hours for a period from their approved time sheets: overtime over 40 in each workweek
    /// (<see cref="Workweeks"/>), with the earlier days of a workweek that started before the period counted first. Time
    /// in a week that isn't approved isn't counted, and is named.
    /// </summary>
    /// <param name="runId">The run the hours are for, whose own paychecks don't count as having paid a day already.</param>
    /// <remarks>
    /// Days of earlier periods whose time was approved after those periods were paid are added, and named
    /// (<see cref="LateDaysAsync"/>): nobody would be paid for them otherwise.
    /// </remarks>
    public async Task<TimeSheetHours> HoursAsync(Employee employee, DateOnly start, DateOnly end, DayOfWeek workweekStart, Guid? runId = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(employee);
        if (employee.WorkerId is not { } worker)
            return new TimeSheetHours(0m, 0m, [], [], []);
        var from = Workweeks.StartOf(start.AddDays(-LateDaysBack), workweekStart);
        var time = (await projects.ListTimeAsync(new TimeFilter(from, end, worker), ct)).Where(t => !t.IsRunning && t.Hours > 0m).ToList();
        var sheets = new Dictionary<DateOnly, TimeSheet?>();
        foreach (var monday in time.Select(t => TimeSheet.MondayOf(t.Date)).Distinct())
            sheets[monday] = await projects.GetTimeSheetAsync(worker, monday, ct);
        bool Approved(TimeEntry t) => sheets[TimeSheet.MondayOf(t.Date)] is { Status: TimeSheetStatus.Approved };

        var approved = time.Where(Approved).ToList();
        var late = await LateDaysAsync(employee, start, [.. approved.Where(t => t.Date < start).Select(t => (t.Date, sheets[TimeSheet.MondayOf(t.Date)]!.Id)).Distinct()], runId, ct);
        var split = Workweeks.Split(approved.Select(t => new WorkedTime(t.Date, t.Hours)), start, end, workweekStart, DailyOvertime.After(employee, end), late);
        var inPeriod = time.Where(t => t.Date >= start && t.Date <= end).ToList();
        var used = inPeriod.Where(Approved).Concat(approved.Where(t => late.Contains(t.Date))).Select(t => sheets[TimeSheet.MondayOf(t.Date)]!.Id).Distinct().Order().ToList();
        var notes = inPeriod.Where(t => !Approved(t)).GroupBy(t => TimeSheet.MondayOf(t.Date)).OrderBy(g => g.Key)
            .Select(g => $"{employee.Name}: the week of {g.Key.ToString("MMM d", CultureInfo.CurrentCulture)} {(sheets[g.Key] is { } sheet ? sheet.Status == TimeSheetStatus.Submitted ? "is waiting for approval" : "was returned" : "hasn't been handed in")}, so its {g.Sum(t => t.Hours):0.##} hours aren't on this paycheck.")
            .ToList();
        if (late.Count > 0)
        {
            notes.Add($"{employee.Name}: {approved.Where(t => late.Contains(t.Date)).Sum(t => t.Hours):0.##} hours from {string.Join(", ", late.Select(d => d.ToString("MMM d", CultureInfo.CurrentCulture)))} are added. They were approved after that pay period was paid.");
        }

        return new TimeSheetHours(split.Regular, split.Overtime, used, notes, late);
    }

    /// <summary>How far back a run looks for time approved after its pay period was paid.</summary>
    public const int LateDaysBack = 62;

    /// <summary>
    /// The days before the period, of time that's approved now, that no paycheck paid. A day is paid when a paycheck for
    /// the period it's in took its week's time sheet, took typed hours (whoever typed them saw to it), is from before
    /// OpenBook or is still a draft, or when a later paycheck already added it. Days before the first pay period paid from
    /// time sheets aren't looked at: they were paid before OpenBook read the hours.
    /// </summary>
    private async Task<IReadOnlyList<DateOnly>> LateDaysAsync(Employee employee, DateOnly start, IReadOnlyList<(DateOnly Date, Guid Sheet)> days, Guid? runId, CancellationToken ct)
    {
        if (days.Count == 0)
            return [];
        var paychecks = (await store.ReadPaychecksAsync(new PaycheckFilter(employee.Id, PeriodFrom: days.Min(d => d.Date)), ct))
            .Where(p => p.Status != PaycheckStatus.Voided && (runId is null || p.PayRunId != runId)).ToList();
        if (paychecks.Where(p => p.FromTimeSheets && p.PeriodStart < start).Select(p => (DateOnly?)p.PeriodStart).Min() is not { } first)
            return [];
        bool Paid((DateOnly Date, Guid Sheet) day) => paychecks.Any(p => p.Late.Contains(day.Date)
            || p.PeriodStart <= day.Date && p.PeriodEnd >= day.Date && (p.Status == PaycheckStatus.Draft || !p.FromTimeSheets && PayrollService.HasRegularPay(p) || p.TimeSheets.Contains(day.Sheet)));
        return [.. days.Where(d => d.Date >= first && !Paid(d)).Select(d => d.Date).Distinct().Order()];
    }

    /// <summary>Works out a draft paycheck for each eligible employee not on the run yet, and notes who was left off.</summary>
    private async Task FillAsync(PayRun run, IReadOnlyCollection<Guid> already, CancellationToken ct, List<string>? notes = null)
    {
        notes ??= [];
        var settings = await payroll.GetSettingsAsync(ct);
        var others = (await store.ReadPaychecksAsync(new PaycheckFilter(PeriodFrom: run.PeriodStart, PeriodTo: run.PeriodEnd), ct))
            .Where(p => p.Status != PaycheckStatus.Voided && !p.IsHistory && p.PayRunId != run.Id)
            .ToLookup(p => p.EmployeeId);
        var inactive = await InactiveClassesAsync(ct);
        var waiting = await TimeOffWaitingAsync(run, ct);
        foreach (var employee in (await store.ListEmployeesAsync(ct))
                     .Where(e => OnSchedule(run, e) && !already.Contains(e.Id))
                     .OrderBy(e => e.LastName, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.FirstName, StringComparer.OrdinalIgnoreCase))
        {
            if (others[employee.Id].FirstOrDefault() is { } paid)
            {
                notes.Add($"{employee.Name} already has a paycheck for {paid.PeriodStart:MMM d} to {paid.PeriodEnd:MMM d}, so isn't on this run.");
                continue;
            }

            decimal regular = 0m, overtime = 0m;
            var off = Recorded(run, employee, waiting[employee.Id], notes);
            IReadOnlyCollection<Guid>? sheets = null;
            IReadOnlyList<DateOnly> late = [];
            if (employee.WorkerId is not null)
            {
                var hours = await HoursAsync(employee, run.PeriodStart, run.PeriodEnd, settings.WorkweekStart, run.Id, ct);
                (regular, overtime, sheets, late) = (hours.Regular, employee.OvertimeExempt ? 0m : hours.Overtime, hours.Sheets, hours.Late);
                notes.AddRange(hours.Notes);
            }
            else if (employee.PayType == PayType.Hourly)
            {
                regular = Math.Max(0m, (employee.DefaultHours ?? 0m) - off.Total);
                if (regular > 0m && (employee.HireDate > run.PeriodStart || employee.EndDate < run.PeriodEnd))
                    notes.Add($"{employee.Name} started or left during this period: their usual hours are filled in, so check them.");
            }

            if (employee.PayType == PayType.Hourly && regular + overtime + off.Total == 0m)
            {
                notes.Add(employee.WorkerId is null
                    ? $"{employee.Name} has no usual hours and isn't linked to Time, so isn't on this run. Add their hours on a paycheck of their own, or set their usual hours."
                    : $"{employee.Name} has no approved hours in this period, so isn't on this run.");
                continue;
            }

            var salary = employee.SalaryFor(run.PeriodStart, run.PeriodEnd);
            if (employee.PayType == PayType.Salary && salary == 0m)
                continue;
            if (employee.ClassId is { } classId && inactive.TryGetValue(classId, out var className))
            {
                notes.Add($"{employee.Name} isn't on this run: {ClassInactive(className)}");
                continue;
            }

            var paycheck = Paycheck.Create(employee.Id, run.PeriodStart, run.PeriodEnd, run.PayDate, false, run.Memo, clock.UtcNow, user.Actor, run.Id);
            try
            {
                await payroll.FillAsync(paycheck, employee,
                    new PaycheckDraft(employee.Id, run.PeriodStart, run.PeriodEnd, run.PayDate, regular, overtime, employee.PayType == PayType.Salary ? salary : null, Memo: run.Memo, TimeOff: off), ct);
                await payroll.TakeTimeOffAsync(paycheck, ct);
            }
            catch (DomainException ex) when (IsTheirs(ex))
            {
                notes.Add($"{employee.Name} isn't on this run: {CantBeWorkedOut(ex)}");
                continue;
            }

            paycheck.HoursFrom(sheets, late);
            store.Add(paycheck);
            store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Created, PayrollService.PaycheckEntity, paycheck.Id, null, PayrollService.Snapshot(paycheck, employee.Name)));
        }

        run.SetNotes(notes);
    }

    /// <summary>The recorded days off waiting to be paid, dated through the run's period.</summary>
    private async Task<ILookup<Guid, TimeOffTaken>> TimeOffWaitingAsync(PayRun run, CancellationToken ct) =>
        (await store.ListTimeOffWaitingAsync(null, ct)).Where(t => t.Date <= run.PeriodEnd).ToLookup(t => t.EmployeeId);

    /// <summary>The hours recorded for an employee, saying so when some are from before the period (recorded after it was paid).</summary>
    private static TimeOffHours Recorded(PayRun run, Employee employee, IEnumerable<TimeOffTaken> waiting, List<string> notes)
    {
        var mine = waiting.ToList();
        var late = mine.Where(t => t.Date < run.PeriodStart).ToList();
        if (late.Count > 0)
            notes.Add($"{employee.Name}: {late.Sum(t => t.Hours):0.##} hours of time off from {string.Join(", ", late.Select(t => t.Date).Distinct().Order().Select(d => d.ToString("MMM d", CultureInfo.CurrentCulture)))} are added. They hadn't been paid yet.");
        return TimeOffHours.Of(kind => mine.Where(t => t.Kind == kind).Sum(t => t.Hours));
    }

    /// <summary>A draft's time off as it's recorded now; hours someone typed on the paycheck instead stay.</summary>
    private static TimeOffHours TimeOffAgain(PayRun run, Paycheck paycheck, Employee employee, IEnumerable<TimeOffTaken> waiting, List<string> notes)
    {
        var now = waiting.ToList();
        var ids = paycheck.TimeOffTaken.ToHashSet();
        var had = now.Where(t => ids.Contains(t.Id)).ToList();
        // One of its days was removed or paid elsewhere: what's left is what's recorded.
        var asRecorded = had.Count != ids.Count || paycheck.TimeOff == TimeOffHours.Of(kind => had.Where(t => t.Kind == kind).Sum(t => t.Hours));
        return asRecorded ? Recorded(run, employee, now, notes) : paycheck.TimeOff;
    }

    private async Task<Paycheck> RunPaycheckAsync(PayRun run, Guid paycheckId, CancellationToken ct)
    {
        var paycheck = await store.GetPaycheckAsync(paycheckId, ct);
        return paycheck is not null && paycheck.PayRunId == run.Id && paycheck.Status == PaycheckStatus.Draft
            ? paycheck : throw new EntityNotFoundException(PayrollService.PaycheckEntity, paycheckId);
    }

    private static List<PaycheckView> Ordered(IEnumerable<PaycheckView> checks) =>
        [.. checks.Where(p => p.Paycheck.Status != PaycheckStatus.Voided || p.Paycheck.JournalEntryId is not null).OrderBy(p => p.EmployeeName, StringComparer.OrdinalIgnoreCase)];

    private static string Name(Dictionary<Guid, string> names, Guid id) => names.GetValueOrDefault(id) ?? "?";

    private AuditRecord Audit(AuditAction action, PayRun run, string? before) =>
        AuditRecord.Create(clock.UtcNow, user.Actor, action, EntityType, run.Id, before, RunSnapshot(run));

    internal static string RunSnapshot(PayRun r) => JsonSerializer.Serialize(new
    {
        Frequency = r.Frequency.ToString(),
        r.PeriodStart,
        r.PeriodEnd,
        r.PayDate,
        Status = r.Status.ToString(),
        r.BankAccountId,
        r.Memo,
    });
}
