using OpenBook.Domain.Common;
using OpenBook.Domain.Payroll;

namespace OpenBook.Domain.Tests;

/// <summary>
/// Payroll's year end (L10 P4b): the W-2s and W-3 added up from the year's paychecks, Form 940 against the examples in the
/// 2026 instructions for Form 940, the year's due dates, and the W-2 file checked position by position against SSA
/// Publication 42-007 (EFW2, tax year 2026) and Georgia's RS record.
/// </summary>
public class PayrollYearTests
{
    private static readonly Guid Mary = Guid.CreateVersion7();
    private static readonly Guid George = Guid.CreateVersion7();
    private static readonly Guid Jane = Guid.CreateVersion7();

    private static DateOnly D(int year, int month, int day) => new(year, month, day);

    /// <summary>A paycheck with every wage taxable, FUTA wages as given (the caller keeps each employee under $7,000).</summary>
    private static QuarterCheck Check(Guid employee, DateOnly payDate, decimal gross, decimal futaWages, decimal fit = 0m, decimal gaTax = 0m, bool inGeorgia = true)
    {
        var ss = decimal.Round(gross * 0.062m, 2, MidpointRounding.AwayFromZero);
        var med = decimal.Round(gross * 0.0145m, 2, MidpointRounding.AwayFromZero);
        return new QuarterCheck(employee, payDate, payDate.AddDays(-6), payDate, false, inGeorgia, gross, gross, fit, gross, gross, 0m, ss, med, 0m, ss, med,
            gaTax, gross, 0m, 0m, futaWages, decimal.Round(futaWages * 0.006m, 2, MidpointRounding.AwayFromZero), inGeorgia ? gross : 0m);
    }

    [Fact]
    public void The_940_examples_first_quarter_liability_and_the_wage_base()
    {
        // Instructions for Form 940 (2026), "When Must You Deposit Your FUTA Tax?": Mary $11,000, George $2,000, Jane $4,000
        // in the first quarter, nothing exempt: $13,000 of FUTA wages, a $78 liability, carried to the next quarter.
        var checks = new List<QuarterCheck>
        {
            Check(Mary, D(2026, 3, 27), 11_000m, 7_000m),
            Check(George, D(2026, 3, 27), 2_000m, 2_000m),
            Check(Jane, D(2026, 3, 27), 4_000m, 4_000m),
        };
        var form = Form940.Build(2026, checks, 0m, 7_000m);
        Assert.Equal(17_000m, form.TotalPayments);
        Assert.Equal(4_000m, form.OverWageBase); // Mary's pay over the $7,000 base
        Assert.Equal(0m, form.ExemptPayments);
        Assert.Equal(13_000m, form.TaxableWages);
        Assert.Equal(78m, form.Tax);
        Assert.False(form.HasPart5);
        Assert.Equal("GA", form.State);
        Assert.Equal(78m, form.BalanceDue);
    }

    [Fact]
    public void The_940_figures_follow_the_instructions_example_for_lines_3_to_8()
    {
        // "Following Our Example": Joan $44,000, Sara $8,000, John $16,000; line 7 is three wage bases, $21,000, and line 8
        // $126. OpenBook keeps no exempt payments per paycheck yet, so what isn't FUTA wages for an employee at the base
        // goes on line 5; lines 6 and 7 come out the same as the instructions'.
        var joan = Guid.CreateVersion7();
        var sara = Guid.CreateVersion7();
        var john = Guid.CreateVersion7();
        var checks = new List<QuarterCheck>
        {
            Check(joan, D(2026, 6, 30), 44_000m, 7_000m),
            Check(sara, D(2026, 6, 30), 8_000m, 7_000m),
            Check(john, D(2026, 6, 30), 16_000m, 7_000m),
        };
        var form = Form940.Build(2026, checks, 126m, 7_000m);
        Assert.Equal(68_000m, form.TotalPayments);
        Assert.Equal(47_000m, form.Subtotal);
        Assert.Equal(21_000m, form.TaxableWages);
        Assert.Equal(126m, form.Tax);
        Assert.Equal(0m, form.BalanceDue);
        Assert.Equal(0m, form.Overpayment);
    }

    [Fact]
    public void Part_5_spreads_the_tax_by_quarter_and_adds_up_to_line_12()
    {
        var checks = new List<QuarterCheck>();
        var people = Enumerable.Range(0, 20).Select(_ => Guid.CreateVersion7()).ToList();
        foreach (var p in people)
        {
            checks.Add(Check(p, D(2026, 1, 9), 3_333.33m, 3_333.33m));
            checks.Add(Check(p, D(2026, 4, 10), 3_333.33m, 3_333.33m));
            checks.Add(Check(p, D(2026, 7, 10), 3_333.33m, 333.34m));
        }

        var form = Form940.Build(2026, checks, 0m, 7_000m);
        Assert.Equal(140_000m, form.TaxableWages);
        Assert.Equal(840m, form.Tax);
        Assert.True(form.HasPart5);
        Assert.Equal(form.Tax, form.QuarterLiability.Sum());
        Assert.Equal(0m, form.QuarterLiability[3]);
        Assert.Contains(form.Warnings, w => w.Contains("Line 14", StringComparison.Ordinal));
    }

