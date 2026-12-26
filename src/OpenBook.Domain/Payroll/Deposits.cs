namespace OpenBook.Domain.Payroll;

/// <summary>The federal deposit schedule for Form 941 taxes (Pub 15 section 11), which the business sets from its lookback period.</summary>
public enum DepositSchedule
{
    /// <summary>$50,000 or less in the lookback period (and every new employer's first year): a month's taxes by the 15th of the next.</summary>
    Monthly,

    /// <summary>More than $50,000: Wednesday to Friday paydays by the next Wednesday, Saturday to Tuesday by the next Friday.</summary>
    Semiweekly,

    /// <summary>Under $2,500 a quarter (this one or the one before): paid with the 941 instead of deposited.</summary>
    WithReturn,
}

/// <summary>Georgia's withholding payer types (Rule 560-7-8-.33), from the business's own lookback period.</summary>
public enum GeorgiaPayer
{
    /// <summary>$50,000 or less: a month's withholding by the 15th of the next.</summary>
    Monthly,

    /// <summary>More than $50,000: the same Wednesday and Friday days as the IRS.</summary>
    Semiweekly,

    /// <summary>$200 or less a month: the quarter's withholding with its G-7.</summary>
    Quarterly,
}

/// <summary>Who payroll taxes are owed to, and the return they go with.</summary>
public enum PayrollAgency
{
    /// <summary>Federal income tax withheld, Social Security and Medicare: Form 941.</summary>
    Irs941,

    /// <summary>FUTA: Form 940.</summary>
    Irs940,

    /// <summary>Georgia income tax withheld: the Department of Revenue's G-7.</summary>
    GeorgiaRevenue,

    /// <summary>Georgia unemployment and its assessment: the Department of Labor's DOL-4.</summary>
    GeorgiaLabor,

    // A state with no income tax's unemployment, with its report (L10 P7). Stored by name (at most 20 letters).
    UnemploymentAK,
    UnemploymentFL,
    UnemploymentNV,
    UnemploymentNH,
    UnemploymentSD,
    UnemploymentTN,
    UnemploymentTX,
    UnemploymentWA,
    UnemploymentWY,

    /// <summary>Washington's Paid Family and Medical Leave premiums, the employee's and the employer's.</summary>
    WashingtonPaidLeave,

    /// <summary>Washington's WA Cares Fund premiums (paid separately from paid leave, on the same report).</summary>
    WashingtonCares,

    // A state with income tax other than Georgia (L10 P9): its unemployment, and its income tax withheld. Stored by name.
    UnemploymentNC,
    WithholdingNC,
    UnemploymentSC,
    WithholdingSC,
    UnemploymentAL,
    WithholdingAL,
    UnemploymentIL,
    WithholdingIL,
    UnemploymentVA,
    WithholdingVA,
    UnemploymentAZ,
    WithholdingAZ,
}

public enum DepositKind
{
    Monthly,
    Semiweekly,

    /// <summary>With the quarter's return.</summary>
    Quarterly,

    /// <summary>$100,000 or more on a day: the next business day.</summary>
    NextDay,
}

/// <summary>A day's tax owed to one agency: the pay date and the amount.</summary>
public sealed record Liability(DateOnly PayDate, decimal Amount);

/// <summary>
/// One deposit owed: the paydays it covers (<see cref="PeriodStart"/> to <see cref="PeriodEnd"/>, inside one quarter),
/// when it's due and how much. <see cref="Carried"/> marks FUTA that isn't due yet because the year's undeposited FUTA is
/// still $500 or less; it's shown as due with the fourth quarter's, though a later quarter may bring it forward.
/// </summary>
public sealed record DepositDue(PayrollAgency Agency, DateOnly PeriodStart, DateOnly PeriodEnd, DateOnly Due, decimal Amount, DepositKind Kind, bool Carried = false);

public sealed record DepositPlan(IReadOnlyList<DepositDue> Deposits, IReadOnlyList<string> Warnings);

/// <summary>
/// When payroll taxes are due, from the paydays' amounts and the schedules the business sets. Pure, so the tests check
/// it against the examples in Pub 15 and Notice 931. The deposit rules follow the dates wages were paid, not the pay periods.
/// </summary>
public static class Deposits
{
    public const decimal NextDayThreshold = 100_000m;
    public const decimal WithReturnLimit = 2_500m;
    public const decimal FutaCarryLimit = 500m;

    /// <summary>
    /// Whether a $100,000 day before <paramref name="quarterStart"/>, that year or the year before, already made the
    /// business a semiweekly depositor for the quarter, whatever schedule is set.
    /// </summary>
    public static bool SemiweeklySince100000Day(IEnumerable<Liability> liabilities, DepositSchedule schedule, DateOnly quarterStart) =>
        Federal(liabilities.Where(l => l.PayDate < quarterStart), schedule).Deposits.Any(d => d.Kind == DepositKind.NextDay && d.PeriodEnd.Year >= quarterStart.Year - 1);

