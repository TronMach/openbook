using OpenBook.Domain.Common;

namespace OpenBook.Domain.Payroll;

/// <summary>How often an employee is paid. The value is the number of pay periods in a year (Pub 15-T, Worksheet 1A line 1b).</summary>
public enum PayFrequency
{
    Weekly = 52,
    Biweekly = 26,
    Semimonthly = 24,
    Monthly = 12,
}

/// <summary>The federal filing status from Form W-4 step 1(c); married filing separately withholds as single.</summary>
public enum FederalFilingStatus
{
    SingleOrSeparate,
    MarriedJointly,
    HeadOfHousehold,
}

/// <summary>Which Form W-4 the employee gave: 2020 or later (steps 2 to 4), or 2019 or earlier (allowances).</summary>
public enum W4Version
{
    From2020,
    Before2020,
}

/// <summary>Georgia Form G-4 line 3, keeping married filing jointly with one income apart from both spouses working.</summary>
public enum GeorgiaFilingStatus
{
    SingleFiler,
    MarriedJointOneIncome,
    MarriedJointBothWorking,
    MarriedSeparate,
    HeadOfHousehold,
}

/// <summary>
/// The lines a paycheck can have. Earnings add to gross pay; employee taxes come out of it; employer taxes are the
/// company's own cost and don't change net pay. Deductions and benefits come in a later step (P6).
/// </summary>
public enum PayLineKind
{
    Regular,
    Overtime,
    Salary,
    Bonus,
    Commission,
    FederalIncomeTax,
    SocialSecurity,
    Medicare,
    AdditionalMedicare,
    GeorgiaIncomeTax,
    EmployerSocialSecurity,
    EmployerMedicare,
    Futa,
    GeorgiaSuta,
    GeorgiaSutaAssessment,
}

public static class PayLineKinds
{
    public static bool IsEarning(PayLineKind kind) => kind <= PayLineKind.Commission;

    /// <summary>Bonuses and commissions are supplemental wages (Pub 15 section 7); the rest are regular wages.</summary>
    public static bool IsSupplemental(PayLineKind kind) => kind is PayLineKind.Bonus or PayLineKind.Commission;

    public static bool IsEmployeeTax(PayLineKind kind) => kind is >= PayLineKind.FederalIncomeTax and <= PayLineKind.GeorgiaIncomeTax;

    public static bool IsEmployerTax(PayLineKind kind) => kind >= PayLineKind.EmployerSocialSecurity;

    public static string Label(PayLineKind kind) => kind switch
    {
        PayLineKind.Regular => "Regular pay",
        PayLineKind.Overtime => "Overtime",
        PayLineKind.Salary => "Salary",
        PayLineKind.Bonus => "Bonus",
        PayLineKind.Commission => "Commission",
        PayLineKind.FederalIncomeTax => "Federal income tax",
        PayLineKind.SocialSecurity => "Social Security",
        PayLineKind.Medicare => "Medicare",
        PayLineKind.AdditionalMedicare => "Additional Medicare",
        PayLineKind.GeorgiaIncomeTax => "Georgia income tax",
        PayLineKind.EmployerSocialSecurity => "Social Security (employer)",
        PayLineKind.EmployerMedicare => "Medicare (employer)",
        PayLineKind.Futa => "Federal unemployment (FUTA)",
        PayLineKind.GeorgiaSuta => "Georgia unemployment (SUTA)",
        PayLineKind.GeorgiaSutaAssessment => "Georgia administrative assessment",
        _ => kind.ToString(),
    };
}

/// <param name="Version">Which W-4; null when none is on file, which withholds as single with no adjustments.</param>
/// <param name="Step2">Step 2(c), "multiple jobs or spouse works", ticked.</param>
/// <param name="Step3Credits">Step 3, the yearly amount for dependents and other credits.</param>
/// <param name="Step4aOtherIncome">Step 4(a), yearly other income.</param>
/// <param name="Step4bDeductions">Step 4(b), yearly deductions.</param>
/// <param name="ExtraPerPeriod">Step 4(c) on a 2020-or-later W-4; the additional amount on an earlier one.</param>
/// <param name="Allowances">Allowances on a 2019-or-earlier W-4.</param>
public sealed record FederalSetup(
    W4Version? Version, FederalFilingStatus Status = FederalFilingStatus.SingleOrSeparate, bool Step2 = false, decimal Step3Credits = 0m, decimal Step4aOtherIncome = 0m,
    decimal Step4bDeductions = 0m, decimal ExtraPerPeriod = 0m, int Allowances = 0, bool Exempt = false)
{
    public static FederalSetup None { get; } = new(Version: null);
}

