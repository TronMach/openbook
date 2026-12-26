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
/// The lines a paycheck can have. Earnings add to gross pay; employee taxes and deductions come out of it; employer taxes
/// and employer contributions are the company's own cost and don't change net pay. Cash tips the employee already has
/// are wages for the taxes but aren't paid again. Stored by name, so the order here is only how they're shown.
/// </summary>
public enum PayLineKind
{
    Regular,
    Overtime,
    Salary,

    /// <summary>Paid sick leave (2026-12-26): regular wages for every tax, no hours worked for overtime. On a salary it's the part of the salary for those hours.</summary>
    SickPay,

    /// <summary>Vacation or other paid time off.</summary>
    VacationPay,

    /// <summary>Pay for a holiday not worked.</summary>
    HolidayPay,

    Bonus,
    Commission,

    /// <summary>Cash tips the employee kept and reported (Form 4070 or a tip report): taxed, not in the net pay.</summary>
    CashTips,

    /// <summary>Tips customers added to card payments, paid to the employee on the paycheck.</summary>
    ChargedTips,

    FederalIncomeTax,
    SocialSecurity,
    Medicare,
    AdditionalMedicare,
    GeorgiaIncomeTax,

    /// <summary>Income tax withheld for a state with income tax other than Georgia, the paycheck's work state (L10 P9).</summary>
    StateIncomeTax,

    /// <summary>The employee's own unemployment contribution in a state that has one (Alaska), on the state's unemployment wages (L10 P7).</summary>
    StateUnemploymentEmployee,

    /// <summary>Washington Paid Family and Medical Leave: the employee's share of the premium.</summary>
    WaPaidLeave,

    /// <summary>Washington's WA Cares Fund (long-term care) premium, the employee's.</summary>
    WaCares,

    /// <summary>Traditional 401(k) deferral: before income tax, after Social Security and Medicare (W-2 box 12 D).</summary>
    Retirement401k,

    /// <summary>Traditional 403(b) deferral (box 12 E).</summary>
    Retirement403b,

    /// <summary>Roth 401(k) deferral: after every tax (box 12 AA).</summary>
    Roth401k,

    /// <summary>Roth 403(b) deferral (box 12 BB).</summary>
    Roth403b,

    /// <summary>Health, dental or vision premiums under a section 125 cafeteria plan: before every tax.</summary>
    HealthPremium,

    /// <summary>The employee's HSA contribution through a cafeteria plan: before every tax (box 12 W with the employer's).</summary>
    HsaContribution,

    /// <summary>Any other deduction after taxes (union dues, a loan repayment, a charity).</summary>
    AfterTaxDeduction,

    /// <summary>A court or agency order (child support, a creditor, a tax levy): after taxes, paid to whoever the order names.</summary>
    Garnishment,

    EmployerSocialSecurity,
    EmployerMedicare,
    Futa,
    GeorgiaSuta,
    GeorgiaSutaAssessment,

    /// <summary>A state with no income tax's unemployment tax, at the company's rate (L10 P7).</summary>
    StateUnemployment,

    /// <summary>A charge that state works out beside its unemployment tax (Nevada's Career Enhancement Program, South Dakota's investment fee).</summary>
    StateUnemploymentAssessment,

    /// <summary>Washington Paid Family and Medical Leave: the employer's share, owed with 50 or more employees in Washington.</summary>
    WaPaidLeaveEmployer,

    /// <summary>The employer's 401(k) or 403(b) match or contribution: not wages for any tax (W-2 box 13 ticked).</summary>
    EmployerRetirement,

    /// <summary>The employer's HSA contribution: not wages (box 12 W).</summary>
    EmployerHsa,

    /// <summary>The employer's share of health premiums: not wages (box 12 DD with the employee's share, when reported).</summary>
    EmployerHealth,
}

public static class PayLineKinds
{
    public static bool IsEarning(PayLineKind kind) => kind is >= PayLineKind.Regular and <= PayLineKind.ChargedTips;

    /// <summary>Bonuses and commissions are supplemental wages (Pub 15 section 7); the rest are regular wages.</summary>
    public static bool IsSupplemental(PayLineKind kind) => kind is PayLineKind.Bonus or PayLineKind.Commission;

    /// <summary>Pay for time off: regular wages, for hours that weren't worked.</summary>
    public static bool IsTimeOff(PayLineKind kind) => kind is PayLineKind.SickPay or PayLineKind.VacationPay or PayLineKind.HolidayPay;

    /// <summary>The line a kind of time off is paid on.</summary>
    public static PayLineKind For(TimeOffKind kind) => kind switch
    {
        TimeOffKind.Sick => PayLineKind.SickPay,
        TimeOffKind.Vacation => PayLineKind.VacationPay,
        _ => PayLineKind.HolidayPay,
    };

    /// <summary>Tips the employee reported: wages for every tax, Social Security tips on the W-2 (box 7) and the 941 (line 5b).</summary>
    public static bool IsTip(PayLineKind kind) => kind is PayLineKind.CashTips or PayLineKind.ChargedTips;

    public static bool IsEmployeeTax(PayLineKind kind) => kind is >= PayLineKind.FederalIncomeTax and <= PayLineKind.WaCares;

    /// <summary>Taken out of the employee's pay for something other than a tax.</summary>
    public static bool IsDeduction(PayLineKind kind) => kind is >= PayLineKind.Retirement401k and <= PayLineKind.Garnishment;

    public static bool IsEmployerTax(PayLineKind kind) => kind is >= PayLineKind.EmployerSocialSecurity and <= PayLineKind.WaPaidLeaveEmployer;

    /// <summary>Paid by the employer on the employee's behalf, beside the pay: not wages.</summary>
    public static bool IsEmployerContribution(PayLineKind kind) => kind is >= PayLineKind.EmployerRetirement and <= PayLineKind.EmployerHealth;

    /// <summary>What an employee's deduction setup can be: a deduction or an employer contribution.</summary>
    public static bool IsBenefit(PayLineKind kind) => IsDeduction(kind) || IsEmployerContribution(kind);

    /// <summary>
    /// Comes out before federal and Georgia income tax (Pub 15 section 15; Georgia starts from federal wages): traditional
    /// deferrals and the cafeteria plan's premiums and HSA contributions.
    /// </summary>
    public static bool BeforeIncomeTax(PayLineKind kind) =>
        kind is PayLineKind.Retirement401k or PayLineKind.Retirement403b or PayLineKind.HealthPremium or PayLineKind.HsaContribution;

    /// <summary>Comes out before Social Security, Medicare, FUTA and Georgia unemployment: only the cafeteria plan's.</summary>
    public static bool BeforeFica(PayLineKind kind) => kind is PayLineKind.HealthPremium or PayLineKind.HsaContribution;

