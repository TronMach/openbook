using System.Xml.Linq;
using OpenBook.Domain.Common;
using OpenBook.Domain.Payroll;

namespace OpenBook.Domain.Tests;

/// <summary>
/// Payroll's IRS e-file data (L10 P8): the 941, Schedule B and 940 as MeF return data, filled from the IRS's own tax year
/// 2026 Assurance Testing System scenarios (941 scenarios 1 and 2, 940 scenario 1, irs.gov/pub/irs-efile, read
/// 2026-12-20), the name control rules of Publication 4164's Exhibits 1 and 4, and the problems that stop or hold up a file.
/// </summary>
public class PayrollEfileTests
{
    private static readonly XNamespace Irs = Mef94x.Namespace;
    private static readonly DateTimeOffset Made = new(2026, 4, 20, 9, 30, 0, TimeSpan.FromHours(-4));
    private static readonly Mef94xSigner Signer = new("Pat Orchid", "President", "(215) 555-0100", new DateOnly(2026, 4, 20));

    private static DateOnly D(int month, int day) => new(2026, month, day);

    /// <summary>A paycheck whose employee and employer Social Security and Medicare are given, for figures copied from a scenario.</summary>
    private static QuarterCheck Check(DateOnly payDate, decimal wages, decimal fit, decimal ss, decimal med, decimal employerSs, decimal employerMed, Guid? employee = null) =>
        new(employee ?? Guid.CreateVersion7(), payDate, payDate.AddDays(-13), payDate, false, false, wages, wages, fit, wages, wages, 0m,
            ss, med, 0m, employerSs, employerMed, 0m, 0m, 0m, 0m);

    private static string Value(XDocument file, params string[] path)
    {
        var element = path.Aggregate(file.Root, (e, name) => e?.Element(Irs + name));
        return element?.Value ?? throw new Xunit.Sdk.XunitException($"No {string.Join('/', path)} in the file.");
    }

