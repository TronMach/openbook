using OpenBook.Domain.Common;
using OpenBook.Domain.Payroll;

namespace OpenBook.Domain.Tests;

/// <summary>
/// Payroll in South Carolina, the second state with income tax after Georgia (L10 P9). The withholding is checked against
/// the South Carolina Department of Revenue's own worked examples in Form WH-1603F: for 2027 (Rev. 10/28/26) $1,000 a
/// week with three allowances is $29.81, and for 2026 (Rev. 11/4/25) $750 a week with three allowances is $10.58 (both
/// read 2026-12-21). Then the SC W-4, unemployment with its contingency assessment, deposits on the federal schedule,
/// the fourth quarter on the WH-1606, and the W-2 file.
/// </summary>
public class PayrollSouthCarolinaTests
{
    private static readonly DateOnly In2026 = new(2026, 6, 12);
    private static readonly DateOnly In2027 = new(2027, 3, 12);
    private static readonly FederalSetup Single = new(W4Version.From2020);
    private static readonly IncomeTaxState SouthCarolina = PayrollStates.FindIncomeTax("SC")!;

    private static PayResult Pay(StateIncomeSetup certificate, decimal regular, DateOnly? date = null, decimal bonus = 0m)
    {
        var earnings = new List<(PayLineKind, decimal)> { (PayLineKind.Regular, regular) };
        if (bonus > 0m)
            earnings.Add((PayLineKind.Bonus, bonus));
        return PayCalculator.Calculate(new PayInput(PayFrequency.Weekly, date ?? In2027, earnings, Single, null, YearToDate.Zero, 2.64m,
            State: new StateSetup("SC"), StateIncome: certificate));
    }

    private static StateIncomeSetup ScW4(int allowances = 0, decimal extra = 0m, bool exempt = false, StateFilingStatus status = StateFilingStatus.SingleFiler) =>
        new("SC", true, status, allowances, extra, exempt);

    [Fact]
    public void WH_1603Fs_2027_example_withholds_29_81()
    {
        // $52,000 − 3 × $2,250 − the lesser of $3,750 and 10% ($5,200) = $41,500; ($41,500 − $19,000) × 5.21% + $378.10 = $1,550.35 ÷ 52 = $29.81.
        var result = Pay(ScW4(3), 1_000m);
        Assert.Equal(29.81m, result.Amount(PayLineKind.StateIncomeTax));
        Assert.Contains(result.Steps, s => s.Tax == "South Carolina income tax" && s.Line == "3" && s.Amount == 3_750m);
        Assert.Contains(result.Steps, s => s.Tax == "South Carolina income tax" && s.Line == "5" && s.Amount == 41_500m);
        Assert.Contains(result.Steps, s => s.Tax == "South Carolina income tax" && s.Line == "6" && s.Amount == 1_550.35m);
        Assert.Contains("South Carolina 2027 (1.99% to 5.21%)", result.TablesUsed, StringComparison.Ordinal);
    }

    [Fact]
    public void WH_1603Fs_2026_example_withholds_10_58()
    {
        // $39,000 − 3 × $5,000 − 10% ($3,900) = $20,100; ($20,100 − $18,230) × 6% + $437.70 = $549.90 ÷ 52 = $10.575, so $10.58.
        Assert.Equal(10.58m, Pay(ScW4(3), 750m, In2026).Amount(PayLineKind.StateIncomeTax));
        var (table, rates, warning) = PayrollTables.StateIncomeFor("SC", In2026);
        Assert.Null(warning);
        Assert.Equal(2026, table!.Year);
        Assert.Equal(5_000m, rates!.Allowance);
        Assert.StartsWith("https://dor.sc.gov/", table.Url, StringComparison.Ordinal);
        // The first $3,640 is taxed at 0%.
        Assert.Equal(0m, Pay(ScW4(), 60m, In2026).Amount(PayLineKind.StateIncomeTax));
    }

