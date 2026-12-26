using OpenBook.Domain.Common;

namespace OpenBook.Domain.Payroll;

/// <summary>
/// A state with no income tax on wages (L10 P7): nothing to withhold for the state, but its own unemployment tax (its
/// wage base each year and the employer's own rate), new hire reporting and a quarterly wage report. The facts here
/// don't change by year; the yearly figures are in <see cref="StateTable"/>.
/// </summary>
/// <param name="Agency">Who the quarterly unemployment report and payment go to.</param>
/// <param name="Report">What that report is called.</param>
/// <param name="Portal">Where it's filed online.</param>
/// <param name="MovesToBusinessDay">The state's rules say a due date on a weekend or holiday moves to the next business day; elsewhere OpenBook doesn't move it.</param>
/// <param name="NewHireDays">How many days after the hire the new hire report is due.</param>
/// <param name="NewHireRegistry">Who takes new hire reports.</param>
/// <param name="ReportAlsoAsks">What the wage report asks for that OpenBook doesn't keep, for the guide and the quarter page.</param>
/// <param name="Unemployment">The agency value payments to it are recorded under.</param>
/// <param name="Form">The filing value its quarterly report is noted under.</param>
/// <param name="CafeteriaPlanIsWages">What an employee puts into a cafeteria plan (health premiums, HSA) is unemployment wages there, though not Social Security or FUTA wages.</param>
public sealed record PayrollState(
    string Code, string Name, string Agency, string Report, string Portal, bool MovesToBusinessDay, int NewHireDays, string NewHireRegistry,
    string? ReportAlsoAsks, PayrollAgency Unemployment, PayrollForm Form, bool CafeteriaPlanIsWages = false)
{
    /// <summary>A paycheck's unemployment wages before the wage base: the gross, less the cafeteria plan's deductions where the state leaves them out.</summary>
    public decimal UnemploymentWages(decimal gross, decimal cafeteriaPlan) => CafeteriaPlanIsWages ? gross : gross - cafeteriaPlan;
}

/// <summary>
/// One year's unemployment figures for a state with no income tax, typed from the state agency's own pages (each entry
/// names its source). Rates are percents.
/// </summary>
/// <param name="EmployeePercent">What the employee pays on the same wages (Alaska); 0 elsewhere.</param>
/// <param name="NewEmployerPercent">The rate a new employer pays until the state gives its own, where there's one for everyone; null where it goes by industry.</param>
/// <param name="AssessmentPercent">A charge the state works out on the same wages and shows on its own line (Nevada's Career Enhancement Program, South Dakota's investment fee for new employers); the company can type its own.</param>
public sealed record StateTable(
    int Year, string State, decimal WageBase, decimal EmployeePercent, decimal? NewEmployerPercent, decimal AssessmentPercent, string? AssessmentName,
    string Source, string Url, DateOnly CheckedOn);

/// <summary>
/// Washington's premiums withheld on top of unemployment (Employment Security Department): Paid Family and Medical
/// Leave, on wages without tips up to the Social Security wage base, split between the employee and (with 50 or more
/// employees in Washington) the employer; and the WA Cares Fund, the employee's, on every wage without tips.
/// </summary>
/// <param name="PaidLeavePercent">The whole premium, a percent of the wages.</param>
/// <param name="EmployeeSharePercent">The employee's share of the premium, a percent of it; the employer pays the rest.</param>
public sealed record WashingtonTable(
    int Year, decimal PaidLeavePercent, decimal EmployeeSharePercent, decimal PaidLeaveWageCap, decimal CaresPercent, string Source, string Url, DateOnly CheckedOn);

/// <summary>How often a state's income tax withheld is paid, as its revenue department assigned it from the amounts withheld.</summary>
public enum StatePayer
{
    /// <summary>A month's withholding by a day of the next month.</summary>
    Monthly,

    /// <summary>Wednesday to Friday paydays by the next Wednesday, Saturday to Tuesday by the next Friday.</summary>
    Semiweekly,

    /// <summary>The quarter's withholding with its quarterly return.</summary>
    Quarterly,
}

