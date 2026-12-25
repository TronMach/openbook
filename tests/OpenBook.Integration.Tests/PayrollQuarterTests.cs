using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Ledger;
using OpenBook.Application.Payroll;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Payroll;
using UglyToad.PdfPig.AcroForms;
using UglyToad.PdfPig.AcroForms.Fields;

namespace OpenBook.Integration.Tests;

/// <summary>
/// Payroll's quarters (L10 P4a): what's owed to each agency and when, payments recorded against it (posted, voided,
/// made outside OpenBook), each quarter's 941, G-7 and DOL-4 worked out from approved paychecks, the IRS's Form 941 filled
/// in, the DOL-4 wage file, filing notes closing the quarter's paychecks, and new hire reports.
/// </summary>
public sealed class PayrollQuarterTests : IAsyncLifetime
{
    private readonly LedgerDatabase _db = new();
    private Account _checking = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _checking = await _db.CreateAccount("Checking", AccountType.Bank, "1000");
        await _db.InScope(sp => sp.GetRequiredService<PayrollService>().SetOnAsync(true));
        await _db.InDb(async db =>
        {
            var company = await db.Companies.SingleAsync();
            company.UpdateDetails("Peachtree Test Bakery", company.BusinessType, "Peachtree Test Bakery LLC", null, "404-555-0100", "12 Peach St\nAtlanta, GA 30303");
            company.SetTaxId("12-3456789");
            await db.SaveChangesAsync();
            return 0;
        });
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> Payroll<T>(Func<PayrollService, Task<T>> work) => _db.InScope(sp => work(sp.GetRequiredService<PayrollService>()));

    private Task<T> Quarters<T>(Func<PayrollQuarterService, Task<T>> work) => _db.InScope(sp => work(sp.GetRequiredService<PayrollQuarterService>()));

    private Task<Employee> Hire(string first, decimal rate, string ssn, DateOnly? hired = null, DateOnly? born = null) =>
        Payroll(s => s.CreateEmployeeAsync(
            new EmployeeDetails(first, "Baker", "1 Oak St\nAtlanta, GA 30303", hired ?? new DateOnly(2025, 6, 2), null, PayType.Hourly, rate, PayFrequency.Weekly,
                DefaultHours: 40m, BirthDate: born ?? new DateOnly(1990, 1, 1)),
            ssn,
            new W4Details(null, W4Version.From2020, FederalFilingStatus.SingleOrSeparate, false, 0m, 0m, 0m, 0m, 0, false),
            new G4Details(null, GeorgiaFilingStatus.SingleFiler, 0, 0, 0m, false)));

    private async Task<Paycheck> Pay(Employee employee, DateOnly payDate, decimal hours = 40m)
    {
        var draft = await Payroll(s => s.CreateDraftAsync(new PaycheckDraft(employee.Id, payDate.AddDays(-6), payDate, payDate, hours)));
        return await Payroll(s => s.ApproveAsync(draft.Id, _checking.Id, null));
    }

    private static DateOnly D(int month, int day) => new(2026, month, day);