    [Fact]
    public void Wages_under_the_base_that_arent_FUTA_wages_go_on_line_4_and_wages_outside_Georgia_on_line_1b()
    {
        var checks = new List<QuarterCheck> { Check(Mary, D(2026, 5, 1), 5_000m, 3_000m), Check(Jane, D(2026, 5, 1), 1_000m, 1_000m, inGeorgia: false) };
        var form = Form940.Build(2026, checks, 0m, 7_000m);
        Assert.Equal(2_000m, form.ExemptPayments);
        Assert.Equal(0m, form.OverWageBase);
        Assert.True(form.MultiState);
        Assert.Contains(form.Warnings, w => w.Contains("line 4", StringComparison.Ordinal));
        Assert.Contains(form.Warnings, w => w.Contains("Schedule A", StringComparison.Ordinal));
    }

    [Fact]
    public void The_W2s_add_up_each_employees_year_and_the_W3_adds_up_the_W2s()
    {
        var checks = new List<QuarterCheck>
        {
            Check(Mary, D(2026, 1, 9), 1_000m, 1_000m, fit: 80m, gaTax: 30m),
            Check(Mary, D(2026, 12, 31), 1_000m, 1_000m, fit: 80m, gaTax: 30m),
            Check(George, D(2026, 6, 5), 500m, 500m, fit: 20m, inGeorgia: false),
            Check(George, D(2027, 1, 1), 500m, 500m, fit: 20m), // next year's
        };
        var w2s = YearForms.W2s(2026, checks);
        var mary = w2s.Single(w => w.EmployeeId == Mary);
        Assert.Equal((2_000m, 160m, 2_000m, 124m, 2_000m, 29m, 2_000m, 60m),
            (mary.Wages, mary.FederalIncomeTax, mary.SocialSecurityWages, mary.SocialSecurityTax, mary.MedicareWages, mary.MedicareTax, mary.StateWages, mary.StateTax));
        Assert.False(w2s.Single(w => w.EmployeeId == George).HasGeorgia);
        var w3 = YearForms.W3(2026, w2s);
        Assert.Equal((2, 2_500m, 180m), (w3.Forms, w3.Wages, w3.FederalIncomeTax));
        Assert.Equal((1, 2_000m, 60m), (YearForms.G1003(2026, w2s).Forms, YearForms.G1003(2026, w2s).Wages, YearForms.G1003(2026, w2s).Withheld));

        // The W-3 agrees with 941s made from the same paychecks, and says where it doesn't.
        var quarters = Enumerable.Range(1, 4).Select(q => Form941.Build(2026, q, checks, 0m, DepositSchedule.Monthly, null)).ToList();
        Assert.Empty(YearForms.Reconcile(w3, quarters));
        Assert.Single(YearForms.Reconcile(w3 with { Wages = 1m }, quarters));
    }

    [Fact]
    public void The_years_forms_are_due_January_31_or_the_next_business_day()
    {
        Assert.Equal(D(2027, 2, 1), YearForms.W2Due(2026, HolidayCalendar.DistrictOfColumbia)); // January 31, 2027 is a Sunday
        Assert.Equal(D(2027, 2, 1), YearForms.Form940Due(2026));
        Assert.Equal(D(2028, 1, 31), YearForms.W2Due(2027, HolidayCalendar.Georgia));
    }

    [Fact]
    public void A_yearly_filing_is_for_quarter_0()
    {
        var now = DateTimeOffset.UnixEpoch;
        Assert.True(PayrollFiling.IsAnnual(PayrollForm.FormW2));
        Assert.False(PayrollFiling.IsAnnual(PayrollForm.GeorgiaG7));
        Assert.Equal("payrollfiling.quarter", Assert.Throws<DomainException>(() => PayrollFiling.Create(2026, 4, PayrollForm.Form940, D(2027, 1, 20), false, 1m, null, "pat", now)).Code);
        Assert.Equal("payrollfiling.quarter", Assert.Throws<DomainException>(() => PayrollFiling.Create(2026, 0, PayrollForm.Form941, D(2027, 1, 20), false, 1m, null, "pat", now)).Code);
        Assert.Equal(0, PayrollFiling.Create(2026, 0, PayrollForm.GeorgiaG1003, D(2027, 1, 20), false, 1m, null, "pat", now).Quarter);
    }

    // The W-2 file.