    /// <summary>An elective deferral counted against the year's 402(g) limit, traditional and Roth together.</summary>
    public static bool IsElectiveDeferral(PayLineKind kind) => kind is >= PayLineKind.Retirement401k and <= PayLineKind.Roth403b;

    /// <summary>Counted against the year's HSA limit, the employee's and the employer's together.</summary>
    public static bool IsHsa(PayLineKind kind) => kind is PayLineKind.HsaContribution or PayLineKind.EmployerHsa;

    /// <summary>The W-2 box 12 code a line is reported under, if any (DD, which needs both shares and is optional, is worked out on the W-2).</summary>
    public static string? Box12Code(PayLineKind kind) => kind switch
    {
        PayLineKind.Retirement401k => "D",
        PayLineKind.Retirement403b => "E",
        PayLineKind.Roth401k => "AA",
        PayLineKind.Roth403b => "BB",
        PayLineKind.HsaContribution or PayLineKind.EmployerHsa => "W",
        _ => null,
    };

    public static string Label(PayLineKind kind) => kind switch
    {
        PayLineKind.Regular => "Regular pay",
        PayLineKind.Overtime => "Overtime",
        PayLineKind.Salary => "Salary",
        PayLineKind.SickPay => "Sick pay",
        PayLineKind.VacationPay => "Vacation pay",
        PayLineKind.HolidayPay => "Holiday pay",
        PayLineKind.Bonus => "Bonus",
        PayLineKind.Commission => "Commission",
        PayLineKind.CashTips => "Cash tips (reported)",
        PayLineKind.ChargedTips => "Card tips",
        PayLineKind.FederalIncomeTax => "Federal income tax",
        PayLineKind.SocialSecurity => "Social Security",
        PayLineKind.Medicare => "Medicare",
        PayLineKind.AdditionalMedicare => "Additional Medicare",
        PayLineKind.GeorgiaIncomeTax => "Georgia income tax",
        PayLineKind.StateIncomeTax => "State income tax",
        PayLineKind.StateUnemploymentEmployee => "State unemployment (employee)",
        PayLineKind.WaPaidLeave => "WA paid family and medical leave",
        PayLineKind.WaCares => "WA Cares Fund",
        PayLineKind.Retirement401k => "401(k)",
        PayLineKind.Retirement403b => "403(b)",
        PayLineKind.Roth401k => "Roth 401(k)",
        PayLineKind.Roth403b => "Roth 403(b)",
        PayLineKind.HealthPremium => "Health premiums (pre-tax)",
        PayLineKind.HsaContribution => "HSA (pre-tax)",
        PayLineKind.AfterTaxDeduction => "Other deduction",
        PayLineKind.Garnishment => "Garnishment",
        PayLineKind.EmployerSocialSecurity => "Social Security (employer)",
        PayLineKind.EmployerMedicare => "Medicare (employer)",
        PayLineKind.Futa => "Federal unemployment (FUTA)",
        PayLineKind.GeorgiaSuta => "Georgia unemployment (SUTA)",
        PayLineKind.GeorgiaSutaAssessment => "Georgia administrative assessment",
        PayLineKind.StateUnemployment => "State unemployment (SUTA)",
        PayLineKind.StateUnemploymentAssessment => "State unemployment assessment",
        PayLineKind.WaPaidLeaveEmployer => "WA paid family and medical leave (employer)",
        PayLineKind.EmployerRetirement => "Retirement plan (employer)",
        PayLineKind.EmployerHsa => "HSA (employer)",
        PayLineKind.EmployerHealth => "Health premiums (employer)",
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

/// <summary>
/// The employee's certificate for a state with income tax other than Georgia (L10 P9), such as North Carolina's NC-4:
/// without one the state withholds as single with no allowances.
/// </summary>
/// <param name="OtherAllowances">The second count, for age and blindness (Illinois, Virginia), at <see cref="StateIncomeRates.OtherAllowance"/> each.</param>
/// <param name="ElectedPercent">The percent the employee chose (Arizona); null for the state's default.</param>
public sealed record StateIncomeSetup(string Code, bool HasCertificate, StateFilingStatus Status = StateFilingStatus.SingleFiler, int Allowances = 0,
    decimal ExtraPerPeriod = 0m, bool Exempt = false, int OtherAllowances = 0, decimal? ElectedPercent = null);

/// <summary>What the employee was paid earlier in the calendar year, from their other paychecks.</summary>
/// <param name="FederalIncomeTaxWithheld">Federal income tax already withheld: supplemental wages may go at the flat rate only once some has been.</param>
/// <param name="ElectiveDeferrals">401(k) and 403(b) deferrals, traditional and Roth, for the 402(g) limit.</param>
/// <param name="HsaContributions">HSA contributions, the employee's and the employer's, for the yearly limit.</param>
/// <param name="StateUnemploymentWages">Unemployment wages already taxed in the same state with no income tax this year (L10 P7).</param>
/// <param name="PaidLeaveWages">Wages already taken for Washington's paid leave premium this year, for its cap.</param>
/// <param name="SocialSecurityTax">Social Security already withheld (or owed by the employee on tips), so the year's tax comes to exactly the wage base's; null when it isn't known.</param>
/// <param name="StateIncomeTaxWithheld">Income tax already withheld for the same state (other than Georgia): a bonus on its own check may go at the state's flat rate only once some has been.</param>
public sealed record YearToDate(
    decimal SocialSecurityWages = 0m, decimal MedicareWages = 0m, decimal FutaWages = 0m, decimal GeorgiaSutaWages = 0m, decimal SupplementalWages = 0m,
    decimal FederalIncomeTaxWithheld = 0m, decimal ElectiveDeferrals = 0m, decimal HsaContributions = 0m, decimal StateUnemploymentWages = 0m, decimal PaidLeaveWages = 0m,
    decimal StateIncomeTaxWithheld = 0m, decimal? SocialSecurityTax = null)
{
    public static YearToDate Zero { get; } = new();
}

/// <summary>
/// The work state's setup for a state with no income tax (L10 P7): its code, the company's rate and assessment (null for
/// the state's new employer rate and usual assessment), whether a Washington company has 50 or more employees there, and
/// whether the employee has an approved WA Cares exemption.
/// </summary>
public sealed record StateSetup(string Code, decimal? RatePercent = null, decimal? AssessmentPercent = null, bool LargeEmployer = false, bool CaresExempt = false);

/// <param name="Georgia">Null for an employee who doesn't work in Georgia: no Georgia lines.</param>
/// <param name="State">The work state when it's one of the nine with no income tax: its unemployment (and Washington's premiums).</param>
/// <param name="SutaPercent">The company's Georgia unemployment rate for the year, from its DOL-626 notice.</param>
/// <param name="Benefits">This paycheck's deductions and employer contributions, with their amounts.</param>
/// <param name="AgeAtYearEnd">The employee's age on December 31 of the pay date's year, for the catch-up limits; null when the birth date isn't known.</param>
/// <param name="HsaFamily">The employee's HSA is for family coverage (the higher limit).</param>
/// <param name="FutaExempt">The employer owes no federal unemployment tax (a 501(c)(3) organization): no FUTA line and no FUTA wages.</param>
public sealed record PayInput(
    PayFrequency Frequency, DateOnly PayDate, IReadOnlyList<(PayLineKind Kind, decimal Amount)> Earnings, FederalSetup Federal, GeorgiaSetup? Georgia,
    YearToDate YearToDate, decimal SutaPercent, IReadOnlyList<BenefitLine>? Benefits = null, int? AgeAtYearEnd = null, bool HsaFamily = false,
    StateSetup? State = null, StateIncomeSetup? StateIncome = null, bool FutaExempt = false);

/// <summary>A line of the worksheet behind an amount, for "Show the math".</summary>
public sealed record PayStep(string Tax, string Line, string Text, decimal? Amount);

/// <summary>The wages each tax was worked out on, which the quarterly and year-end forms add up later.</summary>
/// <param name="SocialSecurityTips">The part of <paramref name="SocialSecurity"/> that is tips (W-2 box 7, Form 941 line 5b).</param>
/// <param name="StateUnemployment">Unemployment wages in a state with no income tax, up to its wage base (L10 P7).</param>
/// <param name="PaidLeave">Washington paid leave wages (no tips), up to the cap.</param>
/// <param name="StateIncome">Wages for a state with income tax other than Georgia (L10 P9): the same wages as federal income tax.</param>
public sealed record TaxableWages(decimal FederalIncome, decimal SocialSecurity, decimal Medicare, decimal Futa, decimal GeorgiaIncome, decimal GeorgiaSuta,
    decimal SocialSecurityTips = 0m, decimal StateUnemployment = 0m, decimal PaidLeave = 0m, decimal StateIncome = 0m)
{
    public static TaxableWages Zero { get; } = new(0m, 0m, 0m, 0m, 0m, 0m);
}

/// <param name="TablesUsed">Which tables, for the paycheck and its stub: "Federal 2027 (Pub 15-T); Georgia 2026 from May 11, 2026".</param>
/// <param name="Planned">The employee's usual amount of each deduction and contribution, where one was typed over.</param>
/// <param name="UncollectedSocialSecurity">Social Security on tips the pay couldn't cover (W-2 box 12 A, 941 line 9).</param>
/// <param name="UncollectedMedicare">Medicare on tips the pay couldn't cover (box 12 B).</param>
public sealed record PayResult(
    IReadOnlyList<(PayLineKind Kind, decimal Amount)> Lines, TaxableWages Taxable, IReadOnlyList<PayStep> Steps, IReadOnlyList<string> Warnings, string TablesUsed,
    IReadOnlyDictionary<PayLineKind, decimal>? Planned = null, decimal UncollectedSocialSecurity = 0m, decimal UncollectedMedicare = 0m)
{
    public decimal Amount(PayLineKind kind) => Lines.Where(l => l.Kind == kind).Sum(l => l.Amount);

    public decimal Gross => Lines.Where(l => PayLineKinds.IsEarning(l.Kind)).Sum(l => l.Amount);

    public decimal Net => Gross - Amount(PayLineKind.CashTips) - Lines.Where(l => PayLineKinds.IsEmployeeTax(l.Kind) || PayLineKinds.IsDeduction(l.Kind)).Sum(l => l.Amount);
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

    /// <summary>30 times the federal minimum wage of $7.25 an hour, which an ordinary garnishment leaves each week (15 U.S.C. 1673(a)(2)).</summary>
    private const decimal ProtectedPayPerWeek = 217.50m;

    /// <summary>The most a year of paychecks' rounding can add up to (half a cent each, with room for extra checks).</summary>
    private const decimal SocialSecurityRounding = 0.50m;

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
        var tips = lines.Where(l => PayLineKinds.IsTip(l.Item1)).Sum(l => l.Item2);
        var periods = (int)input.Frequency;
        if (!Enum.IsDefined(input.Frequency))
            throw new DomainException("payroll.frequency", "Unknown pay frequency.");

        // Deductions and employer contributions: the ones before tax lower the wages each tax is on (Pub 15 section 15).
        var benefits = Benefits(input.Benefits);
        var beforeIncome = benefits.Where(b => PayLineKinds.BeforeIncomeTax(b.Kind)).Sum(b => b.Amount);
        var beforeFica = benefits.Where(b => PayLineKinds.BeforeFica(b.Kind)).Sum(b => b.Amount);
        if (beforeIncome > gross - tips)
            throw new DomainException("payroll.deductions_over_pay",
                $"Deductions before tax of {beforeIncome:N2} are more than this paycheck's pay of {gross - tips:N2}. Lower them for this paycheck.");
        foreach (var b in benefits)
            steps.Add(new(b.Kind == PayLineKind.Garnishment ? "Garnishment" : "Deductions", PayLineKinds.Label(b.Kind), BenefitNote(b.Kind), b.Amount));

        // Wages before tax come off regular pay first, then off supplemental pay.
        var regularPay = gross - supplemental;
        var regular = Math.Max(0m, regularPay - beforeIncome);
        var supplementalTaxable = supplemental - Math.Max(0m, beforeIncome - regularPay);
        var incomeWages = regular + supplementalTaxable;
        var ficaWages = gross - beforeFica;
        var ficaTips = Math.Min(tips, ficaWages);
        var ficaOther = ficaWages - ficaTips;

        // Federal income tax.
        var fit = FederalIncomeTax(federal, input, regular, supplementalTaxable, periods, steps);
        Add(lines, PayLineKind.FederalIncomeTax, fit);

        // Social Security on wages first, then on tips, up to the wage base (W-2 boxes 3 and 7 together).
        var ytd = input.YearToDate;
        var room = Math.Max(0m, federal.SocialSecurityWageBase - ytd.SocialSecurityWages);
        var ssOther = Math.Min(ficaOther, room);
        var ssTips = Math.Min(ficaTips, room - ssOther);
        var ssWages = ssOther + ssTips;
        var ss = Percent(ssWages, federal.SocialSecurityPercent);
        steps.Add(new("Social Security", "Wages", $"{ficaWages:N2} this check{(beforeFica > 0m ? $" after {beforeFica:N2} of cafeteria plan deductions" : "")}{(ficaTips > 0m ? $", {ficaTips:N2} of it tips" : "")}; {ytd.SocialSecurityWages:N2} earlier this year; the {federal.Year} wage base is {federal.SocialSecurityWageBase:N2}", ssWages));
        // The check that reaches the wage base takes what's left of the year's tax, so the cents each check was rounded by
        // don't carry W-2 box 4 past its maximum. A bigger difference isn't rounding (a tax was typed), and is left alone.
        if (ssWages > 0m && ytd.SocialSecurityWages + ssWages == federal.SocialSecurityWageBase && ytd.SocialSecurityTax is { } soFar
            && Percent(federal.SocialSecurityWageBase, federal.SocialSecurityPercent) - soFar is var left && left != ss && Math.Abs(left - ss) <= SocialSecurityRounding)
        {
            steps.Add(new("Social Security", "Rounding", $"The year's {federal.SocialSecurityPercent}% on {federal.SocialSecurityWageBase:N2} less the {soFar:N2} so far, instead of {ss:N2} on this check alone", left));
            ss = Math.Max(0m, left);
        }

        steps.Add(new("Social Security", "Tax", $"{ssWages:N2} × {federal.SocialSecurityPercent}%, withheld and matched by the employer", ss));
        if (ssWages < ficaWages)
            warnings.Add($"This check reaches the {federal.Year} Social Security wage base: only {ssWages:N2} of it is taxed for Social Security.");
        Add(lines, PayLineKind.SocialSecurity, ss);

        var medicare = Percent(ficaWages, federal.MedicarePercent);
        steps.Add(new("Medicare", "Tax", $"{ficaWages:N2} × {federal.MedicarePercent}%, withheld and matched by the employer", medicare));
        Add(lines, PayLineKind.Medicare, medicare);
        var over = Math.Max(0m, ytd.MedicareWages + ficaWages - Math.Max(federal.AdditionalMedicareThreshold, ytd.MedicareWages));
        var additional = Percent(over, federal.AdditionalMedicarePercent);
        if (over > 0m)
            steps.Add(new("Additional Medicare", "Tax", $"{over:N2} of wages over {federal.AdditionalMedicareThreshold:N2} this year × {federal.AdditionalMedicarePercent}% (no employer match)", additional));
        Add(lines, PayLineKind.AdditionalMedicare, additional);

        // Georgia income tax, on the same wages as federal income tax (Georgia starts from federal wages). The wages are
        // recorded even when no rate covers the date: the W-2's box 16 and the G-1003 need them either way.
        var gaWages = input.Georgia is null ? 0m : incomeWages;
        var georgiaNote = "";
        GeorgiaRates? georgiaRates = null;
        if (input.Georgia is { } georgia)
        {
            var (table, rates, warning) = PayrollTables.GeorgiaFor(input.PayDate);
            georgiaRates = rates;
            if (warning is not null)
                warnings.Add(warning);
            if (rates is not null)
            {
                Add(lines, PayLineKind.GeorgiaIncomeTax, GeorgiaIncomeTax(rates, SupplementalOnly(input) ? georgia with { ExtraPerPeriod = 0m } : georgia,
                    regular, supplementalTaxable, periods, steps));
                georgiaNote = $"; Georgia {table!.Year} ({rates.Percent}% from {rates.EffectiveFrom:MMM d, yyyy})";
            }
        }

        // A state with income tax other than Georgia (L10 P9), on the same wages as federal income tax.
        var stateIncomeWages = 0m;
        StateIncomeRates? stateRates = null;
        if (input.StateIncome is { } certificate && PayrollStates.FindIncomeTax(certificate.Code) is { } incomeState)
        {
            var (table, rates, warning) = PayrollTables.StateIncomeFor(incomeState.Code, input.PayDate);
            stateRates = rates;
            if (warning is not null)
                warnings.Add(warning);
            if (rates is not null)
            {
                stateIncomeWages = incomeWages;
                // A bonus on its own check, once the regular pay had tax withheld: the state's flat rate where it has one, never
                // the period's deductions and extra a second time.
                var alone = SupplementalOnly(input) && input.YearToDate.StateIncomeTaxWithheld > 0m && !(certificate.HasCertificate && certificate.Exempt);
                if (alone && rates.SupplementalPercent is { } flatPercent)
                {
                    var flat = Percent(supplementalTaxable, flatPercent);
                    steps.Add(new($"{incomeState.Name} income tax", "Supplemental", $"{supplementalTaxable:N2} of supplemental wages on their own check × {flatPercent}% (flat rate)", flat));
                    Add(lines, PayLineKind.StateIncomeTax, flat);
                }
                else
                {
                    Add(lines, PayLineKind.StateIncomeTax, StateIncomeTax(incomeState, rates, alone ? certificate with { ExtraPerPeriod = 0m } : certificate,
                        regular, supplementalTaxable, periods, steps, Amount(lines, PayLineKind.FederalIncomeTax)));
                }

                georgiaNote += $"; {incomeState.Name} {table!.Year} ({rates.Rates})";
                if (incomeState.AllowanceLimit is { } limit && certificate.HasCertificate && (certificate.Exempt || certificate.Allowances > limit))
                    warnings.Add($"The employee's {incomeState.Certificate} claims {(certificate.Exempt ? "exemption" : $"{certificate.Allowances} allowances")}: {incomeState.Name} asks employers to send it a copy of such a certificate. Check {incomeState.Revenue}'s instructions.");
            }
        }

        // The deductions come out after the taxes.
        foreach (var b in benefits.Where(b => PayLineKinds.IsDeduction(b.Kind)))
            Add(lines, b.Kind, b.Amount);
        Garnishment(lines, benefits, gross - tips + Amount(lines, PayLineKind.ChargedTips), periods, warnings);
        Limits(federal, input, benefits, warnings);

        // Employer taxes and contributions.
        Add(lines, PayLineKind.EmployerSocialSecurity, ss);
        Add(lines, PayLineKind.EmployerMedicare, medicare);
        var futaWages = input.FutaExempt ? 0m : Math.Min(ficaWages, Math.Max(0m, federal.FutaWageBase - ytd.FutaWages));
        var futa = Percent(futaWages, federal.FutaPercent);
        steps.Add(input.FutaExempt ? new("FUTA", "Tax", "None: Payroll settings says this is a 501(c)(3) organization, which owes no federal unemployment tax", 0m) : new("FUTA", "Tax", $"{futaWages:N2} of the first {federal.FutaWageBase:N2} this year × {federal.FutaPercent}% (6.0% less the 5.4% credit; Georgia and the states with no income tax aren't credit reduction states)", futa));
        Add(lines, PayLineKind.Futa, futa);

        var sutaWages = 0m;
        if (input.Georgia is not null && PayrollTables.Georgia.Where(t => t.Year <= input.PayDate.Year).OrderByDescending(t => t.Year).FirstOrDefault() is { } ga)
        {
            if (input.SutaPercent is < 0m or > 15m)
                throw new DomainException("payroll.suta_rate", "Georgia's unemployment rate is a percent between 0 and 15.");
            sutaWages = Math.Min(ficaWages, Math.Max(0m, ga.SutaWageBase - ytd.GeorgiaSutaWages));
            var suta = Percent(sutaWages, input.SutaPercent);
            var assessmentPercent = ga.AssessmentPercentOn(input.PayDate, input.SutaPercent);
            var assessment = Percent(sutaWages, assessmentPercent);
            steps.Add(new("Georgia SUTA", "Tax", $"{sutaWages:N2} of the first {ga.SutaWageBase:N2} this year × your rate of {input.SutaPercent}%", suta));
            steps.Add(new("Georgia SUTA", "Assessment", assessmentPercent > 0m ? $"{sutaWages:N2} × {assessmentPercent}% administrative assessment"
                : input.PayDate > ga.SutaAssessmentThrough ? $"None: the {ga.SutaAssessmentPercent}% administrative assessment ended {ga.SutaAssessmentThrough:MMM d, yyyy}"
                : $"None: an employer at {input.SutaPercent}%, the lowest or highest rate, doesn't owe the {ga.SutaAssessmentPercent}% administrative assessment", assessment));
            Add(lines, PayLineKind.GeorgiaSuta, suta);
            Add(lines, PayLineKind.GeorgiaSutaAssessment, assessment);
        }

        var (stateWages, paidLeaveWages, stateNote) = input.State is { } state && PayrollStates.Find(state.Code) is { } known
            ? StateTaxes(lines, steps, warnings, known, state, input, gross, beforeFica, ficaTips)
            : (0m, 0m, "");

        foreach (var b in benefits.Where(b => PayLineKinds.IsEmployerContribution(b.Kind)))
            Add(lines, b.Kind, b.Amount);

        // Pay too small to cover the taxes on tips (a server's): what can't be withheld (Pub 15, section 6).
        var (uncollectedSs, uncollectedMedicare) = tips > 0m
            ? TipShortfall(lines, steps, warnings, federal, input, georgiaRates, stateRates, regularPay, beforeIncome, supplementalTaxable, tips, ssOther, ficaOther, periods)
            : (0m, 0m);

        var tables = $"Federal {federal.Year} (IRS Pub 15-T){georgiaNote}{stateNote}";
        var planned = benefits.Where(b => b.Planned != b.Amount).ToDictionary(b => b.Kind, b => b.Planned);
        return new PayResult(lines, new TaxableWages(incomeWages, ssWages, ficaWages, futaWages, gaWages, sutaWages, ssTips, stateWages, paidLeaveWages, stateIncomeWages),
            steps, warnings, tables,
            planned.Count == 0 ? null : planned, uncollectedSs, uncollectedMedicare);
    }

    /// <summary>
    /// When the pay on the check (cash tips aren't on it) can't cover its taxes and deductions, Pub 15 has the employer
    /// withhold in this order: taxes on the wages, then Social Security and Medicare on the tips, then income tax on the
    /// tips. So income tax on the tips (federal, then Georgia) is withheld only as far as the pay goes, and what Social
    /// Security and Medicare on the tips can't be withheld is uncollected: the employee owes it, it's reported in W-2 box
    /// 12 A and B, and the 941 takes it off on line 9. The employer's own share is still due in full.
    /// </summary>
    private static (decimal SocialSecurity, decimal Medicare) TipShortfall(List<(PayLineKind, decimal)> lines, List<PayStep> steps, List<string> warnings,
        FederalTable federal, PayInput input, GeorgiaRates? georgiaRates, StateIncomeRates? stateRates, decimal regularPay, decimal beforeIncome, decimal supplemental, decimal tips,
        decimal ssOther, decimal ficaOther, int periods)
    {
        var pay = lines.Where(l => PayLineKinds.IsEarning(l.Item1) && l.Item1 != PayLineKind.CashTips).Sum(l => l.Item2);
        var owed = lines.Where(l => PayLineKinds.IsEmployeeTax(l.Item1) || PayLineKinds.IsDeduction(l.Item1)).Sum(l => l.Item2);
        var short_ = owed - pay;
        if (short_ <= 0m)
            return (0m, 0m);

        decimal Cut(PayLineKind kind, decimal most)
        {
            var cut = Math.Max(0m, Math.Min(short_, most));
            if (cut > 0m)
            {
                var i = lines.FindIndex(l => l.Item1 == kind);
                lines[i] = (kind, lines[i].Item2 - cut);
                if (lines[i].Item2 == 0m)
                    lines.RemoveAt(i);
                short_ -= cut;
            }

            return cut;
        }

        var regularWithoutTips = Math.Max(0m, regularPay - tips - beforeIncome);
        var fit = Amount(lines, PayLineKind.FederalIncomeTax);
        var fitOnTips = fit - FederalIncomeTax(federal, input, regularWithoutTips, supplemental, periods, []);
        var notWithheld = Cut(PayLineKind.FederalIncomeTax, fitOnTips);
        if (input.Georgia is { } georgia && georgiaRates is not null)
            notWithheld += Cut(PayLineKind.GeorgiaIncomeTax, Amount(lines, PayLineKind.GeorgiaIncomeTax) - GeorgiaIncomeTax(georgiaRates, georgia, regularWithoutTips, supplemental, periods));
        if (input.StateIncome is { } certificate && stateRates is not null && PayrollStates.FindIncomeTax(certificate.Code) is { } incomeState)
            notWithheld += Cut(PayLineKind.StateIncomeTax, Amount(lines, PayLineKind.StateIncomeTax)
                - StateIncomeTax(incomeState, stateRates, certificate, regularWithoutTips, supplemental, periods, null, fit - fitOnTips));
        var ss = Cut(PayLineKind.SocialSecurity, Amount(lines, PayLineKind.SocialSecurity) - Percent(ssOther, federal.SocialSecurityPercent));
        var medicare = Cut(PayLineKind.Medicare, Amount(lines, PayLineKind.Medicare) - Percent(ficaOther, federal.MedicarePercent));
        if (short_ > 0m)
            throw new DomainException("paycheck.net_negative",
                $"Taxes on the wages and the deductions are {short_:N2} more than this paycheck's pay. Lower a deduction for this paycheck.");
        if (notWithheld > 0m)
            steps.Add(new("Tips", "Income tax", "The pay on this check couldn't cover the income tax on the tips: none of it was withheld beyond what the pay covers (Pub 15 section 6)", notWithheld));
        if (ss + medicare > 0m)
        {
            steps.Add(new("Tips", "Uncollected", $"Social Security {ss:N2} and Medicare {medicare:N2} on the tips couldn't be withheld: W-2 box 12 A and B, Form 941 line 9", ss + medicare));
            warnings.Add($"The pay couldn't cover Social Security and Medicare on the tips: {ss + medicare:N2} wasn't withheld. The employee owes it (W-2 box 12 A and B show it); your own share is still due. If the employee gives you the money, type the taxes in full instead.");
        }

        return (ss, medicare);
    }

    /// <summary>
    /// A state with no income tax (L10 P7): its unemployment tax on wages up to its wage base (the same wages as Social
    /// Security, before the cafeteria plan, tips in; the whole gross where the state counts the plan's deductions), at the company's rate or the state's new employer rate, any
    /// assessment beside it, and the employee's own share where the state has one (Alaska). In Washington, also the paid
    /// leave premium on wages without tips up to its cap (the employee's share, and the employer's with 50 or more
    /// employees) and WA Cares on every wage without tips, unless the employee has an approved exemption.
    /// </summary>
    private static (decimal StateWages, decimal PaidLeaveWages, string Note) StateTaxes(List<(PayLineKind, decimal)> lines, List<PayStep> steps, List<string> warnings,
        PayrollState state, StateSetup setup, PayInput input, decimal gross, decimal cafeteriaPlan, decimal ficaTips)
    {
        var ficaWages = gross - cafeteriaPlan;
        var tax = $"{state.Name} unemployment";
        var (table, warning) = PayrollTables.StateFor(state.Code, input.PayDate);
        if (warning is not null)
            warnings.Add(warning);
        var stateWages = 0m;
        var note = "";
        if (table is not null)
        {
            note = $"; {state.Name} unemployment {table.Year}";
            stateWages = Math.Min(state.UnemploymentWages(gross, cafeteriaPlan), Math.Max(0m, table.WageBase - input.YearToDate.StateUnemploymentWages));
            if (state.CafeteriaPlanIsWages && cafeteriaPlan > 0m)
                steps.Add(new(tax, "Wages", $"{gross:N2} of gross pay: {state.Name} counts the {cafeteriaPlan:N2} of cafeteria plan deductions as wages", stateWages));
            var rate = setup.RatePercent ?? PayrollTables.NewEmployerPercent(state.Code, input.PayDate.Year);
            if (rate is null)
                warnings.Add($"Type your {state.Name} unemployment rate from your rate notice in Payroll settings: {state.Name} gives a new employer the rate of its industry, so OpenBook can't work it out.");
            else
            {
                if (rate is < 0m or > 15m)
                    throw new DomainException("payroll.state_rate", "The unemployment rate is a percent between 0 and 15.");
                if (setup.RatePercent is null)
                    warnings.Add($"{state.Name}'s new employer rate of {rate}% was used. Type your own rate from your rate notice in Payroll settings once {state.Name} sends one.");
                var suta = Percent(stateWages, rate.Value);
                steps.Add(new(tax, "Tax", $"{stateWages:N2} of the first {table.WageBase:N2} this year × {(setup.RatePercent is null ? "the new employer rate of " : "your rate of ")}{rate}%", suta));
                Add(lines, PayLineKind.StateUnemployment, suta);
            }

            var assessmentPercent = setup.AssessmentPercent ?? table.AssessmentPercent;
            if (assessmentPercent is < 0m or > 15m)
                throw new DomainException("payroll.state_rate", "The assessment is a percent between 0 and 15.");
            if (assessmentPercent > 0m)
            {
                var assessment = Percent(stateWages, assessmentPercent);
                steps.Add(new(tax, "Assessment", $"{stateWages:N2} × {assessmentPercent}% ({table.AssessmentName ?? "assessment"})", assessment));
                Add(lines, PayLineKind.StateUnemploymentAssessment, assessment);
            }

            if (table.EmployeePercent > 0m)
            {
                var employee = Percent(stateWages, table.EmployeePercent);
                steps.Add(new(tax, "Employee", $"{stateWages:N2} × {table.EmployeePercent}%, withheld from the employee", employee));
                Add(lines, PayLineKind.StateUnemploymentEmployee, employee);
            }
        }

        if (state.Code != PayrollStates.Washington)
            return (stateWages, 0m, note);

        var (wa, waWarning) = PayrollTables.WashingtonFor(input.PayDate);
        if (waWarning is not null)
            warnings.Add(waWarning);
        if (wa is null)
            return (stateWages, 0m, note);
        note += $"; Washington paid leave {wa.Year}";

        // Paid leave and WA Cares are on wages without tips (ESD).
        var wages = ficaWages - ficaTips;
        var paidLeaveWages = Math.Min(wages, Math.Max(0m, wa.PaidLeaveWageCap - input.YearToDate.PaidLeaveWages));
        var premium = Percent(paidLeaveWages, wa.PaidLeavePercent);
        var employeeShare = decimal.Round(paidLeaveWages * wa.PaidLeavePercent / 100m * wa.EmployeeSharePercent / 100m, 2, MidpointRounding.AwayFromZero);
        steps.Add(new("WA paid leave", "Premium", $"{paidLeaveWages:N2} of wages without tips (up to {wa.PaidLeaveWageCap:N2} this year) × {wa.PaidLeavePercent}%", premium));
        steps.Add(new("WA paid leave", "Employee", $"{wa.EmployeeSharePercent}% of the premium, withheld from the employee", employeeShare));
        Add(lines, PayLineKind.WaPaidLeave, employeeShare);
        if (setup.LargeEmployer)
        {
            steps.Add(new("WA paid leave", "Employer", "The rest of the premium, the employer's (50 or more employees in Washington)", premium - employeeShare));
            Add(lines, PayLineKind.WaPaidLeaveEmployer, premium - employeeShare);
        }
        else
            steps.Add(new("WA paid leave", "Employer", "None: under 50 employees in Washington, the employer's share isn't owed", 0m));
        if (paidLeaveWages < wages)
            warnings.Add($"This check reaches Washington's {wa.Year} paid leave cap of {wa.PaidLeaveWageCap:N2}: only {paidLeaveWages:N2} of it is taken for the premium.");

        if (setup.CaresExempt)
            steps.Add(new("WA Cares", "Premium", "None: the employee has an approved WA Cares exemption", 0m));
        else
        {
            var cares = Percent(wages, wa.CaresPercent);
            steps.Add(new("WA Cares", "Premium", $"{wages:N2} of wages without tips × {wa.CaresPercent}% (no cap), withheld from the employee", cares));
            Add(lines, PayLineKind.WaCares, cares);
        }

        return (stateWages, paidLeaveWages, note);
    }

    /// <summary>The paycheck's deductions and contributions, one line a kind, checked.</summary>
    private static List<BenefitLine> Benefits(IReadOnlyList<BenefitLine>? lines)
    {
        var result = new List<BenefitLine>();
        foreach (var group in (lines ?? []).GroupBy(b => b.Kind).OrderBy(g => g.Key))
        {
            if (!PayLineKinds.IsBenefit(group.Key))
                throw new DomainException("payroll.not_a_benefit", $"{PayLineKinds.Label(group.Key)} isn't a deduction or an employer contribution.");
            foreach (var b in group)
            {
                if (b.Amount < 0m || b.Amount > Money.MaxAmount || decimal.Round(b.Amount, 2) != b.Amount)
                    throw new DomainException("payroll.benefit_amount", $"{PayLineKinds.Label(b.Kind)}: enter an amount of zero or more, in cents.");
            }

            var amount = group.Sum(b => b.Amount);
            if (amount != 0m || group.Sum(b => b.Planned) != 0m)
                result.Add(new BenefitLine(group.Key, amount, group.Sum(b => b.Planned)));
        }

        return result;
    }

    private static string BenefitNote(PayLineKind kind) => kind switch
    {
        PayLineKind.Retirement401k or PayLineKind.Retirement403b => "Before income tax (federal and Georgia); Social Security, Medicare and unemployment still apply",
        PayLineKind.HealthPremium or PayLineKind.HsaContribution => "Through the cafeteria plan: before every tax",
        PayLineKind.Roth401k or PayLineKind.Roth403b => "After every tax",
        PayLineKind.EmployerRetirement or PayLineKind.EmployerHsa or PayLineKind.EmployerHealth => "Paid by the employer beside the pay: not wages",
        _ => "After taxes",
    };

    /// <summary>
    /// A garnishment over a quarter of the pay left after taxes, or that leaves less than 30 times the federal minimum wage
    /// a week, is worth a look: federal law (the Consumer Credit Protection Act, 15 U.S.C. 1673) usually stops ordinary
    /// garnishments at whichever takes less, though support orders and tax levies allow more. OpenBook
    /// takes what the order says and only warns.
    /// </summary>
    private static void Garnishment(List<(PayLineKind, decimal)> lines, List<BenefitLine> benefits, decimal paid, int periods, List<string> warnings)
    {
        var garnished = benefits.Where(b => b.Kind == PayLineKind.Garnishment).Sum(b => b.Amount);
        if (garnished == 0m)
            return;
        var disposable = paid - lines.Where(l => PayLineKinds.IsEmployeeTax(l.Item1)).Sum(l => l.Item2);
        if (garnished > Math.Max(0m, disposable) * 0.25m)
            warnings.Add($"The garnishment of {garnished:N2} is more than a quarter of the {Math.Max(0m, disposable):N2} left after taxes. Federal law usually limits an ordinary garnishment to that; child support and tax levies can take more. Check the order.");
        else if (disposable - garnished < ProtectedPayPerWeek * 52m / periods)
            warnings.Add($"The garnishment of {garnished:N2} leaves {disposable - garnished:N2} of the {disposable:N2} left after taxes. Federal law usually protects {ProtectedPayPerWeek * 52m / periods:N2} of it (30 times the minimum wage for each week); child support and tax levies can take more. Check the order.");
    }

    /// <summary>Warns when the year's deferrals or HSA contributions pass the IRS limits (the employee is the one taxed on an excess).</summary>
    private static void Limits(FederalTable table, PayInput input, List<BenefitLine> benefits, List<string> warnings)
    {
        if (table.Limits is not { } limits)
            return;
        var deferrals = benefits.Where(b => PayLineKinds.IsElectiveDeferral(b.Kind)).Sum(b => b.Amount);
        var deferralLimit = limits.DeferralLimit(input.AgeAtYearEnd);
        if (deferrals > 0m && input.YearToDate.ElectiveDeferrals + deferrals > deferralLimit)
            warnings.Add($"401(k) and 403(b) deferrals reach {input.YearToDate.ElectiveDeferrals + deferrals:N2} this year with this check, over the {table.Year} limit of {deferralLimit:N2}{(input.AgeAtYearEnd is null ? " (no birth date on file, so no catch-up is counted)" : "")}. Lower the deferral or end it for the year.");
        var hsa = benefits.Where(b => PayLineKinds.IsHsa(b.Kind)).Sum(b => b.Amount);
        var hsaLimit = limits.HsaLimit(input.HsaFamily, input.AgeAtYearEnd);
        if (hsa > 0m && input.YearToDate.HsaContributions + hsa > hsaLimit)
            warnings.Add($"HSA contributions, the employee's and yours, reach {input.YearToDate.HsaContributions + hsa:N2} this year with this check, over the {table.Year} {(input.HsaFamily ? "family" : "self-only")} limit of {hsaLimit:N2}. Lower them or end them for the year.");
    }

    /// <summary>The check pays only a bonus or commission: the period's regular pay is on another one.</summary>
    private static bool SupplementalOnly(PayInput input) => input.Earnings.All(e => e.Amount == 0m || PayLineKinds.IsSupplemental(e.Kind));

    private static decimal Amount(List<(PayLineKind, decimal)> lines, PayLineKind kind) => lines.Where(l => l.Item1 == kind).Sum(l => l.Item2);

    /// <summary>Pub 15-T Worksheet 1A, with supplemental wages at the flat rate when Pub 15 section 7 allows it.</summary>
    private static decimal FederalIncomeTax(FederalTable table, PayInput input, decimal regular, decimal supplemental, int periods, List<PayStep> steps)
    {
        const string Tax = "Federal income tax";
        var w4 = input.Federal;
        if (w4.Exempt)
        {
            steps.Add(new(Tax, "Exempt", "The employee's W-4 claims exemption from withholding (it ends the next February 15 unless a new W-4 comes in).", 0m));
            var overMillion = Math.Max(0m, input.YearToDate.SupplementalWages + supplemental - Math.Max(SupplementalMillion, input.YearToDate.SupplementalWages));
            if (overMillion <= 0m)
                return 0m;
            var mandatory = Percent(overMillion, table.SupplementalOverMillionPercent);
            steps.Add(new(Tax, "Over $1 million", $"{overMillion:N2} of supplemental wages over $1,000,000 this year × {table.SupplementalOverMillionPercent}% (required)", mandatory));
            return mandatory;
        }

        // Supplemental wages at the flat rate need income tax withheld from regular wages this year (or last: unknown
        // here, so this year's only); otherwise they're added to regular wages (the aggregate method).
        var only = SupplementalOnly(input);
        var flat = supplemental > 0m && (input.YearToDate.FederalIncomeTaxWithheld > 0m || !only && Worksheet1A(table, w4, regular, periods) > 0m);
        var withRegular = flat ? regular : regular + supplemental;
        // With no regular pay on the check, the flat rate is all there is: the W-4's yearly and per-period amounts belong to the regular paychecks.
        var tentative = flat && only ? 0m : Worksheet1A(table, w4, withRegular, periods, steps);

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
    /// A state with income tax's withholding other than Georgia's (L10 P9), North Carolina's annualized method (Form
    /// NC-30): the period's wages times the periods in a year, less the standard deduction for the certificate's filing
    /// status and the allowance amount for each allowance, times the withholding rate, back to the pay period, rounded to
    /// the whole dollar where the state says so, plus any extra the certificate asks for. Supplemental wages go with the
    /// regular wages (the aggregate method, which the state allows whether or not tax was withheld from regular pay).
    /// No certificate withholds as single with no allowances.
    /// </summary>
    public static decimal StateIncomeTax(IncomeTaxState state, StateIncomeRates rates, StateIncomeSetup certificate, decimal regular, decimal supplemental, int periods,
        List<PayStep>? steps = null, decimal federalTax = 0m)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(rates);
        ArgumentNullException.ThrowIfNull(certificate);
        var tax = $"{state.Name} income tax";
        void Step(string line, string text, decimal? amount) => steps?.Add(new(tax, line, text, amount));
        if (certificate.HasCertificate && certificate.Exempt)
        {
            Step("Exempt", $"The employee's {state.Certificate} claims exemption from {state.Name} withholding.", 0m);
            return 0m;
        }

        var extra = certificate.HasCertificate ? certificate.ExtraPerPeriod : 0m;
        if (state.Elections is not null)
            return ElectedStateTax(state, rates, certificate, regular + supplemental, Step) + extra;
        var status = state.StatusFor(certificate.HasCertificate ? certificate.Status : null);
        var allowances = certificate.HasCertificate ? certificate.Allowances : 0;
        var others = certificate.HasCertificate && rates.OtherAllowance > 0m ? certificate.OtherAllowances : 0;
        if (!certificate.HasCertificate)
            Step(state.Certificate, state.FilingStatuses.Count == 0 ? $"No {state.Certificate} on file: withheld with no allowances"
                : $"No {state.Certificate} on file: withheld as {StatusLabel(status)} with no {(rates.DependentTiers is null ? "allowances" : "dependents")}", null);
        var wages = regular + supplemental;
        var annual = wages * periods;
        var deduction = rates.Deduction(status, annual, allowances);
        var each = rates.AllowanceOn(annual);
        var allowanceAmount = allowances * each + others * rates.OtherAllowance;
        var federal = rates.DeductsFederalTax ? federalTax * periods : 0m;
        var personal = rates.PersonalExemption?.GetValueOrDefault(status) ?? 0m;
        var taxable = Math.Max(0m, annual - deduction - allowanceAmount - federal - personal);
        var yearly = rates.Tax(taxable, status);
        var perPeriod = yearly / periods;
        var rounded = rates.RoundToDollar ? decimal.Round(perPeriod, 0, MidpointRounding.AwayFromZero) : decimal.Round(perPeriod, 2, MidpointRounding.AwayFromZero);
        Step("1", supplemental > 0m ? $"Wages this pay period, {supplemental:N2} of them supplemental (added to regular wages)" : "Wages this pay period", wages);
        Step("2", $"Line 1 × {periods} pay periods", annual);
        Step("3", rates.PhasedDeductions?.ContainsKey(status) == true ? $"Standard deduction for {StatusLabel(status)} on line 2's wages"
            : rates.DeductionPercent is { } dp
            ? rates.DeductionNeedsAllowance && allowances < 1
                ? "Standard deduction: none, since no allowance is claimed"
                : $"Standard deduction, {dp}% of line 2{(rates.DeductionCap is { } cap ? $" up to {cap:N0}" : "")}"
            : state.FilingStatuses.Count == 0 ? deduction > 0m ? "Standard deduction" : $"Standard deduction: none in {state.Name}'s method"
            : $"Standard deduction, {StatusLabel(status)}", deduction);
        Step("4", rates.DependentTiers is null ? $"{allowances} allowance{(allowances == 1 ? "" : "s")} × {each:N0}{(others > 0 ? $" and {others} for age or blindness × {rates.OtherAllowance:N0}" : "")}"
            : $"{allowances} dependent{(allowances == 1 ? "" : "s")} × {each:N0}", allowanceAmount);
        if (rates.DeductsFederalTax)
            Step("4a", $"Federal income tax withheld {federalTax:N2} × {periods}", federal);
        if (rates.PersonalExemption is not null)
            Step("4b", $"Personal exemption, {StatusLabel(status)}", personal);
        Step("5", rates.DeductsFederalTax || rates.PersonalExemption is not null ? "Line 2 − 3 − 4 − 4a − 4b, not below zero" : "Line 2 − 3 − 4, not below zero", taxable);
        Step("6", (rates.StatusBrackets?.GetValueOrDefault(status) ?? rates.Brackets) is { Count: > 0 } brackets && brackets.Last(r => taxable >= r.From) is var row
            ? $"Line 5: {row.Base:N2} plus {row.Percent}% of the amount over {row.From:N0}"
            : $"Line 5 × {rates.Percent}%", decimal.Round(yearly, 2, MidpointRounding.AwayFromZero));
        Step("7", rates.RoundToDollar ? $"Line 6 ÷ {periods}, rounded to the whole dollar" : $"Line 6 ÷ {periods}", rounded);
        if (extra > 0m)
            Step("8", $"Extra withholding on the {state.Certificate}", extra);
        return rounded + extra;
    }

    /// <summary>A state whose certificate asks for a percent of the pay (Arizona's A-4): that percent of the period's wages, the state's default without one.</summary>
    private static decimal ElectedStateTax(IncomeTaxState state, StateIncomeRates rates, StateIncomeSetup certificate, decimal wages, Action<string, string, decimal?> step)
    {
        var chosen = certificate.HasCertificate ? certificate.ElectedPercent : null;
        var tax = Percent(wages, chosen ?? rates.Percent);
        step("1", "Wages this pay period", wages);
        step("2", chosen is { } percent ? $"Line 1 × {percent}%, chosen on the {state.Certificate}" : $"Line 1 × {rates.Percent}%, {state.Name}'s rate without a choice on Form {state.Certificate}", tax);
        if (certificate is { HasCertificate: true, ExtraPerPeriod: > 0m })
            step("3", $"Extra withholding on the {state.Certificate}", certificate.ExtraPerPeriod);
        return tax;
    }

    private static string StatusLabel(StateFilingStatus status) => status switch
    {
        StateFilingStatus.MarriedJointly => "married filing jointly",
        StateFilingStatus.HeadOfHousehold => "head of household",
        StateFilingStatus.MarriedSeparately => "married filing separately",
        StateFilingStatus.NoPersonalExemption => "no personal exemption",
        _ => "single",
    };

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
