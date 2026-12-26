namespace OpenBook.Domain.Payroll;

/// <summary>
/// One approved paycheck's figures for a quarter's forms, from what it stored when it was approved (typed, imported or
/// calculated alike). <see cref="AdditionalMedicareWages"/> is the part of its Medicare wages above the employee's $200,000
/// for the year, worked out across the year's paychecks (<see cref="QuarterForms.AdditionalMedicareWages"/>). The last three
/// are for the year's forms (940, W-2, G-1003), and so are the deductions and tips after them (L10 P6).
/// </summary>
/// <param name="SocialSecurityTips">The tips in <paramref name="SocialSecurityWages"/> (941 line 5b, W-2 box 7).</param>
/// <param name="CafeteriaPlan">Cafeteria plan premiums and HSA contributions taken before tax: in the gross, not unemployment wages.</param>
/// <param name="EmployerContributions">What the employer paid into plans beside the pay (940 line 3 and 4).</param>
/// <param name="Benefits">The check's deductions and contributions by kind (W-2 box 12 and 13).</param>
/// <param name="Tips">All reported tips, cash and card (W-2 box 12 TP).</param>
/// <param name="QualifiedOvertime">The overtime premium (W-2 box 12 TT).</param>
/// <param name="UncollectedSocialSecurity">Social Security on tips the pay couldn't cover (941 line 9, W-2 box 12 A).</param>
/// <param name="UncollectedMedicare">Medicare on tips the pay couldn't cover (941 line 9, W-2 box 12 B).</param>
public sealed record QuarterCheck(
    Guid EmployeeId, DateOnly PayDate, DateOnly PeriodStart, DateOnly PeriodEnd, bool IsHistory, bool InGeorgia,
    decimal Gross, decimal FederalIncomeWages, decimal FederalIncomeTax, decimal SocialSecurityWages, decimal MedicareWages, decimal AdditionalMedicareWages,
    decimal SocialSecurity, decimal Medicare, decimal AdditionalMedicare, decimal EmployerSocialSecurity, decimal EmployerMedicare,
    decimal GeorgiaIncomeTax, decimal GeorgiaSutaWages, decimal GeorgiaSuta, decimal GeorgiaSutaAssessment,
    decimal FutaWages = 0m, decimal Futa = 0m, decimal GeorgiaIncomeWages = 0m,
    decimal SocialSecurityTips = 0m, decimal CafeteriaPlan = 0m, decimal EmployerContributions = 0m, IReadOnlyDictionary<PayLineKind, decimal>? Benefits = null,
    decimal Tips = 0m, decimal QualifiedOvertime = 0m, decimal UncollectedSocialSecurity = 0m, decimal UncollectedMedicare = 0m,
    string? WorkState = null, decimal StateUnemploymentWages = 0m, decimal StateUnemployment = 0m, decimal StateUnemploymentAssessment = 0m,
    decimal StateUnemploymentEmployee = 0m, decimal PaidLeaveWages = 0m, decimal PaidLeave = 0m, decimal PaidLeaveEmployer = 0m, decimal Cares = 0m, decimal Hours = 0m,
    decimal StateIncomeWages = 0m, decimal StateIncomeTax = 0m)
{
    /// <summary>What the check owes its state with no income tax's unemployment agency: the employer's tax, the assessment and the employee's share (L10 P7).</summary>
    public decimal StateUnemploymentOwed => StateUnemployment + StateUnemploymentAssessment + StateUnemploymentEmployee;

    /// <summary>The check's amount of a deduction or contribution.</summary>
    public decimal Benefit(PayLineKind kind) => Benefits?.GetValueOrDefault(kind) ?? 0m;

    /// <summary>What the check adds to the 941's tax liability: income tax withheld and both shares of Social Security and Medicare.</summary>
    public decimal Liability941 => FederalIncomeTax + SocialSecurity + Medicare + AdditionalMedicare + EmployerSocialSecurity + EmployerMedicare;

    public bool Covers(DateOnly day) => PeriodStart <= day && day <= PeriodEnd;
}

/// <summary>Part 3 of the 941: the last day wages were paid when the business stopped paying them in the quarter (line 17), and a seasonal employer (line 18).</summary>
public sealed record Form941Part3(DateOnly? WagesStoppedOn, bool Seasonal);

