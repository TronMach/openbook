using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Banking;
using OpenBook.Application.Companies;
using OpenBook.Application.Forms;
using OpenBook.Application.Purchases;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Banking;
using OpenBook.Domain.Common;
using OpenBook.Domain.Companies;
using OpenBook.Domain.Purchases;
using UglyToad.PdfPig;

namespace OpenBook.Integration.Tests;

/// <summary>January's 1099s for 2026: the IRS's own Copy B for each vendor, and the file for its IRIS portal.</summary>
public sealed class January1099Tests : IAsyncLifetime
{
    private static readonly DateOnly Mar1 = new(2026, 3, 1);

    private readonly LedgerDatabase _db = new();
    private Account _checking = null!;
    private Account _contractors = null!;
    private Vendor _dana = null!;
    private Vendor _landlord = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _checking = await _db.CreateAccount("Checking", AccountType.Bank, "1000");
        _contractors = await _db.CreateAccount("Contractors", AccountType.Expense, "6000");
        _dana = await Vendor(new VendorDetails("Dana Ruiz", Email: "dana@ruiz.test", Address: "1 Main St\nSuite 4\nSpringfield, IL 62701", Track1099: true, TaxId: "123-45-6789"));
        _landlord = await Vendor(new VendorDetails("Oak Street Partners", Address: "9 Oak St\nDover, DE 19901", Track1099: true, TaxId: "12-3456789", Form1099Box: Form1099Box.MiscRents));
        await Pay(_dana, 5_000m);
        await Pay(_landlord, 24_000m);
        await Company("5 Elm Rd\nDover, DE 19901", "98-7654321", "302-555-0100");
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> In<TService, T>(Func<TService, Task<T>> work) where TService : notnull => _db.InScope(sp => work(sp.GetRequiredService<TService>()));

    private Task<Vendor> Vendor(VendorDetails details) => In<VendorService, Vendor>(s => s.CreateAsync(details));

    private Task<BankTransaction> Pay(Vendor vendor, decimal amount) => In<BankingService, BankTransaction>(s => s.RecordAsync(new RecordBankTransactionCommand(
        BankTransactionKind.Spend, _checking.Id, Mar1, [new BankSplit(_contractors.Id, amount)], VendorId: vendor.Id)));

    private async Task Company(string? address, string? taxId, string? phone)
    {
        var c = await In<CompanySettingsService, Company>(s => s.GetAsync());
        await In<CompanySettingsService, Company>(s => s.UpdateAsync(new UpdateCompanySettingsCommand(
            c.Name, c.BusinessType, "Studio LLC", null, phone, address, c.FiscalYearStartMonth, false, c.DefaultReportBasis, TaxId: taxId)));
    }

    private Task<ExportText> File(string form, string? template = null, bool withoutTaxIds = false, int year = 2026) =>
        In<Filing1099Service, ExportText>(s => s.IrisFileAsync(year, form, template: template, withoutTaxIds: withoutTaxIds));

    private Task<DomainException> Refused(string form, string? template = null) => Assert.ThrowsAsync<DomainException>(() => File(form, template));

    [Fact]
    public async Task Each_vendor_gets_the_IRSs_own_Copy_B_with_its_instructions_and_only_four_digits()
    {
        using var copies = PdfDocument.Open((await In<Filing1099Service, RenderedForm>(s => s.CopiesAsync(2026))).Pdf);
        Assert.Equal(4, copies.NumberOfPages);
        Dictionary<string, string> Boxes(int page, string blank) => IrsFormText.Read(copies.GetPage(page), blank, 4);
        string Words(int page) => string.Join(' ', copies.GetPage(page).GetWords().Select(w => w.Text));

        Assert.Contains("1099-NEC", Words(1), StringComparison.Ordinal);
        Assert.Contains("Copy B", Words(1), StringComparison.Ordinal);
        var nec = Boxes(1, "f1099nec-2026-12.pdf");
        IEnumerable<string> Shown(params int[] boxes) => boxes.Select(n => nec[$"f2_{n}[0]"]);
        Assert.Equal(["2026", "Studio LLC", "5 Elm Rd", "Dover", "302-555-0100", "DE", "US", "19901", "98-7654321"],
            Shown(1, 2, 3, 5, 6, 7, 8, 9, 10));
        Assert.Equal(["XXX-XX-6789", "Dana Ruiz", "1 Main St, Suite 4", "Springfield", "IL", "US", "62701", "5,000.00"],
            Shown(11, 12, 13, 15, 16, 17, 18, 20));
        Assert.False(nec.ContainsKey("f2_26[0]")); // nothing withheld
        Assert.DoesNotContain("123-45", Words(1), StringComparison.Ordinal);
        Assert.Contains("Instructions for Recipient", Words(2), StringComparison.Ordinal);

        Assert.Contains("1099-MISC", Words(3), StringComparison.Ordinal);
        var misc = Boxes(3, "f1099msc-2026-12.pdf");
        Assert.Equal(("XX-XXX6789", "Oak Street Partners", "24,000.00"), (misc["f2_11[0]"], misc["f2_12[0]"], misc["f2_20[0]"]));
    }