    [Fact]
    public void The_941_of_ATS_scenario_1_Orchid_Incorporated()
    {
        // Scenario 1: three employees, $1,000 of wages, $100 withheld, line 12 $253 deposited in full, under $2,500.
        var checks = new[]
        {
            Check(D(3, 13), 400m, 40m, 24.80m, 5.80m, 24.80m, 5.80m),
            Check(D(3, 13), 300m, 30m, 18.60m, 4.35m, 18.60m, 4.35m),
            Check(D(3, 13), 300m, 30m, 18.60m, 4.35m, 18.60m, 4.35m),
        };
        var form = Form941.Build(2026, 1, checks, 253m, DepositSchedule.Monthly, null);
        var filer = new Mef94xFiler("003000004", "Orchid Incorporated", null, Mef94x.SuggestNameControl("Orchid Incorporated"), "1st Test Street", "Willow Grove", "PA", "19090");

        var file = Mef94x.Return941(form, filer, Signer, "12345678", Made);

        var root = file.Root!;
        Assert.Equal(Irs + "Return", root.Name);
        Assert.Equal("2026Q1-Q4v4.0", (string?)root.Attribute("returnVersion"));
        Assert.Equal("2026-03-31", Value(file, "ReturnHeader", "QuarterEndingDt"));
        Assert.Equal("941", Value(file, "ReturnHeader", "ReturnTypeCd"));
        Assert.Equal("12345678", Value(file, "ReturnHeader", "SoftwareId"));
        Assert.Equal("2026-04-20T09:30:00-04:00", Value(file, "ReturnHeader", "ReturnTs"));
        Assert.Equal("003000004", Value(file, "ReturnHeader", "Filer", "EIN"));
        Assert.Equal("Orchid Incorporated", Value(file, "ReturnHeader", "Filer", "BusinessName", "BusinessNameLine1Txt"));
        Assert.Equal("ORCH", Value(file, "ReturnHeader", "Filer", "BusinessNameControlTxt"));
        Assert.Equal("Willow Grove", Value(file, "ReturnHeader", "Filer", "USAddress", "CityNm"));
        Assert.Equal(Mef94x.Form8453Option, Value(file, "ReturnHeader", "SignatureDocumentGrp", "SignatureOptionCd"));
        Assert.Equal("2155550100", Value(file, "ReturnHeader", "SignatureDocumentGrp", "DaytimePhoneNum"));

        Assert.Equal("1", (string?)root.Element(Irs + "ReturnData")!.Attribute("documentCnt"));
        Assert.Equal("3", Value(file, "ReturnData", "IRS941", "EmployeeCnt"));
        Assert.Equal("1000.00", Value(file, "ReturnData", "IRS941", "WagesAmt"));
        Assert.Equal("100.00", Value(file, "ReturnData", "IRS941", "FederalIncomeTaxWithheldAmt"));
        Assert.Equal("1000.00", Value(file, "ReturnData", "IRS941", "SocialSecurityWageAndTaxGrp", "SocialSecurityTaxCashWagesAmt"));
        Assert.Equal("124.00", Value(file, "ReturnData", "IRS941", "SocialSecurityWageAndTaxGrp", "SocialSecurityTaxAmt"));
        Assert.Equal("29.00", Value(file, "ReturnData", "IRS941", "MedicareWageTipsAndTaxGrp", "TaxOnMedicareWagesTipsAmt"));
        Assert.Equal("153.00", Value(file, "ReturnData", "IRS941", "TotalSSMdcrTaxAmt"));
        Assert.Equal("253.00", Value(file, "ReturnData", "IRS941", "TotalTaxBeforeAdjustmentAmt"));
        Assert.Equal("253.00", Value(file, "ReturnData", "IRS941", "TotalTaxAmt"));
        Assert.Equal("253.00", Value(file, "ReturnData", "IRS941", "TotalTaxDepositAmt"));
        Assert.Equal("0.00", Value(file, "ReturnData", "IRS941", "BalanceDueAmt"));
        Assert.Equal("X", Value(file, "ReturnData", "IRS941", "TotalTaxLessThanLimitAmtInd"));
        var irs941 = root.Element(Irs + "ReturnData")!.Element(Irs + "IRS941")!;
        // Lines with nothing on them (5b, 5d, 7, 9) and the other line 16 boxes aren't written.
        Assert.Null(irs941.Element(Irs + "SocialSecurityTipsAndTaxGrp"));
        Assert.Null(irs941.Element(Irs + "AddnlMedicareWageTipsAndTaxGrp"));
        Assert.Null(irs941.Element(Irs + "CurrentQtrFractionsCentsAmt"));
        Assert.Null(irs941.Element(Irs + "MonthlyScheduleDepositorGrp"));
        Assert.Null(irs941.Element(Irs + "OverpaymentGrp"));
        // In the order of the form's lines.
        var names = irs941.Elements().Select(e => e.Name.LocalName).ToList();
        Assert.Equal(["EmployeeCnt", "WagesAmt", "FederalIncomeTaxWithheldAmt", "SocialSecurityWageAndTaxGrp", "MedicareWageTipsAndTaxGrp", "TotalSSMdcrTaxAmt",
            "TotalTaxBeforeAdjustmentAmt", "TotalTaxAfterAdjustmentAmt", "TotalTaxAmt", "TotalTaxDepositAmt", "BalanceDueAmt", "TotalTaxLessThanLimitAmtInd"], names);
        Assert.DoesNotContain(Mef94x.Problems941(form, filer, Signer, "12345678", D(4, 20)), p => !p.Text.Contains("8453-EMP", StringComparison.Ordinal));
    }

