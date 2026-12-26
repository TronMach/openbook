using Microsoft.Extensions.Localization;
using OpenBook.Application.Payroll;
using OpenBook.Domain.Payroll;
using OpenBook.Web.Localization;

namespace OpenBook.Web.Components.Payroll;

/// <summary>Payroll's names on screen, each written out as an L[] lookup so the string catalog finds it.</summary>
public static class PayrollLabels
{
    public static string Frequency(IStringLocalizer<SharedResource> L, PayFrequency frequency) => frequency switch
    {
        PayFrequency.Weekly => L["Weekly"],
        PayFrequency.Biweekly => L["Every two weeks"],
        PayFrequency.Semimonthly => L["Twice a month"],
        _ => L["Monthly"],
    };

    public static string TimeOff(IStringLocalizer<SharedResource> L, TimeOffKind kind) => kind switch
    {
        TimeOffKind.Sick => L["Sick leave"],
        TimeOffKind.Vacation => L["Vacation"],
        _ => L["Holiday"],
    };

    /// <summary>A time off policy's terms in a line.</summary>
    public static string Terms(IStringLocalizer<SharedResource> L, TimeOffPolicy p)
    {
        ArgumentNullException.ThrowIfNull(p);
        static string H(decimal? hours) => (hours ?? 0m).ToString("0.##", System.Globalization.CultureInfo.CurrentCulture);
        var parts = new List<string>
        {
            p.Earning switch
            {
                TimeOffEarning.HoursWorked => L["One hour for every {0} worked", H(p.HoursWorkedFor)],
                TimeOffEarning.PayPeriod => L["{0} hours every paycheck", H(p.HoursGiven)],
                TimeOffEarning.YearStart => L["{0} hours each January 1", H(p.HoursGiven)],
                _ => L["Typed by hand"],
            },
        };
        if (p.YearlyMax is not null)
            parts.Add(L["up to {0} a year", H(p.YearlyMax)]);
        if (p.BalanceMax is not null)
            parts.Add(L["to a balance of {0}", H(p.BalanceMax)]);
        if (p.CarryoverMax is not null)
            parts.Add(L["{0} kept into a new year", H(p.CarryoverMax)]);
        if (p.WaitingDays > 0)
            parts.Add(L["used after {0} days", p.WaitingDays]);
        return string.Join(", ", parts);
    }

    public static string Line(IStringLocalizer<SharedResource> L, PayLineKind kind) => kind switch
    {
        PayLineKind.Regular => L["Regular pay"],
        PayLineKind.Overtime => L["Overtime"],
        PayLineKind.Salary => L["Salary"],
        PayLineKind.SickPay => L["Sick pay"],
        PayLineKind.VacationPay => L["Vacation pay"],
        PayLineKind.HolidayPay => L["Holiday pay"],
        PayLineKind.Bonus => L["Bonus"],
        PayLineKind.Commission => L["Commission"],
        PayLineKind.FederalIncomeTax => L["Federal income tax"],
        PayLineKind.SocialSecurity => L["Social Security"],
        PayLineKind.Medicare => L["Medicare"],
        PayLineKind.AdditionalMedicare => L["Additional Medicare"],
        PayLineKind.GeorgiaIncomeTax => L["Georgia income tax"],
        PayLineKind.StateIncomeTax => L["State income tax"],
        PayLineKind.EmployerSocialSecurity => L["Social Security (employer)"],
        PayLineKind.EmployerMedicare => L["Medicare (employer)"],
        PayLineKind.Futa => L["Federal unemployment (FUTA)"],
        PayLineKind.GeorgiaSuta => L["Georgia unemployment (SUTA)"],
        PayLineKind.GeorgiaSutaAssessment => L["Georgia administrative assessment"],
        PayLineKind.StateUnemployment => L["State unemployment (SUTA)"],
        PayLineKind.StateUnemploymentAssessment => L["State unemployment assessment"],
        PayLineKind.StateUnemploymentEmployee => L["State unemployment (employee)"],
        PayLineKind.WaPaidLeave => L["WA paid family and medical leave"],
        PayLineKind.WaPaidLeaveEmployer => L["WA paid family and medical leave (employer)"],
        PayLineKind.WaCares => L["WA Cares Fund"],
        PayLineKind.CashTips => L["Cash tips (reported)"],
        PayLineKind.ChargedTips => L["Card tips"],
        PayLineKind.Retirement401k => L["401(k)"],
        PayLineKind.Retirement403b => L["403(b)"],
        PayLineKind.Roth401k => L["Roth 401(k)"],
        PayLineKind.Roth403b => L["Roth 403(b)"],
        PayLineKind.HealthPremium => L["Health premiums (pre-tax)"],
        PayLineKind.HsaContribution => L["HSA (pre-tax)"],
        PayLineKind.AfterTaxDeduction => L["Other deduction"],
        PayLineKind.Garnishment => L["Garnishment"],
        PayLineKind.EmployerRetirement => L["Retirement plan (employer)"],
        PayLineKind.EmployerHsa => L["HSA (employer)"],
        _ => L["Health premiums (employer)"],
    };