    [Fact]
    public async Task Each_month_of_941_taxes_is_due_by_the_15th_and_a_payment_settles_it()
    {
        var dana = await Hire("Dana", 25m, "123-45-6789");
        var january = new List<Paycheck>();
        foreach (var day in new[] { 9, 16, 23, 30 })
            january.Add(await Pay(dana, D(1, day)));
        await Pay(dana, D(2, 6));

        var liabilities = await Quarters(q => q.LiabilitiesAsync());
        var federal = liabilities.Agencies.Single(a => a.Agency == PayrollAgency.Irs941);
        var owedJanuary = january.Sum(p => p.Amount(PayLineKind.FederalIncomeTax) + p.Amount(PayLineKind.SocialSecurity) + p.Amount(PayLineKind.Medicare)
            + p.Amount(PayLineKind.EmployerSocialSecurity) + p.Amount(PayLineKind.EmployerMedicare));
        Assert.Equal([(D(2, 17), owedJanuary)], federal.Deposits.Take(1).Select(d => (d.Deposit.Due, d.Deposit.Amount))); // February 16 is Washington's Birthday
        Assert.Equal(D(3, 16), federal.Deposits[1].Deposit.Due); // March 15 is a Sunday

        await Quarters(q => q.RecordPaymentAsync(new RecordPayrollPayment(PayrollAgency.Irs941, D(1, 9), D(1, 30), D(2, 10), owedJanuary, _checking.Id, Reference: "EFT-1")));
        liabilities = await Quarters(q => q.LiabilitiesAsync());
        federal = liabilities.Agencies.Single(a => a.Agency == PayrollAgency.Irs941);
        Assert.True(federal.Deposits[0].IsPaid);
        Assert.False(federal.Deposits[1].IsPaid);

        // The payment cleared January's two payables exactly.
        var settings = await Payroll(s => s.GetSettingsAsync());
        var february = (await Payroll(s => s.ListPaychecksAsync())).Single(p => p.Paycheck.PayDate == D(2, 6)).Paycheck;
        Assert.Equal(february.Amount(PayLineKind.FederalIncomeTax), await Owed(settings.FederalWithholdingAccountId!.Value));
        var fica = february.Amount(PayLineKind.SocialSecurity) + february.Amount(PayLineKind.Medicare) + february.Amount(PayLineKind.EmployerSocialSecurity) + february.Amount(PayLineKind.EmployerMedicare);
        Assert.InRange(await Owed(settings.FicaAccountId!.Value) - fica, -0.01m, 0.01m);
        await AssertBooksAgree();

        // Voiding the payment puts January's taxes back to owing.
        var payment = liabilities.Payments.Single();
        await Quarters(q => q.VoidPaymentAsync(payment.Id, "Bounced"));
        Assert.False((await Quarters(q => q.LiabilitiesAsync())).Agencies.Single(a => a.Agency == PayrollAgency.Irs941).Deposits[0].IsPaid);
        await AssertBooksAgree();
    }

    [Fact]
    public async Task FUTA_carried_over_several_quarters_is_paid_in_one_payment_for_all_of_them()
    {
        // Two employees' FUTA is at most $84 a year, so it's carried to January 31 (a Sunday in 2027).
        await Pay(await Hire("Dana", 25m, "123-45-6789"), D(1, 9));
        await Pay(await Hire("Lee", 18.5m, "123-45-6788"), D(5, 8));
        var due = Assert.Single((await Quarters(q => q.LiabilitiesAsync())).Agencies.Single(a => a.Agency == PayrollAgency.Irs940).Deposits);
        Assert.Equal((D(1, 9), D(6, 30), new DateOnly(2027, 2, 1)), (due.Deposit.PeriodStart, due.Deposit.PeriodEnd, due.Deposit.Due));

        // What the row's Record payment fills in.
        await Quarters(q => q.RecordPaymentAsync(new RecordPayrollPayment(PayrollAgency.Irs940, due.Deposit.PeriodStart, due.Deposit.PeriodEnd, D(7, 1), due.Owed, _checking.Id)));
        var futa = (await Quarters(q => q.LiabilitiesAsync())).Agencies.Single(a => a.Agency == PayrollAgency.Irs940);
        Assert.Equal((0m, 0m), (futa.Owed, futa.Unapplied));
        Assert.Equal(due.Deposit.Amount, (await _db.InScope(sp => sp.GetRequiredService<PayrollYearService>().YearAsync(2026))).Federal.Deposits);

        // Still one year at a time, and the other taxes one quarter.
        var ex = await Assert.ThrowsAsync<DomainException>(() => Quarters(q => q.RecordPaymentAsync(
            new RecordPayrollPayment(PayrollAgency.Irs940, new DateOnly(2025, 12, 1), D(1, 31), D(7, 1), 1m, _checking.Id))));
        Assert.Equal("payrollpayment.period_years", ex.Code);
        ex = await Assert.ThrowsAsync<DomainException>(() => Quarters(q => q.RecordPaymentAsync(
            new RecordPayrollPayment(PayrollAgency.Irs941, D(3, 1), D(4, 30), D(7, 1), 1m, _checking.Id))));
        Assert.Equal("payrollpayment.period_quarters", ex.Code);
        await AssertBooksAgree();
    }