/// <summary>
/// A state with its own income tax on wages, other than Georgia (L10 P9): who takes the withholding, the employee's
/// certificate, the returns and when they're due, and the state's code in the W-2 file. Its unemployment side is a
/// <see cref="PayrollState"/> like the states with no income tax (<see cref="Unemployment"/>). The yearly withholding
/// figures are in <see cref="StateIncomeTable"/>.
/// </summary>
/// <param name="Certificate">The employee's withholding certificate (NC-4).</param>
/// <param name="QuarterReturn">The return a quarter's withholding is reported on, for the quarter page and the filing note.</param>
/// <param name="AnnualReturn">The yearly reconciliation sent with the W-2s (NC-3).</param>
/// <param name="Efw2Code">The state's numeric code in the W-2 file (EFW2 Appendix F).</param>
/// <param name="MonthlyDueDay">A monthly payer's day of the next month.</param>
/// <param name="DecemberDueJanuary31">December's withholding is due with the yearly return on January 31 instead of on <paramref name="MonthlyDueDay"/>.</param>
/// <param name="AllowanceLimit">More allowances than this (or exempt) on a certificate is a copy the state wants to see; null when the state names no number.</param>
/// <param name="Rules">One line on the payer types and their thresholds, for settings and the guide.</param>
/// <param name="W2FileName">The name the state's W-2 upload wants; "YY" is replaced by the tax year's last two digits.</param>
/// <param name="UsesFilingStatus">The certificate's filing status changes the withholding (North Carolina's standard deduction); South Carolina's doesn't.</param>
/// <param name="FollowsFederal">The withholding is paid when the federal 941 deposits are (South Carolina's resident employers), not on a payer type of the state's own.</param>
/// <param name="FourthQuarterIsAnnual">The fourth quarter's return is the yearly reconciliation (South Carolina's WH-1606), so it has no quarterly return of its own.</param>
/// <param name="WithholdingDigits">How many digits the withholding account number has, where the state says (North Carolina's nine); null for any.</param>
/// <param name="Statuses">The certificate's filing statuses, where the state has others than North Carolina's three (Alabama's five).</param>
/// <param name="DefaultStatus">The status without a certificate (single; Alabama's "0", no personal exemption).</param>
/// <param name="Payers">The payer types the state has (Alabama has no semiweekly); null for all three.</param>
/// <param name="ThirdMonthWithReturn">A monthly payer pays a quarter's third month with the quarterly return, not on its monthly day (Alabama's A-6 and A-1).</param>
/// <param name="OtherAllowances">Where the certificate has the second count of allowances, for age and blindness ("IL-W-4 line 2"); null when it has none.</param>
/// <param name="Elections">The percentages of pay the certificate offers (Arizona's A-4), in place of allowances and a formula.</param>
/// <param name="Paying">How the withholding is paid and the quarter's return filed, for the quarter page.</param>
public sealed record IncomeTaxState(
    string Code, string Name, string Revenue, string Certificate, string QuarterReturn, string AnnualReturn, string Portal, string Efw2Code,
    int MonthlyDueDay, bool DecemberDueJanuary31, int? AllowanceLimit, string Rules, PayrollAgency Withholding, PayrollForm QuarterForm, PayrollForm AnnualForm,
    PayrollState Unemployment, string W2FileName = "W2REPORT.txt", bool UsesFilingStatus = true, bool FollowsFederal = false, bool FourthQuarterIsAnnual = false,
    int? WithholdingDigits = null, IReadOnlyList<StateFilingStatus>? Statuses = null, StateFilingStatus DefaultStatus = StateFilingStatus.SingleFiler,
    IReadOnlyList<StatePayer>? Payers = null, bool ThirdMonthWithReturn = false,
    string? OtherAllowances = null, IReadOnlyList<decimal>? Elections = null, string? Paying = null)
{
    /// <summary>The certificate's filing statuses that change the withholding; none where the state's doesn't (South Carolina).</summary>
    public IReadOnlyList<StateFilingStatus> FilingStatuses => Statuses
        ?? (UsesFilingStatus ? [StateFilingStatus.SingleFiler, StateFilingStatus.MarriedJointly, StateFilingStatus.HeadOfHousehold] : []);

    /// <summary>The status the withholding uses: the certificate's where the state has it, otherwise the state's default (North Carolina's married filing separately is single).</summary>
    public StateFilingStatus StatusFor(StateFilingStatus? certificate) =>
        certificate is { } s && FilingStatuses.Contains(s) ? s : DefaultStatus;

    public IReadOnlyList<StatePayer> PayerTypes => Payers ?? [StatePayer.Monthly, StatePayer.Semiweekly, StatePayer.Quarterly];

    public string W2File(int year) => W2FileName.Replace("YY", (year % 100).ToString("00", System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);

    /// <summary>Whether a quarter has its own withholding return (not the fourth where the yearly return takes its place).</summary>
    public bool HasQuarterReturn(int quarter) => !(FourthQuarterIsAnnual && quarter == 4);
}

/// <summary>
/// A state certificate's filing status. North Carolina's NC-4 uses the first three (married filing separately is
/// withheld as single); Alabama's A-4 all five ("0", "S", "MS", "M", "H"). South Carolina's SC W-4 has none that counts.
/// Stored by name, so new values go at the end.
/// </summary>
public enum StateFilingStatus
{
    SingleFiler,
    MarriedJointly,
    HeadOfHousehold,
    MarriedSeparately,
    NoPersonalExemption,
}

/// <summary>Alabama's standard deduction, which shrinks as the yearly wages grow: <paramref name="Amount"/> up to <paramref name="Over"/>, less <paramref name="Reduce"/> for each <paramref name="Step"/> (or part) above it, never below <paramref name="Floor"/>.</summary>
public sealed record PhasedDeduction(decimal Amount, decimal Over, decimal Step, decimal Reduce, decimal Floor)
{
    public decimal On(decimal annualWages) =>
        annualWages <= Over ? Amount : Math.Max(Floor, Amount - (Math.Floor((annualWages - Over - 1m) / Step) + 1m) * Reduce);
}

/// <summary>An amount for each dependent while the yearly wages are at most <paramref name="UpTo"/> (Alabama's; null for any wages).</summary>
public sealed record DependentTier(decimal? UpTo, decimal Amount);

/// <summary>
/// A state's withholding formula from one date on, all yearly: the wages less a standard deduction (a fixed amount by
/// filing status, or a percent of the wages up to a cap, where some states give it only with an allowance) and an
/// amount an allowance, then a flat rate or brackets.
/// </summary>
/// <param name="Percent">The flat withholding rate, in percent (North Carolina's is its income tax rate plus 0.1); unused with <paramref name="Brackets"/>.</param>
/// <param name="RoundToDollar">The state rounds the withholding to the whole dollar (North Carolina's percentage and annualized methods).</param>
/// <param name="Brackets">Rows of at least, base and percent of the excess, as Pub 15-T's (South Carolina's addition method); null for a flat rate.</param>
/// <param name="DeductionPercent">A standard deduction that's a percent of the yearly wages (South Carolina's 10%), up to <paramref name="DeductionCap"/>, in place of the fixed amounts.</param>
/// <param name="DeductionNeedsAllowance">The percent deduction is given only to an employee who claims one or more allowances.</param>
/// <param name="StatusBrackets">Brackets for a filing status that has its own (Alabama's married filing jointly), in place of <paramref name="Brackets"/>.</param>
/// <param name="PhasedDeductions">A standard deduction by status that shrinks with the wages (Alabama's), in place of the fixed amounts.</param>
/// <param name="PersonalExemption">A yearly amount by filing status taken off as well (Alabama's $1,500 or $3,000).</param>
/// <param name="DependentTiers">The allowances are dependents worth an amount that depends on the wages (Alabama's $1,000, $500 or $300), in place of <paramref name="Allowance"/>.</param>
/// <param name="DeductsFederalTax">The federal income tax withheld, made yearly, is taken off the wages too (Alabama).</param>
/// <param name="SupplementalPercent">The flat rate the state allows on supplemental wages paid apart from regular wages; null where it names none (South Carolina).</param>
/// <param name="OtherAllowance">What each allowance for age or blindness is worth (Illinois's $1,000, Virginia's $800).</param>
public sealed record StateIncomeRates(DateOnly EffectiveFrom, decimal Percent, decimal Allowance, IReadOnlyDictionary<StateFilingStatus, decimal> StandardDeduction, bool RoundToDollar,
    IReadOnlyList<WithholdingRow>? Brackets = null, decimal? DeductionPercent = null, decimal? DeductionCap = null, bool DeductionNeedsAllowance = false,
    IReadOnlyDictionary<StateFilingStatus, IReadOnlyList<WithholdingRow>>? StatusBrackets = null,
    IReadOnlyDictionary<StateFilingStatus, PhasedDeduction>? PhasedDeductions = null,
    IReadOnlyDictionary<StateFilingStatus, decimal>? PersonalExemption = null,
    IReadOnlyList<DependentTier>? DependentTiers = null, bool DeductsFederalTax = false, decimal? SupplementalPercent = null, decimal OtherAllowance = 0m)
{
    /// <summary>The standard deduction on a year's wages.</summary>
    public decimal Deduction(StateFilingStatus status, decimal annualWages, int allowances) =>
        PhasedDeductions?.GetValueOrDefault(status) is { } phased ? phased.On(annualWages)
        : DeductionPercent is { } percent
            ? DeductionNeedsAllowance && allowances < 1 ? 0m : Math.Min(annualWages * percent / 100m, DeductionCap ?? decimal.MaxValue)
            : StandardDeduction.GetValueOrDefault(status);

    /// <summary>What each allowance (or dependent) is worth on a year's wages.</summary>
    public decimal AllowanceOn(decimal annualWages) =>
        DependentTiers is { Count: > 0 } tiers ? tiers.First(t => t.UpTo is null || annualWages <= t.UpTo).Amount : Allowance;

    /// <summary>The yearly tax on taxable wages.</summary>
    public decimal Tax(decimal taxable, StateFilingStatus status = StateFilingStatus.SingleFiler)
    {
        var brackets = StatusBrackets?.GetValueOrDefault(status) ?? Brackets;
        if (brackets is not { Count: > 0 } rows)
            return taxable * Percent / 100m;
        var row = rows.Last(r => taxable >= r.From);
        return row.Base + (taxable - row.From) * row.Percent / 100m;
    }

    /// <summary>The rate or the brackets' rates, for the paycheck's note: "3.59%" or "1.99% to 5.21%".</summary>
    public string Rates => Brackets is { Count: > 0 } rows
        ? $"{rows.First(r => r.Percent > 0m).Percent}% to {rows[^1].Percent}%"
        : $"{Percent}%";
}

/// <summary>A year's withholding figures for a state with income tax other than Georgia, typed from its revenue department's own employer instructions (each file names its source).</summary>
public sealed record StateIncomeTable(int Year, string State, string Source, string Url, DateOnly CheckedOn, IReadOnlyList<StateIncomeRates> Entries);

/// <summary>The states payroll knows (L10 P7): Georgia, and the nine with no income tax on wages.</summary>
public static class PayrollStates
{
    public const string Georgia = "GA";
    public const string Washington = "WA";

    /// <summary>Georgia's new hire reports are due within 10 days.</summary>
    public const int GeorgiaNewHireDays = 10;

    /// <summary>The federal law's longest time to report a new hire, and most states'.</summary>
    public const int UsualNewHireDays = 20;

    public static IReadOnlyList<PayrollState> NoIncomeTax { get; } =
    [
        new("AK", "Alaska", "Alaska Department of Labor and Workforce Development, Employment Security Tax", "Quarterly Contribution Report (TQ01C)",
            "the department's Employment Security Tax online services", false, 20, "Alaska Child Support Services (its Business Portal)",
            "each employee's occupation (title or code) and the area they work in (the geographic code)", PayrollAgency.UnemploymentAK, PayrollForm.UnemploymentAK),
        new("FL", "Florida", "Florida Department of Revenue, Reemployment Tax", "Employer's Quarterly Report (RT-6)", "the Department of Revenue's File and Pay",
            true, 20, "the Florida New Hire Reporting Center", null, PayrollAgency.UnemploymentFL, PayrollForm.UnemploymentFL),
        new("NV", "Nevada", "Nevada DETR, Employment Security Division", "quarterly contribution and wage report", "the ESS employer portal", true, 20,
            "DETR's New Hire Unit", "the tips each employee reported, on their own", PayrollAgency.UnemploymentNV, PayrollForm.UnemploymentNV,
            CafeteriaPlanIsWages: true), // Employer Handbook (9/2023), Payments That ARE Wages.
        new("NH", "New Hampshire", "New Hampshire Employment Security", "quarterly tax and wage report", "WebTax", false, 20,
            "New Hampshire Employment Security's directory of new hires", null, PayrollAgency.UnemploymentNH, PayrollForm.UnemploymentNH),
        new("SD", "South Dakota", "South Dakota Department of Labor and Regulation, Reemployment Assistance", "quarterly report (Form 21)",
            "the Internet Quarterly Wage Reporting System", false, 20, "the South Dakota New Hire Reporting Center", null, PayrollAgency.UnemploymentSD, PayrollForm.UnemploymentSD),
        new("TN", "Tennessee", "Tennessee Department of Labor and Workforce Development", "quarterly premium and wage report", "Employer e-Services", false, 20,
            "the Tennessee New Hire Reporting Program", null, PayrollAgency.UnemploymentTN, PayrollForm.UnemploymentTN),
        new("TX", "Texas", "Texas Workforce Commission", "Employer's Quarterly Report", "Unemployment Tax Services", true, 20,
            "the Office of the Attorney General's employer portal", null, PayrollAgency.UnemploymentTX, PayrollForm.UnemploymentTX),
        new("WA", "Washington", "Washington Employment Security Department", "quarterly tax and wage report", "the Employer Account Management System (EAMS)",
            true, 20, "the Division of Child Support's New Hire Program", "each employee's hours worked and job title or occupation (SOC) code",
            PayrollAgency.UnemploymentWA, PayrollForm.UnemploymentWA, CafeteriaPlanIsWages: true), // Unemployment Insurance Tax Handbook for Employers (2026), wages to report.
        new("WY", "Wyoming", "Wyoming Department of Workforce Services, Unemployment Insurance", "quarterly summary and wage report", "the WYUI employer portal",
            true, 20, "the Wyoming New Hire Reporting Center", null, PayrollAgency.UnemploymentWY, PayrollForm.UnemploymentWY),
    ];

    public const string NorthCarolina = "NC";
    public const string SouthCarolina = "SC";
    public const string Alabama = "AL";
    public const string Illinois = "IL";
    public const string Virginia = "VA";
    public const string Arizona = "AZ";

    /// <summary>
    /// The states with income tax other than Georgia that payroll calculates (L10 P9), one a step: their withholding, and
    /// their unemployment through the same setup as the states with no income tax.
    /// </summary>
    public static IReadOnlyList<IncomeTaxState> IncomeTax { get; } =
    [
        new(NorthCarolina, "North Carolina", "North Carolina Department of Revenue", "NC-4", "NC-5 or NC-5Q", "NC-3", "the Department of Revenue's eNC3 and online filing",
            "37", 15, true, 10,
            "Quarterly under $250 a month on average, monthly from $250 to under $2,000, semiweekly from $2,000 (Form NC-30).",
            PayrollAgency.WithholdingNC, PayrollForm.WithholdingNC, PayrollForm.AnnualNC,
            new("NC", "North Carolina", "North Carolina Division of Employment Security", "Quarterly Tax and Wage Report", "NCSUITS", true, 20,
                "the North Carolina New Hire Directory", null, PayrollAgency.UnemploymentNC, PayrollForm.UnemploymentNC),
            WithholdingDigits: 9),
        new(SouthCarolina, "South Carolina", "South Carolina Department of Revenue", "SC W-4", "WH-1605", "WH-1606", "MyDORWAY", "45", 15, false, null,
            "A South Carolina employer pays its withholding when its federal deposits are due (Form WH-105), so it follows the federal deposit schedule in Payroll settings.",
            PayrollAgency.WithholdingSC, PayrollForm.WithholdingSC, PayrollForm.AnnualSC,
            new("SC", "South Carolina", "South Carolina Department of Employment and Workforce", "quarterly wage report", "the State Unemployment Insurance Tax System (SUITS)",
                true, 20, "the South Carolina New Hire Reporting Program (newhire.sc.gov)", "each employee's hours worked and occupation (SOC) code",
                PayrollAgency.UnemploymentSC, PayrollForm.UnemploymentSC),
            "W2Report_YY.txt", UsesFilingStatus: false, FollowsFederal: true, FourthQuarterIsAnnual: true),
        new(Alabama, "Alabama", "Alabama Department of Revenue", "A-4", "A-1", "A-3", "My Alabama Taxes (MAT)", "01", 15, false, null,
            "Monthly with Form A-6 when more than $1,000 is withheld in the first or second month of a quarter (the third month is paid with the A-1); otherwise quarterly with the A-1. A payment of $750 or more is made electronically.",
            PayrollAgency.WithholdingAL, PayrollForm.WithholdingAL, PayrollForm.AnnualAL,
            new("AL", "Alabama", "Alabama Department of Workforce", "Contribution and Wage Report", "eGov", false, 7, "the Alabama New-Hire Program", null,
                PayrollAgency.UnemploymentAL, PayrollForm.UnemploymentAL, CafeteriaPlanIsWages: true), // Department of Workforce, Employers FAQ.
            "W2Report.txt",
            Statuses: [StateFilingStatus.NoPersonalExemption, StateFilingStatus.SingleFiler, StateFilingStatus.MarriedSeparately, StateFilingStatus.MarriedJointly, StateFilingStatus.HeadOfHousehold],
            DefaultStatus: StateFilingStatus.NoPersonalExemption, Payers: [StatePayer.Monthly, StatePayer.Quarterly], ThirdMonthWithReturn: true),
        new(Illinois, "Illinois", "Illinois Department of Revenue", "IL-W-4", "IL-941", "W-2 file", "MyTax Illinois", "17", 15, false, null,
            "Monthly with $12,000 or less withheld in the look-back year (July 1 to June 30), semiweekly over it, and from the quarter after one with more than $12,000 (Form IL-941 instructions).",
            PayrollAgency.WithholdingIL, PayrollForm.WithholdingIL, PayrollForm.AnnualIL,
            new("IL", "Illinois", "Illinois Department of Employment Security", "UI-3/40 contribution and wage report", "MyTax Illinois", true, 20,
                "the Illinois New Hire Directory (IDES)", "wages every month as well, from an employer with 25 or more employees in the year before",
                PayrollAgency.UnemploymentIL, PayrollForm.UnemploymentIL),
            UsesFilingStatus: false, Payers: [StatePayer.Monthly, StatePayer.Semiweekly], OtherAllowances: "IL-W-4 line 2",
            Paying: "Pay each month's or semiweekly period's withholding in MyTax Illinois (Form IL-501), and file the IL-941 there by the last day of the month after the quarter. Illinois has no yearly return: the four IL-941s and the W-2 file settle the year."),
        new(Virginia, "Virginia", "Virginia Tax", "VA-4", "VA-5 or VA-16", "VA-6", "Virginia Tax's Business Online Services or eForms", "51", 25, false, null,
            "Quarterly under $100 a month on average, monthly from $100 to under $1,000, semiweekly from $1,000 (Virginia's Income Tax Withholding Guide for Employers).",
            PayrollAgency.WithholdingVA, PayrollForm.WithholdingVA, PayrollForm.AnnualVA,
            new("VA", "Virginia", "Virginia Employment Commission", "quarterly tax and payroll report (FC-20 and FC-21)", "the VEC employer portal", true, 20,
                "the Virginia New Hire Reporting Center", null, PayrollAgency.UnemploymentVA, PayrollForm.UnemploymentVA),
            UsesFilingStatus: false, OtherAllowances: "VA-4 line 1(b)",
            Paying: "A quarterly payer files one VA-5 with the quarter's payment; a monthly payer files a VA-5 with each month's payment by the 25th of the next month (mark the quarter filed after the third); a semiweekly payer pays with VA-15 and files the VA-16 for the quarter."),
        new(Arizona, "Arizona", "Arizona Department of Revenue", "A-4", "A1-QRT", "A1-R", "AZTaxes.gov", "04", 15, false, null,
            "Quarterly when the last four quarters averaged $1,500 or less withheld; over it, on the days your federal deposits are due: choose monthly or semiweekly to match your federal schedule (Arizona's withholding filing obligations).",
            PayrollAgency.WithholdingAZ, PayrollForm.WithholdingAZ, PayrollForm.AnnualAZ,
            new("AZ", "Arizona", "Arizona Department of Economic Security", "Unemployment Tax and Wage Report (UC-018)", "the Tax and Wage System (TWS)", true, 20,
                "the Arizona New Hire Reporting Center", null, PayrollAgency.UnemploymentAZ, PayrollForm.UnemploymentAZ),
            UsesFilingStatus: false, Elections: [0.5m, 1m, 1.5m, 2m, 2.5m, 3m, 3.5m],
            Paying: "Pay in AZTaxes.gov, and file the A1-QRT there by the last day of the month after the quarter."),
    ];

    /// <summary>Every state whose unemployment payroll works out besides Georgia: the nine with no income tax and the states with income tax (L10 P7, P9).</summary>
    public static IReadOnlyList<PayrollState> Unemployment { get; } = [.. NoIncomeTax, .. IncomeTax.Select(s => s.Unemployment)];

    /// <summary>A state whose unemployment payroll works out besides Georgia (one of the nine, or a state with income tax), or null.</summary>
    public static PayrollState? Find(string? code) => Unemployment.FirstOrDefault(s => s.Code == code);

    public static PayrollState? ForAgency(PayrollAgency agency) => Unemployment.FirstOrDefault(s => s.Unemployment == agency);

    public static PayrollState? ForForm(PayrollForm form) => Unemployment.FirstOrDefault(s => s.Form == form);

    /// <summary>Tennessee's and New Hampshire's unemployment rates run from July 1 to June 30, so a rate's year isn't its paychecks' calendar year.</summary>
    public static bool RateYearStartsInJuly(string code) => code is "TN" or "NH";

    /// <summary>A state with income tax other than Georgia that payroll calculates, or null.</summary>
    public static IncomeTaxState? FindIncomeTax(string? code) => IncomeTax.FirstOrDefault(s => s.Code == code);

    public static IncomeTaxState? ForWithholdingAgency(PayrollAgency agency) => IncomeTax.FirstOrDefault(s => s.Withholding == agency);

    public static IncomeTaxState? ForWithholdingForm(PayrollForm form) => IncomeTax.FirstOrDefault(s => s.QuarterForm == form);

    public static IncomeTaxState? ForAnnualForm(PayrollForm form) => IncomeTax.FirstOrDefault(s => s.AnnualForm == form);

    /// <summary>The states payroll calculates: Georgia, the nine, and the states with income tax added since.</summary>
    public static bool IsCalculated(string? code) => code == Georgia || Find(code) is not null;

    /// <summary>Every state whose payroll taxes OpenBook works out, Georgia first: one list, for the pages that name them.</summary>
    public static IReadOnlyList<string> Calculated { get; } =
        [Georgia, .. IncomeTax.Select(s => s.Code).Where(c => c != Georgia), .. NoIncomeTax.Select(s => s.Code)];

    public static string Name(string code) => code == Georgia ? "Georgia" : Find(code)?.Name ?? code;

    /// <summary>
    /// When a state's withholding is due (L10 P9): monthly by its day of the next month (December's by January 31 where the
    /// state says so), semiweekly by the next Wednesday or Friday, quarterly by the last day of the month after the
    /// quarter; each moved past a weekend (a state holiday it might also skip would only make OpenBook's date a day early).
    /// </summary>
    public static DateOnly WithholdingDue(IncomeTaxState state, StatePayer payer, DateOnly periodStart, DateOnly nominalEnd)
    {
        ArgumentNullException.ThrowIfNull(state);
        var due = payer switch
        {
            StatePayer.Monthly when state.ThirdMonthWithReturn && periodStart.Month % 3 == 0 =>
                PayrollCalendar.QuarterEnd(periodStart.Year, PayrollCalendar.QuarterOf(periodStart)).AddDays(1).AddMonths(1).AddDays(-1),
            StatePayer.Monthly => periodStart.Month == 12 && state.DecemberDueJanuary31
                ? new DateOnly(periodStart.Year + 1, 1, 31)
                : new DateOnly(periodStart.Year, periodStart.Month, state.MonthlyDueDay).AddMonths(1),
            StatePayer.Semiweekly => nominalEnd.AddDays(nominalEnd.DayOfWeek == DayOfWeek.Friday ? 5 : 3),
            _ => PayrollCalendar.QuarterEnd(periodStart.Year, PayrollCalendar.QuarterOf(periodStart)).AddDays(1).AddMonths(1).AddDays(-1),
        };
        return PayrollCalendar.OnOrAfter(due, HolidayCalendar.WeekendsOnly);
    }

    /// <summary>
    /// How an employer pays a state's withholding: on the payer type set for the state, or, where the state follows the
    /// federal schedule (South Carolina), the federal one (paid with the return becomes quarterly). That's for a business
    /// based in the state: one based elsewhere pays South Carolina by the 15th of the next month, or with the quarter's
    /// return under $500 a quarter (Form WH-105), as set for the state.
    /// </summary>
    /// <param name="basedIn">The state in the company's address; null or blank when it isn't known, taken as based in the state.</param>
    public static StatePayer PayerFor(IncomeTaxState state, StatePayer? set, DepositSchedule federal, string? basedIn = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.FollowsFederal && IsElsewhere(state, basedIn))
            return set == StatePayer.Quarterly ? StatePayer.Quarterly : StatePayer.Monthly;
        return !state.FollowsFederal ? set ?? StatePayer.Monthly : federal switch
        {
            DepositSchedule.Monthly => StatePayer.Monthly,
            DepositSchedule.Semiweekly => StatePayer.Semiweekly,
            _ => StatePayer.Quarterly,
        };
    }

    /// <summary>Whether the business's address is in another state than this one.</summary>
    public static bool IsElsewhere(IncomeTaxState state, string? basedIn)
    {
        ArgumentNullException.ThrowIfNull(state);
        return !string.IsNullOrWhiteSpace(basedIn) && !string.Equals(basedIn.Trim(), state.Code, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A state's yearly reconciliation and W-2s: January 31 after the year, moved past a weekend.</summary>
    public static DateOnly AnnualDue(IncomeTaxState state, int year)
    {
        ArgumentNullException.ThrowIfNull(state);
        return PayrollCalendar.OnOrAfter(new DateOnly(year + 1, 1, 31), HolidayCalendar.WeekendsOnly);
    }

    /// <summary>Days after the hire date a new hire report is due in a state: 10 in Georgia, 20 in the others (the federal longest).</summary>
    public static int NewHireDays(string? code) => code == Georgia ? GeorgiaNewHireDays : Find(code)?.NewHireDays ?? UsualNewHireDays;

    public static string NewHireRegistry(string? code) =>
        code == Georgia ? "the Georgia New Hire Reporting Program" : Find(code)?.NewHireRegistry ?? "your state's new hire registry";

    /// <summary>
    /// A state's quarterly report and payment: the last day of the month after the quarter, moved past a weekend only
    /// where the state's rules move it (a state holiday it might also skip would only make OpenBook's date a day early).
    /// </summary>
    public static DateOnly QuarterDue(PayrollState state, int year, int quarter)
    {
        ArgumentNullException.ThrowIfNull(state);
        var due = PayrollCalendar.QuarterEnd(year, quarter).AddDays(1).AddMonths(1).AddDays(-1);
        return state.MovesToBusinessDay ? PayrollCalendar.OnOrAfter(due, HolidayCalendar.WeekendsOnly) : due;
    }

    /// <summary>Washington's Paid Family and Medical Leave and WA Cares reports and payments: the last day of the month after the quarter, or the next business day.</summary>
    public static DateOnly WashingtonPremiumsDue(int year, int quarter) =>
        PayrollCalendar.QuarterReturnDue(year, quarter, HolidayCalendar.WeekendsOnly);
}

/// <summary>
/// The company's own figures for a state with no income tax (L10 P7), one row a state: its unemployment rate from the
/// state's yearly notice (a new employer's rate until typed), any assessment worked out beside it, its account number
/// with the state, and the accounts its taxes are owed in, made the first time a paycheck needs them. Washington adds
/// whether the company has 50 or more employees there (it then pays the employer's share of the paid leave premium).
/// </summary>
public sealed class StatePayrollSetup
{
    private StatePayrollSetup()
    {
        State = string.Empty;
    }

    public Guid Id { get; private set; }
    public string State { get; private set; }

    /// <summary>The employer's unemployment rate, in percent; null until typed, when a new employer's rate is used where the state has one.</summary>
    public decimal? RatePercent { get; private set; }

    /// <summary>The year <see cref="RatePercent"/> is for, so January can remind someone to update it.</summary>
    public int? RateYear { get; private set; }

    /// <summary>What to say on a paycheck paid in <paramref name="year"/> when the rate typed is for another year; null when it isn't, or the state's rate year isn't a calendar year.</summary>
    public string? RateWarning(int year)
    {
        if (RatePercent is null || RateYear is not { } typed || typed == year || PayrollStates.RateYearStartsInJuly(State))
            return null;
        var name = PayrollStates.Name(State);
        return typed < year
            ? $"Your {name} unemployment rate in Payroll settings is for {typed}, not {year}. Type the rate from {name}'s {year} notice there once it comes."
            : $"Your {name} unemployment rate in Payroll settings is for {typed}, and this paycheck is paid in {year}. If your {year} rate was different, put it back there, work this paycheck out again, then type the {typed} rate.";
    }

    /// <summary>The assessment beside the rate, in percent; null uses the state's usual one (see <see cref="StateTable.AssessmentPercent"/>).</summary>
    public decimal? AssessmentPercent { get; private set; }

    /// <summary>The company's account number with the state's unemployment agency.</summary>
    public string? AccountNumber { get; private set; }

    /// <summary>Washington: 50 or more employees in the state (the average over the four quarters ESD counts), so the employer pays its share of the paid leave premium.</summary>
    public bool LargeEmployer { get; private set; }

    public Guid? UnemploymentAccountId { get; private set; }
    public Guid? PaidLeaveAccountId { get; private set; }
    public Guid? CaresAccountId { get; private set; }

    /// <summary>A state with income tax (L10 P9): how often its withholding is paid, as its revenue department assigned it.</summary>
    public StatePayer WithholdingPayer { get; private set; } = StatePayer.Monthly;

    /// <summary>A state with income tax: the company's withholding account number with the state's revenue department (North Carolina's is nine digits).</summary>
    public string? WithholdingNumber { get; private set; }

    /// <summary>A state with income tax: the payable its withholding is owed in, made the first time a paycheck withholds it.</summary>
    public Guid? WithholdingAccountId { get; private set; }

    public static StatePayrollSetup Create(string state) =>
        PayrollStates.Find(state) is null
            ? throw new DomainException("payroll.state", "OpenBook keeps figures for the states whose taxes it works out.")
            : new StatePayrollSetup { Id = Guid.CreateVersion7(), State = state };

    /// <summary>Sets a state with income tax's payer type and withholding account number (L10 P9).</summary>
    public void SetWithholding(StatePayer payer, string? number)
    {
        if (PayrollStates.FindIncomeTax(State) is null)
            throw new DomainException("payroll.state", "This state has no income tax for OpenBook to work out.");
        WithholdingPayer = Enum.IsDefined(payer) ? payer : throw new DomainException("payroll.state_payer", "Choose how often the state's withholding is paid.");
        var value = Text.Optional(number, 20, "payroll.state_withholding_too_long", "Withholding account number");
        var income = PayrollStates.FindIncomeTax(State)!;
        if (!income.PayerTypes.Contains(payer))
            throw new DomainException("payroll.state_payer", $"{income.Name} has no {payer.ToString().ToLowerInvariant()} payers.");
        if (value is not null && State == PayrollStates.Alabama)
        {
            // Alabama's withholding account: a number below 700000, or R and nine digits (Form 10, positions 248-257).
            value = new string(value.Where(char.IsAsciiLetterOrDigit).ToArray()).ToUpperInvariant();
            if (!System.Text.RegularExpressions.Regex.IsMatch(value, "^(R[0-9]{9}|[0-9]{1,6})$"))
                throw new DomainException("payroll.state_withholding", "Alabama's withholding account number is R and nine digits, or a number of up to six digits.");
        }
        else if (value is not null)
        {
            var state = income;
            value = new string(value.Where(char.IsAsciiDigit).ToArray());
            if (value.Length == 0 || state.WithholdingDigits is { } digits && value.Length != digits)
                throw new DomainException("payroll.state_withholding", state.WithholdingDigits is { } n
                    ? $"{state.Name}'s withholding account number is {(n == 9 ? "nine" : n.ToString(System.Globalization.CultureInfo.InvariantCulture))} digits."
                    : $"{state.Name}'s withholding account number is digits.");
        }

        WithholdingNumber = value;
    }

    public void SetWithholdingAccount(Guid account) => WithholdingAccountId = account;

    public void Set(decimal? ratePercent, int? rateYear, decimal? assessmentPercent, string? accountNumber, bool largeEmployer)
    {
        static decimal? Percent(decimal? value, string what) =>
            value is null || (value is >= 0m and <= 15m && decimal.Round(value.Value, 4) == value) ? value
                : throw new DomainException("payroll.state_rate", $"{what} is a percent between 0 and 15, with up to four decimals.");
        RatePercent = Percent(ratePercent, "The unemployment rate");
        AssessmentPercent = Percent(assessmentPercent, "The assessment");
        RateYear = rateYear is null or (>= 2000 and <= 2100) ? rateYear : throw new DomainException("payroll.suta_year", "Enter the year the rate is for.");
        AccountNumber = Text.Optional(accountNumber, 30, "payroll.state_account_too_long", "Account number");
        LargeEmployer = State == PayrollStates.Washington && largeEmployer;
    }

    public void SetAccounts(Guid? unemployment, Guid? paidLeave, Guid? cares) =>
        (UnemploymentAccountId, PaidLeaveAccountId, CaresAccountId) = (unemployment ?? UnemploymentAccountId, paidLeave ?? PaidLeaveAccountId, cares ?? CaresAccountId);
}
