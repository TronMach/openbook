using System.Globalization;
using System.Text.Json;
using OpenBook.Application.Import;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Payroll;

namespace OpenBook.Application.Payroll;

/// <summary>A pay register to look at or bring in, with what the person chose for its columns and names.</summary>
/// <param name="Columns">What each heading holds, where the person said so; the rest is remembered from earlier files or guessed.</param>
/// <param name="Names">Whose each name is, where the person said so: <see cref="Guid.Empty"/> leaves the name out.</param>
/// <param name="PeriodStart">The pay period and payday for rows whose file doesn't say.</param>
/// <param name="AcceptDifferences">Bring in paychecks whose parts don't add up to the file's own gross or net pay too.</param>
/// <param name="LeaveOutProblems">Bring in the rest when some can't be.</param>
public sealed record PayRegisterRequest(string FileName, string Text, IReadOnlyDictionary<string, PayRegisterField>? Columns = null, IReadOnlyDictionary<string, Guid>? Names = null,
    DateOnly? PeriodStart = null, DateOnly? PeriodEnd = null, DateOnly? PayDate = null, bool AcceptDifferences = false, bool LeaveOutProblems = false);

/// <param name="Sample">A value from the column, to tell what it is.</param>
/// <param name="Remembered">Chosen on an earlier file.</param>
public sealed record PayRegisterColumn(string Heading, PayRegisterField Field, string? Sample, bool Remembered);

/// <param name="EmployeeId">Whose it is; null when nobody matches yet.</param>
public sealed record PayRegisterName(string Name, Guid? EmployeeId, bool LeftOut, int Paychecks);

/// <summary>One paycheck as it would be brought in.</summary>
/// <param name="Problem">Why it can't be; null when it can.</param>
/// <param name="AlreadyHere">The number of the paycheck that's here already, so this one is passed over.</param>
public sealed record PayRegisterLine(int Line, string Name, string? Employee, DateOnly? PeriodStart, DateOnly? PeriodEnd, DateOnly? PayDate, decimal Gross, decimal Taxes, decimal Deductions, decimal Net,
    string? Problem, int? AlreadyHere, PayComparison? Comparison)
{
    public bool WillCome => Problem is null && AlreadyHere is null;
}

public sealed record PayRegisterPlan(IReadOnlyList<PayRegisterColumn> Columns, IReadOnlyList<PayRegisterName> Names, IReadOnlyList<PayRegisterLine> Lines, IReadOnlyList<string> Warnings)
{
    public int Coming => Lines.Count(l => l.WillCome);

    public int Problems => Lines.Count(l => l.Problem is not null);

    public int Compared => Lines.Count(l => l.Comparison?.Compared == true);

    public int Matching => Lines.Count(l => l.Comparison?.Matches == true);

    /// <summary>The taxes that differ, with on how many paychecks and by how much altogether.</summary>
    public IReadOnlyList<(PayLineKind Kind, int Paychecks, decimal Difference)> ByTax =>
        [.. Lines.Where(l => l.Comparison is not null).SelectMany(l => l.Comparison!.Differences).GroupBy(d => d.Kind).OrderBy(g => g.Key).Select(g => (g.Key, g.Count(), g.Sum(d => d.Difference)))];
}

/// <summary>
/// Past pay from another payroll service (audit milestone 2): a pay register becomes a paycheck from before OpenBook for
/// each employee and payday, all in one save, posting nothing. Before anything is saved each one is shown beside what
/// OpenBook works out for the same pay (<see cref="PayCompare"/>). What the person says about the columns and names is
/// kept with the import, so the next file from the same service needs no choosing. An import is taken back whole.
/// </summary>
public sealed class PayRegisterImportService(IPayrollStore store, PayrollService payroll, PayCompare compare, IUnitOfWork unitOfWork, IClock clock, ICurrentUser user)
{
    public const string EntityType = "pay_register_import";
    public const int MaxPaychecks = 2_000;

    private sealed record Choices(Dictionary<string, PayRegisterField> Columns, Dictionary<string, Guid> Names);

    public async Task<IReadOnlyList<PayRegisterImport>> ListAsync(CancellationToken ct = default) => await store.ListImportsAsync(ct);

    /// <summary>What the file would bring in and how it compares, saving nothing.</summary>
    public async Task<PayRegisterPlan> PlanAsync(PayRegisterRequest request, CancellationToken ct = default) => (await WorkOutAsync(request, Guid.Empty, ct)).Plan;