/// <param name="HasG4">Whether a G-4 is on file: without one Georgia withholds as single with no allowances.</param>
public sealed record GeorgiaSetup(bool HasG4, GeorgiaFilingStatus Status = GeorgiaFilingStatus.SingleFiler, int DependentAllowances = 0, int AdditionalAllowances = 0,
    decimal ExtraPerPeriod = 0m, bool Exempt = false)
{
    public static GeorgiaSetup None { get; } = new(false);
}

/// <summary>What the employee was paid earlier in the calendar year, from their other paychecks.</summary>
/// <param name="FederalIncomeTaxWithheld">Federal income tax already withheld: supplemental wages may go at the flat rate only once some has been.</param>
public sealed record YearToDate(
    decimal SocialSecurityWages = 0m, decimal MedicareWages = 0m, decimal FutaWages = 0m, decimal GeorgiaSutaWages = 0m, decimal SupplementalWages = 0m,
    decimal FederalIncomeTaxWithheld = 0m)
{
    public static YearToDate Zero { get; } = new();
}

/// <param name="Georgia">Null for an employee who doesn't work in Georgia: no Georgia lines.</param>
/// <param name="SutaPercent">The company's Georgia unemployment rate for the year, from its DOL-626 notice.</param>
public sealed record PayInput(
    PayFrequency Frequency, DateOnly PayDate, IReadOnlyList<(PayLineKind Kind, decimal Amount)> Earnings, FederalSetup Federal, GeorgiaSetup? Georgia,
    YearToDate YearToDate, decimal SutaPercent);

/// <summary>A line of the worksheet behind an amount, for "Show the math".</summary>
public sealed record PayStep(string Tax, string Line, string Text, decimal? Amount);

/// <summary>The wages each tax was worked out on, which the quarterly and year-end forms add up later.</summary>
public sealed record TaxableWages(decimal FederalIncome, decimal SocialSecurity, decimal Medicare, decimal Futa, decimal GeorgiaIncome, decimal GeorgiaSuta)
{
    public static TaxableWages Zero { get; } = new(0m, 0m, 0m, 0m, 0m, 0m);
}

/// <param name="TablesUsed">Which tables, for the paycheck and its stub: "Federal 2027 (Pub 15-T); Georgia 2026 from May 11, 2026".</param>
public sealed record PayResult(
    IReadOnlyList<(PayLineKind Kind, decimal Amount)> Lines, TaxableWages Taxable, IReadOnlyList<PayStep> Steps, IReadOnlyList<string> Warnings, string TablesUsed)
{
    public decimal Amount(PayLineKind kind) => Lines.Where(l => l.Kind == kind).Sum(l => l.Amount);

    public decimal Gross => Lines.Where(l => PayLineKinds.IsEarning(l.Kind)).Sum(l => l.Amount);

    public decimal Net => Gross - Lines.Where(l => PayLineKinds.IsEmployeeTax(l.Kind)).Sum(l => l.Amount);
}

/// <summary>
/// Works out a paycheck's taxes from its earnings: federal income tax by Pub 15-T's Worksheet 1A (percentage method for
/// automated payroll systems), Social Security and Medicare with their wage base and the Additional Medicare threshold,
/// FUTA, and Georgia's percentage method and unemployment. Pure: no database, so the tests check it against the
/// official tables. Every tax is rounded to the cent; the worksheet lines are kept for "Show the math".
/// Not handled here (refused or typed instead): nonresident aliens, pre-tax deductions, tips, other states.
/// </summary>
public static class PayCalculator
{
    private const decimal SupplementalMillion = 1_000_000m;

