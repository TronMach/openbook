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
public sealed record PayrollState(
    string Code, string Name, string Agency, string Report, string Portal, bool MovesToBusinessDay, int NewHireDays, string NewHireRegistry,
    string? ReportAlsoAsks, PayrollAgency Unemployment, PayrollForm Form);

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
            "DETR's New Hire Unit", "the tips each employee reported, on their own", PayrollAgency.UnemploymentNV, PayrollForm.UnemploymentNV),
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
            PayrollAgency.UnemploymentWA, PayrollForm.UnemploymentWA),
        new("WY", "Wyoming", "Wyoming Department of Workforce Services, Unemployment Insurance", "quarterly summary and wage report", "the WYUI employer portal",
            true, 20, "the Wyoming New Hire Reporting Center", null, PayrollAgency.UnemploymentWY, PayrollForm.UnemploymentWY),
    ];

    /// <summary>One of the nine states with no income tax on wages, or null.</summary>
    public static PayrollState? Find(string? code) => NoIncomeTax.FirstOrDefault(s => s.Code == code);

    public static PayrollState? ForAgency(PayrollAgency agency) => NoIncomeTax.FirstOrDefault(s => s.Unemployment == agency);

    public static PayrollState? ForForm(PayrollForm form) => NoIncomeTax.FirstOrDefault(s => s.Form == form);

    /// <summary>The states payroll calculates: Georgia and the nine.</summary>
    public static bool IsCalculated(string? code) => code == Georgia || Find(code) is not null;

    public static string Name(string code) => code == Georgia ? "Georgia" : Find(code)?.Name ?? code;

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

    /// <summary>The assessment beside the rate, in percent; null uses the state's usual one (see <see cref="StateTable.AssessmentPercent"/>).</summary>
    public decimal? AssessmentPercent { get; private set; }

    /// <summary>The company's account number with the state's unemployment agency.</summary>
    public string? AccountNumber { get; private set; }

    /// <summary>Washington: 50 or more employees in the state (the average over the four quarters ESD counts), so the employer pays its share of the paid leave premium.</summary>
    public bool LargeEmployer { get; private set; }

    public Guid? UnemploymentAccountId { get; private set; }
    public Guid? PaidLeaveAccountId { get; private set; }
    public Guid? CaresAccountId { get; private set; }

    public static StatePayrollSetup Create(string state) =>
        PayrollStates.Find(state) is null
            ? throw new DomainException("payroll.state", "OpenBook keeps unemployment figures for the nine states with no income tax on wages.")
            : new StatePayrollSetup { Id = Guid.CreateVersion7(), State = state };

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