    /// <summary>
    /// Form 941 taxes. A Wednesday-to-Friday or Saturday-to-Tuesday period that crosses a quarter's end is two deposits
    /// (due the same day). $100,000 accumulated in a deposit period is due the next business day, and the accumulating
    /// starts again; a monthly depositor who reaches it is semiweekly from the next day for the rest of that year and the next.
    /// </summary>
    public static DepositPlan Federal(IEnumerable<Liability> liabilities, DepositSchedule schedule)
    {
        var deposits = new List<DepositDue>();
        var warnings = new List<string>();
        DateOnly? switched = null;
        Bucket? open = null;
        foreach (var (day, amount) in Days(liabilities))
        {
            var effective = switched is { } s && day > s && day.Year <= s.Year + 1 ? DepositSchedule.Semiweekly : schedule;
            var (start, end, nominalEnd) = Window(day, effective);
            if (open is not null && (open.Start != start || open.Schedule != effective))
                Close(open);
            open ??= new Bucket(effective, start, end, nominalEnd);
            open.Add(day, amount);
            if (open.Amount >= NextDayThreshold)
            {
                deposits.Add(new(PayrollAgency.Irs941, open.First!.Value, day, PayrollCalendar.NextBusinessDay(day, HolidayCalendar.DistrictOfColumbia), open.Amount, DepositKind.NextDay));
                if (effective == DepositSchedule.Monthly && switched is null)
                {
                    switched = day;
                    warnings.Add($"{open.Amount:N2} of 941 taxes built up by {day:MMM d, yyyy}, so it was due the next business day, and from {day.AddDays(1):MMM d} you're a semiweekly depositor for the rest of {day.Year} and all of {day.Year + 1}. Change the deposit schedule in Payroll settings for {day.Year + 1}.");
                }

                open = new Bucket(effective, start, end, nominalEnd);
            }
        }

        if (open is not null)
            Close(open);
        if (schedule == DepositSchedule.WithReturn)
        {
            foreach (var quarter in deposits.Where(d => d.Kind == DepositKind.Quarterly).GroupBy(d => (d.PeriodStart.Year, PayrollCalendar.QuarterOf(d.PeriodStart))))
            {
                var total = quarter.Sum(d => d.Amount);
                if (total >= WithReturnLimit)
                    warnings.Add($"941 taxes for quarter {quarter.Key.Item2} of {quarter.Key.Year} come to {total:N2}. Paying them with the return is allowed only when this quarter's or the last quarter's total is under {WithReturnLimit:N0}; otherwise they're deposited monthly. Check the deposit schedule in Payroll settings.");
            }
        }

        return new([.. deposits.OrderBy(d => d.Due).ThenBy(d => d.PeriodStart)], warnings);

        void Close(Bucket b)
        {
            open = null;
            if (b.First is null)
                return;
            var due = b.Schedule switch
            {
                DepositSchedule.Monthly => PayrollCalendar.OnOrAfter(new DateOnly(b.Start.Year, b.Start.Month, 15).AddMonths(1), HolidayCalendar.DistrictOfColumbia),
                // At least 3 business days after the semiweekly period closes: Wednesday after a Friday, Friday after a Tuesday,
                // a day more for each holiday among them.
                DepositSchedule.Semiweekly => PayrollCalendar.AddBusinessDays(b.NominalEnd, 3, HolidayCalendar.DistrictOfColumbia),
                _ => PayrollCalendar.QuarterReturnDue(b.Start.Year, PayrollCalendar.QuarterOf(b.Start), HolidayCalendar.DistrictOfColumbia),
            };
            var kind = b.Schedule switch
            {
                DepositSchedule.Monthly => DepositKind.Monthly,
                DepositSchedule.Semiweekly => DepositKind.Semiweekly,
                _ => DepositKind.Quarterly,
            };
            deposits.Add(new(PayrollAgency.Irs941, b.First.Value, b.Last!.Value, due, b.Amount, kind));
        }
    }