    [Fact]
    public void The_941_and_Schedule_B_of_ATS_scenario_2_Marigold_Corporation()
    {
        // Scenario 2: a semiweekly depositor; $33,594 of wages and $3,576 withheld over six paydays; the liability on
        // Schedule B for each day as the scenario has it; $9,000 deposited, $284.11 overpaid and refunded.
        (DateOnly Day, decimal Liability)[] days =
            [(D(1, 11), 1_452.64m), (D(1, 20), 1_452.65m), (D(2, 1), 1_452.64m), (D(2, 18), 1_452.65m), (D(3, 10), 1_452.64m), (D(3, 19), 1_452.67m)];
        var employees = Enumerable.Range(0, 10).Select(_ => Guid.CreateVersion7()).ToList();
        var checks = days.Select((d, i) =>
        {
            // The employee's withholding adds up to the employee share of line 5e (line 7 is empty), the employer's to the rest.
            var employee = i < 5 ? 428.33m : 428.30m;
            var employer = d.Liability - 596m - employee;
            return Check(d.Day, 5_599m, 596m, employee - 81.19m, 81.19m, employer - 81.19m, 81.19m, employees[i]);
        }).ToList();
        // Line 1: ten employees paid for the period with March 12 in it (the others on the last payday with nothing taxed).
        checks.AddRange(employees.Where((_, i) => i != 5).Select(e => Check(D(3, 19), 0m, 0m, 0m, 0m, 0m, 0m, e)));
        var form = Form941.Build(2026, 1, checks, 9_000m, DepositSchedule.Semiweekly, 10_000m);
        Assert.Equal(8_715.89m, form.TotalTaxes);
        Assert.Equal(0m, form.FractionsOfCents);
        var filer = new Mef94xFiler("003333330", "Marigold Corporation", null, "MARI", "2nd Test Street", "Willow Grove", "PA", "19090");

        var file = Mef94x.Return941(form, filer, Signer, "12345678", Made, refund: true);

        Assert.Equal("10", Value(file, "ReturnData", "IRS941", "EmployeeCnt"));
        Assert.Equal("33594.00", Value(file, "ReturnData", "IRS941", "WagesAmt"));
        Assert.Equal("4165.66", Value(file, "ReturnData", "IRS941", "SocialSecurityWageAndTaxGrp", "SocialSecurityTaxAmt"));
        Assert.Equal("974.23", Value(file, "ReturnData", "IRS941", "MedicareWageTipsAndTaxGrp", "TaxOnMedicareWagesTipsAmt"));
        Assert.Equal("5139.89", Value(file, "ReturnData", "IRS941", "TotalSSMdcrTaxAmt"));
        Assert.Equal("8715.89", Value(file, "ReturnData", "IRS941", "TotalTaxAmt"));
        Assert.Equal("284.11", Value(file, "ReturnData", "IRS941", "OverpaymentGrp", "OverpaidAmt"));
        Assert.Equal("X", Value(file, "ReturnData", "IRS941", "OverpaymentGrp", "RefundOverpaymentInd"));
        Assert.Equal("X", Value(file, "ReturnData", "IRS941", "SemiweeklyScheduleDepositorInd"));
        Assert.Null(file.Root!.Element(Irs + "ReturnData")!.Element(Irs + "IRS941")!.Element(Irs + "BalanceDueAmt"));

        var scheduleB = file.Root!.Element(Irs + "ReturnData")!.Element(Irs + "IRS941ScheduleB")!;
        Assert.Equal("2", (string?)file.Root!.Element(Irs + "ReturnData")!.Attribute("documentCnt"));
        var months = scheduleB.Elements(Irs + "TaxLiabilityQtrMonthlyDetail").ToList();
        Assert.Equal(["1", "2", "3"], months.Select(m => m.Element(Irs + "MonthOfQuarterCd")!.Value));
        Assert.Equal(["2905.29", "2905.29", "2905.31"], months.Select(m => m.Element(Irs + "TotalTaxLiabilityAmt")!.Value));
        var march = months[2].Elements(Irs + "DailyTaxLiabilityDetail").Select(d => (d.Element(Irs + "DayNum")!.Value, d.Element(Irs + "TaxLiabilityAmt")!.Value)).ToList();
        Assert.Equal([("10", "1452.64"), ("19", "1452.67")], march);
        Assert.Equal("8715.89", scheduleB.Element(Irs + "TotalQuarterTaxLiabilityAmt")!.Value);
    }

