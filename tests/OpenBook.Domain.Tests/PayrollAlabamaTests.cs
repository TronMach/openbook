using OpenBook.Domain.Common;
using OpenBook.Domain.Payroll;

namespace OpenBook.Domain.Tests;

/// <summary>
/// Payroll in Alabama, the third state with income tax after Georgia (L10 P9). The withholding is checked against the
/// Alabama Department of Revenue's worked example in its Withholding Tax Tables and Instructions (January 2025): status M
/// with two dependents, $850 a week and $35.19 of federal tax withheld is $29.59 a week (read 2026-12-21). Then the
/// standard deduction's steps, the dependent amounts by wages, the A-4 statuses, deposits (A-6 and A-1), the account
/// number and the Form 10 W-2 file.
/// </summary>
public class PayrollAlabamaTests
{
    private static readonly DateOnly In2027 = new(2027, 3, 12);
    private static readonly IncomeTaxState Alabama = PayrollStates.FindIncomeTax("AL")!;
    private static StateIncomeRates Rates => PayrollTables.StateIncomeFor("AL", In2027).Rates!;

    private static StateIncomeSetup A4(StateFilingStatus status, int dependents = 0, decimal extra = 0m, bool exempt = false) =>
        new("AL", true, status, dependents, extra, exempt);

    private static decimal Weekly(StateIncomeSetup certificate, decimal wages, decimal federal, List<PayStep>? steps = null) =>
        PayCalculator.StateIncomeTax(Alabama, Rates, certificate, wages, 0m, 52, steps, federal);

    [Fact]
    public void The_Departments_example_withholds_29_59()
    {
        // $44,200 − $5,000 standard deduction − $1,829.88 federal − $3,000 personal − 2 × $1,000 = $32,370.12;
        // 2% of $1,000 + 4% of $5,000 + 5% of $26,370.12 = $1,538.51 ÷ 52 = $29.59.
        var steps = new List<PayStep>();
        Assert.Equal(29.59m, Weekly(A4(StateFilingStatus.MarriedJointly, 2), 850m, 35.19m, steps));
        Assert.Contains(steps, s => s.Line == "3" && s.Amount == 5_000m);
        Assert.Contains(steps, s => s.Line == "4a" && s.Amount == 1_829.88m);
        Assert.Contains(steps, s => s.Line == "4b" && s.Amount == 3_000m);
        var (table, _, warning) = PayrollTables.StateIncomeFor("AL", new DateOnly(2026, 5, 1));
        Assert.Null(warning);
        Assert.StartsWith("https://revenue.alabama.gov/", table!.Url, StringComparison.Ordinal);
    }

    [Theory]
    // The standard deduction chart's steps: $25 less for each $500 of wages from $26,000, never under $2,500.
    [InlineData(StateFilingStatus.SingleFiler, 25_999, 3_000)]
    [InlineData(StateFilingStatus.SingleFiler, 26_000, 2_975)]
    [InlineData(StateFilingStatus.SingleFiler, 26_499, 2_975)]
    [InlineData(StateFilingStatus.SingleFiler, 26_500, 2_950)]
    [InlineData(StateFilingStatus.SingleFiler, 35_499, 2_525)]
    [InlineData(StateFilingStatus.SingleFiler, 35_500, 2_500)]
    [InlineData(StateFilingStatus.NoPersonalExemption, 40_000, 2_500)]
    [InlineData(StateFilingStatus.MarriedSeparately, 12_999, 4_250)]
    [InlineData(StateFilingStatus.MarriedSeparately, 13_000, 4_162)]
    [InlineData(StateFilingStatus.MarriedSeparately, 17_750, 2_500)]
    [InlineData(StateFilingStatus.MarriedJointly, 30_000, 6_925)]
    [InlineData(StateFilingStatus.MarriedJointly, 35_500, 5_000)]
    [InlineData(StateFilingStatus.HeadOfHousehold, 26_000, 5_065)]
    [InlineData(StateFilingStatus.HeadOfHousehold, 35_500, 2_500)]
    public void The_standard_deduction_shrinks_with_the_wages(StateFilingStatus status, int wages, int deduction) =>
        Assert.Equal(deduction, Rates.Deduction(status, wages, 0));

    [Fact]
    public void Dependents_are_worth_less_as_the_wages_grow()
    {
        Assert.Equal(1_000m, Rates.AllowanceOn(50_000m));
        Assert.Equal(500m, Rates.AllowanceOn(50_000.01m));
        Assert.Equal(500m, Rates.AllowanceOn(100_000m));
        Assert.Equal(300m, Rates.AllowanceOn(100_001m));
    }

    [Fact]
    public void Without_an_A4_it_withholds_at_zero_exemptions()
    {
        // $26,000 − $2,975 − $1,040 federal = $21,985: $10 + $100 + 5% of $18,985 = $1,059.25 ÷ 52 = $20.37.
        var steps = new List<PayStep>();
        Assert.Equal(20.37m, Weekly(new StateIncomeSetup("AL", false, StateFilingStatus.MarriedJointly, 4), 500m, 20m, steps));
        Assert.Contains(steps, s => s.Line == "A-4");
        // Single: $1,500 more off, $20,485: $984.25 ÷ 52 = $18.93; plus $5 extra.
        Assert.Equal(18.93m, Weekly(A4(StateFilingStatus.SingleFiler), 500m, 20m));
        Assert.Equal(23.93m, Weekly(A4(StateFilingStatus.SingleFiler, extra: 5m), 500m, 20m));
        Assert.Equal(0m, Weekly(A4(StateFilingStatus.SingleFiler, exempt: true), 500m, 20m));
    }