    public static PayResult Calculate(PayInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        foreach (var (kind, amount) in input.Earnings)
        {
            if (!PayLineKinds.IsEarning(kind))
                throw new DomainException("payroll.not_an_earning", $"{PayLineKinds.Label(kind)} isn't an earning.");
            if (amount < 0m || decimal.Round(amount, 2) != amount)
                throw new DomainException("payroll.earning_amount", $"{PayLineKinds.Label(kind)}: enter an amount of zero or more, in cents.");
        }

        var federal = PayrollTables.FederalFor(input.PayDate);
        var steps = new List<PayStep>();
        var warnings = new List<string>();
        var lines = new List<(PayLineKind, decimal)>();
        foreach (var group in input.Earnings.Where(e => e.Amount != 0m).GroupBy(e => e.Kind).OrderBy(g => g.Key))
            lines.Add((group.Key, group.Sum(e => e.Amount)));

        var gross = lines.Sum(l => l.Item2);
        var supplemental = lines.Where(l => PayLineKinds.IsSupplemental(l.Item1)).Sum(l => l.Item2);
        var regular = gross - supplemental;
        var periods = (int)input.Frequency;
        if (!Enum.IsDefined(input.Frequency))
            throw new DomainException("payroll.frequency", "Unknown pay frequency.");

        // Federal income tax.
        var fit = FederalIncomeTax(federal, input, regular, supplemental, periods, steps, out var fitWages);
        Add(lines, PayLineKind.FederalIncomeTax, fit);

        // Social Security and Medicare (no pre-tax deductions yet: every earning is FICA wages).
        var ytd = input.YearToDate;
        var ssWages = Math.Min(gross, Math.Max(0m, federal.SocialSecurityWageBase - ytd.SocialSecurityWages));
        var ss = Percent(ssWages, federal.SocialSecurityPercent);
        steps.Add(new("Social Security", "Wages", $"{gross:N2} this check; {ytd.SocialSecurityWages:N2} earlier this year; the {federal.Year} wage base is {federal.SocialSecurityWageBase:N2}", ssWages));
        steps.Add(new("Social Security", "Tax", $"{ssWages:N2} × {federal.SocialSecurityPercent}%, withheld and matched by the employer", ss));
        if (ssWages < gross)
            warnings.Add($"This check reaches the {federal.Year} Social Security wage base: only {ssWages:N2} of it is taxed for Social Security.");
        Add(lines, PayLineKind.SocialSecurity, ss);

        var medicare = Percent(gross, federal.MedicarePercent);
        steps.Add(new("Medicare", "Tax", $"{gross:N2} × {federal.MedicarePercent}%, withheld and matched by the employer", medicare));
        Add(lines, PayLineKind.Medicare, medicare);
        var over = Math.Max(0m, ytd.MedicareWages + gross - Math.Max(federal.AdditionalMedicareThreshold, ytd.MedicareWages));
        var additional = Percent(over, federal.AdditionalMedicarePercent);
        if (over > 0m)
            steps.Add(new("Additional Medicare", "Tax", $"{over:N2} of wages over {federal.AdditionalMedicareThreshold:N2} this year × {federal.AdditionalMedicarePercent}% (no employer match)", additional));
        Add(lines, PayLineKind.AdditionalMedicare, additional);

        // Georgia income tax.
        var gaWages = 0m;
        var georgiaNote = "";
        if (input.Georgia is { } georgia)
        {
            var (table, rates, warning) = PayrollTables.GeorgiaFor(input.PayDate);
            if (warning is not null)
                warnings.Add(warning);
            if (rates is not null)
            {
                gaWages = gross;
                Add(lines, PayLineKind.GeorgiaIncomeTax, GeorgiaIncomeTax(rates, georgia, regular, supplemental, periods, steps));
                georgiaNote = $"; Georgia {table!.Year} ({rates.Percent}% from {rates.EffectiveFrom:MMM d, yyyy})";
            }
        }

        // Employer taxes.
        Add(lines, PayLineKind.EmployerSocialSecurity, ss);
        Add(lines, PayLineKind.EmployerMedicare, medicare);
        var futaWages = Math.Min(gross, Math.Max(0m, federal.FutaWageBase - ytd.FutaWages));
        var futa = Percent(futaWages, federal.FutaPercent);
        steps.Add(new("FUTA", "Tax", $"{futaWages:N2} of the first {federal.FutaWageBase:N2} this year × {federal.FutaPercent}% (6.0% less the 5.4% credit; Georgia isn't a credit reduction state)", futa));
        Add(lines, PayLineKind.Futa, futa);

        var sutaWages = 0m;
        if (input.Georgia is not null && PayrollTables.Georgia.Where(t => t.Year <= input.PayDate.Year).OrderByDescending(t => t.Year).FirstOrDefault() is { } ga)
        {
            if (input.SutaPercent is < 0m or > 15m)
                throw new DomainException("payroll.suta_rate", "Georgia's unemployment rate is a percent between 0 and 15.");
            sutaWages = Math.Min(gross, Math.Max(0m, ga.SutaWageBase - ytd.GeorgiaSutaWages));
            var suta = Percent(sutaWages, input.SutaPercent);
            var assessment = Percent(sutaWages, ga.SutaAssessmentPercent);
            steps.Add(new("Georgia SUTA", "Tax", $"{sutaWages:N2} of the first {ga.SutaWageBase:N2} this year × your rate of {input.SutaPercent}%", suta));
            steps.Add(new("Georgia SUTA", "Assessment", $"{sutaWages:N2} × {ga.SutaAssessmentPercent}% administrative assessment", assessment));
            Add(lines, PayLineKind.GeorgiaSuta, suta);
            Add(lines, PayLineKind.GeorgiaSutaAssessment, assessment);
        }

        var tables = $"Federal {federal.Year} (IRS Pub 15-T){georgiaNote}";
        return new PayResult(lines, new TaxableWages(fitWages, ssWages, gross, futaWages, gaWages, sutaWages), steps, warnings, tables);
    }