    [Fact]
    public async Task Taxes_deposited_for_a_voided_paycheck_count_toward_the_quarters_next_deposit()
    {
        var dana = await Hire("Dana", 25m, "123-45-6789");
        var january = await Pay(dana, D(1, 30));
        async Task<AgencyLiabilities> Federal() => (await Quarters(q => q.LiabilitiesAsync())).Agencies.Single(a => a.Agency == PayrollAgency.Irs941);
        var deposited = (await Federal()).Owed;
        await Quarters(q => q.RecordPaymentAsync(new RecordPayrollPayment(PayrollAgency.Irs941, D(1, 30), D(1, 30), D(2, 10), deposited, _checking.Id)));
        await Payroll(s => s.VoidAsync(january.Id, "Never cashed"));
        Assert.Equal((0m, deposited), ((await Federal()).Owed, (await Federal()).Unapplied));

        // February owes more: only the difference is still to pay, and that settles it.
        await Pay(dana, D(2, 27), 60m);
        var next = await Federal();
        var february = Assert.Single(next.Deposits);
        Assert.Equal((deposited, 0m), (february.Paid, next.Unapplied));
        Assert.Equal(february.Deposit.Amount - deposited, february.Owed);
        await Quarters(q => q.RecordPaymentAsync(new RecordPayrollPayment(PayrollAgency.Irs941, D(2, 27), D(2, 27), D(3, 10), february.Owed, _checking.Id)));
        next = await Federal();
        Assert.Equal((0m, 0m), (next.Owed, next.Unapplied));
        var settings = await Payroll(s => s.GetSettingsAsync());
        Assert.Equal(0m, await Owed(settings.FederalWithholdingAccountId!.Value) + await Owed(settings.FicaAccountId!.Value));

        // Another quarter's taxes aren't paid from it: the 941 says whether an overpayment carries over.
        var march = await Pay(dana, D(3, 27));
        await Quarters(q => q.RecordPaymentAsync(new RecordPayrollPayment(PayrollAgency.Irs941, D(3, 27), D(3, 27), D(4, 10), 50m, _checking.Id)));
        await Payroll(s => s.VoidAsync(march.Id, "Never cashed"));
        await Pay(dana, D(4, 10));
        next = await Federal();
        Assert.Equal(50m, next.Unapplied);
        Assert.Equal(0m, next.Deposits.Single(d => d.Deposit.PeriodStart == D(4, 10)).Paid);
        await AssertBooksAgree();
    }

    [Fact]
    public async Task The_quarter_works_out_the_941_G7_and_DOL4_from_its_paychecks()
    {
        var dana = await Hire("Dana", 25m, "123-45-6789");
        var lee = await Hire("Lee", 18.5m, "123-45-6788");
        var checks = new List<Paycheck>();
        for (var d = D(1, 2); d <= D(3, 27); d = d.AddDays(7))
        {
            checks.Add(await Pay(dana, d));
            checks.Add(await Pay(lee, d, 30m));
        }

        await Quarters(q => q.RecordPaymentAsync(new RecordPayrollPayment(PayrollAgency.Irs941, D(1, 2), D(1, 30), D(2, 10), 1_000m, _checking.Id)));
        // A deposit made by a previous service counts on line 13 too.
        await Quarters(q => q.RecordPaymentAsync(new RecordPayrollPayment(PayrollAgency.Irs941, D(1, 2), D(1, 2), D(1, 5), 50m, null, Outside: true)));
        await Quarters(q => q.RecordPaymentAsync(new RecordPayrollPayment(PayrollAgency.GeorgiaRevenue, D(1, 2), D(1, 30), D(2, 10), 200m, _checking.Id)));

        var report = await Quarters(q => q.QuarterAsync(2026, 1));
        var f = report.Federal;
        Assert.Equal(26, report.Paychecks);
        Assert.Equal(2, f.Employees);
        Assert.Equal(checks.Sum(p => p.Gross), f.Wages);
        Assert.Equal(checks.Sum(p => p.Amount(PayLineKind.FederalIncomeTax)), f.FederalIncomeTax);
        Assert.Equal(decimal.Round(f.Wages * 0.124m, 2), f.SocialSecurityTax);
        Assert.InRange(Math.Abs(f.FractionsOfCents), 0m, 0.50m);
        var liability = checks.Sum(p => p.Amount(PayLineKind.FederalIncomeTax) + p.Amount(PayLineKind.SocialSecurity) + p.Amount(PayLineKind.Medicare)
            + p.Amount(PayLineKind.EmployerSocialSecurity) + p.Amount(PayLineKind.EmployerMedicare));
        Assert.InRange(f.TotalTaxes - liability, -0.50m, 0.50m);
        Assert.Equal(1_050m, f.Deposits);
        Assert.Equal(Form941Schedule.Monthly, f.Schedule);
        Assert.Equal(f.TotalTaxes, f.MonthLiability.Sum());

        Assert.Equal(checks.Sum(p => p.Amount(PayLineKind.GeorgiaIncomeTax)), report.Georgia.TotalWithheld);
        Assert.Equal([200m, 0m, 0m], report.Georgia.Paid);
        Assert.Equal(2, report.Unemployment.Rows.Count);
        Assert.Equal(checks.Sum(p => p.Gross), report.Unemployment.Gross);
        Assert.Equal(checks.Sum(p => p.GeorgiaSutaWages), report.Unemployment.Taxable);
        Assert.Equal([2, 2, 2], report.Unemployment.Workers);
        Assert.Equal(new PayrollEmployer("Peachtree Test Bakery LLC", "Peachtree Test Bakery", "123456789", "12 Peach St", "Atlanta", "GA", "30303", "404-555-0100"), report.Employer);
    }