    /// <summary>What a pay register's column can be said to hold, as the choices read.</summary>
    public static string Field(IStringLocalizer<SharedResource> L, PayRegisterField field) => field switch
    {
        PayRegisterField.Ignore => L["Not used"],
        PayRegisterField.Employee => L["Employee's name"],
        PayRegisterField.FirstName => L["First name"],
        PayRegisterField.LastName => L["Last name"],
        PayRegisterField.Period => L["Pay period, both dates"],
        PayRegisterField.PeriodStart => L["Pay period from"],
        PayRegisterField.PeriodEnd => L["Pay period to"],
        PayRegisterField.PayDate => L["Pay date"],
        PayRegisterField.CheckNumber => L["Check number"],
        PayRegisterField.RegularHours => L["Regular hours"],
        PayRegisterField.OvertimeHours => L["Overtime hours"],
        PayRegisterField.RegularPay => L["Regular pay, salary or time off"],
        PayRegisterField.OvertimePay => L["Overtime pay"],
        PayRegisterField.Gross => L["Gross pay (a check)"],
        PayRegisterField.Net => L["Net pay (a check)"],
        PayRegisterField.Reimbursement => L["Paid back to the employee (not pay)"],
        PayRegisterField.StateIncomeTax => L["State income tax"],
        PayRegisterField.StateUnemployment => L["State unemployment (employer)"],
        PayRegisterField.StateUnemploymentAssessment => L["State unemployment assessment"],
        _ => Enum.TryParse<PayLineKind>(field.ToString(), out var kind) ? Line(L, kind) : field.ToString(),
    };

    public static string Method(IStringLocalizer<SharedResource> L, EmployeeBenefit benefit) => benefit.Method switch
    {
        BenefitMethod.PercentOfPay => L["{0}% of pay", benefit.Value.ToString("0.####", System.Globalization.CultureInfo.CurrentCulture)],
        BenefitMethod.MatchOfDeferral => L["{0}% of deferrals, up to {1}% of pay", benefit.Value.ToString("0.####", System.Globalization.CultureInfo.CurrentCulture), benefit.MatchUpToPercent?.ToString("0.####", System.Globalization.CultureInfo.CurrentCulture) ?? ""],
        _ => L["{0} a paycheck", benefit.Value.ToString("N2", System.Globalization.CultureInfo.CurrentCulture)],
    };

    public static string FederalStatus(IStringLocalizer<SharedResource> L, FederalFilingStatus status) => status switch
    {
        FederalFilingStatus.MarriedJointly => L["Married filing jointly"],
        FederalFilingStatus.HeadOfHousehold => L["Head of household"],
        _ => L["Single or married filing separately"],
    };

    public static string GeorgiaStatus(IStringLocalizer<SharedResource> L, GeorgiaFilingStatus status) => status switch
    {
        GeorgiaFilingStatus.MarriedJointOneIncome => L["Married filing jointly, one income"],
        GeorgiaFilingStatus.MarriedJointBothWorking => L["Married filing jointly, both spouses working"],
        GeorgiaFilingStatus.MarriedSeparate => L["Married filing separately"],
        GeorgiaFilingStatus.HeadOfHousehold => L["Head of household"],
        _ => L["Single"],
    };

    /// <summary>What a state's certificate decides, and what's withheld without one.</summary>
    public static string CertificateHint(IStringLocalizer<SharedResource> L, IncomeTaxState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return state.Code switch
        {
            PayrollStates.NorthCarolina => L["Form NC-4. Without one, tax is withheld as single with no allowances."],
            PayrollStates.Alabama => L["Form A-4. Without one, tax is withheld with no exemptions (status 0)."],
            PayrollStates.Arizona => L["Form A-4. The employee chooses a percent of their pay within 5 days of being hired; without a choice, {0} is withheld. An employee who expects to owe no Arizona tax can choose zero: tick the exemption, and ask for a new form by February 15 each year.", "2.0%"],
            _ => L["Form {0}. Without one, tax is withheld with no allowances.", state.Certificate],
        };
    }

    /// <summary>A state certificate's filing status (North Carolina's NC-4, L10 P9).</summary>
    public static string StateStatus(IStringLocalizer<SharedResource> L, StateFilingStatus status) => status switch
    {
        StateFilingStatus.MarriedJointly => L["Married filing jointly or surviving spouse (Alabama M)"],
        StateFilingStatus.HeadOfHousehold => L["Head of household (Alabama H, head of family)"],
        StateFilingStatus.MarriedSeparately => L["Married filing separately (Alabama MS; North Carolina withholds it as single)"],
        StateFilingStatus.NoPersonalExemption => L["No personal exemption (Alabama 0)"],
        _ => L["Single (Alabama S; North Carolina also married filing separately)"],
    };

    public static string StatePayerLabel(IStringLocalizer<SharedResource> L, StatePayer payer) => payer switch
    {
        StatePayer.Semiweekly => L["Semiweekly"],
        StatePayer.Quarterly => L["Quarterly"],
        _ => L["Monthly"],
    };

    public static string RunStatus(IStringLocalizer<SharedResource> L, PayRunStatus status) => status switch
    {
        PayRunStatus.Draft => L["Waiting for approval"],
        PayRunStatus.Approved => L["Approved"],
        _ => L["Discarded"],
    };

    public static string Status(IStringLocalizer<SharedResource> L, Paycheck paycheck) => paycheck.Status switch
    {
        PaycheckStatus.Draft => L["Draft"],
        PaycheckStatus.Voided => L["Voided"],
        _ when paycheck.IsHistory => L["From before OpenBook"],
        _ => L["Approved"],
    };
}
