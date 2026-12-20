using Microsoft.Extensions.Localization;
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

    public static string Line(IStringLocalizer<SharedResource> L, PayLineKind kind) => kind switch
    {
        PayLineKind.Regular => L["Regular pay"],
        PayLineKind.Overtime => L["Overtime"],
        PayLineKind.Salary => L["Salary"],
        PayLineKind.Bonus => L["Bonus"],
        PayLineKind.Commission => L["Commission"],
        PayLineKind.FederalIncomeTax => L["Federal income tax"],
        PayLineKind.SocialSecurity => L["Social Security"],
        PayLineKind.Medicare => L["Medicare"],
        PayLineKind.AdditionalMedicare => L["Additional Medicare"],
        PayLineKind.GeorgiaIncomeTax => L["Georgia income tax"],
        PayLineKind.EmployerSocialSecurity => L["Social Security (employer)"],
        PayLineKind.EmployerMedicare => L["Medicare (employer)"],
        PayLineKind.Futa => L["Federal unemployment (FUTA)"],
        PayLineKind.GeorgiaSuta => L["Georgia unemployment (SUTA)"],
        _ => L["Georgia administrative assessment"],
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
