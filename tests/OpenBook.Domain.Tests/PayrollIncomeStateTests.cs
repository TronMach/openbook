using OpenBook.Domain.Common;
using OpenBook.Domain.Payroll;

namespace OpenBook.Domain.Tests;

/// <summary>
/// Payroll in North Carolina, the first state with income tax after Georgia (L10 P9). The withholding is checked against
/// the North Carolina Department of Revenue's own answers: Form NC-30 (2027) works the annualized method for a weekly
/// $450 single employee with two allowances to $4, and its wage bracket tables are the same method applied to the middle
/// of each band, rounded to the whole dollar (rows typed here as printed, read 2026-12-21). Then the NC-4, unemployment
/// through the same setup as the states with no income tax, deposits, the quarter's and year's figures and the W-2 file.
/// </summary>
public class PayrollIncomeStateTests
{
    private static readonly DateOnly In2026 = new(2026, 6, 12);
    private static readonly DateOnly In2027 = new(2027, 3, 12);
    private static readonly FederalSetup Single = new(W4Version.From2020);
    private static readonly IncomeTaxState NorthCarolina = PayrollStates.FindIncomeTax("NC")!;

    private static PayResult Pay(StateIncomeSetup certificate, decimal regular, DateOnly? date = null, PayFrequency frequency = PayFrequency.Weekly,
        decimal bonus = 0m, decimal cashTips = 0m)
    {
        var earnings = new List<(PayLineKind, decimal)> { (PayLineKind.Regular, regular) };
        if (bonus > 0m)
            earnings.Add((PayLineKind.Bonus, bonus));
        if (cashTips > 0m)
            earnings.Add((PayLineKind.CashTips, cashTips));
        return PayCalculator.Calculate(new PayInput(frequency, date ?? In2027, earnings, Single, null, YearToDate.Zero, 2.64m,
            State: new StateSetup("NC"), StateIncome: certificate));
    }

    private static StateIncomeSetup Nc4(int allowances = 0, StateFilingStatus status = StateFilingStatus.SingleFiler, decimal extra = 0m, bool exempt = false) =>
        new("NC", true, status, allowances, extra, exempt);

    /// <summary>The withholding at the middle of a wage bracket band, rounded to the dollar, as the NC-30's tables are made.</summary>
    private static decimal Band(decimal atLeast, decimal butLessThan, int allowances, PayFrequency frequency, StateFilingStatus status = StateFilingStatus.SingleFiler)
    {
        var (_, rates, _) = PayrollTables.StateIncomeFor("NC", In2027);
        var exact = PayCalculator.StateIncomeTax(NorthCarolina, rates! with { RoundToDollar = false }, Nc4(allowances, status), (atLeast + butLessThan) / 2m, 0m, (int)frequency);
        return decimal.Round(exact, 0, MidpointRounding.AwayFromZero);
    }

    [Fact]
    public void The_tables_name_their_source_and_the_2027_rate_is_3_59_percent()
    {
        var (table, rates, warning) = PayrollTables.StateIncomeFor("NC", In2027);
        Assert.Null(warning);
        Assert.Equal(2027, table!.Year);
        Assert.Equal(3.59m, rates!.Percent);
        Assert.Equal(2_500m, rates.Allowance);
        Assert.Equal(12_750m, rates.StandardDeduction[StateFilingStatus.SingleFiler]);
        Assert.Equal(12_750m, rates.StandardDeduction[StateFilingStatus.MarriedJointly]);
        Assert.Equal(19_125m, rates.StandardDeduction[StateFilingStatus.HeadOfHousehold]);
        Assert.True(rates.RoundToDollar);
        Assert.StartsWith("https://www.ncdor.gov/", table.Url, StringComparison.Ordinal);
        Assert.Equal(4.09m, PayrollTables.StateIncomeFor("NC", In2026).Rates!.Percent);

        // A year without its own table uses the last one, with a warning.
        var (later, laterRates, laterWarning) = PayrollTables.StateIncomeFor("NC", new DateOnly(2028, 1, 14));
        Assert.Equal(2027, later!.Year);
        Assert.Equal(3.59m, laterRates!.Percent);
        Assert.Contains("2028", laterWarning, StringComparison.Ordinal);
    }