    private static readonly Efw2Employer Employer = new("12-3456789", "Peachtree Test Bakery LLC", new Efw2Address("12 Peach St", "Atlanta", "GA", "30303-1234"),
        "ab12cd34", "Pat Rivera", "(404) 555-0100", "Pat@Bakery.example", 'N', "1234567AB");

    private static Efw2Employee Person(string ssn, string first, string last, W2Form w2) =>
        new(ssn, first, last, new Efw2Address("1 Oak St, Apt 2", "Decatur", "GA", "30030"), w2);

    private static string Field(string record, int start, int end) => record.Substring(start - 1, end - start + 1);

    [Fact]
    public void The_W2_file_has_a_512_character_record_for_each_part_in_order()
    {
        var w1 = new W2Form(Mary, 2026, 52_000m, 4_100.25m, 52_000m, 3_224m, 52_000m, 754m, 52_000m, 2_100.50m);
        var w2 = new W2Form(George, 2026, 10_000.01m, 0m, 10_000.01m, 620m, 10_000.01m, 145m, 0m, 0m);
        var file = Efw2.Build(2026, Employer, [Person("123-45-6789", "José", "O'Brien-Smith", w1), Person("123456788", "George", "Jones", w2)]);
        var records = file.Split("\r\n");
        Assert.Equal("", records[^1]); // every record ends with CR LF
        records = records[..^1];
        Assert.Equal(["RA", "RE", "RW", "RS", "RW", "RT", "RF"], records.Select(r => r[..2]));
        Assert.All(records, r => Assert.Equal(512, r.Length));
        Assert.All(file, c => Assert.True(c is '\r' or '\n' or (>= ' ' and <= '~'), $"'{c}'"));

        var (ra, re, rw, rs, rt, rf) = (records[0], records[1], records[2], records[3], records[5], records[6]);
        // RA: EIN, BSO user ID, software code 98, company and submitter, contact, email as typed, preparer L.
        Assert.Equal("123456789", Field(ra, 3, 11));
        Assert.Equal("AB12CD34", Field(ra, 12, 19));
        Assert.Equal("0", Field(ra, 29, 29));
        Assert.Equal("98", Field(ra, 36, 37));
        Assert.Equal("PEACHTREE TEST BAKERY LLC", Field(ra, 38, 94).TrimEnd());
        Assert.Equal("12 PEACH ST", Field(ra, 117, 138).TrimEnd());
        Assert.Equal("ATLANTA", Field(ra, 139, 160).TrimEnd());
        Assert.Equal(("GA", "30303", "1234"), (Field(ra, 161, 162), Field(ra, 163, 167), Field(ra, 168, 171)));
        Assert.Equal("PEACHTREE TEST BAKERY LLC", Field(ra, 217, 273).TrimEnd());
        Assert.Equal("12 PEACH ST", Field(ra, 296, 317).TrimEnd());
        Assert.Equal("PAT RIVERA", Field(ra, 396, 422).TrimEnd());
        Assert.Equal("4045550100", Field(ra, 423, 437).TrimEnd());
        Assert.Equal("Pat@Bakery.example", Field(ra, 446, 485).TrimEnd());
        Assert.Equal("L", Field(ra, 500, 500));
        Assert.Equal(new string(' ', 12), Field(ra, 501, 512));

        // RE: year, EIN, not terminating, employer, kind N, employment code R, contact.
        Assert.Equal("2026", Field(re, 3, 6));
        Assert.Equal(" ", Field(re, 7, 7));
        Assert.Equal("123456789", Field(re, 8, 16));
        Assert.Equal("0", Field(re, 26, 26));
        Assert.Equal("PEACHTREE TEST BAKERY LLC", Field(re, 40, 96).TrimEnd());
        Assert.Equal("12 PEACH ST", Field(re, 119, 140).TrimEnd());
        Assert.Equal(("GA", "30303"), (Field(re, 163, 164), Field(re, 165, 169)));
        Assert.Equal("N", Field(re, 174, 174));
        Assert.Equal(("R", " ", "0"), (Field(re, 219, 219), Field(re, 220, 220), Field(re, 221, 221)));
        Assert.Equal("PAT RIVERA", Field(re, 222, 248).TrimEnd());
        Assert.Equal("4045550100", Field(re, 249, 263).TrimEnd());
        Assert.Equal("Pat@Bakery.example", Field(re, 279, 318).TrimEnd());
        Assert.Equal(new string(' ', 184), Field(re, 329, 512));

        // RW: SSN, name as on the card (accents taken off), address, the money in cents, the indicators.
        Assert.Equal("123456789", Field(rw, 3, 11));
        Assert.Equal("JOSE", Field(rw, 12, 26).TrimEnd());
        Assert.Equal("O'BRIEN-SMITH", Field(rw, 42, 61).TrimEnd());
        Assert.Equal("1 OAK ST, APT 2", Field(rw, 88, 109).TrimEnd());
        Assert.Equal(("DECATUR", "GA", "30030", "    "), (Field(rw, 110, 131).TrimEnd(), Field(rw, 132, 133), Field(rw, 134, 138), Field(rw, 139, 142)));
        Assert.Equal("00005200000", Field(rw, 188, 198));
        Assert.Equal("00000410025", Field(rw, 199, 209));
        Assert.Equal("00005200000", Field(rw, 210, 220));
        Assert.Equal("00000322400", Field(rw, 221, 231));
        Assert.Equal("00005200000", Field(rw, 232, 242));
        Assert.Equal("00000075400", Field(rw, 243, 253));
        Assert.Equal("00000000000", Field(rw, 254, 264));
        Assert.Equal(new string(' ', 11), Field(rw, 265, 275));
        Assert.Equal("00000000000", Field(rw, 276, 286));
        Assert.Equal(new string(' ', 11), Field(rw, 342, 352));
        Assert.Equal(new string(' ', 11), Field(rw, 397, 407));
        Assert.Equal("00000000000", Field(rw, 474, 484));
        Assert.Equal((" ", "0", " ", "0", "0"), (Field(rw, 485, 485), Field(rw, 486, 486), Field(rw, 487, 487), Field(rw, 488, 488), Field(rw, 489, 489)));
        Assert.Equal(new string(' ', 23), Field(rw, 490, 512));
        Assert.Equal("00001000001", Field(records[4], 188, 198));

        // RS: Georgia's code, the employee, Georgia wages and tax, the period's end, withholding number, employer and EIN.
        Assert.Equal(("13", "     "), (Field(rs, 3, 4), Field(rs, 5, 9)));
        Assert.Equal("123456789", Field(rs, 10, 18));
        Assert.Equal("JOSE", Field(rs, 19, 33).TrimEnd());
        Assert.Equal("O'BRIEN-SMITH", Field(rs, 49, 68).TrimEnd());
        Assert.Equal("1 OAK ST, APT 2", Field(rs, 95, 116).TrimEnd());
        Assert.Equal("13", Field(rs, 274, 275));
        Assert.Equal("00005200000", Field(rs, 276, 286));
        Assert.Equal("00000210050", Field(rs, 287, 297));
        Assert.Equal("12/31/2026", Field(rs, 298, 307));
        Assert.Equal("1234567AB", Field(rs, 331, 339));
        Assert.Equal("PEACHTREE TEST BAKERY LLC", Field(rs, 340, 396).TrimEnd());
        Assert.Equal("123456789", Field(rs, 397, 405));
        Assert.Equal("00000000000", Field(rs, 411, 421));
        Assert.Equal(new string(' ', 91), Field(rs, 422, 512));

        // RT: the count and totals; RF: the count.
        Assert.Equal("0000002", Field(rt, 3, 9));
        Assert.Equal("000000006200001", Field(rt, 10, 24));
        Assert.Equal("000000000410025", Field(rt, 25, 39));
        Assert.Equal("000000000384400", Field(rt, 55, 69));
        Assert.Equal("000000000089900", Field(rt, 85, 99));
        Assert.Equal(new string(' ', 15), Field(rt, 115, 129));
        Assert.Equal("000000000000000", Field(rt, 130, 144));
        Assert.Equal(new string(' ', 15), Field(rt, 220, 234));
        Assert.Equal("000000000000000", Field(rt, 400, 414));
        Assert.Equal(new string(' ', 98), Field(rt, 415, 512));
        Assert.Equal(("RF", "     ", "000000002"), (Field(rf, 1, 2), Field(rf, 3, 7), Field(rf, 8, 16)));
    }

    [Fact]
    public void The_W2_file_leaves_out_Georgia_without_a_withholding_number_and_refuses_bad_amounts()
    {
        var w = new W2Form(Mary, 2026, 100m, 0m, 100m, 6.2m, 100m, 1.45m, 100m, 1m);
        var file = Efw2.Build(2026, Employer with { GeorgiaWithholdingId = null }, [Person("123456789", "Mary", "Smith", w)]);
        Assert.DoesNotContain("\r\nRS", file, StringComparison.Ordinal);
        Assert.Equal("efw2.negative", Assert.Throws<DomainException>(() => Efw2.Build(2026, Employer, [Person("123456789", "Mary", "Smith", w with { Wages = -1m })])).Code);
        Assert.Equal("efw2.empty", Assert.Throws<DomainException>(() => Efw2.Build(2026, Employer, [])).Code);
        Assert.Equal("1234567AB", Efw2.GeorgiaWithholdingId("1234567-ab"));
        Assert.Null(Efw2.GeorgiaWithholdingId("12345678A"));
    }
}
