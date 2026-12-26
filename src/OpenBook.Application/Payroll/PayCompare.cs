using System.Globalization;
using OpenBook.Application.Companies;
using OpenBook.Domain.Common;
using OpenBook.Domain.Payroll;

namespace OpenBook.Application.Payroll;

/// <summary>One amount on a paycheck beside what OpenBook works out for the same pay.</summary>
public sealed record PayDifference(PayLineKind Kind, decimal OldService, decimal OpenBook, string? Why)
{
    public decimal Difference => OpenBook - OldService;

    /// <summary>Within two cents: payroll services round in different places.</summary>
    public bool Matches => Math.Abs(Difference) <= PayCompare.Tolerance;
}

/// <summary>A paycheck from an earlier payroll service compared with OpenBook's calculation.</summary>
/// <param name="CantCompare">Why there's nothing to compare (it sums up several paydays, a year without tables); null when it was compared.</param>
public sealed record PayComparison(IReadOnlyList<PayDifference> Lines, string? CantCompare)
{
    public bool Compared => CantCompare is null;

    public bool Matches => Compared && Lines.All(l => l.Matches);

    public IEnumerable<PayDifference> Differences => Lines.Where(l => !l.Matches);
}

/// <summary>A paycheck from before OpenBook on the comparison page.</summary>
public sealed record ComparedPaycheck(Paycheck Paycheck, string Employee, PayComparison Comparison);

/// <summary>
/// The parallel run (audit milestone 2): what an earlier payroll service withheld on a paycheck beside what OpenBook
/// works out for the same pay, line by line, with the likeliest reason for a difference. The pay and deductions are taken
/// as the old service had them, so what's compared is the taxes. Nothing here is saved or posted.
/// </summary>
public sealed class PayCompare(IPayrollStore store, PayrollService payroll, IClock clock, ICurrentUser user)
{
    public const decimal Tolerance = 0.02m;

    /// <summary>Whether a paycheck's period is one payday's of a schedule, not a quarter or the year so far.</summary>
    public static bool IsOnePeriod(PayFrequency frequency, DateOnly start, DateOnly end) => end.DayNumber - start.DayNumber + 1 <= frequency switch
    {
        PayFrequency.Weekly => 8,
        PayFrequency.Biweekly => 15,
        PayFrequency.Semimonthly => 17,
        _ => 32,
    };