    /// <summary>Pub 15-T Worksheet 1A, with supplemental wages at the flat rate when Pub 15 section 7 allows it.</summary>
    private static decimal FederalIncomeTax(FederalTable table, PayInput input, decimal regular, decimal supplemental, int periods, List<PayStep> steps, out decimal taxableWages)
    {
        const string Tax = "Federal income tax";
        var w4 = input.Federal;
        taxableWages = regular + supplemental;
        if (w4.Exempt)
        {
            steps.Add(new(Tax, "Exempt", "The employee's W-4 claims exemption from withholding (it ends February 15 unless a new W-4 comes in).", 0m));
            var overMillion = Math.Max(0m, input.YearToDate.SupplementalWages + supplemental - Math.Max(SupplementalMillion, input.YearToDate.SupplementalWages));
            if (overMillion <= 0m)
                return 0m;
            var mandatory = Percent(overMillion, table.SupplementalOverMillionPercent);
            steps.Add(new(Tax, "Over $1 million", $"{overMillion:N2} of supplemental wages over $1,000,000 this year × {table.SupplementalOverMillionPercent}% (required)", mandatory));
            return mandatory;
        }

        // Supplemental wages at the flat rate need income tax withheld from regular wages this year (or last: unknown
        // here, so this year's only); otherwise they're added to regular wages (the aggregate method).
        var flat = supplemental > 0m && (input.YearToDate.FederalIncomeTaxWithheld > 0m || Worksheet1A(table, w4, regular, periods) > 0m);
        var withRegular = flat ? regular : regular + supplemental;
        var tentative = Worksheet1A(table, w4, withRegular, periods, steps);

        if (!flat || supplemental == 0m)
        {
            if (supplemental > 0m)
                steps.Add(new(Tax, "Supplemental", $"Supplemental wages of {supplemental:N2} added to regular wages (aggregate method): no income tax has been withheld from regular wages this year.", null));
            return tentative;
        }

        var before = input.YearToDate.SupplementalWages;
        var overLimit = Math.Max(0m, before + supplemental - Math.Max(SupplementalMillion, before));
        var underLimit = supplemental - overLimit;
        var onSupplemental = Percent(underLimit, table.SupplementalPercent) + Percent(overLimit, table.SupplementalOverMillionPercent);
        steps.Add(new(Tax, "Supplemental", overLimit > 0m
            ? $"{underLimit:N2} of supplemental wages × {table.SupplementalPercent}%, and {overLimit:N2} over $1,000,000 this year × {table.SupplementalOverMillionPercent}%"
            : $"{supplemental:N2} of supplemental wages × {table.SupplementalPercent}% (optional flat rate)", onSupplemental));
        return tentative + onSupplemental;
    }