    /// <summary>Brings the paychecks in, all or none, each with its number, and keeps the choices for the next file.</summary>
    public async Task<PayRegisterImport> ImportAsync(PayRegisterRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await payroll.EnsureOnAsync(ct);
        await using var turn = await unitOfWork.BeginTurnAsync(ct);
        var id = Guid.CreateVersion7();
        var (plan, paychecks) = await WorkOutAsync(request, id, ct);
        if (plan.Problems > 0 && !request.LeaveOutProblems)
        {
            throw new DomainException("payregister.has_problems",
                $"{plan.Problems} paycheck{(plan.Problems == 1 ? " needs" : "s need")} something first, so nothing was brought in. Put them right, or tick the box to leave them out.");
        }

        if (paychecks.Count == 0)
            throw new DomainException("payregister.nothing", "There's no paycheck in this file to bring in.");
        var now = clock.UtcNow;
        var choices = JsonSerializer.Serialize(new Choices(
            plan.Columns.GroupBy(c => Csv.Normalize(c.Heading)).ToDictionary(g => g.Key, g => g.First().Field),
            plan.Names.Where(n => n.EmployeeId is not null || n.LeftOut).GroupBy(n => NameKey(n.Name)).ToDictionary(g => g.Key, g => g.First().EmployeeId ?? Guid.Empty)));
        var import = PayRegisterImport.Create(id, request.FileName, choices, paychecks.Count, paychecks.Min(p => p.Paycheck.PayDate), paychecks.Max(p => p.Paycheck.PayDate), now, user.Actor);
        store.Add(import);
        var number = await store.LastPaycheckNumberAsync(ct);
        foreach (var (paycheck, name) in paychecks)
        {
            paycheck.Approve(++number, null, null, null, now, user.Actor);
            store.Add(paycheck);
            store.Add(AuditRecord.Create(now, user.Actor, AuditAction.Created, PayrollService.PaycheckEntity, paycheck.Id, null, PayrollService.Snapshot(paycheck, name)));
        }

        store.Add(AuditRecord.Create(now, user.Actor, AuditAction.Created, EntityType, import.Id, null, Snapshot(import)));
        await store.SaveChangesAsync(ct);
        await turn.CommitAsync(ct);
        return import;
    }