/// <summary>Which box of the 941's line 16 applies.</summary>
public enum Form941Schedule
{
    /// <summary>Line 12 under $2,500 (this quarter, or the last with this one under $100,000) and no $100,000 day: no liability record.</summary>
    UnderLimit,

    /// <summary>A monthly depositor all quarter: the liability for each month.</summary>
    Monthly,

    /// <summary>A semiweekly depositor for any part of the quarter: Schedule B, the liability for each payday.</summary>
    Semiweekly,
}

/// <summary>
/// Form 941's figures for one quarter, line by line (Rev. March 2026). Line 9 holds only the uncollected Social Security
/// and Medicare on tips. Lines OpenBook has no data for (5f tips under section 3121(q), 8 third-party sick pay, group-term
/// life on line 9, 11 the research credit) are 0; the guide says so.
/// </summary>
public sealed class Form941
{
    public const decimal SocialSecurityRate = 0.124m;
    public const decimal MedicareRate = 0.029m;
    public const decimal AdditionalMedicareRate = 0.009m;

    private Form941() { }

    public int Year { get; private init; }
    public int Quarter { get; private init; }

    /// <summary>Line 1: employees paid for the pay period that includes the 12th of the quarter's last month, whenever it was paid.</summary>
    public int Employees { get; private init; }

    /// <summary>Line 2.</summary>
    public decimal Wages { get; private init; }

    /// <summary>Line 3.</summary>
    public decimal FederalIncomeTax { get; private init; }

    /// <summary>Line 4: none of the wages were subject to Social Security or Medicare.</summary>
    public bool NoSocialSecurityOrMedicare { get; private init; }

    /// <summary>Line 5a, both columns: Social Security wages other than tips.</summary>
    public decimal SocialSecurityWages { get; private init; }
    public decimal SocialSecurityTax { get; private init; }

    /// <summary>Line 5b, both columns: tips employees reported, up to the wage base.</summary>
    public decimal SocialSecurityTips { get; private init; }
    public decimal SocialSecurityTipsTax { get; private init; }

    /// <summary>Line 5c, both columns.</summary>
    public decimal MedicareWages { get; private init; }
    public decimal MedicareTax { get; private init; }

    /// <summary>Line 5d, both columns.</summary>
    public decimal AdditionalMedicareWages { get; private init; }
    public decimal AdditionalMedicareTax { get; private init; }

    /// <summary>Line 5e.</summary>
    public decimal SocialSecurityAndMedicare { get; private init; }

    /// <summary>Line 6.</summary>
    public decimal TaxesBeforeAdjustments { get; private init; }

    /// <summary>Line 7: what was really withheld from employees for Social Security and Medicare, less the employee share of line 5e.</summary>
    public decimal FractionsOfCents { get; private init; }

    /// <summary>Line 9: the employee's Social Security and Medicare on tips the pay couldn't cover, taken off (negative).</summary>
    public decimal TipsAdjustment { get; private init; }

    /// <summary>Line 10, and line 12 (no credit on line 11).</summary>
    public decimal TotalTaxes { get; private init; }

    /// <summary>Line 13: deposits recorded for the quarter.</summary>
    public decimal Deposits { get; private init; }

    /// <summary>Line 14.</summary>
    public decimal BalanceDue { get; private init; }

    /// <summary>Line 15.</summary>
    public decimal Overpayment { get; private init; }

    public Form941Schedule Schedule { get; private init; }

    /// <summary>Line 16's three months (monthly depositors), adding up to line 12.</summary>
    public IReadOnlyList<decimal> MonthLiability { get; private init; } = [];

    /// <summary>Schedule B: the liability on each payday, adding up to line 12.</summary>
    public IReadOnlyList<(DateOnly Day, decimal Amount)> DayLiability { get; private init; } = [];

    /// <summary>
    /// Rounding put on the last payday so the months and Schedule B add up to line 12: the employer's share on the
    /// return is worked out on the quarter's wages, the paychecks' share check by check.
    /// </summary>
    public decimal RoundingOnLastDay { get; private init; }

    public IReadOnlyList<string> Warnings { get; private init; } = [];