    [Fact]
    public void A_monthly_depositor_has_the_three_months()
    {
        var checks = new[]
        {
            Check(D(4, 15), 10_000m, 1_500m, 620m, 145m, 620m, 145m),
            Check(D(5, 15), 10_000m, 1_500m, 620m, 145m, 620m, 145m),
            Check(D(6, 15), 10_000m, 1_500m, 620m, 145m, 620m, 145m),
        };
        var form = Form941.Build(2026, 2, checks, 9_090m, DepositSchedule.Monthly, 9_090m);
        var file = Mef94x.Return941(form, new Mef94xFiler("123456789", "Peach Co", null, "PEAC", "1 Main St", "Atlanta", "GA", "30303"), Signer, null, Made);

        Assert.Equal("2026-06-30", Value(file, "ReturnHeader", "QuarterEndingDt"));
        Assert.Equal("X", Value(file, "ReturnData", "IRS941", "MonthlyScheduleDepositorGrp", "MonthlyScheduleDepositorInd"));
        Assert.Equal("3030.00", Value(file, "ReturnData", "IRS941", "MonthlyScheduleDepositorGrp", "TaxLiabilityMonth2Amt"));
        Assert.Equal("9090.00", Value(file, "ReturnData", "IRS941", "MonthlyScheduleDepositorGrp", "TotalQuarterTaxLiabilityAmt"));
        // No software ID yet: the element is left out, and the problems say why the IRS wouldn't take it.
        Assert.Null(file.Root!.Element(Irs + "ReturnHeader")!.Element(Irs + "SoftwareId"));
    }

    [Fact]
    public void The_940_of_ATS_scenario_1_Zinnia_Company()
    {
        // Scenario 1: $200,000 paid in Arizona, $4,000 over the wage base, $196,000 taxable, $1,176 of tax, $2,886
        // deposited and $1,710 refunded; Part 5 of $300, $300, $300 and $276.
        var checks = new List<QuarterCheck>();
        void Pay(DateOnly day, decimal gross, decimal futaWages) => checks.Add(new QuarterCheck(Guid.CreateVersion7(), day, day.AddDays(-13), day, false, false,
            gross, gross, 0m, gross, gross, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, futaWages, decimal.Round(futaWages * 0.006m, 2), 0m, WorkState: "AZ"));
        foreach (var quarterEnd in new[] { D(3, 31), D(6, 30), D(9, 30) })
        {
            for (var i = 0; i < 7; i++)
                Pay(quarterEnd, 7_000m, 7_000m);
            Pay(quarterEnd, 1_000m, 1_000m);
        }

        for (var i = 0; i < 5; i++)
            Pay(D(12, 31), 7_000m, 7_000m);
        Pay(D(12, 31), 11_000m, 7_000m);
        Pay(D(12, 31), 4_000m, 4_000m);
        var form = Form940.Build(2026, checks, 2_886m, 7_000m);
        var filer = new Mef94xFiler("003000011", "Zinnia Company", null, "ZINN", "5000 Purple Road", "Phoenix", "AZ", "85001");

        var file = Mef94x.Return940(form, filer, Signer, "12345678", Made, refund: true);

        Assert.Equal("2026v3.0", (string?)file.Root!.Attribute("returnVersion"));
        Assert.Equal("2026", Value(file, "ReturnHeader", "TaxYr"));
        Assert.Equal("940", Value(file, "ReturnHeader", "ReturnTypeCd"));
        Assert.Equal("AZ", Value(file, "ReturnData", "IRS940", "FUTAStateCd"));
        Assert.Equal("200000.00", Value(file, "ReturnData", "IRS940", "WagesAmt"));
        Assert.Equal("4000.00", Value(file, "ReturnData", "IRS940", "WagesOverLimitAmt"));
        Assert.Equal("4000.00", Value(file, "ReturnData", "IRS940", "TotalExemptWagesAmt"));
        Assert.Equal("196000.00", Value(file, "ReturnData", "IRS940", "TotalTaxableWagesAmt"));
        Assert.Equal("1176.00", Value(file, "ReturnData", "IRS940", "FUTATaxBeforeAdjustmentAmt"));
        Assert.Equal("1176.00", Value(file, "ReturnData", "IRS940", "FUTATaxAfterAdjustmentAmt"));
        Assert.Equal("2886.00", Value(file, "ReturnData", "IRS940", "TotalTaxDepositAmt"));
        Assert.Equal("1710.00", Value(file, "ReturnData", "IRS940", "OverpaymentGrp", "OverpaidAmt"));
        Assert.Equal("X", Value(file, "ReturnData", "IRS940", "OverpaymentGrp", "RefundOverpaymentInd"));
        Assert.Equal("300.00", Value(file, "ReturnData", "IRS940", "FirstQuarterTaxLiabilityAmt"));
        Assert.Equal("276.00", Value(file, "ReturnData", "IRS940", "FourthQuarterTaxLiabilityAmt"));
        Assert.Equal("1176.00", Value(file, "ReturnData", "IRS940", "TotalTaxLiabilityAmt"));
        Assert.Null(file.Root!.Element(Irs + "ReturnData")!.Element(Irs + "IRS940")!.Element(Irs + "ExemptWagesAmt"));
        Assert.DoesNotContain(Mef94x.Problems940(form, filer, Signer, "12345678", new DateOnly(2027, 1, 15)), p => !p.Text.Contains("8453-EMP", StringComparison.Ordinal));
    }