    [Fact]
    public async Task Georgias_assessment_is_on_the_last_DOL4_of_2026_and_not_on_2027s()
    {
        var dana = await Hire("Dana", 25m, "123-45-6789");
        await Pay(dana, D(12, 31));
        var january = await Pay(dana, new DateOnly(2027, 1, 1));
        Assert.Equal((27m, 0m), (january.Amount(PayLineKind.GeorgiaSuta), january.Amount(PayLineKind.GeorgiaSutaAssessment)));
        Assert.Contains("No Georgia unemployment rate for 2027", january.Warnings, StringComparison.Ordinal);

        var last = await Quarters(q => q.QuarterAsync(2026, 4));
        Assert.Equal((26.40m, 0.60m, 27m), (last.Unemployment.Contributions, last.Unemployment.Assessment, last.Unemployment.OnPaychecks));
        Assert.DoesNotContain(last.Warnings, w => w.Contains("unemployment rate", StringComparison.Ordinal));
        var first = await Quarters(q => q.QuarterAsync(2027, 1));
        Assert.Equal((27m, 0m, 27m), (first.Unemployment.Contributions, first.Unemployment.Assessment, first.Unemployment.OnPaychecks));
        Assert.Contains(first.Warnings, w => w.Contains("Georgia Department of Labor", StringComparison.Ordinal));

        // A rate typed for 2026 stays what it is in 2027, with the warning.
        await Payroll(s => s.SetSutaAsync(2.64m, 2026));
        var next = await Payroll(s => s.CreateDraftAsync(new PaycheckDraft(dana.Id, new DateOnly(2027, 1, 2), new DateOnly(2027, 1, 8), new DateOnly(2027, 1, 8), 40m)));
        Assert.Equal(26.40m, next.Amount(PayLineKind.GeorgiaSuta));
        Assert.Contains("is for 2026, not 2027", next.Warnings, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Typing_the_new_years_unemployment_rate_leaves_last_years_reports_at_their_own()
    {
        await Payroll(s => s.SetSutaAsync(2.7m, 2026));
        await Payroll(s => s.SetStateAsync("NC", 1.2m, 2026, null, "12345678", false, (StatePayer.Monthly, "600123456")));
        var dana = await Hire("Dana", 60m, "123-45-6789");
        var nora = await Payroll(s => s.CreateEmployeeAsync(new EmployeeDetails("Nora", "Baker", "1 Oak St\nAsheville, NC 28801", new DateOnly(2025, 6, 2), null, PayType.Hourly, 60m,
            PayFrequency.Weekly, WorkState: "NC"), "123-45-6788", null, null));
        await Pay(dana, D(12, 4));
        await Pay(nora, D(12, 4));
        async Task<(decimal, decimal, IReadOnlyList<string>)> Q4()
        {
            var r = await Quarters(q => q.QuarterAsync(2026, 4));
            return (r.Unemployment.Total, r.States!.Single().Total, r.Warnings);
        }

        Assert.Equal((66.24m, 28.80m), ((await Q4()).Item1, (await Q4()).Item2)); // $2,400 at 2.7% + 0.06%, and at 1.2%.
        await Payroll(s => s.SetSutaAsync(4m, 2027));
        await Payroll(s => s.SetStateAsync("NC", 2.4m, 2027, null, "12345678", false, (StatePayer.Monthly, "600123456")));
        var (georgia, carolina, warnings) = await Q4();
        Assert.Equal((66.24m, 28.80m), (georgia, carolina));
        Assert.Contains(warnings, w => w.Contains("is for 2027, so the DOL-4 keeps the 2.7%", StringComparison.Ordinal));
        Assert.Contains(warnings, w => w.Contains("North Carolina", StringComparison.Ordinal) && w.Contains("keeps the 1.2%", StringComparison.Ordinal));

        // A paycheck whose Georgia unemployment was typed over: no one rate, so the report is what the paychecks took.
        var typed = await Payroll(s => s.CreateDraftAsync(new PaycheckDraft(dana.Id, D(12, 5), D(12, 11), D(12, 11), 40m,
            Typed: new Dictionary<PayLineKind, decimal> { [PayLineKind.GeorgiaSuta] = 70m })));
        Assert.Contains("is for 2027, and this paycheck is paid in 2026", typed.Warnings, StringComparison.Ordinal);
        await Payroll(s => s.ApproveAsync(typed.Id, _checking.Id, null));
        (georgia, _, warnings) = await Q4();
        Assert.Equal(66.24m + 70m + 1.44m, georgia);
        Assert.Contains(warnings, w => w.Contains("weren't all worked out at one rate", StringComparison.Ordinal));
    }

    [Fact]
    public async Task After_a_100000_day_the_later_quarters_941_is_a_semiweekly_depositors()
    {
        // Pub 15, section 11: semiweekly from the next day, for the rest of that year and all of the next.
        var dana = await Hire("Dana", 60m, "123-45-6789");
        async Task Bonus(DateOnly day, decimal bonus)
        {
            var draft = await Payroll(s => s.CreateDraftAsync(new PaycheckDraft(dana.Id, day.AddDays(-6), day, day, 40m, Bonus: bonus)));
            await Payroll(s => s.ApproveAsync(draft.Id, _checking.Id, null));
        }

        await Bonus(D(2, 6), 500_000m);
        await Bonus(D(5, 8), 20_000m);
        await Pay(dana, D(8, 7));
        await Bonus(new DateOnly(2027, 2, 5), 20_000m);
        Assert.Equal(Form941Schedule.Semiweekly, (await Quarters(q => q.QuarterAsync(2026, 2))).Federal.Schedule);
        Assert.Equal(Form941Schedule.UnderLimit, (await Quarters(q => q.QuarterAsync(2026, 3))).Federal.Schedule);
        Assert.Equal(Form941Schedule.Semiweekly, (await Quarters(q => q.QuarterAsync(2027, 1))).Federal.Schedule);
    }

    [Fact]
    public async Task Workers_are_counted_by_the_pay_period_even_when_its_paid_in_the_next_quarter()
    {
        // Form 941 line 1: the pay period including March 12. Paid monthly, on the 1st of the next month.
        var dana = await Hire("Dana", 25m, "123-45-6789");
        await Payroll(s => s.UpdateEmployeeAsync(dana.Id, new EmployeeDetails("Dana", "Baker", "1 Oak St\nAtlanta, GA 30303", new DateOnly(2025, 6, 2), null, PayType.Salary, 60_000m, PayFrequency.Monthly),
            null, null, null));
        for (var month = 1; month <= 4; month++)
        {
            var start = D(month, 1);
            var draft = await Payroll(s => s.CreateDraftAsync(new PaycheckDraft(dana.Id, start, start.AddMonths(1).AddDays(-1), start.AddMonths(1))));
            await Payroll(s => s.ApproveAsync(draft.Id, _checking.Id, null));
        }

        var first = await Quarters(q => q.QuarterAsync(2026, 1));
        Assert.Equal((2, 1, 10_000m), (first.Paychecks, first.Federal.Employees, first.Federal.Wages));
        Assert.Equal([1, 1, 1], first.Unemployment.Workers);
        Assert.Equal([1, 0, 0], (await Quarters(q => q.QuarterAsync(2026, 2))).Unemployment.Workers);
    }

    [Fact]
    public async Task The_IRS_Form_941_comes_back_filled_in()
    {
        var dana = await Hire("Dana", 25m, "123-45-6789");
        for (var d = D(4, 3); d <= D(6, 26); d = d.AddDays(7))
            await Pay(dana, d);
        var report = await Quarters(q => q.QuarterAsync(2026, 2));
        var (name, pdf) = await Quarters(q => q.Form941PdfAsync(2026, 2));
        Assert.Equal("Form 941 2026 Q2.pdf", name);

        using var document = UglyToad.PdfPig.PdfDocument.Open(pdf);
        Assert.Equal(3, document.NumberOfPages);
        Assert.True(document.TryGetForm(out var form));
        var fields = Flatten(form.Fields).ToDictionary(x => x.Name, x => x.Field);
        string? Text(string field) => fields.TryGetValue("topmostSubform[0]." + field, out var f) && f is AcroTextField t ? t.Value : null;
        Assert.Equal("12", Text("Page1[0].Header[0].EntityArea[0].f1_1[0]"));
        Assert.Equal("3456789", Text("Page1[0].Header[0].EntityArea[0].f1_2[0]"));
        Assert.Equal("Peachtree Test Bakery LLC", Text("Page1[0].Header[0].EntityArea[0].f1_3[0]"));
        Assert.Equal("Atlanta", Text("Page1[0].Header[0].EntityArea[0].f1_6[0]"));
        Assert.Equal("30303", Text("Page1[0].Header[0].EntityArea[0].f1_8[0]"));
        Assert.Equal("1", Text("Page1[0].f1_12[0]"));
        Assert.Equal(Dollars(report.Federal.Wages), Text("Page1[0].f1_13[0]"));
        Assert.Equal(Cents(report.Federal.Wages), Text("Page1[0].f1_14[0]"));
        Assert.Equal(Dollars(report.Federal.TotalTaxes), Text("Page1[0].f1_49[0]"));
        Assert.Equal(Cents(report.Federal.TotalTaxes), Text("Page1[0].f1_50[0]"));
        Assert.Equal(Dollars(report.Federal.MonthLiability[0]), Text("Page2[0].f2_1[0]"));
        Assert.Equal(Dollars(report.Federal.TotalTaxes), Text("Page2[0].f2_7[0]"));
        Assert.True(fields["topmostSubform[0].Page1[0].Header[0].ReportForQuarter[0].c1_1[1]"] is AcroCheckboxField { IsChecked: true });
        Assert.True(fields["topmostSubform[0].Page1[0].Header[0].ReportForQuarter[0].c1_1[0]"] is AcroCheckboxField { IsChecked: false });
        Assert.True(fields["topmostSubform[0].Page2[0].c2_1[1]"] is AcroCheckboxField { IsChecked: true });
        // Zero lines stay blank.
        Assert.Null(Text("Page1[0].f1_41[0]"));

        // A semiweekly depositor's 941 has Schedule B behind it.
        await Quarters(q => q.SetFilingDetailsAsync(DepositSchedule.Semiweekly, GeorgiaPayer.Monthly, "1234567-AB", "123456-01"));
        var (_, withScheduleB) = await Quarters(q => q.Form941PdfAsync(2026, 2));
        using var semiweekly = UglyToad.PdfPig.PdfDocument.Open(withScheduleB);
        Assert.Equal(4, semiweekly.NumberOfPages);
    }

    [Fact]
    public async Task The_DOL4_wage_file_holds_each_employees_wages_and_its_download_is_recorded()
    {
        var dana = await Hire("Dana", 25m, "123-45-6789");
        var teen = await Hire("Sam-Lee", 12m, "123-45-6787", born: new DateOnly(2009, 3, 1));
        var danaChecks = new List<Paycheck> { await Pay(dana, D(1, 9)), await Pay(dana, D(1, 16)) };
        var teenCheck = await Pay(teen, D(1, 16), 20m);
        var (name, content) = await Quarters(q => q.Dol4FileAsync(2026, 1));
        Assert.Equal("DOL-4 wages 2026 Q1.csv", name);
        var lines = Encoding.ASCII.GetString(content).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(
            [$"123456789,Baker,Dana,,{danaChecks.Sum(p => p.Gross):0.00},N", $"123456787,Baker,SamLee,,{teenCheck.Gross:0.00},Y"],
            lines.OrderBy(l => l, StringComparer.Ordinal).ToArray().Reverse());
        Assert.True(await _db.InDb(db => db.AuditRecords.AnyAsync(a => a.Action == AuditAction.Exported && a.EntityType == PayrollQuarterService.FilingEntity)));
    }

    [Fact]
    public async Task A_941_marked_filed_closes_its_quarter_until_the_note_is_removed()
    {
        var dana = await Hire("Dana", 25m, "123-45-6789");
        var paycheck = await Pay(dana, D(1, 9));
        var early = await Assert.ThrowsAsync<DomainException>(() => Quarters(q => q.MarkFiledAsync(2026, 1, PayrollForm.Form941, D(1, 31), false, null)));
        Assert.Equal("payrollfiling.not_ended", early.Code);

        _db.Clock.UtcNow = new DateTimeOffset(2026, 4, 20, 15, 0, 0, TimeSpan.Zero);
        Assert.Contains(await Quarters(q => q.ReturnsDueAsync(D(4, 20))), r => r.Form == PayrollForm.Form941 && r.Due == D(4, 30));
        var filing = await Quarters(q => q.MarkFiledAsync(2026, 1, PayrollForm.Form941, D(4, 20), false, "941-OK"));
        Assert.True(filing.AmountReported > 0m);
        Assert.DoesNotContain(await Quarters(q => q.ReturnsDueAsync(D(4, 20))), r => r.Form == PayrollForm.Form941);

        var closed = await Assert.ThrowsAsync<DomainException>(() => Payroll(s => s.VoidAsync(paycheck.Id, "Wrong hours")));
        Assert.Equal("paycheck.quarter_filed", closed.Code);
        var late = await Payroll(s => s.CreateDraftAsync(new PaycheckDraft(dana.Id, D(3, 21), D(3, 27), D(3, 27), 40m)));
        Assert.Equal("paycheck.quarter_filed", (await Assert.ThrowsAsync<DomainException>(() => Payroll(s => s.ApproveAsync(late.Id, _checking.Id, null)))).Code);
        // A draft can still be thrown away.
        await Payroll(s => s.VoidAsync(late.Id, null));

        await _db.InScope(sp => sp.GetRequiredService<PayrollQuarterService>().RemoveFilingAsync(filing.Id));
        Assert.Equal(PaycheckStatus.Voided, (await Payroll(s => s.VoidAsync(paycheck.Id, "Wrong hours"))).Status);
    }

    [Fact]
    public async Task A_quarter_a_previous_service_filed_doesnt_close_its_paychecks_from_before_OpenBook()
    {
        var dana = await Hire("Dana", 25m, "123-45-6789");
        await Quarters(q => q.MarkFiledAsync(2025, 4, PayrollForm.Form941, new DateOnly(2026, 1, 20), true, null, 4_321m));
        var draft = await Payroll(s => s.CreateDraftAsync(new PaycheckDraft(dana.Id, new DateOnly(2025, 12, 13), new DateOnly(2025, 12, 19), new DateOnly(2025, 12, 19), 40m,
            Typed: new Dictionary<PayLineKind, decimal> { [PayLineKind.FederalIncomeTax] = 80m }, IsHistory: true)));
        var history = await Payroll(s => s.ApproveAsync(draft.Id, null, null));
        Assert.Equal(PaycheckStatus.Approved, history.Status);
        // The quarter before (filed elsewhere) gives the $2,500 rule its figure.
        var q4 = (await Quarters(q => q.QuartersAsync(D(1, 31)))).Single(x => x.Year == 2025 && x.Quarter == 4);
        Assert.True(q4.Filed(PayrollForm.Form941)!.Outside);
        Assert.Empty((await Quarters(q => q.LiabilitiesAsync())).Agencies.SelectMany(a => a.Deposits));
    }

    [Fact]
    public async Task A_new_hire_is_listed_until_marked_reported()
    {
        var fresh = await Hire("Robin", 20m, "123-45-6786", hired: D(1, 26));
        var hires = await Quarters(q => q.NewHiresAsync(D(1, 31)));
        Assert.Equal((fresh.Id, D(2, 5)), (hires.Single().Id, hires.Single().NewHireDue));
        await Quarters(q => q.SetNewHireReportedAsync(fresh.Id, D(1, 30)));
        Assert.Empty(await Quarters(q => q.NewHiresAsync(D(1, 31))));
    }

    [Fact]
    public async Task Someone_hired_again_is_listed_as_a_new_hire_again()
    {
        var robin = await Hire("Robin", 20m, "123-45-6786", hired: D(1, 5));
        await Quarters(q => q.SetNewHireReportedAsync(robin.Id, D(1, 8)));
        Task<Employee> Save(DateOnly hired, DateOnly? left) => Payroll(s => s.UpdateEmployeeAsync(robin.Id,
            new EmployeeDetails("Robin", "Baker", null, hired, left, PayType.Hourly, 20m, PayFrequency.Weekly), null, null, null));

        // A hire date put right by a few days is the same hire.
        Assert.Equal(D(1, 8), (await Save(D(1, 12), null)).NewHireReportedOn);
        Assert.Equal(D(1, 8), (await Save(D(1, 12), D(3, 31))).NewHireReportedOn);
        // Back in July after more than 60 days away, they're reported again.
        Assert.Null((await Save(D(7, 1), null)).NewHireReportedOn);
        Assert.Equal((robin.Id, D(7, 11)), (await Quarters(q => q.NewHiresAsync(D(7, 2)))).Select(e => (e.Id, e.NewHireDue)).Single());
    }

    [Fact]
    public async Task A_states_payment_still_shows_once_its_only_paycheck_is_voided()
    {
        var sam = await Payroll(s => s.CreateEmployeeAsync(new EmployeeDetails("Sam", "Baker", "1 Oak St\nMobile, AL 36602", new DateOnly(2025, 6, 2), null, PayType.Hourly, 20m,
            PayFrequency.Weekly, WorkState: "AL"), null, null, null));
        var paycheck = await Pay(sam, D(1, 9));
        var owed = (await Quarters(q => q.LiabilitiesAsync())).Agencies.Single(a => a.Agency == PayrollAgency.UnemploymentAL).Owed;
        Assert.True(owed > 0m);
        await Quarters(q => q.RecordPaymentAsync(new RecordPayrollPayment(PayrollAgency.UnemploymentAL, D(1, 1), D(3, 31), D(4, 10), owed, _checking.Id)));
        await Payroll(s => s.VoidAsync(paycheck.Id, "Not cashed"));

        var left = (await Quarters(q => q.LiabilitiesAsync())).Agencies.Single(a => a.Agency == PayrollAgency.UnemploymentAL);
        Assert.Equal((0m, owed), (left.Owed, left.Unapplied));
    }

    [Fact]
    public async Task A_payable_that_still_holds_payroll_taxes_stays_active()
    {
        var paycheck = await Pay(await Hire("Lee", 25m, "123-45-6787"), D(1, 9));
        var fica = (await Payroll(s => s.GetSettingsAsync())).FicaAccountId!.Value;
        Task<Account> Deactivate() => _db.InScope(sp => sp.GetRequiredService<OpenBook.Application.Accounts.AccountService>().DeactivateAsync(fica));
        Assert.Equal("account.in_use", (await Assert.ThrowsAsync<DomainException>(Deactivate)).Code);

        // With nothing left in it, it can go.
        await Payroll(s => s.VoidAsync(paycheck.Id, "Not cashed"));
        Assert.False((await Deactivate()).IsActive);
    }

    private static string Dollars(decimal amount) => decimal.Truncate(amount).ToString("#,##0", System.Globalization.CultureInfo.InvariantCulture);

    private static string Cents(decimal amount) => ((int)((amount - decimal.Truncate(amount)) * 100m)).ToString("00", System.Globalization.CultureInfo.InvariantCulture);

    private static IEnumerable<(string Name, AcroFieldBase Field)> Flatten(IEnumerable<AcroFieldBase> fields, string prefix = "")
    {
        foreach (var field in fields)
        {
            var name = string.IsNullOrEmpty(field.Information.PartialName) ? prefix.TrimEnd('.') : prefix + field.Information.PartialName;
            if (field is AcroNonTerminalField parent)
            {
                foreach (var child in Flatten(parent.Children, name + "."))
                    yield return child;
            }
            else
            {
                yield return (name, field);
            }
        }
    }

    private Task<decimal> Owed(Guid accountId) => _db.InDb(async db => -(await db.JournalEntries.AsNoTracking().Include(e => e.Lines).ToListAsync()).SelectMany(e => e.Lines).Where(l => l.AccountId == accountId).Sum(l => l.Amount));

    private async Task AssertBooksAgree()
    {
        var check = await _db.InScope(sp => sp.GetRequiredService<BooksCheckService>().RunAsync());
        var documents = Assert.Single(check.Results, r => r.Key == "documents-entries");
        Assert.True(documents.Outcome == CheckOutcome.Ok, string.Join("; ", documents.Findings.Select(f => f.Text)));
        Assert.Empty(check.Results.Where(r => r.Outcome == CheckOutcome.Problem).Select(r => $"{r.Key}: {r.Summary}"));
    }
}