    /// <summary>
    /// Georgia withholding: monthly by the 15th, semiweekly by the next Wednesday or Friday, quarterly with the G-7; a
    /// payday whose withholding is more than $100,000 by the next business day.
    /// </summary>
    public static DepositPlan Georgia(IEnumerable<Liability> liabilities, GeorgiaPayer payer)
    {
        const HolidayCalendar Ga = HolidayCalendar.Georgia;
        var deposits = new List<DepositDue>();
        var schedule = payer switch
        {
            GeorgiaPayer.Monthly => DepositSchedule.Monthly,
            GeorgiaPayer.Semiweekly => DepositSchedule.Semiweekly,
            _ => DepositSchedule.WithReturn,
        };
        foreach (var group in Days(liabilities).GroupBy(d => Window(d.Day, schedule)))
        {
            var (start, _, nominalEnd) = group.Key;
            var rest = new List<(DateOnly Day, decimal Amount)>();
            foreach (var d in group)
            {
                if (d.Amount > NextDayThreshold)
                    deposits.Add(new(PayrollAgency.GeorgiaRevenue, d.Day, d.Day, PayrollCalendar.NextBusinessDay(d.Day, Ga), d.Amount, DepositKind.NextDay));
                else
                    rest.Add(d);
            }

            if (rest.Count == 0)
                continue;
            var (due, kind) = payer switch
            {
                GeorgiaPayer.Monthly => (PayrollCalendar.OnOrAfter(new DateOnly(start.Year, start.Month, 15).AddMonths(1), Ga), DepositKind.Monthly),
                // Wednesday to Friday paydays by the following Wednesday, Saturday to Tuesday by the following Friday.
                GeorgiaPayer.Semiweekly => (PayrollCalendar.OnOrAfter(nominalEnd.AddDays(nominalEnd.DayOfWeek == DayOfWeek.Friday ? 5 : 3), Ga), DepositKind.Semiweekly),
                _ => (PayrollCalendar.QuarterReturnDue(start.Year, PayrollCalendar.QuarterOf(start), Ga), DepositKind.Quarterly),
            };
            deposits.Add(new(PayrollAgency.GeorgiaRevenue, rest[0].Day, rest[^1].Day, due, rest.Sum(r => r.Amount), kind));
        }

        return new([.. deposits.OrderBy(d => d.Due).ThenBy(d => d.PeriodStart)], []);
    }

    /// <summary>
    /// A state with income tax's withholding other than Georgia's (L10 P9), on its payer type: a month's by its day of the
    /// next month, a Wednesday-to-Friday or Saturday-to-Tuesday period's by the next Wednesday or Friday, or a quarter's
    /// with its return (see <see cref="PayrollStates.WithholdingDue"/>).
    /// </summary>
    public static DepositPlan StateWithholding(IncomeTaxState state, IEnumerable<Liability> liabilities, StatePayer payer)
    {
        ArgumentNullException.ThrowIfNull(state);
        var schedule = payer switch
        {
            StatePayer.Monthly => DepositSchedule.Monthly,
            StatePayer.Semiweekly => DepositSchedule.Semiweekly,
            _ => DepositSchedule.WithReturn,
        };
        var kind = payer switch
        {
            StatePayer.Monthly => DepositKind.Monthly,
            StatePayer.Semiweekly => DepositKind.Semiweekly,
            _ => DepositKind.Quarterly,
        };
        return new([.. Days(liabilities).GroupBy(d => Window(d.Day, schedule))
            .Select(g => new DepositDue(state.Withholding, g.First().Day, g.Last().Day, PayrollStates.WithholdingDue(state, payer, g.Key.Start, g.Key.NominalEnd),
                g.Sum(d => d.Amount), kind))
            .OrderBy(d => d.Due).ThenBy(d => d.PeriodStart)], []);
    }

    /// <summary>
    /// FUTA (Pub 15 section 14): a quarter's FUTA, with any carried from earlier quarters of the year, is deposited by the
    /// end of the next month once it's over $500, else carried on; whatever's left after the fourth quarter is due by
    /// January 31 (and may be paid with Form 940 when it's $500 or less).
    /// </summary>
    public static DepositPlan Futa(IEnumerable<Liability> liabilities)
    {
        var deposits = new List<DepositDue>();
        foreach (var year in Days(liabilities).GroupBy(d => d.Day.Year))
        {
            var byQuarter = year.GroupBy(d => PayrollCalendar.QuarterOf(d.Day)).ToDictionary(g => g.Key, g => g.Sum(d => d.Amount));
            var lastQuarter = byQuarter.Keys.Max();
            var carried = 0m;
            DateOnly? from = null;
            for (var q = 1; q <= lastQuarter; q++)
            {
                if (byQuarter.TryGetValue(q, out var amount))
                {
                    from ??= year.Where(d => PayrollCalendar.QuarterOf(d.Day) == q).Min(d => d.Day);
                    carried += amount;
                }

                if (carried > FutaCarryLimit || q == 4 && carried > 0m)
                {
                    deposits.Add(new(PayrollAgency.Irs940, from!.Value, PayrollCalendar.QuarterEnd(year.Key, q),
                        PayrollCalendar.QuarterReturnDue(year.Key, q, HolidayCalendar.DistrictOfColumbia), carried, DepositKind.Quarterly));
                    (carried, from) = (0m, null);
                }
            }

            if (carried > 0m)
            {
                deposits.Add(new(PayrollAgency.Irs940, from!.Value, PayrollCalendar.QuarterEnd(year.Key, lastQuarter),
                    PayrollCalendar.QuarterReturnDue(year.Key, 4, HolidayCalendar.DistrictOfColumbia), carried, DepositKind.Quarterly, Carried: true));
            }
        }

        return new([.. deposits.OrderBy(d => d.Due).ThenBy(d => d.PeriodStart)], []);
    }

