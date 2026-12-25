using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Forms;
using OpenBook.Application.Payroll;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Payroll;
using UglyToad.PdfPig.AcroForms;
using UglyToad.PdfPig.AcroForms.Fields;

namespace OpenBook.Integration.Tests;

/// <summary>
/// Payroll's year end (L10 P4b): the year's W-2s, W-3, Form 940 and G-1003 worked out from approved paychecks and FUTA
/// payments, the IRS's Form 940 and the employees' W-2 copies filled in, the W-2 file (EFW2 with Georgia's records) and the
/// G-1003 upload line, yearly filing notes and the returns due, and W-2s emailed only to employees who agreed.
/// </summary>
public sealed class PayrollYearTests : IAsyncLifetime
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
        await Quarters(q => q.SetFilingDetailsAsync(DepositSchedule.Monthly, GeorgiaPayer.Monthly, "1234567-AB", "123456-01"));
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> Payroll<T>(Func<PayrollService, Task<T>> work) => _db.InScope(sp => work(sp.GetRequiredService<PayrollService>()));

    private Task<T> Quarters<T>(Func<PayrollQuarterService, Task<T>> work) => _db.InScope(sp => work(sp.GetRequiredService<PayrollQuarterService>()));

    private Task<T> Years<T>(Func<PayrollYearService, Task<T>> work) => _db.InScope(sp => work(sp.GetRequiredService<PayrollYearService>()));

    private Task<Employee> Hire(string first, decimal rate, string? ssn, string? email = null) =>
        Payroll(s => s.CreateEmployeeAsync(
            new EmployeeDetails(first, "Baker", "1 Oak St\nAtlanta, GA 30303", new DateOnly(2025, 6, 2), null, PayType.Hourly, rate, PayFrequency.Weekly,
                DefaultHours: 40m, BirthDate: new DateOnly(1990, 1, 1), Email: email),
            ssn,
            new W4Details(null, W4Version.From2020, FederalFilingStatus.SingleOrSeparate, false, 0m, 0m, 0m, 0m, 0, false),
            new G4Details(null, GeorgiaFilingStatus.SingleFiler, 0, 0, 0m, false)));

    private async Task<Paycheck> Pay(Employee employee, DateOnly payDate, decimal hours = 40m)
    {
        var draft = await Payroll(s => s.CreateDraftAsync(new PaycheckDraft(employee.Id, payDate.AddDays(-6), payDate, payDate, hours)));
        return await Payroll(s => s.ApproveAsync(draft.Id, _checking.Id, null));
    }

    private static DateOnly D(int month, int day) => new(2026, month, day);

    /// <summary>Two employees paid once a quarter, one of them a lot, so FUTA reaches its base.</summary>
    private async Task<(Employee Dana, Employee Lee, List<Paycheck> Checks)> AYearOfPay()
    {
        var dana = await Hire("Dana", 60m, "123-45-6789", "dana@staff.test");
        var lee = await Hire("Lee", 18.5m, "123-45-6788");
        var checks = new List<Paycheck>();
        foreach (var day in new[] { D(3, 6), D(6, 5), D(9, 4), D(12, 4) })
        {
            checks.Add(await Pay(dana, day));
            checks.Add(await Pay(lee, day, 30m));
        }

        return (dana, lee, checks);
    }

    [Fact]
    public async Task The_year_adds_up_its_W2s_W3_940_and_G1003_from_the_paychecks()
    {
        var (dana, _, checks) = await AYearOfPay();
        await Quarters(q => q.RecordPaymentAsync(new RecordPayrollPayment(PayrollAgency.Irs940, D(1, 1), D(3, 31), D(4, 30), 30m, _checking.Id)));
        var report = await Years(y => y.YearAsync(2026));

        Assert.Equal(8, report.Paychecks);
        var danas = checks.Where(c => c.EmployeeId == dana.Id).ToList();
        var w2 = report.W2s.Single(w => w.EmployeeId == dana.Id);
        Assert.Equal(danas.Sum(c => c.FederalIncomeWages), w2.Wages);
        Assert.Equal(danas.Sum(c => c.Amount(PayLineKind.FederalIncomeTax)), w2.FederalIncomeTax);
        Assert.Equal(danas.Sum(c => c.Amount(PayLineKind.SocialSecurity)), w2.SocialSecurityTax);
        Assert.Equal(danas.Sum(c => c.Amount(PayLineKind.Medicare) + c.Amount(PayLineKind.AdditionalMedicare)), w2.MedicareTax);
        Assert.Equal(danas.Sum(c => c.GeorgiaIncomeWages), w2.StateWages);
        Assert.Equal(danas.Sum(c => c.Amount(PayLineKind.GeorgiaIncomeTax)), w2.StateTax);

        Assert.Equal((2, checks.Sum(c => c.FederalIncomeWages)), (report.W3.Forms, report.W3.Wages));
        Assert.Equal((2, checks.Sum(c => c.Amount(PayLineKind.GeorgiaIncomeTax))), (report.Georgia.Forms, report.Georgia.Withheld));

        // Dana's $2,400 a week reaches FUTA's $7,000 in the second quarter.
        var f = report.Federal;
        Assert.Equal(checks.Sum(c => c.Gross), f.TotalPayments);
        Assert.Equal(checks.Sum(c => c.FutaWages), f.TaxableWages);
        Assert.Equal(7_000m + checks.Where(c => c.EmployeeId != dana.Id).Sum(c => c.FutaWages), f.TaxableWages);
        Assert.Equal(decimal.Round(f.TaxableWages * 0.006m, 2), f.Tax);
        Assert.Equal(30m, f.Deposits);
        Assert.Equal(f.Tax - 30m, f.BalanceDue);
        Assert.Equal("GA", f.State);

        // The details the W-2 file needs aren't in yet; the W-3 agrees with the 941s.
        Assert.Contains(report.FileProblems, p => p.Contains("Business Services Online", StringComparison.Ordinal));
        Assert.DoesNotContain(report.Warnings, w => w.StartsWith("Box ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Georgia_wages_paid_before_its_first_rate_are_in_box_16_and_the_G1003()
    {
        // Paychecks approved before the wages were recorded without a rate hold 0 Georgia wages, and stay as they are.
        var dana = await Hire("Dana", 60m, "123-45-6789");
        var early = await Pay(dana, D(3, 6));
        Assert.Equal((2_400m, 2_400m), (early.FederalIncomeWages, early.GeorgiaIncomeWages));
        await _db.InDb(db => db.Database.ExecuteSqlAsync($"UPDATE \"Paychecks\" SET \"GeorgiaIncomeWagesMinor\" = 0"));
        await Pay(dana, D(6, 5));

        // Someone in North Carolina, and someone whose whole pay went to the cafeteria plan.
        var nora = await Payroll(s => s.CreateEmployeeAsync(new EmployeeDetails("Nora", "Baker", "1 Oak St\nAsheville, NC 28801", new DateOnly(2025, 6, 2), null, PayType.Hourly, 30m,
            PayFrequency.Weekly, WorkState: "NC"), "123-45-6787", null, null));
        await Pay(nora, D(3, 6));
        var lee = await Hire("Lee", 18.5m, "123-45-6788");
        await _db.InScope(sp => sp.GetRequiredService<PayrollBenefitService>().SaveAsync(lee.Id, null,
            new EmployeeBenefitCommand(PayLineKind.HealthPremium, BenefitMethod.Amount, 740m, null, "Plan", null, null)));
        await Pay(lee, D(3, 6));

        var year = await Years(y => y.YearAsync(2026));
        W2Form Of(Employee e) => year.W2s.Single(w => w.EmployeeId == e.Id);
        Assert.Equal((4_800m, 4_800m), (Of(dana).Wages, Of(dana).StateWages));
        Assert.Equal((0m, 0m, false), (Of(lee).Wages, Of(lee).StateWages, Of(lee).HasGeorgia));
        Assert.Equal((0m, 1_200m), (Of(nora).StateWages, Assert.Single(Of(nora).States).Wages));
        Assert.Equal((1, year.W2s.Sum(w => w.StateWages)), (year.Georgia.Forms, year.Georgia.Wages));
        Assert.Equal(0m, await _db.InDb(async db => (await db.Paychecks.SingleAsync(p => p.Id == early.Id)).GeorgiaIncomeWages));
    }

    [Fact]
    public async Task The_W2_file_holds_every_employee_with_Georgias_records_and_its_download_is_recorded()
    {
        var (_, lee, checks) = await AYearOfPay();
        Assert.Equal("efw2.incomplete", (await Assert.ThrowsAsync<DomainException>(() => Years(y => y.W2FileAsync(2026)))).Code);
        await Years(y => y.SetW2DetailsAsync("Pat Rivera", "404-555-0100", "pat@bakery.test", "ab12cd34", 'N'));
        Assert.Equal("payroll.bso_user", (await Assert.ThrowsAsync<DomainException>(() => Years(y => y.SetW2DetailsAsync("Pat", "4045550100", "pat@bakery.test", "short", 'N')))).Code);

        var (name, content) = await Years(y => y.W2FileAsync(2026));
        Assert.Equal("W2 2026.txt", name);
        var records = Encoding.ASCII.GetString(content).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(["RA", "RE", "RW", "RS", "RW", "RS", "RT", "RF"], records.Select(r => r[..2]));
        Assert.All(records, r => Assert.Equal(512, r.Length));
        Assert.Equal("AB12CD34", records[0].Substring(11, 8));
        var lees = checks.Where(c => c.EmployeeId == lee.Id).ToList();
        var leeRecord = records.Single(r => r.StartsWith("RW123456788", StringComparison.Ordinal));
        Assert.Equal(((long)(lees.Sum(c => c.FederalIncomeWages) * 100m)).ToString("00000000000", System.Globalization.CultureInfo.InvariantCulture), leeRecord.Substring(187, 11));
        Assert.Equal("1234567AB", records[3].Substring(330, 9));
        Assert.Equal("000000002", records[7].Substring(7, 9));
        Assert.True(await _db.InDb(db => db.AuditRecords.AnyAsync(a => a.Action == AuditAction.Exported && a.EntityType == PayrollQuarterService.FilingEntity && a.After!.Contains("W-2 file"))));

        // An employee without a Social Security number stops the file.
        await Pay(await Hire("Robin", 20m, null), D(12, 11));
        Assert.Contains("Robin Baker's Social Security number", (await Assert.ThrowsAsync<DomainException>(() => Years(y => y.W2FileAsync(2026)))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_W2_file_is_refused_while_a_Social_Security_number_cant_be_read()
    {
        await AYearOfPay();
        await Years(y => y.SetW2DetailsAsync("Pat Rivera", "404-555-0100", "pat@bakery.test", "ab12cd34", 'N'));

        // The books restored on a new computer without the keys folder.
        await _db.InDb(db => db.Database.ExecuteSqlRawAsync("""UPDATE "Employees" SET "ProtectedSsn" = 'under other keys' WHERE "FirstName" = 'Lee'"""));

        Assert.Contains("Lee Baker's Social Security number, which can't be read", Assert.Single((await Years(y => y.YearAsync(2026))).FileProblems), StringComparison.Ordinal);
        var refused = new List<DomainException> { await Assert.ThrowsAsync<DomainException>(() => Years(y => y.W2FileAsync(2026))) };
        foreach (var state in new[] { "NC", "SC", "AL" })
            refused.Add(await Assert.ThrowsAsync<DomainException>(() => Years(y => y.StateW2FileAsync(2026, state))));
        Assert.All(refused, ex => Assert.Contains("Lee Baker's Social Security number, which can't be read", ex.Message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_G1003_upload_line_has_every_field_Georgia_asks_for()
    {
        var (_, _, checks) = await AYearOfPay();
        var (name, content) = await Years(y => y.G1003FileAsync(2026));
        Assert.Equal("G-1003 2026.csv", name);
        var wages = checks.Sum(c => c.GeorgiaIncomeWages);
        var tax = checks.Sum(c => c.Amount(PayLineKind.GeorgiaIncomeTax));
        Assert.Equal($"2026-12-31,0,0,0,123456789,1234567AB,2027-01-31,2026,0,2,{wages:0.00},{tax:0.00}\r\n", Encoding.ASCII.GetString(content));
    }

    [Fact]
    public async Task The_IRS_Form_940_comes_back_filled_in()
    {
        var (_, _, _) = await AYearOfPay();
        var report = await Years(y => y.YearAsync(2026));
        var (name, pdf) = await Years(y => y.Form940PdfAsync(2026));
        Assert.Equal("Form 940 2026.pdf", name);
        using var document = UglyToad.PdfPig.PdfDocument.Open(pdf);
        Assert.Equal(3, document.NumberOfPages);
        Assert.True(document.TryGetForm(out var form));
        var fields = Flatten(form.Fields).ToDictionary(x => x.Name, x => x.Field);
        string? Text(string field) => fields.TryGetValue("topmostSubform[0]." + field, out var f) && f is AcroTextField t ? t.Value : null;
        Assert.Equal("12", Text("Page1[0].EntityArea[0].f1_1[0]"));
        Assert.Equal("3456789", Text("Page1[0].EntityArea[0].f1_2[0]"));
        Assert.Equal("Peachtree Test Bakery LLC", Text("Page1[0].EntityArea[0].f1_3[0]"));
        Assert.Equal("Peachtree Test Bakery", Text("Page1[0].EntityArea[0].f1_4[0]"));
        Assert.Equal("12 Peach St", Text("Page1[0].EntityArea[0].f1_5[0]"));
        Assert.Equal(("G", "A"), (Text("Page1[0].f1_12[0]"), Text("Page1[0].f1_13[0]")));
        var f = report.Federal;
        Assert.Equal(Dollars(f.TotalPayments), Text("Page1[0].f1_14[0]"));
        Assert.Equal(Cents(f.TotalPayments), Text("Page1[0].f1_15[0]"));
        Assert.Equal(Dollars(f.OverWageBase), Text("Page1[0].f1_18[0]"));
        Assert.Equal(Dollars(f.TaxableWages), Text("Page1[0].f1_22[0]"));
        Assert.Equal(Dollars(f.Tax), Text("Page1[0].f1_24[0]"));
        Assert.Equal(Cents(f.Tax), Text("Page1[0].f1_25[0]"));
        Assert.Equal(Dollars(f.Tax), Text("Page1[0].f1_32[0]"));
        Assert.Equal(Dollars(f.BalanceDue), Text("Page1[0].f1_36[0]"));
        Assert.Null(Text("Page1[0].f1_16[0]")); // nothing exempt: line 4 blank
        Assert.Null(Text("Page1[0].f1_26[0]")); // line 9 left to the filer
        Assert.Equal("Peachtree Test Bakery LLC", Text("Page2[0].f2_1[0]"));
        Assert.Equal(f.HasPart5, Text("Page2[0].f2_12[0]") is not null);
        // The voucher, with a balance due.
        Assert.Equal(Dollars(f.BalanceDue), Text("Page3[0].f3_3[0]"));
        Assert.Equal("Atlanta, GA 30303", Text("Page3[0].f3_7[0]"));
    }

    [Fact]
    public async Task The_employees_W2_copies_are_filled_two_to_a_sheet_with_the_SSN_shortened()
    {
        var (dana, lee, _) = await AYearOfPay();
        var report = await Years(y => y.YearAsync(2026));

        var (allName, all) = await Years(y => y.W2CopiesAsync(2026));
        Assert.Equal("W-2 copies 2026.pdf", allName);
        using (var document = UglyToad.PdfPig.PdfDocument.Open(all))
        {
            Assert.Equal(6, document.NumberOfPages); // B, C and 2, each with its back
            // Drawn into the page: a copy put together from several sheets has no form, so Chrome and Edge show no fields.
            Assert.Empty(document.GetPage(1).GetAnnotations());
            var values = IrsFormText.Read(document.GetPage(1), "fw2-2026.pdf", 4);
            // Sorted by name: Dana on top, Lee below.
            Assert.Equal("XXX-XX-6789", values["f2_01[0]"]);
            Assert.Equal("XXX-XX-6788", values["f2_45[0]"]);
            Assert.Equal("12-3456789", values["f2_02[0]"]);
            Assert.Equal("Peachtree Test Bakery LLC\n12 Peach St\nAtlanta, GA 30303", values["f2_03[0]"]);
            Assert.Equal(("Dana", "Baker"), (values["f2_05[0]"], values["f2_06[0]"]));
            Assert.Equal("1 Oak St\nAtlanta, GA 30303", values["f2_08[0]"]);
            var w = report.W2s.Single(x => x.EmployeeId == dana.Id);
            Assert.Equal(w.Wages.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), values["f2_09[0]"]);
            Assert.Equal(w.MedicareTax.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), values["f2_14[0]"]);
            Assert.Equal(("GA", "1234567AB"), (values["f2_31[0]"], values["f2_32[0]"]));
            Assert.Equal(w.StateTax.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), values["f2_37[0]"]);
            Assert.Equal("Lee", values["f2_49[0]"]);
            Assert.DoesNotContain(values.Values, v => v.Contains("123-45-6789", StringComparison.Ordinal) || v.Contains("123456789", StringComparison.Ordinal));
        }

        var (oneName, one) = await Years(y => y.W2CopiesAsync(2026, lee.Id));
        Assert.Equal("W-2 2026 Lee Baker.pdf", oneName);
        using var single = UglyToad.PdfPig.PdfDocument.Open(one);
        Assert.Equal(6, single.NumberOfPages);
        var lees = IrsFormText.Read(single.GetPage(3), "fw2-2026.pdf", 6);
        Assert.Equal("Lee", lees["f2_05[0]"]);
        Assert.False(lees.ContainsKey("f2_49[0]"));
    }

    [Fact]
    public async Task Yearly_returns_are_due_once_the_year_is_over_and_marked_filed_on_the_years_page()
    {
        await AYearOfPay();
        var early = await Assert.ThrowsAsync<DomainException>(() => Years(y => y.MarkFiledAsync(2026, PayrollForm.Form940, D(12, 20), false, null)));
        Assert.Equal("payrollfiling.not_ended", early.Code);
        Assert.DoesNotContain(await Quarters(q => q.ReturnsDueAsync(D(12, 20))), r => r.Quarter == 0);
        Assert.Equal("payrollfiling.quarter", (await Assert.ThrowsAsync<DomainException>(() => Quarters(q => q.MarkFiledAsync(2026, 4, PayrollForm.Form940, D(12, 20), false, null)))).Code);

        _db.Clock.UtcNow = new DateTimeOffset(2027, 1, 20, 15, 0, 0, TimeSpan.Zero);
        var today = new DateOnly(2027, 1, 20);
        var due = await Quarters(q => q.ReturnsDueAsync(today));
        Assert.Contains(due, r => r is { Form: PayrollForm.FormW2, Quarter: 0 } && r.Due == new DateOnly(2027, 2, 1) && r.Page == "/payroll/years/2026");
        Assert.Contains(due, r => r is { Form: PayrollForm.Form940, Quarter: 0 });
        Assert.Contains(due, r => r is { Form: PayrollForm.GeorgiaG1003, Quarter: 0 });

        var report = await Years(y => y.YearAsync(2026));
        var filing = await Years(y => y.MarkFiledAsync(2026, PayrollForm.Form940, today, false, "940-OK"));
        Assert.Equal((0, report.Federal.Tax), (filing.Quarter, filing.AmountReported));
        Assert.Equal("payrollfiling.exists", (await Assert.ThrowsAsync<DomainException>(() => Years(y => y.MarkFiledAsync(2026, PayrollForm.Form940, today, false, null)))).Code);
        Assert.DoesNotContain(await Quarters(q => q.ReturnsDueAsync(today)), r => r.Form == PayrollForm.Form940);
        var year = (await Years(y => y.YearsAsync(today))).Single();
        Assert.Equal((2026, true, true), (year.Year, year.Ended, year.Filed(PayrollForm.Form940) is not null));
        // A yearly note doesn't add a quarter to the quarterly list.
        Assert.DoesNotContain(await Quarters(q => q.QuartersAsync(today)), q => q.Quarter == 0);
    }

    [Fact]
    public async Task The_January_page_counts_the_W2s_and_lists_the_years_returns()
    {
        await AYearOfPay();
        Task<Application.Reporting.JanuaryFiling> January(bool withPayroll) =>
            _db.InScope(sp => sp.GetRequiredService<Application.Reporting.JanuaryService>().ForAsync(2026, new DateOnly(2027, 1, 5), withPayroll, withSalesTax: false));
        var w2s = (await Years(y => y.YearAsync(2026))).W2s.Count;

        var filing = await January(withPayroll: true);
        Assert.Equal((w2s, w2s, true), (filing.W2, filing.Forms, filing.PaperAllowed));
        Assert.Contains(filing.Dates, d => d.What == "Employees' copies of their W-2s" && d.Due == new DateOnly(2027, 2, 1));
        Assert.Contains(filing.Dates, d => d is { What: "Form 940", Page: "/payroll/years/2026" });

        var without = await January(withPayroll: false);
        Assert.Null(without.W2);
        Assert.Empty(without.Dates);
        Assert.Empty(without.Missing);
    }

    [Fact]
    public async Task W2s_are_emailed_only_to_employees_who_agreed()
    {
        var (dana, _, _) = await AYearOfPay();
        await _db.InScope(sp => sp.GetRequiredService<EmailService>().SaveSettingsAsync(new EmailSettingsCommand(
            Domain.Companies.EmailDelivery.Smtp, "smtp.test", 587, Domain.Companies.SmtpSecurity.Auto, "books", "s3cret", false, "books@company.test", "Company", null)));
        Assert.Equal("formw2.year_not_over", (await Assert.ThrowsAsync<DomainException>(() => Years(y => y.EmailW2sAsync(2026)))).Code);

        _db.Clock.UtcNow = new DateTimeOffset(2027, 1, 20, 15, 0, 0, TimeSpan.Zero);
        var nobody = await Years(y => y.EmailW2sAsync(2026));
        Assert.Equal((0, 2), (nobody.Sent, nobody.OnPaper.Count));
        Assert.Empty(_db.Mail.Sent);

        await Years(y => y.SetW2ConsentAsync(dana.Id, new DateOnly(2026, 11, 2)));
        Assert.Single((await Years(y => y.YearAsync(2026))).ElectronicCopies);
        var run = await Years(y => y.EmailW2sAsync(2026));
        Assert.Equal(1, run.Sent);
        Assert.Equal(["Lee Baker"], run.OnPaper);
        var sent = Assert.Single(_db.Mail.Sent);
        Assert.Equal("dana@staff.test", sent.Message.To);
        Assert.Contains("2026 W-2", sent.Message.Subject, StringComparison.Ordinal);
        Assert.Equal(("W-2 2026 Dana Baker.pdf", "application/pdf"), (Assert.Single(sent.Message.Attachments).FileName, sent.Message.Attachments[0].ContentType));
        Assert.True(await _db.InDb(db => db.AuditRecords.AnyAsync(a => a.Action == AuditAction.Emailed && a.EntityId == dana.Id)));

        // Taking the consent back puts them on paper again.
        await Years(y => y.SetW2ConsentAsync(dana.Id, null));
        Assert.Empty((await Years(y => y.YearAsync(2026))).ElectronicCopies);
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
}