    /// <param name="checks">The quarter's paychecks, with any later ones: line 1 goes by the pay period, which may be paid in the next quarter.</param>
    /// <param name="priorQuarterTotal">Line 12 of the quarter before, when OpenBook has it, for the $2,500 rule.</param>
    /// <param name="semiweeklyAlready">A $100,000 day in an earlier quarter made the business semiweekly (<see cref="Deposits.SemiweeklySince100000Day"/>).</param>
    public static Form941 Build(int year, int quarter, IReadOnlyList<QuarterCheck> checks, decimal deposits, DepositSchedule schedule, decimal? priorQuarterTotal,
        bool semiweeklyAlready = false)
    {
        ArgumentNullException.ThrowIfNull(checks);
        var (start, end) = (PayrollCalendar.QuarterStart(year, quarter), PayrollCalendar.QuarterEnd(year, quarter));
        var mine = checks.Where(c => c.PayDate >= start && c.PayDate <= end).ToList();
        var warnings = new List<string>();
        var line1Date = PayrollCalendar.Line1Date(year, quarter);
        var ssTips = mine.Sum(c => c.SocialSecurityTips);
        var ssWages = mine.Sum(c => c.SocialSecurityWages) - ssTips;
        var medWages = mine.Sum(c => c.MedicareWages);
        var addWages = mine.Sum(c => c.AdditionalMedicareWages);
        var ss = Cents(ssWages * SocialSecurityRate);
        var ssTipsTax = Cents(ssTips * SocialSecurityRate);
        var med = Cents(medWages * MedicareRate);
        var add = Cents(addWages * AdditionalMedicareRate);
        var line5e = ss + ssTipsTax + med + add;
        var fit = mine.Sum(c => c.FederalIncomeTax);
        // The employer's share on the return is its rate on the quarter's wages; the rest of 5e is the employee's, which
        // line 7 squares with what the paychecks really withheld.
        var employerShare = Cents((ssWages + ssTips) * SocialSecurityRate / 2m) + Cents(medWages * MedicareRate / 2m);
        var uncollected = mine.Sum(c => c.UncollectedSocialSecurity + c.UncollectedMedicare);
        var withheld = mine.Sum(c => c.SocialSecurity + c.Medicare + c.AdditionalMedicare) + uncollected;
        var line7 = mine.Count == 0 ? 0m : withheld - (line5e - employerShare);
        var line6 = fit + line5e;
        var total = line6 + line7 - uncollected;
        if (Math.Abs(line7) > 1m)
            warnings.Add($"Line 7 (fractions of cents) is {line7:N2}. Rounding is usually a few cents; a bigger amount means a paycheck's Social Security or Medicare was typed differently from its wages. Check the paychecks before filing.");

        var nextDay = Payroll.Deposits.Federal(mine.Select(c => new Liability(c.PayDate, c.Liability941)), schedule).Deposits.Any(d => d.Kind == DepositKind.NextDay);
        // The prior quarter's $2,500 doesn't help a quarter of $100,000 or more: it needs a record of its liability (line 16).
        var form941Schedule = !nextDay && (total < Payroll.Deposits.WithReturnLimit
                || priorQuarterTotal < Payroll.Deposits.WithReturnLimit && total < Payroll.Deposits.NextDayThreshold)
            ? Form941Schedule.UnderLimit
            : schedule == DepositSchedule.Semiweekly || nextDay || semiweeklyAlready ? Form941Schedule.Semiweekly : Form941Schedule.Monthly;
        if (schedule == DepositSchedule.WithReturn && form941Schedule != Form941Schedule.UnderLimit)
            warnings.Add($"Line 12 is {total:N2}: over {Payroll.Deposits.WithReturnLimit:N0}, so these taxes should have been deposited monthly. The months are filled in below; set the deposit schedule in Payroll settings.");

        var days = mine.GroupBy(c => c.PayDate).OrderBy(g => g.Key).Select(g => (Day: g.Key, Amount: g.Sum(c => c.Liability941))).ToList();
        var rounding = days.Count == 0 ? 0m : total - days.Sum(d => d.Amount);
        if (days.Count > 0 && rounding != 0m)
            days[^1] = (days[^1].Day, days[^1].Amount + rounding);
        var months = Enumerable.Range(0, 3).Select(m => days.Where(d => d.Day.Month == start.Month + m).Sum(d => d.Amount)).ToList();
        if (mine.Any(c => c.IsHistory))
            warnings.Add("Some paychecks this quarter are from before OpenBook. Record the deposits your previous payroll service made for them (Pay liabilities, Record a payment, made outside OpenBook) so line 13 counts them.");

        var line14 = Math.Max(0m, total - deposits);
        if (line14 >= 1m && form941Schedule != Form941Schedule.UnderLimit)
            warnings.Add($"Deposits are {line14:N2} short of the quarter's taxes. A depositor pays this by the return's due date; a late deposit can bring a penalty. Record any deposit already made under Pay liabilities.");

        return new Form941
        {
            Year = year,
            Quarter = quarter,
            Employees = checks.Where(c => c.Covers(line1Date)).Select(c => c.EmployeeId).Distinct().Count(),
            Wages = mine.Sum(c => c.FederalIncomeWages),
            FederalIncomeTax = fit,
            NoSocialSecurityOrMedicare = mine.Count > 0 && ssWages + ssTips == 0m && medWages == 0m,
            SocialSecurityWages = ssWages,
            SocialSecurityTax = ss,
            SocialSecurityTips = ssTips,
            SocialSecurityTipsTax = ssTipsTax,
            MedicareWages = medWages,
            MedicareTax = med,
            AdditionalMedicareWages = addWages,
            AdditionalMedicareTax = add,
            SocialSecurityAndMedicare = line5e,
            TaxesBeforeAdjustments = line6,
            FractionsOfCents = line7,
            TipsAdjustment = -uncollected,
            TotalTaxes = total,
            Deposits = deposits,
            BalanceDue = line14,
            Overpayment = Math.Max(0m, deposits - total),
            Schedule = form941Schedule,
            MonthLiability = months,
            DayLiability = days,
            RoundingOnLastDay = rounding,
            Warnings = warnings,
        };
    }