    [Fact]
    public void Line_4_of_the_940_ticks_its_kinds_of_payment()
    {
        var employee = Guid.CreateVersion7();
        var check = new QuarterCheck(employee, D(5, 15), D(5, 1), D(5, 15), false, true, 3_000m, 2_800m, 0m, 2_800m, 2_800m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m,
            2_800m, 16.80m, 2_800m, CafeteriaPlan: 200m, EmployerContributions: 150m,
            Benefits: new Dictionary<PayLineKind, decimal> { [PayLineKind.EmployerRetirement] = 150m });
        var form = Form940.Build(2026, [check], 16.80m, 7_000m);
        Assert.Equal(200m, form.FringeBenefits);
        Assert.Equal(150m, form.RetirementPension);
        Assert.Equal(0m, form.OtherExempt);

        var file = Mef94x.Return940(form, new Mef94xFiler("123456789", "Peach Co", null, "PEAC", "1 Main St", "Atlanta", "GA", "30303"), Signer, null, Made);
        Assert.Equal("GA", Value(file, "ReturnData", "IRS940", "FUTAStateCd"));
        Assert.Equal("350.00", Value(file, "ReturnData", "IRS940", "ExemptWagesAmt"));
        Assert.Equal("X", Value(file, "ReturnData", "IRS940", "FringeBenefitsInd"));
        Assert.Equal("X", Value(file, "ReturnData", "IRS940", "RetirementPensionInd"));
        Assert.Null(file.Root!.Element(Irs + "ReturnData")!.Element(Irs + "IRS940")!.Element(Irs + "OtherInd"));
        // Under $500 of tax: no Part 5.
        Assert.Null(file.Root!.Element(Irs + "ReturnData")!.Element(Irs + "IRS940")!.Element(Irs + "TotalTaxLiabilityAmt"));
    }

    [Theory]
    [InlineData("Sumac Field Plow Inc", "SUMA")]
    [InlineData("11th Street Inc.", "11TH")]
    [InlineData("P&P Company", "P&PC")]
    [InlineData("Y-Z Drive Co", "Y-ZD")]
    [InlineData("ZZZ Club", "ZZZC")]
    [InlineData("The Willow Co.", "WILL")]
    [InlineData("The Hawthorn", "THEH")]
    [InlineData("The Joseph Holly Foundation", "JOSE")]
    [InlineData("Jon.com", "JONC")]
    [InlineData("4U.com", "4UCO")]
    [InlineData("The Willow LLC", "WILL")]
    [InlineData("DBA Howard Elder Development", "HOWA")]
    [InlineData("Café Sol", "CAFE")]
    public void The_name_control_follows_Publication_4164(string name, string expected) => Assert.Equal(expected, Mef94x.SuggestNameControl(name));