    [Fact]
    public void NC_30s_annualized_example_withholds_four_dollars()
    {
        // Form NC-30 (2027): an unmarried employee paid $450.00 weekly with two allowances: $23,400 − $12,750 − $5,000 = $5,650 × .0359 = $202.84 ÷ 52 = $4.
        var result = Pay(Nc4(2), 450m);
        Assert.Equal(4m, result.Amount(PayLineKind.StateIncomeTax));
        Assert.Equal(450m, result.Taxable.StateIncome);
        Assert.Contains(result.Steps, s => s.Tax == "North Carolina income tax" && s.Line == "5" && s.Amount == 5_650m);
        Assert.Contains("North Carolina 2027 (3.59%)", result.TablesUsed, StringComparison.Ordinal);
    }

    [Theory]
    // Weekly, Single Person, Married Person, or Surviving Spouse (NC-30 2027), as printed: at least, but less than, then 0 to 10 allowances.
    [InlineData(390, 405, new[] { 5, 4, 2, 0, 0, 0, 0, 0, 0, 0, 0 })]
    [InlineData(405, 420, new[] { 6, 4, 3, 1, 0, 0, 0, 0, 0, 0, 0 })]
    [InlineData(420, 435, new[] { 7, 5, 3, 1, 0, 0, 0, 0, 0, 0, 0 })]
    [InlineData(600, 615, new[] { 13, 11, 10, 8, 6, 4, 3, 1, 0, 0, 0 })]
    [InlineData(1000, 1020, new[] { 27, 26, 24, 22, 21, 19, 17, 15, 14, 12, 10 })]
    public void Every_weekly_column_matches_the_wage_bracket_table(int atLeast, int butLessThan, int[] amounts)
    {
        for (var allowances = 0; allowances <= 10; allowances++)
            Assert.Equal(amounts[allowances], Band(atLeast, butLessThan, allowances, PayFrequency.Weekly));
    }

    [Theory]
    // Monthly, Single Person, Married Person, or Surviving Spouse (NC-30 2027), 0 allowances, as printed.
    [InlineData(1070, 1085, 1)]
    [InlineData(1085, 1100, 1)]
    [InlineData(1100, 1115, 2)]
    [InlineData(1115, 1130, 2)]
    [InlineData(1130, 1145, 3)]
    [InlineData(1145, 1160, 3)]
    [InlineData(1160, 1175, 4)]
    public void Monthly_rows_match_the_wage_bracket_table(int atLeast, int butLessThan, int amount) =>
        Assert.Equal(amount, Band(atLeast, butLessThan, 0, PayFrequency.Monthly));

    [Fact]
    public void Without_an_NC4_it_withholds_as_single_with_no_allowances()
    {
        var without = Pay(new StateIncomeSetup("NC", false, StateFilingStatus.HeadOfHousehold, 5), 1_010m);
        Assert.Equal(27m, without.Amount(PayLineKind.StateIncomeTax)); // the 0-allowance column of the 1,000-1,020 row
        Assert.Contains(without.Steps, s => s.Line == "NC-4");
    }

    [Fact]
    public void Head_of_household_takes_the_larger_deduction_and_extra_withholding_is_added()
    {
        // ($1,010 × 52 − $19,125) × 3.59% ÷ 52 = $23.07, rounded to $23, plus $10 extra.
        Assert.Equal(33m, Pay(Nc4(0, StateFilingStatus.HeadOfHousehold, extra: 10m), 1_010m).Amount(PayLineKind.StateIncomeTax));
    }

    [Fact]
    public void An_exempt_NC4_withholds_nothing_and_asks_for_a_copy_to_be_sent()
    {
        var result = Pay(Nc4(exempt: true), 1_010m);
        Assert.Equal(0m, result.Amount(PayLineKind.StateIncomeTax));
        Assert.Contains(result.Warnings, w => w.Contains("NC-4", StringComparison.Ordinal) && w.Contains("copy", StringComparison.Ordinal));
        Assert.Contains(Pay(Nc4(11), 1_010m).Warnings, w => w.Contains("11 allowances", StringComparison.Ordinal));
        Assert.DoesNotContain(Pay(Nc4(10), 1_010m).Warnings, w => w.Contains("NC-4", StringComparison.Ordinal));
    }