    private static decimal Cents(decimal amount) => decimal.Round(amount, 2, MidpointRounding.AwayFromZero);
}

/// <summary>Georgia's G-7 for one quarter: withholding by month, what was paid for each month, and for semiweekly payers each payday.</summary>
public sealed record FormG7(
    int Year, int Quarter, GeorgiaPayer Payer, IReadOnlyList<decimal> Withheld, IReadOnlyList<decimal> Paid, IReadOnlyList<(DateOnly Day, decimal Amount)> Paydays)
{
    public decimal TotalWithheld => Withheld.Sum();
    public decimal TotalPaid => Paid.Sum();
    public decimal BalanceDue => Math.Max(0m, TotalWithheld - TotalPaid);

    /// <param name="payments">Each Georgia withholding payment recorded for the quarter, by the last day of the period it paid for.</param>
    public static FormG7 Build(int year, int quarter, IReadOnlyList<QuarterCheck> checks, IReadOnlyList<(DateOnly PeriodEnd, decimal Amount)> payments, GeorgiaPayer payer)
    {
        ArgumentNullException.ThrowIfNull(checks);
        ArgumentNullException.ThrowIfNull(payments);
        var start = PayrollCalendar.QuarterStart(year, quarter);
        var end = PayrollCalendar.QuarterEnd(year, quarter);
        var mine = checks.Where(c => c.PayDate >= start && c.PayDate <= end && c.GeorgiaIncomeTax != 0m).ToList();
        return new FormG7(year, quarter, payer,
            [.. Enumerable.Range(0, 3).Select(m => mine.Where(c => c.PayDate.Month == start.Month + m).Sum(c => c.GeorgiaIncomeTax))],
            [.. Enumerable.Range(0, 3).Select(m => payments.Where(p => p.PeriodEnd >= start && p.PeriodEnd <= end && p.PeriodEnd.Month == start.Month + m).Sum(p => p.Amount))],
            [.. mine.GroupBy(c => c.PayDate).OrderBy(g => g.Key).Select(g => (g.Key, g.Sum(c => c.GeorgiaIncomeTax)))]);
    }
}

/// <summary>One employee's line on the DOL-4: the quarter's gross wages, the part over the year's wage base, and the taxable rest.</summary>
public sealed record Dol4Row(Guid EmployeeId, decimal Gross, decimal Taxable)
{
    public decimal Excess => Gross - Taxable;
}