    [Fact]
    public void Names_and_addresses_keep_only_what_MeF_takes()
    {
        Assert.Equal("Peach & Pine Bakery LLC", Mef94x.BusinessName("Peach & Pine Bakery, L.L.C".Replace("L.L.C", "LLC", StringComparison.Ordinal)));
        Assert.Equal("Cafe Sol", Mef94x.BusinessName("Café   Sol"));
        Assert.Equal("123 Main St Suite 4", Mef94x.Street("123 Main St., Suite #4".Replace("#", "", StringComparison.Ordinal)));
        Assert.Equal("Winston-Salem", Mef94x.Street("Winston-Salem"));
        Assert.Equal("St Marys", Mef94x.City("St. Mary's"));
        Assert.True(Mef94x.IsNameControl("P&PC"));
        Assert.False(Mef94x.IsNameControl("ORCHI"));
        Assert.False(Mef94x.IsNameControl("orch"));
        Assert.True(Mef94x.IsSoftwareId("12345678"));
        Assert.False(Mef94x.IsSoftwareId("1234567A"));
    }

    [Fact]
    public void What_stops_or_holds_up_the_file()
    {
        var form = Form941.Build(2026, 4, [Check(D(10, 15), 1_000m, 100m, 62m, 14.50m, 62m, 14.50m)], 253m, DepositSchedule.Monthly, null);
        var empty = new Mef94xFiler("", "", null, null, "", "", "", "");
        var problems = Mef94x.Problems941(form, empty, new Mef94xSigner(null, null, null, D(12, 20)), null, D(12, 20));

        Assert.Contains(problems, p => p.Stops && p.Text.Contains("EIN", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Stops && p.Text.Contains("legal name", StringComparison.Ordinal));
        Assert.Contains(problems, p => !p.Stops && p.Text.Contains("name control", StringComparison.Ordinal));
        Assert.Contains(problems, p => !p.Stops && p.Text.Contains("software ID", StringComparison.Ordinal));
        Assert.Contains(problems, p => !p.Stops && p.Text.Contains("signs the return", StringComparison.Ordinal));
        Assert.Contains(problems, p => !p.Stops && p.Text.Contains("hasn't ended", StringComparison.Ordinal));

        var later = Form941.Build(2027, 1, [Check(new DateOnly(2027, 1, 15), 1_000m, 100m, 62m, 14.50m, 62m, 14.50m)], 253m, DepositSchedule.Monthly, null);
        Assert.Contains(Mef94x.Problems941(later, empty, Signer, null, new DateOnly(2027, 4, 2)), p => p.Stops && p.Text.Contains("no e-file layout", StringComparison.Ordinal));
        var ex = Assert.Throws<DomainException>(() => Mef94x.Return941(later, empty, Signer, null, Made));
        Assert.Equal("efile.no_layout", ex.Code);
    }

    [Fact]
    public void The_file_is_UTF8_without_a_byte_order_mark()
    {
        var form = Form941.Build(2026, 1, [Check(D(3, 13), 1_000m, 100m, 62m, 14.50m, 62m, 14.50m)], 253m, DepositSchedule.Monthly, null);
        var bytes = Mef94x.Bytes(Mef94x.Return941(form, new Mef94xFiler("123456789", "Peach & Pine", null, "PEAC", "1 Main St", "Atlanta", "GA", "30303"), Signer, null, Made));
        Assert.Equal((byte)'<', bytes[0]);
        var text = System.Text.Encoding.UTF8.GetString(bytes);
        Assert.StartsWith("<?xml version=\"1.0\" encoding=\"utf-8\"?>", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Peach &amp; Pine", text, StringComparison.Ordinal);
        Assert.Contains("xmlns=\"http://www.irs.gov/efile\"", text, StringComparison.Ordinal);
    }
}