    /// <summary>The worksheet's lines for one pay period's regular wages; the result is rounded to the cent.</summary>
    public static decimal Worksheet1A(FederalTable table, FederalSetup w4, decimal wages, int periods, List<PayStep>? steps = null) =>
        decimal.Round(Worksheet1AExact(table, w4, wages, periods, steps), 2, MidpointRounding.AwayFromZero);

    /// <summary>
    /// The worksheet before rounding: the IRS's wage bracket tables are this amount at each band's middle rounded to the
    /// dollar, which rounding to the cent first can push the other way (78.4969 is $78; 78.50 would be $79).
    /// </summary>
    public static decimal Worksheet1AExact(FederalTable table, FederalSetup w4, decimal wages, int periods, List<PayStep>? steps = null)
    {
        const string Tax = "Federal income tax";
        void Step(string line, string text, decimal? amount) => steps?.Add(new(Tax, line, text, amount));
        var annual = wages * periods;
        Step("1a", "Wages this pay period", wages);
        Step("1b", "Pay periods a year", periods);
        Step("1c", "1a × 1b", annual);
        decimal adjusted;
        FederalFilingStatus status;
        WithholdingSchedules schedules;
        bool step2;
        if (w4.Version == W4Version.Before2020)
        {
            var allowances = w4.Allowances * table.Allowance;
            adjusted = Math.Max(0m, annual - allowances);
            // An old W-4's "married" uses the married filing jointly schedule; "single" and "married, but withhold at the higher single rate" use single.
            status = w4.Status == FederalFilingStatus.MarriedJointly ? FederalFilingStatus.MarriedJointly : FederalFilingStatus.SingleOrSeparate;
            step2 = false;
            Step("1j", "Allowances on the 2019-or-earlier W-4", w4.Allowances);
            Step("1k", $"1j × {table.Allowance:N0}", allowances);
            Step("1l", "Adjusted annual wage amount (1c − 1k)", adjusted);
        }
        else
        {
            status = w4.Version is null ? FederalFilingStatus.SingleOrSeparate : w4.Status;
            step2 = w4.Version is not null && w4.Step2;
            var otherIncome = w4.Version is null ? 0m : w4.Step4aOtherIncome;
            var deductions = w4.Version is null ? 0m : w4.Step4bDeductions;
            var e = annual + otherIncome;
            var g = step2 ? 0m : status == FederalFilingStatus.MarriedJointly ? table.DeductionMarriedJointly : table.DeductionOther;
            adjusted = Math.Max(0m, e - (deductions + g));
            if (w4.Version is null)
                Step("W-4", "No W-4 on file: withheld as single with no adjustments", null);
            Step("1d", "Step 4(a) other income", otherIncome);
            Step("1e", "1c + 1d", e);
            Step("1f", "Step 4(b) deductions", deductions);
            Step("1g", step2 ? "Step 2 box ticked" : "Standard amount for the filing status", g);
            Step("1h", "1f + 1g", deductions + g);
            Step("1i", "Adjusted annual wage amount (1e − 1h)", adjusted);
        }

        schedules = table.Schedules[status];
        var rows = step2 ? schedules.Step2 : schedules.Standard;
        var row = rows.Last(r => adjusted >= r.From);
        var excess = adjusted - row.From;
        var yearly = row.Base + excess * row.Percent / 100m;
        var perPeriod = yearly / periods;
        Step("2a", $"Adjusted annual wage amount, on the {Schedule(status, step2)} schedule", adjusted);
        Step("2b", "Column A of its row", row.From);
        Step("2c", "Column C", row.Base);
        Step("2d", "Column D, percent", row.Percent);
        Step("2e", "2a − 2b", excess);
        Step("2f", "2e × 2d", excess * row.Percent / 100m);
        Step("2g", "2c + 2f, the tentative yearly withholding", yearly);
        Step("2h", "2g ÷ 1b", decimal.Round(perPeriod, 2, MidpointRounding.AwayFromZero));
        var credits = w4.Version == W4Version.From2020 ? w4.Step3Credits : 0m;
        var afterCredits = Math.Max(0m, perPeriod - credits / periods);
        Step("3a", "Step 3 credits", credits);
        Step("3b", "3a ÷ 1b", decimal.Round(credits / periods, 2, MidpointRounding.AwayFromZero));
        Step("3c", "2h − 3b, not below zero", decimal.Round(afterCredits, 2, MidpointRounding.AwayFromZero));
        var extra = w4.Version is null ? 0m : w4.ExtraPerPeriod;
        var result = afterCredits + extra;
        Step("4a", w4.Version == W4Version.Before2020 ? "Additional amount from the W-4" : "Step 4(c) extra withholding", extra);
        Step("4b", "3c + 4a, to withhold", decimal.Round(result, 2, MidpointRounding.AwayFromZero));
        return result;
    }