    /// <summary>The paychecks from before OpenBook paid in a year, newest first, each compared.</summary>
    public async Task<IReadOnlyList<ComparedPaycheck>> YearAsync(int year, CancellationToken ct = default)
    {
        var employees = (await store.ListEmployeesAsync(ct)).ToDictionary(e => e.Id);
        var paychecks = (await store.ReadPaychecksAsync(PaycheckFilter.Year(year), ct)).Where(p => employees.ContainsKey(p.EmployeeId)).ToLookup(p => p.EmployeeId);
        var compared = new List<ComparedPaycheck>();
        foreach (var mine in paychecks.Where(g => g.Any(p => p.IsHistory)))
        {
            var employee = employees[mine.Key];
            var earlier = new List<Paycheck>();
            foreach (var paycheck in mine.OrderBy(p => p.PayDate).ThenBy(p => p.Number))
            {
                if (paycheck.IsHistory)
                    compared.Add(new ComparedPaycheck(paycheck, employee.SortName, await CompareAsync(paycheck, employee, earlier, null, ct)));
                earlier.Add(paycheck);
            }
        }

        return [.. compared.OrderByDescending(c => c.Paycheck.PayDate).ThenBy(c => c.Employee, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>The years with a paycheck from before OpenBook, newest first.</summary>
    public async Task<IReadOnlyList<int>> YearsAsync(CancellationToken ct = default) =>
        [.. (await store.ReadPaychecksAsync(new PaycheckFilter(Status: PaycheckStatus.Approved), ct)).Where(p => p.IsHistory).Select(p => p.PayDate.Year).Distinct().OrderDescending()];

    /// <summary>Notes that someone looked at the comparison and accepted it (or takes that back); recorded in the audit log.</summary>
    public Task<PayrollSettings> SetComparedAsync(bool accepted, CancellationToken ct = default) =>
        payroll.SetComparedAsync(accepted ? CompanyTime.TodayAt(clock.UtcNow, CompanyTime.Zone) : null, user.Actor, ct);

    /// <param name="old">The old service's paycheck, its taxes as it withheld them.</param>
    /// <param name="earlier">The employee's paychecks paid before it, for the year's limits as they stood then.</param>
    /// <param name="given">The employer taxes the old service's file had; null takes those that were typed over OpenBook's.</param>
    internal async Task<PayComparison> CompareAsync(Paycheck old, Employee employee, IReadOnlyCollection<Paycheck> earlier, IReadOnlySet<PayLineKind>? given, CancellationToken ct)
    {
        static PayComparison Cant(string why) => new([], why);
        if (!IsOnePeriod(employee.Frequency, old.PeriodStart, old.PeriodEnd))
            return Cant($"It covers {old.PeriodStart:d} to {old.PeriodEnd:d}, more than one {Name(employee.Frequency)} payday, so there's no single paycheck to work out.");
        if (PayrollTables.Federal.All(t => t.Year != old.PayDate.Year))
            return Cant($"This version of OpenBook has no federal tax tables for {old.PayDate.Year}.");

        var year = earlier.Where(p => p.PayDate.Year == old.PayDate.Year).ToList();
        var mine = Paycheck.Create(employee.Id, old.PeriodStart, old.PeriodEnd, old.PayDate, false, null, clock.UtcNow, user.Actor);
        // The pay and the deductions exactly as they were; every tax worked out.
        var typed = Enum.GetValues<PayLineKind>().Where(PayLineKinds.IsBenefit).ToDictionary(k => k, old.Amount);
        var (regular, overtime) = PayrollService.HoursOn(old);
        var salaried = employee.PayType == PayType.Salary;
        try
        {
            await payroll.FillAsync(mine, employee, new PaycheckDraft(employee.Id, old.PeriodStart, old.PeriodEnd, old.PayDate, Math.Min(regular, 400m), Math.Min(overtime, 400m),
                salaried ? old.Amount(PayLineKind.Salary) + old.Amount(PayLineKind.Regular) + TimeOff(old) : null, old.Amount(PayLineKind.Bonus), old.Amount(PayLineKind.Commission), typed,
                CashTips: old.Amount(PayLineKind.CashTips), ChargedTips: old.Amount(PayLineKind.ChargedTips),
                RegularAmount: salaried ? null : old.Amount(PayLineKind.Regular) + old.Amount(PayLineKind.Salary) + TimeOff(old), OvertimeAmount: old.Amount(PayLineKind.Overtime)),
                PayrollService.YearToDateOf(year, employee.WorkState), ct);
        }
        catch (DomainException ex)
        {
            return Cant(ex.Message);
        }

        var lines = new List<PayDifference>();
        foreach (var kind in Enum.GetValues<PayLineKind>().Where(k => PayLineKinds.IsEmployeeTax(k)
            || PayLineKinds.IsEmployerTax(k) && (given?.Contains(k) ?? old.Lines.Any(l => l.Kind == k && l.Overridden))))
        {
            var (theirs, ours) = (old.Amount(kind), mine.Amount(kind));
            if (theirs == 0m && ours == 0m)
                continue;
            var line = new PayDifference(kind, theirs, ours, null);
            lines.Add(line.Matches ? line : line with { Why = Why(kind, theirs, ours, old, mine, employee, year) });
        }

        return new PayComparison(lines, null);
    }

    private static decimal TimeOff(Paycheck p) => p.Lines.Where(l => PayLineKinds.IsTimeOff(l.Kind)).Sum(l => l.Amount);

    /// <summary>The likeliest reason for a difference, from what's on file: a clue to look into, not a finding.</summary>
    private static string? Why(PayLineKind kind, decimal theirs, decimal ours, Paycheck old, Paycheck mine, Employee employee, List<Paycheck> year)
    {
        static string N(decimal amount) => amount.ToString("N2", CultureInfo.CurrentCulture);
        // Social Security and Medicare are a fixed percent, so the tax says which wages it was on.
        (decimal Percent, decimal Wages)? flat = kind switch
        {
            PayLineKind.SocialSecurity or PayLineKind.EmployerSocialSecurity => (6.2m, mine.SocialSecurityWages),
            PayLineKind.Medicare or PayLineKind.EmployerMedicare => (1.45m, mine.MedicareWages),
            _ => null,
        };
        if (flat is { } f)
        {
            var taxed = decimal.Round(theirs / f.Percent * 100m, 0, MidpointRounding.AwayFromZero);
            return theirs == 0m ? "The old service withheld none. Check whether the employee or this pay is exempt."
                : taxed < f.Wages ? $"The old service taxed about {taxed:N0} of wages and OpenBook {N(f.Wages)}. A deduction taken before tax, such as health premiums or an HSA, may be in a column you left out or marked as after tax."
                : $"The old service taxed about {taxed:N0} of wages and OpenBook {N(f.Wages)}. A deduction marked as before tax may have been taken after it, or some pay isn't in the file.";
        }

        var bonus = old.Lines.Any(l => PayLineKinds.IsSupplemental(l.Kind));
        switch (kind)
        {
            case PayLineKind.FederalIncomeTax when !employee.HasW4:
                return $"There's no W-4 on {employee.Name}'s page, so OpenBook withholds as single with no adjustments. Type the W-4 the old service has.";
            case PayLineKind.FederalIncomeTax when theirs == 0m:
                return $"The old service withheld none. Check whether {employee.Name} claims exemption on the W-4.";
            case PayLineKind.FederalIncomeTax when bonus:
                return "This check has a bonus or commission. Services tax those at a flat 22% or together with the regular pay, and both are allowed.";
            case PayLineKind.FederalIncomeTax:
                return $"Compare the W-4 on {employee.Name}'s page with the one the old service has: filing status, step 2's box, dependents and any extra amount.";
            case PayLineKind.GeorgiaIncomeTax when !employee.HasG4:
                return $"There's no G-4 on {employee.Name}'s page, so OpenBook withholds as single with no allowances. Type the G-4 the old service has.";
            case PayLineKind.StateIncomeTax when !employee.HasStateW4:
                return $"There's no state certificate on {employee.Name}'s page, so OpenBook withholds as single with no allowances. Type the one the old service has.";
            case PayLineKind.GeorgiaIncomeTax or PayLineKind.StateIncomeTax:
                return $"Compare the state certificate on {employee.Name}'s page with the one the old service has. Some services also change to a new state rate later than others.";
            case PayLineKind.AdditionalMedicare:
                return "It starts once the year's Medicare wages pass 200,000. Check that every earlier paycheck of the year is here.";
        }

        if (kind is PayLineKind.Futa or PayLineKind.GeorgiaSuta or PayLineKind.StateUnemployment)
        {
            if (theirs == 0m && ours > 0m)
                return year.Count == 0
                    ? "The old service had already reached the year's wage limit. Bring in the year's earlier paychecks too."
                    : "The old service had already reached the year's wage limit, so an earlier paycheck of the year may be missing here.";
            var wages = kind == PayLineKind.Futa ? mine.FutaWages : kind == PayLineKind.GeorgiaSuta ? mine.GeorgiaSutaWages : mine.StateUnemploymentWages;
            if (wages > 0m && kind != PayLineKind.Futa)
                return $"On the same {N(wages)} of wages the old service's rate comes to {(theirs / wages * 100m).ToString("0.##", CultureInfo.CurrentCulture)}%. Compare it with the rate in Payroll settings.";
        }

        return null;
    }

    private static string Name(PayFrequency frequency) => frequency switch
    {
        PayFrequency.Weekly => "weekly",
        PayFrequency.Biweekly => "biweekly",
        PayFrequency.Semimonthly => "twice-a-month",
        _ => "monthly",
    };
}