    [Fact]
    public void A_bonus_is_added_to_the_regular_wages()
    {
        // Aggregate method: ($600 + $400) × 52 − $12,750 = $39,250 × 3.59% ÷ 52 = $27.10, so $27.
        var result = Pay(Nc4(), 600m, bonus: 400m);
        Assert.Equal(27m, result.Amount(PayLineKind.StateIncomeTax));
        Assert.Equal(1_000m, result.Taxable.StateIncome);
    }

    [Fact]
    public void A_401k_deferral_lowers_the_North_Carolina_wages_like_federal_ones()
    {
        var result = PayCalculator.Calculate(new PayInput(PayFrequency.Weekly, In2027, [(PayLineKind.Regular, 1_100m)], Single, null, YearToDate.Zero, 2.64m,
            [new BenefitLine(PayLineKind.Retirement401k, 100m, 100m)], State: new StateSetup("NC"), StateIncome: Nc4()));
        Assert.Equal(1_000m, result.Taxable.StateIncome);
        Assert.Equal(result.Taxable.FederalIncome, result.Taxable.StateIncome);
        Assert.Equal(1_100m, result.Taxable.StateUnemployment);
    }

    [Fact]
    public void North_Carolina_unemployment_takes_the_beginning_rate_to_its_wage_base()
    {
        var result = Pay(Nc4(), 1_000m);
        Assert.Equal(10.00m, result.Amount(PayLineKind.StateUnemployment)); // 1% of $1,000
        Assert.Equal(34_200m, PayrollTables.StateFor("NC", In2026).Table!.WageBase);
        Assert.Equal(35_600m, PayrollTables.StateFor("NC", In2027).Table!.WageBase);
        Assert.DoesNotContain(result.Lines, l => l.Kind is PayLineKind.GeorgiaIncomeTax or PayLineKind.GeorgiaSuta);
        Assert.Equal(20, PayrollStates.NewHireDays("NC"));
        Assert.True(PayrollStates.IsCalculated("NC"));
        Assert.Equal("North Carolina", PayrollStates.Name("NC"));
    }

    [Fact]
    public void Tips_the_pay_cannot_cover_leave_the_North_Carolina_tax_on_them_unwithheld()
    {
        // $50 of pay and $600 of cash tips: the income tax on the tips can't come out of $50.
        var result = Pay(Nc4(), 50m, cashTips: 600m);
        Assert.True(result.Net >= 0m);
        Assert.True(result.Amount(PayLineKind.StateIncomeTax) < Pay(Nc4(), 650m).Amount(PayLineKind.StateIncomeTax));
    }

    [Fact]
    public void The_NC4_is_kept_on_the_employee_and_read_only_in_North_Carolina()
    {
        var employee = Employee.Create(new EmployeeDetails("Lee", "Park", "1 Elm St\nRaleigh, NC 27601", new DateOnly(2026, 1, 5), null, PayType.Hourly, 20m,
            PayFrequency.Weekly, WorkState: "NC"));
        Assert.Equal(new StateIncomeSetup("NC", false), employee.StateIncome);
        employee.SetStateW4(new StateW4Details(new DateOnly(2026, 1, 5), StateFilingStatus.MarriedJointly, 2, 5m, false));
        Assert.Equal(new StateIncomeSetup("NC", true, StateFilingStatus.MarriedJointly, 2, 5m), employee.StateIncome);
        Assert.Throws<DomainException>(() => employee.SetStateW4(new StateW4Details(null, StateFilingStatus.SingleFiler, 100, 0m, false)));
        Assert.Throws<DomainException>(() => employee.SetStateW4(new StateW4Details(null, StateFilingStatus.SingleFiler, 1, 0.001m, false)));
        employee.Update(new EmployeeDetails("Lee", "Park", null, new DateOnly(2026, 1, 5), null, PayType.Hourly, 20m, PayFrequency.Weekly, WorkState: "GA"));
        Assert.Null(employee.StateIncome);
        Assert.True(employee.HasStateW4); // kept, in case they move back
    }

    [Fact]
    public void The_setup_takes_a_nine_digit_withholding_number_and_a_payer_type()
    {
        var setup = StatePayrollSetup.Create("NC");
        setup.SetWithholding(StatePayer.Semiweekly, "600-123-456");
        Assert.Equal("600123456", setup.WithholdingNumber);
        Assert.Equal(StatePayer.Semiweekly, setup.WithholdingPayer);
        Assert.Throws<DomainException>(() => setup.SetWithholding(StatePayer.Monthly, "12345"));
        Assert.Throws<DomainException>(() => StatePayrollSetup.Create("TX").SetWithholding(StatePayer.Monthly, null));
    }