    /// <summary>
    /// Georgia's percentage method (Employer's Tax Guide): yearly wages less the standard deduction and $5,000 an
    /// allowance, times the rate, back to the pay period, plus any extra the G-4 asks for. Supplemental wages at the rate.
    /// </summary>
    public static decimal GeorgiaIncomeTax(GeorgiaRates rates, GeorgiaSetup g4, decimal regular, decimal supplemental, int periods, List<PayStep>? steps = null)
    {
        const string Tax = "Georgia income tax";
        void Step(string line, string text, decimal? amount) => steps?.Add(new(Tax, line, text, amount));
        if (g4.HasG4 && g4.Exempt)
        {
            Step("Exempt", "The employee's G-4 claims exemption from Georgia withholding.", 0m);
            return 0m;
        }

        var status = g4.HasG4 ? g4.Status : GeorgiaFilingStatus.SingleFiler;
        var allowances = g4.HasG4 ? g4.DependentAllowances + g4.AdditionalAllowances : 0;
        if (!g4.HasG4)
            Step("G-4", "No G-4 on file: withheld as single with no allowances", null);
        var annual = regular * periods;
        var deduction = rates.StandardDeduction[status];
        var allowanceAmount = allowances * rates.Allowance;
        var taxable = Math.Max(0m, annual - deduction - allowanceAmount);
        var yearly = taxable * rates.Percent / 100m;
        var onRegular = decimal.Round(yearly / periods, 2, MidpointRounding.AwayFromZero);
        Step("1", $"Regular wages {regular:N2} × {periods} pay periods", annual);
        Step("2", $"Standard deduction ({StatusLabel(status)})", deduction);
        Step("3", $"{allowances} allowance(s) × {rates.Allowance:N0}", allowanceAmount);
        Step("4", "Taxable yearly wages (1 − 2 − 3, not below zero)", taxable);
        Step("5", $"4 × {rates.Percent}%", yearly);
        Step("6", "5 ÷ pay periods", onRegular);
        var onSupplemental = Percent(supplemental, rates.Percent);
        if (supplemental > 0m)
            Step("7", $"Supplemental wages {supplemental:N2} × {rates.Percent}%", onSupplemental);
        var extra = g4.HasG4 ? g4.ExtraPerPeriod : 0m;
        Step("8", "Extra withholding from the G-4", extra);
        var total = onRegular + onSupplemental + extra;
        Step("9", "To withhold", total);
        return total;
    }

    public static string StatusLabel(GeorgiaFilingStatus status) => status switch
    {
        GeorgiaFilingStatus.MarriedJointOneIncome => "married filing jointly, one income",
        GeorgiaFilingStatus.MarriedJointBothWorking => "married filing jointly, both spouses working",
        GeorgiaFilingStatus.MarriedSeparate => "married filing separately",
        GeorgiaFilingStatus.HeadOfHousehold => "head of household",
        _ => "single",
    };

    private static string Schedule(FederalFilingStatus status, bool step2) =>
        (status switch
        {
            FederalFilingStatus.MarriedJointly => "married filing jointly",
            FederalFilingStatus.HeadOfHousehold => "head of household",
            _ => "single or married filing separately",
        }) + (step2 ? " Step 2 checkbox" : " standard");

    private static decimal Percent(decimal amount, decimal percent) =>
        decimal.Round(amount * percent / 100m, 2, MidpointRounding.AwayFromZero);

    private static void Add(List<(PayLineKind, decimal)> lines, PayLineKind kind, decimal amount)
    {
        if (amount != 0m)
            lines.Add((kind, amount));
    }
}