    /// <summary>Takes an import back: every paycheck it made that still stands is voided, all or none. They posted nothing, so the books don't change.</summary>
    public async Task<int> UndoAsync(Guid id, CancellationToken ct = default)
    {
        await payroll.EnsureOnAsync(ct);
        await using var turn = await unitOfWork.BeginTurnAsync(ct);
        var import = (await store.ListImportsAsync(ct)).FirstOrDefault(i => i.Id == id) ?? throw new EntityNotFoundException(EntityType, id);
        var names = (await store.ListEmployeesAsync(ct)).ToDictionary(e => e.Id, e => e.Name);
        var before = Snapshot(import);
        import.Undo(clock.UtcNow);
        var standing = (await store.ListImportPaychecksAsync(id, ct)).Where(p => p.Status == PaycheckStatus.Approved).ToList();
        foreach (var quarter in standing.Select(p => PayrollCalendar.QuarterStart(p.PayDate.Year, PayrollCalendar.QuarterOf(p.PayDate))).Distinct())
            await PayrollQuarterService.EnsureQuarterOpenAsync(store, quarter, ct);
        foreach (var paycheck in standing)
        {
            var name = names.GetValueOrDefault(paycheck.EmployeeId) ?? "";
            var was = PayrollService.Snapshot(paycheck, name);
            paycheck.Void("Pay register taken back");
            store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Voided, PayrollService.PaycheckEntity, paycheck.Id, was, PayrollService.Snapshot(paycheck, name)));
        }

        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Voided, EntityType, import.Id, before, Snapshot(import)));
        await store.SaveChangesAsync(ct);
        await turn.CommitAsync(ct);
        return standing.Count;
    }

    private async Task<(PayRegisterPlan Plan, List<(Paycheck Paycheck, string Name)> Paychecks)> WorkOutAsync(PayRegisterRequest request, Guid importId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        await payroll.EnsureOnAsync(ct);
        var table = PayRegister.Read(request.Text);
        var remembered = Remembered(await store.ListImportsAsync(ct));
        var columns = table.Headers.Select((heading, i) =>
        {
            var sample = table.Rows.Take(200).Select(r => i < r.Cells.Count ? r.Cells[i].Trim() : "").FirstOrDefault(v => v.Length > 0);
            var known = remembered.Columns.TryGetValue(Csv.Normalize(heading), out var before) && Enum.IsDefined(before);
            var chosen = request.Columns is { } said && said.TryGetValue(heading, out var field) && Enum.IsDefined(field) ? field : (PayRegisterField?)null;
            return new PayRegisterColumn(heading, chosen ?? (known ? before : table.Guesses[i]), sample is { Length: > 40 } ? sample[..40] : sample, known && chosen is null);
        }).ToList();

        var read = PayRegister.Paychecks(table, [.. columns.Select(c => c.Field)], out var ambiguous);
        if (read.Count > MaxPaychecks)
            throw new DomainException("payregister.too_many", $"This file has {read.Count:N0} paychecks. Bring in up to {MaxPaychecks:N0} at a time.");
        var warnings = new List<string>();
        if (ambiguous)
            warnings.Add("Every date in this file could be day first or month first. Check the pay dates below before you bring them in.");
        var held = columns.Select(c => c.Field).ToHashSet();
        if (!held.Contains(PayRegisterField.FederalIncomeTax) && !held.Contains(PayRegisterField.SocialSecurity))
            warnings.Add("No column has federal income tax or Social Security. OpenBook needs each tax on its own, not one total: in the old service, export a report that lists each tax, or choose the columns below.");

        var employees = (await store.ListEmployeesAsync(ct)).ToList();
        var names = read.GroupBy(p => NameKey(p.Name)).Select(g =>
        {
            var name = g.First().Name;
            Guid? id = request.Names is { } said && said.TryGetValue(name, out var chosen) ? chosen
                : remembered.Names.TryGetValue(g.Key, out var before) && (before == Guid.Empty || employees.Any(e => e.Id == before)) ? before
                : Match(name, employees);
            return new PayRegisterName(name, id == Guid.Empty ? null : id, id == Guid.Empty, g.Count());
        }).OrderBy(n => n.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var whose = names.ToDictionary(n => NameKey(n.Name));

        var lines = new List<PayRegisterLine>();
        var made = new List<(Paycheck, string)>();
        var closed = new Dictionary<DateOnly, string?>();
        foreach (var person in read.GroupBy(p => whose[NameKey(p.Name)]))
        {
            if (person.Key.LeftOut)
                continue;
            var employee = employees.FirstOrDefault(e => e.Id == person.Key.EmployeeId);
            // This person's standing paychecks, and the ones being brought in as they're worked out: each counts toward the year's limits.
            var theirs = employee is null ? [] : (await store.ReadPaychecksAsync(new PaycheckFilter(employee.Id, PaycheckStatus.Approved), ct)).ToList();
            foreach (var row in person.Select(r => (Row: r, Dates: DatesOf(r, request, employee))).OrderBy(r => r.Dates.PayDate))
            {
                lines.Add(await LineAsync(row.Row, row.Dates, employee, theirs, request, importId, closed, made, ct));
            }
        }

        if (lines.Any(l => l.PayDate is not null) && read.Any(r => r.PeriodStart is null && request.PeriodStart is null))
            warnings.Add("Some rows don't say which pay period they're for, so the usual period ending on or before the payday is used. Type the period above if it was another.");
        return (new PayRegisterPlan(columns, names, [.. lines.OrderByDescending(l => l.PayDate).ThenBy(l => l.Employee ?? l.Name, StringComparer.CurrentCultureIgnoreCase)], warnings), made);
    }

    private async Task<PayRegisterLine> LineAsync(RegisterPaycheck row, (DateOnly? Start, DateOnly? End, DateOnly? PayDate) dates, Employee? employee, List<Paycheck> theirs,
        PayRegisterRequest request, Guid importId, Dictionary<DateOnly, string?> closed, List<(Paycheck, string)> made, CancellationToken ct)
    {
        var pay = PayOf(row);
        var taxes = Sum(row, PayRegisterField.FederalIncomeTax, PayRegisterField.WaCares);
        var deductions = Sum(row, PayRegisterField.Retirement401k, PayRegisterField.Garnishment);
        var net = pay.Gross - row[PayRegisterField.CashTips] - taxes - deductions;
        PayRegisterLine Line(string? problem, int? here = null, PayComparison? comparison = null) =>
            new(row.Line, row.Name, employee?.SortName, dates.Start, dates.End, dates.PayDate, pay.Gross, taxes, deductions, net, problem, here, comparison);

        if (row.Problem is not null)
            return Line(row.Problem);
        if (employee is null)
            return Line("Choose who this is above, or leave the name out.");
        if (dates is not ({ } start, { } end, { } payDate))
            return Line(dates.PayDate is null ? "The file doesn't say when this was paid. Type the pay date above." : "The file doesn't say which pay period this is for. Type it above.");
        if (row.Amounts.FirstOrDefault(a => a.Value < 0m) is { Value: < 0m } negative)
            return Line($"It has a negative amount ({negative.Value:N2}), which is a correction of another paycheck. Put the two together in the file, or type this one by hand.");
        if (pay.Gross <= 0m)
            return Line("It has no pay on it.");
        if (theirs.FirstOrDefault(p => p.PayDate == payDate && p.PeriodEnd == end && p.Gross == pay.Gross) is { } same)
            return Line(null, same.Number > 0 ? same.Number : 0) with { Problem = same.Number > 0 ? null : "This paycheck is in the file twice." };
        if (theirs.FirstOrDefault(p => !p.IsHistory && p.PeriodStart <= end && p.PeriodEnd >= start) is { } live)
            return Line($"Paycheck {live.Number} was already made in OpenBook for {live.PeriodStart:d} to {live.PeriodEnd:d}.");
        if (!request.AcceptDifferences && Unexplained(row, pay, net) is { } gap)
            return Line(gap);

        try
        {
            var quarter = PayrollCalendar.QuarterStart(payDate.Year, PayrollCalendar.QuarterOf(payDate));
            if (!closed.TryGetValue(quarter, out var why))
            {
                try
                {
                    await PayrollQuarterService.EnsureQuarterOpenAsync(store, payDate, ct);
                }
                catch (DomainException ex)
                {
                    why = ex.Message;
                }

                closed[quarter] = why;
            }

            if (why is not null)
                return Line(why);
            PayrollService.EnsureEmployed(employee, start, payDate);
            var paycheck = Paycheck.Create(employee.Id, start, end, payDate, true, TextCleaning.Cut($"From {request.FileName}", Paycheck.MaxMemoLength), clock.UtcNow, user.Actor,
                payRegisterImportId: importId == Guid.Empty ? null : importId);
            var given = new HashSet<PayLineKind>();
            var typed = Enum.GetValues<PayLineKind>().Where(PayLineKinds.IsBenefit).ToDictionary(k => k, _ => 0m);
            foreach (var (field, amount) in row.Amounts)
            {
                if (PayRegister.LineFor(field, employee.WorkState) is not { } kind)
                    continue;
                typed[kind] = typed.GetValueOrDefault(kind) + amount;
                given.Add(kind);
            }

            var salaried = employee.PayType == PayType.Salary;
            await payroll.FillAsync(paycheck, employee, new PaycheckDraft(employee.Id, start, end, payDate, row[PayRegisterField.RegularHours], row[PayRegisterField.OvertimeHours],
                salaried ? pay.Regular : null, row[PayRegisterField.Bonus], row[PayRegisterField.Commission], typed, true, paycheck.Memo, row[PayRegisterField.CashTips], row[PayRegisterField.ChargedTips],
                salaried ? null : pay.Regular, row[PayRegisterField.OvertimePay]), PayrollService.YearToDateOf([.. theirs.Where(p => p.PayDate.Year == payDate.Year)], employee.WorkState), ct);
            var comparison = await compare.CompareAsync(paycheck, employee, [.. theirs.Where(p => p.PayDate < payDate)], given, ct);
            theirs.Add(paycheck);
            made.Add((paycheck, employee.Name));
            return Line(null, null, comparison);
        }
        catch (DomainException ex)
        {
            return Line(ex.Message);
        }
    }

    /// <summary>The regular pay and the gross: the file's own gross less the rest where no column has regular pay.</summary>
    private static (decimal Regular, decimal Gross) PayOf(RegisterPaycheck row)
    {
        var rest = row[PayRegisterField.OvertimePay] + row[PayRegisterField.Bonus] + row[PayRegisterField.Commission] + row[PayRegisterField.CashTips] + row[PayRegisterField.ChargedTips];
        var regular = row.Has(PayRegisterField.RegularPay) ? row[PayRegisterField.RegularPay] : Math.Max(0m, row[PayRegisterField.Gross] - rest);
        return (regular, regular + rest);
    }

    private static decimal Sum(RegisterPaycheck row, PayRegisterField from, PayRegisterField to) => row.Amounts.Where(a => a.Key >= from && a.Key <= to).Sum(a => a.Value);

    /// <summary>What the file's own gross or net pay says is missing from the columns, or null when they add up.</summary>
    private static string? Unexplained(RegisterPaycheck row, (decimal Regular, decimal Gross) pay, decimal net)
    {
        static string N(decimal amount) => amount.ToString("N2", CultureInfo.CurrentCulture);
        if (row[PayRegisterField.Gross] is var gross && gross != 0m && Math.Abs(gross - pay.Gross) > PayCompare.Tolerance && Math.Abs(gross - (pay.Gross - row[PayRegisterField.CashTips])) > PayCompare.Tolerance)
        {
            return $"Its pay adds up to {N(pay.Gross)} but the file's gross pay is {N(gross)}: {N(Math.Abs(gross - pay.Gross))} {(gross > pay.Gross ? "of pay is in a column that isn't used" : "too much is counted as pay")}. Check the columns above.";
        }

        if (row.Has(PayRegisterField.Net) && row[PayRegisterField.Net] is var said && said != 0m && Math.Abs(said - (net + row[PayRegisterField.Reimbursement])) is var off && off > PayCompare.Tolerance)
        {
            return $"After taxes and deductions it comes to {N(net + row[PayRegisterField.Reimbursement])} but the file's net pay is {N(said)}: {N(off)} {(said < net ? "of tax or deductions is in a column that isn't used" : "too much is counted as taken out, or something was paid back to the employee")}. Check the columns above.";
        }

        return null;
    }

    /// <summary>The row's own dates, else those typed for the file, else the usual period that ends by the payday.</summary>
    private static (DateOnly? Start, DateOnly? End, DateOnly? PayDate) DatesOf(RegisterPaycheck row, PayRegisterRequest request, Employee? employee)
    {
        var payDate = row.PayDate ?? request.PayDate;
        var (start, end) = (row.PeriodStart ?? request.PeriodStart, row.PeriodEnd ?? request.PeriodEnd);
        if (employee is null || payDate is not { } paid)
            return (start, end, payDate);
        if (end is null && start is { } from)
            end = PayPeriods.EndOf(employee.Frequency, from);
        if (end is null)
        {
            var (holdingStart, holdingEnd) = PayPeriods.Holding(employee.Frequency, paid);
            // The period that has ended by the payday: the one holding it when it ends that day, else the one before.
            (start, end) = holdingEnd <= paid ? (holdingStart, holdingEnd) : PayPeriods.Holding(employee.Frequency, holdingStart.AddDays(-1));
        }

        if (start is null && end is { } to)
        {
            start = employee.Frequency switch
            {
                PayFrequency.Weekly => to.AddDays(-6),
                PayFrequency.Biweekly => to.AddDays(-13),
                PayFrequency.Semimonthly => new DateOnly(to.Year, to.Month, to.Day <= 15 ? 1 : 16),
                _ => new DateOnly(to.Year, to.Month, 1),
            };
        }

        return (start, end, payDate);
    }

    // Names.

    private static string NameKey(string name) => Csv.Normalize(name);

    /// <summary>The one employee a name fits: "Ann Lee", "Lee, Ann" or either with a middle name or initial; nobody when two fit.</summary>
    internal static Guid? Match(string name, IReadOnlyCollection<Employee> employees)
    {
        var comma = name.Split(',', 2);
        var (first, last) = comma.Length == 2 ? (comma[1].Trim(), comma[0].Trim()) : ("", "");
        bool Fits(Employee e)
        {
            var (f, l) = (Csv.Normalize(e.FirstName), Csv.Normalize(e.LastName));
            if (comma.Length == 2)
                return Csv.Normalize(last) == l && (Csv.Normalize(first) == f || first.Split(' ', StringSplitOptions.RemoveEmptyEntries) is [var given, ..] && Csv.Normalize(given) == f);
            var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var whole = Csv.Normalize(name);
            return whole == f + l || whole == l + f || words.Length > 2 && Csv.Normalize(words[0]) == f && Csv.Normalize(words[^1]) == l;
        }

        var fits = employees.Where(Fits).ToList();
        return fits.Count == 1 ? fits[0].Id : null;
    }

    /// <summary>What was said about headings and names on earlier files, the latest word on each.</summary>
    private static Choices Remembered(IReadOnlyList<PayRegisterImport> imports)
    {
        var all = new Choices(new(StringComparer.Ordinal), new(StringComparer.Ordinal));
        foreach (var import in imports)
        {
            Choices? choices;
            try
            {
                choices = JsonSerializer.Deserialize<Choices>(import.Choices);
            }
            catch (JsonException)
            {
                continue;
            }

            foreach (var (heading, field) in choices?.Columns ?? [])
                all.Columns.TryAdd(heading, field);
            foreach (var (name, id) in choices?.Names ?? [])
                all.Names.TryAdd(name, id);
        }

        return all;
    }

    private static string Snapshot(PayRegisterImport i) => JsonSerializer.Serialize(new { i.FileName, i.Paychecks, i.FirstPayDate, i.LastPayDate, TakenBack = i.UndoneAt is not null });
}