    /// <summary>
    /// A state's quarterly tax paid with its report (L10 P7): each quarter's by <paramref name="due"/> (the last day of the
    /// month after it, moved as the state's rules say).
    /// </summary>
    public static DepositPlan Quarterly(PayrollAgency agency, IEnumerable<Liability> liabilities, Func<int, int, DateOnly> due) =>
        new([.. Days(liabilities).GroupBy(d => (d.Day.Year, Quarter: PayrollCalendar.QuarterOf(d.Day)))
            .Select(g => new DepositDue(agency, g.Min(d => d.Day), g.Max(d => d.Day), due(g.Key.Year, g.Key.Quarter), g.Sum(d => d.Amount), DepositKind.Quarterly))
            .OrderBy(d => d.Due)], []);

    /// <summary>Georgia unemployment and its assessment: each quarter's with its DOL-4, by the end of the next month.</summary>
    public static DepositPlan Unemployment(IEnumerable<Liability> liabilities) =>
        new([.. Days(liabilities).GroupBy(d => (d.Day.Year, Quarter: PayrollCalendar.QuarterOf(d.Day)))
            .Select(g => new DepositDue(PayrollAgency.GeorgiaLabor, g.Min(d => d.Day), g.Max(d => d.Day),
                PayrollCalendar.QuarterReturnDue(g.Key.Year, g.Key.Quarter, HolidayCalendar.Georgia), g.Sum(d => d.Amount), DepositKind.Quarterly))
            .OrderBy(d => d.Due)], []);

    /// <summary>The deposit period a payday falls in: its first and last day inside the quarter, and the last day it would have without the quarter's end.</summary>
    internal static (DateOnly Start, DateOnly End, DateOnly NominalEnd) Window(DateOnly day, DepositSchedule schedule)
    {
        var quarter = PayrollCalendar.QuarterOf(day);
        var (qStart, qEnd) = (PayrollCalendar.QuarterStart(day.Year, quarter), PayrollCalendar.QuarterEnd(day.Year, quarter));
        switch (schedule)
        {
            case DepositSchedule.Monthly:
                var month = new DateOnly(day.Year, day.Month, 1);
                return (month, month.AddMonths(1).AddDays(-1), month.AddMonths(1).AddDays(-1));
            case DepositSchedule.Semiweekly:
                // Wednesday to Friday, or Saturday to Tuesday.
                var wednesdayToFriday = day.DayOfWeek is DayOfWeek.Wednesday or DayOfWeek.Thursday or DayOfWeek.Friday;
                var start = wednesdayToFriday
                    ? day.AddDays(-((int)day.DayOfWeek - (int)DayOfWeek.Wednesday))
                    : day.AddDays(-(((int)day.DayOfWeek - (int)DayOfWeek.Saturday + 7) % 7));
                var end = start.AddDays(wednesdayToFriday ? 2 : 3);
                return (start < qStart ? qStart : start, end > qEnd ? qEnd : end, end);
            default:
                return (qStart, qEnd, qEnd);
        }
    }

    private static List<(DateOnly Day, decimal Amount)> Days(IEnumerable<Liability> liabilities) =>
        [.. liabilities.GroupBy(l => l.PayDate).Select(g => (Day: g.Key, Amount: g.Sum(l => l.Amount))).Where(d => d.Amount != 0m).OrderBy(d => d.Day)];

    private sealed class Bucket(DepositSchedule schedule, DateOnly start, DateOnly end, DateOnly nominalEnd)
    {
        public DepositSchedule Schedule { get; } = schedule;
        public DateOnly Start { get; } = start;
        public DateOnly End { get; } = end;
        public DateOnly NominalEnd { get; } = nominalEnd;
        public decimal Amount { get; private set; }
        public DateOnly? First { get; private set; }
        public DateOnly? Last { get; private set; }

        public void Add(DateOnly day, decimal amount)
        {
            First ??= day;
            Last = day;
            Amount += amount;
        }
    }
}