    [Fact]
    public void A_paycheck_takes_its_own_federal_tax_off()
    {
        var result = PayCalculator.Calculate(new PayInput(PayFrequency.Weekly, In2027, [(PayLineKind.Regular, 850m)], new FederalSetup(W4Version.From2020),
            null, YearToDate.Zero, 2.64m, State: new StateSetup("AL"), StateIncome: A4(StateFilingStatus.MarriedJointly, 2)));
        var federal = result.Amount(PayLineKind.FederalIncomeTax);
        Assert.True(federal > 0m);
        Assert.Equal(Weekly(A4(StateFilingStatus.MarriedJointly, 2), 850m, federal), result.Amount(PayLineKind.StateIncomeTax));
        Assert.Equal(22.95m, result.Amount(PayLineKind.StateUnemployment)); // 2.7% of $850
        Assert.Contains("Alabama 2027 (2% to 5%)", result.TablesUsed, StringComparison.Ordinal);
        Assert.Equal(8_000m, PayrollTables.StateFor("AL", In2027).Table!.WageBase);
        Assert.Equal(7, PayrollStates.NewHireDays("AL"));
    }

    [Fact]
    public void Deposits_are_monthly_with_the_third_month_on_the_A1_or_quarterly()
    {
        var monthly = Deposits.StateWithholding(Alabama, [new Liability(new DateOnly(2027, 1, 8), 400m), new Liability(new DateOnly(2027, 3, 12), 500m)],
            StatePayer.Monthly).Deposits;
        Assert.Equal((new DateOnly(2027, 2, 15), PayrollAgency.WithholdingAL), (monthly[0].Due, monthly[0].Agency));
        Assert.Equal(new DateOnly(2027, 4, 30), monthly[1].Due);
        Assert.Equal(new DateOnly(2027, 4, 30), Deposits.StateWithholding(Alabama, [new Liability(new DateOnly(2027, 2, 12), 30m)], StatePayer.Quarterly).Deposits[0].Due);
        Assert.True(Alabama.HasQuarterReturn(4));
        Assert.Equal(new DateOnly(2028, 1, 31), PayrollStates.AnnualDue(Alabama, 2027));
        Assert.Equal([StatePayer.Monthly, StatePayer.Quarterly], Alabama.PayerTypes);
    }

    [Fact]
    public void The_account_number_is_R_and_nine_digits_or_up_to_six_digits()
    {
        var setup = StatePayrollSetup.Create("AL");
        setup.SetWithholding(StatePayer.Monthly, "r-123-456-789");
        Assert.Equal("R123456789", setup.WithholdingNumber);
        setup.SetWithholding(StatePayer.Quarterly, "12345");
        Assert.Equal("12345", setup.WithholdingNumber);
        Assert.Throws<DomainException>(() => setup.SetWithholding(StatePayer.Monthly, "1234567"));
        Assert.Throws<DomainException>(() => setup.SetWithholding(StatePayer.Semiweekly, "12345"));
    }

    [Fact]
    public void The_Form_10_file_has_no_line_breaks_and_Alabamas_RS_fields()
    {
        var employer = new Efw2Employer("12-3456789", "Peachtree Test Bakery LLC", new Efw2Address("12 Peach St", "Atlanta", "GA", "30303-1234"),
            "ab12cd34", "Pat Rivera", "(404) 555-0100", "Pat@Bakery.example", 'N', "1234567AB");
        var al = new W2Form(Guid.NewGuid(), 2027, 3_000m, 300m, 3_000m, 186m, 3_000m, 43.50m, 0m, 0m, OtherStates: [new W2State("AL", 3_000m, 98.76m)]);
        var file = Efw2.BuildState(2027, employer, [new("123456789", "Lee", "Park", new Efw2Address("1 Elm St", "Mobile", "AL", "36602"), al)], Alabama, "12345");
        Assert.DoesNotContain('\r', file);
        Assert.DoesNotContain('\n', file);
        Assert.Equal(0, file.Length % Efw2.RecordLength);
        var rs = Enumerable.Range(0, file.Length / Efw2.RecordLength).Select(i => file.Substring(i * Efw2.RecordLength, Efw2.RecordLength)).Single(r => r.StartsWith("RS", StringComparison.Ordinal));
        Assert.Equal("0000012345", rs.Substring(247, 10));
        Assert.Equal("123456789", rs.Substring(257, 9));
        Assert.Equal("01", rs.Substring(273, 2));
        Assert.Equal("00000300000", rs.Substring(275, 11));
        Assert.Equal("00000009876", rs.Substring(286, 11));
        Assert.Equal("0000030000", rs.Substring(297, 10));
        Assert.Equal("00000000000", rs.Substring(337, 11));
        Assert.Equal("2027", rs.Substring(392, 4));
        Assert.Equal("W2Report.txt", Alabama.W2File(2027));
    }
}