    [Fact]
    public void With_no_allowances_there_is_no_standard_deduction()
    {
        // $52,000 taxable: ($52,000 − $19,000) × 5.21% + $378.10 = $2,097.40 ÷ 52 = $40.33.
        var none = Pay(ScW4(0), 1_000m);
        Assert.Equal(40.33m, none.Amount(PayLineKind.StateIncomeTax));
        Assert.Contains(none.Steps, s => s.Line == "3" && s.Amount == 0m);
        // Without an SC W-4: no allowances (WH-105, employees hired after 2019).
        var without = Pay(new StateIncomeSetup("SC", false, StateFilingStatus.HeadOfHousehold, 5), 1_000m);
        Assert.Equal(40.33m, without.Amount(PayLineKind.StateIncomeTax));
        Assert.Contains(without.Steps, s => s.Line == "SC W-4");
    }

    [Fact]
    public void The_first_bracket_and_the_filing_status()
    {
        // $15,600 − $2,250 − $1,560 = $11,790 × 1.99% = $234.62 ÷ 52 = $4.51; the filing status doesn't change South Carolina's withholding.
        Assert.Equal(4.51m, Pay(ScW4(1), 300m).Amount(PayLineKind.StateIncomeTax));
        Assert.Equal(4.51m, Pay(ScW4(1, status: StateFilingStatus.HeadOfHousehold), 300m).Amount(PayLineKind.StateIncomeTax));
        Assert.Equal(14.51m, Pay(ScW4(1, extra: 10m), 300m).Amount(PayLineKind.StateIncomeTax));
        // A bonus goes with the regular wages.
        Assert.Equal(29.81m, Pay(ScW4(3), 600m, bonus: 400m).Amount(PayLineKind.StateIncomeTax));
    }

    [Fact]
    public void An_exempt_SC_W4_withholds_nothing_without_the_copy_warning()
    {
        var result = Pay(ScW4(exempt: true), 1_000m);
        Assert.Equal(0m, result.Amount(PayLineKind.StateIncomeTax));
        Assert.DoesNotContain(result.Warnings, w => w.Contains("SC W-4", StringComparison.Ordinal));
        Assert.DoesNotContain(Pay(ScW4(15), 1_000m).Warnings, w => w.Contains("SC W-4", StringComparison.Ordinal));
    }

    [Fact]
    public void Unemployment_is_the_new_employer_rate_plus_the_contingency_assessment()
    {
        var result = Pay(ScW4(), 1_000m);
        Assert.Equal(10.00m, result.Amount(PayLineKind.StateUnemployment)); // class 30, 1%
        Assert.Equal(0.60m, result.Amount(PayLineKind.StateUnemploymentAssessment)); // 0.06%
        Assert.Equal(14_000m, PayrollTables.StateFor("SC", In2026).Table!.WageBase);
        Assert.Equal(14_000m, PayrollTables.StateFor("SC", In2027).Table!.WageBase);
        Assert.Equal("Departmental Administrative Contingency Assessment", PayrollTables.StateFor("SC", In2027).Table!.AssessmentName);
        Assert.Equal(20, PayrollStates.NewHireDays("SC"));
        Assert.True(PayrollStates.IsCalculated("SC"));
        Assert.Equal(new DateOnly(2027, 11, 1), PayrollStates.QuarterDue(PayrollStates.Find("SC")!, 2027, 3)); // October 31 is a Sunday
    }