    [Fact]
    public async Task Copies_on_the_IRSs_form_need_the_payers_number()
    {
        await Company("5 Elm Rd\nDover, DE 19901", "", null);
        Assert.Equal("filing1099.no_payer_tax_id", (await Assert.ThrowsAsync<DomainException>(() => In<Filing1099Service, RenderedForm>(s => s.CopiesAsync(2026)))).Code);
    }

    [Fact]
    public async Task A_year_without_the_IRSs_columns_needs_the_portals_template_and_gets_it_back_filled()
    {
        Assert.Equal("iris.template_needed", (await Refused(IrisFile.Nec)).Code);
        var file = await File(IrisFile.Nec, Fuzz.Seeds.IrisTemplate.Replace("Recipient Business or Entity Name Line 1", "Recipient First Name,Recipient Last Name (Surname),Recipient Address Line 2,Payer Phone Type,Payer Phone", StringComparison.Ordinal));
        Assert.Equal("1099-NEC 2026 for IRIS.csv", file.FileName);
        var row = file.Text.Split("\r\n")[^2];
        Assert.StartsWith("1099-NEC,2026,EIN,98-7654321,B,Studio LLC,US,5 Elm Rd,Dover,DE,19901,SSN,123-45-6789,I,Dana,Ruiz,Suite 4,D,3025550100,US,1 Main St,", row, StringComparison.Ordinal);
        Assert.Contains(",5000.00,", row, StringComparison.Ordinal);

        // It held full numbers, so the log says who made it, and never what was in it.
        var audit = await _db.InDb(db => db.AuditRecords.AsNoTracking().SingleAsync(a => a.EntityType == "filing_1099" && a.Action == AuditAction.Exported));
        Assert.DoesNotContain("6789", audit.After, StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_is_missing_is_named_before_any_file_is_made()
    {
        var bad = await Vendor(new VendorDetails("No Address", Track1099: true, TaxId: "22-2222222"));
        await Pay(bad, 3_000m);
        await Company(null, "", null);

        var review = await In<Filing1099Service, IrisReview>(s => s.IrisReviewAsync(2026));
        Assert.True(review.Blocked);
        Assert.Equal(["There's no employer ID.", "There's no address."], review.PayerProblems);
        Assert.Equal(["There's no address."], review.Rows.Single(r => r.Due.Vendor.Id == bad.Id).Problems);
        Assert.Equal("iris.not_ready", (await Refused(IrisFile.Nec, Fuzz.Seeds.IrisTemplate)).Code);
    }

    [Fact]
    public async Task A_vendor_with_no_tax_id_goes_in_only_when_the_business_says_so()
    {
        await Pay(_dana, 1m);
        var none = await Vendor(new VendorDetails("Nora None", Address: "2 Main St\nDover, DE 19901", Track1099: true));
        await In<BankingService, BankTransaction>(s => s.RecordAsync(new RecordBankTransactionCommand(BankTransactionKind.Spend, _checking.Id, new DateOnly(2025, 5, 1), [new BankSplit(_contractors.Id, 900m)], VendorId: none.Id)));

        Assert.Equal("iris.no_tax_id", (await Assert.ThrowsAsync<DomainException>(() => File(IrisFile.Nec, year: 2025))).Code);
        var file = await File(IrisFile.Nec, withoutTaxIds: true, year: 2025); // OpenBook has 2025's columns, so no template.
        var cells = file.Text.Split("\r\n")[1].Split(',');
        Assert.Equal(("", "", "B", "Nora None", "900.00"), (cells[19], cells[20], cells[21], cells[22], cells[37]));
        Assert.Equal("filing1099.none_due", (await Assert.ThrowsAsync<DomainException>(() => File(IrisFile.Misc, year: 2025))).Code);
    }
}

/// <summary>The page behind "File for the IRS", through the browser.</summary>
public sealed class Iris1099PageTests(EmptyCompanyApp app) : IClassFixture<EmptyCompanyApp>
{
    [Fact]
    public async Task The_page_fills_an_uploaded_template_and_says_what_stops_it()
    {
        var (dana, year) = (Guid.Empty, 2026);
        using (var scope = app.App.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var accounts = sp.GetRequiredService<OpenBook.Application.Accounts.AccountService>();
            var bank = await accounts.CreateAsync(new OpenBook.Application.Accounts.CreateAccountCommand("Test checking", AccountType.Bank));
            var cost = await accounts.CreateAsync(new OpenBook.Application.Accounts.CreateAccountCommand("Test contractors", AccountType.Expense));
            var vendor = await sp.GetRequiredService<VendorService>().CreateAsync(new VendorDetails("Dana Designs", Track1099: true, TaxId: "12-3456789"));
            dana = vendor.Id;
            await sp.GetRequiredService<BankingService>().RecordAsync(new RecordBankTransactionCommand(BankTransactionKind.Spend, bank.Id, new DateOnly(year, 3, 1), [new BankSplit(cost.Id, 5_000m)], VendorId: vendor.Id));
        }

        var page = await app.Browser.GetStringAsync($"/reports/1099/file?year={year}");
        Assert.Contains("There's no employer ID.", WebUtility.HtmlDecode(page), StringComparison.Ordinal);
        Assert.DoesNotContain("Make the 1099-NEC file", page, StringComparison.Ordinal);
        Assert.DoesNotContain("12-3456789", page, StringComparison.Ordinal);

        using (var scope = app.App.Services.CreateScope())
        {
            var settings = scope.ServiceProvider.GetRequiredService<CompanySettingsService>();
            var c = await settings.GetAsync();
            await settings.UpdateAsync(new UpdateCompanySettingsCommand(c.Name, c.BusinessType, null, null, null, "5 Elm Rd\nDover, DE 19901", c.FiscalYearStartMonth, false, c.DefaultReportBasis, TaxId: "98-7654321"));
            var vendors = scope.ServiceProvider.GetRequiredService<VendorService>();
            await vendors.UpdateAsync(dana, new VendorDetails("Dana Designs", Address: "1 Main St\nDover, DE 19901", Track1099: true));
        }

        page = await app.Browser.GetStringAsync($"/reports/1099/file?year={year}");
        Assert.Contains("Make the 1099-NEC file", page, StringComparison.Ordinal);
        Assert.DoesNotContain("1099-MISC file", page, StringComparison.Ordinal);

        var answer = await Post(page, year, Fuzz.Seeds.IrisTemplate);
        Assert.Equal((HttpStatusCode.OK, "text/csv"), (answer.StatusCode, answer.Content.Headers.ContentType?.MediaType));
        Assert.Contains("12-3456789,B,Dana Designs,US,1 Main St,Dover,DE,19901,N,5000.00,N,", await answer.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var refused = await Post(page, year, "name,amount\r\n");
        Assert.Contains("Form%20Type", refused.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.StartsWith($"/reports/1099/file?year={year}", refused.Headers.Location!.ToString(), StringComparison.Ordinal);
    }

    private async Task<HttpResponseMessage> Post(string page, int year, string template)
    {
        using var form = new MultipartFormDataContent
        {
            { new StringContent(WebUtility.HtmlDecode(PageSmokeTests.Token().Match(page).Groups[1].Value)), "__RequestVerificationToken" },
            { new StringContent(year.ToString(System.Globalization.CultureInfo.InvariantCulture)), "year" },
            { new StringContent(IrisFile.Nec), "form" },
            { new ByteArrayContent(Encoding.UTF8.GetBytes(template)), "template", "1099-NEC.csv" },
        };
        return await app.Browser.PostAsync("/accountant/1099/iris", form);
    }
}