    [Fact]
    public void Deposits_follow_the_payer_type()
    {
        // Monthly: the 15th of the next month (moved past a weekend); December's by January 31.
        var monthly = Deposits.StateWithholding(NorthCarolina, [new Liability(new DateOnly(2027, 1, 8), 40m), new Liability(new DateOnly(2027, 1, 22), 45m),
            new Liability(new DateOnly(2027, 12, 17), 50m)], StatePayer.Monthly).Deposits;
        Assert.Equal(2, monthly.Count);
        Assert.Equal((new DateOnly(2027, 2, 15), 85m, PayrollAgency.WithholdingNC), (monthly[0].Due, monthly[0].Amount, monthly[0].Agency));
        Assert.Equal(new DateOnly(2028, 1, 31), monthly[1].Due);
        // May 15, 2027 is a Saturday: the next Monday.
        Assert.Equal(new DateOnly(2027, 5, 17), Deposits.StateWithholding(NorthCarolina, [new Liability(new DateOnly(2027, 4, 9), 10m)], StatePayer.Monthly).Deposits[0].Due);

        // Semiweekly: Wednesday to Friday paydays by the next Wednesday, Saturday to Tuesday by the next Friday.
        var semiweekly = Deposits.StateWithholding(NorthCarolina, [new Liability(new DateOnly(2027, 3, 12), 2_000m), new Liability(new DateOnly(2027, 3, 16), 2_100m)],
            StatePayer.Semiweekly).Deposits;
        Assert.Equal(new DateOnly(2027, 3, 17), semiweekly[0].Due); // Friday March 12 → Wednesday March 17
        Assert.Equal(new DateOnly(2027, 3, 19), semiweekly[1].Due); // Tuesday March 16 → Friday March 19

        // Quarterly: the last day of the month after the quarter; July 31, 2027 is a Saturday.
        var quarterly = Deposits.StateWithholding(NorthCarolina, [new Liability(new DateOnly(2027, 4, 9), 30m), new Liability(new DateOnly(2027, 6, 25), 30m)],
            StatePayer.Quarterly).Deposits;
        Assert.Equal((new DateOnly(2027, 8, 2), 60m), (Assert.Single(quarterly).Due, quarterly[0].Amount));

        // The unemployment report: the last day of the month after the quarter, or the first working day after.
        Assert.Equal(new DateOnly(2027, 11, 1), PayrollStates.QuarterDue(PayrollStates.Find("NC")!, 2027, 3));
        Assert.Equal(new DateOnly(2027, 1, 31).AddDays(1), PayrollStates.AnnualDue(NorthCarolina, 2026)); // January 31, 2027 is a Sunday
    }

    private static QuarterCheck Check(Guid employee, DateOnly payDate, decimal gross, decimal ncTax, string state = "NC") =>
        new(employee, payDate, payDate.AddDays(-6), payDate, false, false, gross, gross, 0m, gross, gross, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m,
            gross, 0m, 0m, WorkState: state, StateIncomeWages: state == "NC" ? gross : 0m, StateIncomeTax: ncTax);