/// <summary>
/// Georgia's DOL-4 for one quarter: each employee's wages, the covered workers in the pay period that includes the 12th
/// of each month, and the contributions and administrative assessment at the company's rate.
/// </summary>
/// <param name="PaycheckTotals">What the paychecks took, shown instead when no one rate gives it (the settings' rate is already a later year's).</param>
public sealed record FormDol4(
    int Year, int Quarter, IReadOnlyList<Dol4Row> Rows, IReadOnlyList<int> Workers, decimal RatePercent, decimal AssessmentPercent,
    decimal OnPaychecks, (decimal Contributions, decimal Assessment)? PaycheckTotals = null)
{
    public decimal Gross => Rows.Sum(r => r.Gross);
    public decimal Excess => Rows.Sum(r => r.Excess);
    public decimal Taxable => Rows.Sum(r => r.Taxable);
    public decimal Contributions => PaycheckTotals?.Contributions ?? decimal.Round(Taxable * RatePercent / 100m, 2, MidpointRounding.AwayFromZero);
    public decimal Assessment => PaycheckTotals?.Assessment ?? decimal.Round(Taxable * AssessmentPercent / 100m, 2, MidpointRounding.AwayFromZero);
    public decimal Total => Contributions + Assessment;

    public static FormDol4 Build(int year, int quarter, IReadOnlyList<QuarterCheck> checks, decimal ratePercent, decimal assessmentPercent, bool paycheckTotals = false)
    {
        ArgumentNullException.ThrowIfNull(checks);
        var start = PayrollCalendar.QuarterStart(year, quarter);
        var end = PayrollCalendar.QuarterEnd(year, quarter);
        var mine = checks.Where(c => c.PayDate >= start && c.PayDate <= end && c.InGeorgia).ToList();
        return new FormDol4(year, quarter,
            [.. mine.GroupBy(c => c.EmployeeId).Select(g => new Dol4Row(g.Key, g.Sum(c => c.Gross - c.CafeteriaPlan), g.Sum(c => c.GeorgiaSutaWages)))],
            [.. Enumerable.Range(0, 3).Select(m => checks.Where(c => c.InGeorgia && c.Covers(new DateOnly(year, start.Month + m, 12))).Select(c => c.EmployeeId).Distinct().Count())],
            ratePercent, assessmentPercent, mine.Sum(c => c.GeorgiaSuta + c.GeorgiaSutaAssessment),
            paycheckTotals ? (mine.Sum(c => c.GeorgiaSuta), mine.Sum(c => c.GeorgiaSutaAssessment)) : null);
    }
}

public static class QuarterForms
{
    /// <summary>
    /// The one rate, in percent with up to four decimals, that gives every paycheck's tax on its taxable wages to the cent;
    /// null when none does (a tax was typed over, or the rate changed). The fewest decimals win, as notices print them.
    /// </summary>
    public static decimal? RateUsed(IReadOnlyCollection<(decimal Wages, decimal Tax)> paychecks)
    {
        ArgumentNullException.ThrowIfNull(paychecks);
        var wages = paychecks.Sum(p => p.Wages);
        if (wages <= 0m)
            return null;
        return Enumerable.Range(2, 3).Select(decimals => (decimal?)decimal.Round(paychecks.Sum(p => p.Tax) / wages * 100m, decimals, MidpointRounding.AwayFromZero))
            .FirstOrDefault(rate => paychecks.All(p => decimal.Round(p.Wages * rate!.Value / 100m, 2, MidpointRounding.AwayFromZero) == p.Tax));
    }

    /// <summary>
    /// Each paycheck's Medicare wages above the employee's $200,000 for the calendar year (941 line 5d), in the order the
    /// paychecks were paid. <paramref name="checks"/> is the year's approved paychecks in pay order.
    /// </summary>
    public static IReadOnlyDictionary<Guid, decimal> AdditionalMedicareWages(IEnumerable<(Guid PaycheckId, Guid EmployeeId, int Year, decimal MedicareWages)> checks, decimal threshold)
    {
        ArgumentNullException.ThrowIfNull(checks);
        var result = new Dictionary<Guid, decimal>();
        var soFar = new Dictionary<(Guid, int), decimal>();
        foreach (var c in checks)
        {
            var before = soFar.GetValueOrDefault((c.EmployeeId, c.Year));
            var after = before + c.MedicareWages;
            result[c.PaycheckId] = Math.Max(0m, after - Math.Max(threshold, before));
            soFar[(c.EmployeeId, c.Year)] = after;
        }

        return result;
    }
}