    [Fact]
    public void Deposits_follow_the_federal_schedule()
    {
        Assert.Equal(StatePayer.Monthly, PayrollStates.PayerFor(SouthCarolina, StatePayer.Semiweekly, DepositSchedule.Monthly));
        Assert.Equal(StatePayer.Semiweekly, PayrollStates.PayerFor(SouthCarolina, null, DepositSchedule.Semiweekly));
        Assert.Equal(StatePayer.Quarterly, PayrollStates.PayerFor(SouthCarolina, null, DepositSchedule.WithReturn));
        var nc = PayrollStates.FindIncomeTax("NC")!;
        Assert.Equal(StatePayer.Semiweekly, PayrollStates.PayerFor(nc, StatePayer.Semiweekly, DepositSchedule.Monthly));

        // Monthly: the 15th of the next month, December's included (January 15).
        var monthly = Deposits.StateWithholding(SouthCarolina, [new Liability(new DateOnly(2027, 1, 8), 40m), new Liability(new DateOnly(2027, 12, 17), 50m)],
            StatePayer.Monthly).Deposits;
        Assert.Equal((new DateOnly(2027, 2, 15), 40m, PayrollAgency.WithholdingSC), (monthly[0].Due, monthly[0].Amount, monthly[0].Agency));
        Assert.Equal(new DateOnly(2028, 1, 17), monthly[1].Due); // January 15, 2028 is a Saturday
        // Quarterly (federal "with the return"): with the WH-1605, the last day of the month after the quarter.
        Assert.Equal(new DateOnly(2027, 4, 30), Deposits.StateWithholding(SouthCarolina, [new Liability(new DateOnly(2027, 2, 12), 30m)], StatePayer.Quarterly).Deposits[0].Due);
    }

    [Fact]
    public void The_fourth_quarter_is_on_the_WH_1606()
    {
        Assert.True(SouthCarolina.HasQuarterReturn(3));
        Assert.False(SouthCarolina.HasQuarterReturn(4));
        Assert.True(PayrollStates.FindIncomeTax("NC")!.HasQuarterReturn(4));
        Assert.Equal("WH-1605", SouthCarolina.QuarterReturn);
        Assert.Equal("WH-1606", SouthCarolina.AnnualReturn);
        Assert.Equal(new DateOnly(2028, 1, 31), PayrollStates.AnnualDue(SouthCarolina, 2027));
        Assert.True(PayrollFiling.IsAnnual(PayrollForm.AnnualSC));
        Assert.False(PayrollFiling.IsAnnual(PayrollForm.WithholdingSC));
        Assert.Equal("W2Report_27.txt", SouthCarolina.W2File(2027));
        Assert.Equal("W2REPORT.txt", PayrollStates.FindIncomeTax("NC")!.W2File(2027));
    }

    [Fact]
    public void The_setup_takes_a_withholding_file_number_of_any_length()
    {
        var setup = StatePayrollSetup.Create("SC");
        setup.SetWithholding(StatePayer.Monthly, "250-01234-5");
        Assert.Equal("250012345", setup.WithholdingNumber);
        Assert.Throws<DomainException>(() => setup.SetWithholding(StatePayer.Monthly, "abc"));
        setup.SetWithholding(StatePayer.Monthly, null);
        Assert.Null(setup.WithholdingNumber);
    }

    private static readonly Efw2Employer Employer = new("12-3456789", "Peachtree Test Bakery LLC", new Efw2Address("12 Peach St", "Atlanta", "GA", "30303-1234"),
        "ab12cd34", "Pat Rivera", "(404) 555-0100", "Pat@Bakery.example", 'N', "1234567AB");

    [Fact]
    public void The_South_Carolina_W2_file_has_state_code_45()
    {
        // SCDOR RS-1 (EFW2 through MyDORWAY): state code 45 at 3-4 and 274-275, the withholding file number at 248-267.
        var sc = new W2Form(Guid.NewGuid(), 2027, 3_000m, 300m, 3_000m, 186m, 3_000m, 43.50m, 0m, 0m, OtherStates: [new W2State("SC", 3_000m, 89.43m)]);
        var file = Efw2.BuildState(2027, Employer, [new("123456789", "Lee", "Park", new Efw2Address("1 Elm St", "Columbia", "SC", "29201"), sc)], SouthCarolina, "250012345");
        var rs = file.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Single(r => r.StartsWith("RS", StringComparison.Ordinal));
        Assert.Equal("45", rs.Substring(2, 2));
        Assert.Equal("45", rs.Substring(273, 2));
        Assert.Equal("250012345" + new string(' ', 11), rs.Substring(247, 20));
        Assert.Equal("00000300000", rs.Substring(275, 11));
        Assert.Equal("00000008943", rs.Substring(286, 11));
    }
}