    [Fact]
    public void The_quarter_and_the_year_add_up_the_North_Carolina_withholding()
    {
        var (a, b) = (Guid.NewGuid(), Guid.NewGuid());
        var checks = new[]
        {
            Check(a, new DateOnly(2027, 1, 8), 1_000m, 27m), Check(a, new DateOnly(2027, 2, 12), 1_000m, 27m), Check(b, new DateOnly(2027, 2, 12), 500m, 6m),
            Check(a, new DateOnly(2027, 4, 9), 1_000m, 27m), Check(b, new DateOnly(2027, 4, 9), 800m, 0m, "GA"),
        };
        var quarter = StateWithholdingReport.Build(NorthCarolina, 2027, 1, checks, [(new DateOnly(2027, 1, 31), 27m)], StatePayer.Monthly);
        Assert.Equal([27m, 33m, 0m], quarter.Withheld);
        Assert.Equal([27m, 0m, 0m], quarter.Paid);
        Assert.Equal(33m, quarter.BalanceDue);
        Assert.Equal(2_500m, quarter.Wages);
        Assert.Equal(new DateOnly(2027, 4, 30), quarter.Due);

        var w2s = YearForms.W2s(2027, checks);
        var w2a = w2s.Single(w => w.EmployeeId == a);
        Assert.Equal(new W2State("NC", 3_000m, 81m), Assert.Single(w2a.States));
        Assert.False(w2a.HasGeorgia);
        Assert.Equal(new W2State("NC", 500m, 6m), w2s.Single(w => w.EmployeeId == b).StateLine("NC"));
        Assert.Equal(87m, YearForms.W3(2027, w2s).StateTax);

        var annual = StateAnnualReturn.Build(NorthCarolina, 2027, checks, w2s, 80m);
        Assert.Equal(2, annual.Forms);
        Assert.Equal((3_500m, 87m), (annual.W2Wages, annual.W2Tax));
        Assert.Equal(27m, annual.Withheld[0]);
        Assert.Equal(33m, annual.Withheld[1]);
        Assert.Equal(87m, annual.TotalWithheld);
        Assert.Equal(7m, annual.BalanceDue);
        Assert.Equal(new DateOnly(2028, 1, 31), annual.Due);
        Assert.Equal(PayrollForm.AnnualNC, NorthCarolina.AnnualForm);
        Assert.True(PayrollFiling.IsAnnual(PayrollForm.AnnualNC));
        Assert.False(PayrollFiling.IsAnnual(PayrollForm.WithholdingNC));
    }

    private static readonly Efw2Employer Employer = new("12-3456789", "Peachtree Test Bakery LLC", new Efw2Address("12 Peach St", "Atlanta", "GA", "30303-1234"),
        "ab12cd34", "Pat Rivera", "(404) 555-0100", "Pat@Bakery.example", 'N', "1234567AB");

    private static string Field(string record, int start, int end) => record.Substring(start - 1, end - start + 1);

    [Fact]
    public void The_North_Carolina_W2_file_holds_only_its_employees_with_the_state_record()
    {
        // North Carolina's eNC3 W-2 specification (tax year 2026): RS state code 37 at 3-4, the nine-digit account number at
        // 248-267 left-justified, the state's wages at 276-286 and tax at 287-297, in cents; 512 characters a record.
        var nc = new W2Form(Guid.NewGuid(), 2026, 3_000m, 300m, 3_000m, 186m, 3_000m, 43.50m, 0m, 0m, OtherStates: [new W2State("NC", 3_000m, 123.45m)]);
        var ga = new W2Form(Guid.NewGuid(), 2026, 2_000m, 200m, 2_000m, 124m, 2_000m, 29m, 2_000m, 99m);
        var file = Efw2.BuildState(2026, Employer, [new("123456789", "Lee", "Park", new Efw2Address("1 Elm St", "Raleigh", "NC", "27601"), nc),
            new("987654321", "Dana", "Reyes", new Efw2Address("2 Oak St", "Macon", "GA", "31201"), ga)], NorthCarolina, "600123456");
        var records = file.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.All(records, r => Assert.Equal(Efw2.RecordLength, r.Length));
        Assert.Equal(["RA", "RE", "RW", "RS", "RT", "RF"], records.Select(r => r[..2]));
        var rs = records[3];
        Assert.Equal("37", Field(rs, 3, 4));
        Assert.Equal("123456789", Field(rs, 10, 18));
        Assert.Equal("LEE", Field(rs, 19, 33).TrimEnd());
        Assert.Equal("PARK", Field(rs, 49, 68).TrimEnd());
        Assert.Equal("600123456" + new string(' ', 11), Field(rs, 248, 267));
        Assert.Equal("37", Field(rs, 274, 275));
        Assert.Equal("00000300000", Field(rs, 276, 286));
        Assert.Equal("00000012345", Field(rs, 287, 297));
        Assert.Equal("000000001", Field(records[5], 8, 16)); // RF: one employee
        Assert.Throws<DomainException>(() => Efw2.BuildState(2026, Employer, [new("987654321", "Dana", "Reyes", new Efw2Address("2 Oak St", "Macon", "GA", "31201"), ga)],
            NorthCarolina, "600123456"));
    }
}
