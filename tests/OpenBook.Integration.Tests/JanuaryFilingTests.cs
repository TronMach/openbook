using System.Net;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Accounts;
using OpenBook.Application.Companies;
using OpenBook.Application.Purchases;
using OpenBook.Application.Reporting;
using OpenBook.Application.SalesTax;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Companies;
using OpenBook.Domain.Purchases;
using OpenBook.Domain.SalesTax;

namespace OpenBook.Integration.Tests;

/// <summary>The January page's facts: how many forms, whether paper is allowed, when each is due and what's missing.</summary>
public sealed class JanuaryFilingTests : IAsyncLifetime
{
    private static readonly DateOnly Jan5 = new(2027, 1, 5);

    private readonly LedgerDatabase _db = new();
    private Account _checking = null!;
    private Account _services = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _checking = await _db.CreateAccount("Checking", AccountType.Bank, "1000");
        _services = await _db.CreateAccount("Contractors", AccountType.Expense, "6000");
        await Company("5 Elm Rd\nDover, DE 19901", "98-7654321", "302-555-0100");
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> In<TService, T>(Func<TService, Task<T>> work) where TService : notnull =>
        _db.InScope(sp => work(sp.GetRequiredService<TService>()));

    private async Task Company(string? address, string? taxId, string? phone)
    {
        var c = await In<CompanySettingsService, Company>(s => s.GetAsync());
        await In<CompanySettingsService, Company>(s => s.UpdateAsync(new UpdateCompanySettingsCommand(
            c.Name, c.BusinessType, null, null, phone, address, c.FiscalYearStartMonth, false, c.DefaultReportBasis, TaxId: taxId ?? "")));
    }

    private async Task Pay(string name, Form1099Box box, string? taxId = "12-3456789", string? address = "1 Oak St\nDover, DE 19901")
    {
        var vendor = await In<VendorService, Vendor>(s => s.CreateAsync(new VendorDetails(name, Address: address, Track1099: true, TaxId: taxId, Form1099Box: box)));
        var bill = await In<BillService, Bill>(s => s.CreateAsync(new CreateBillCommand(vendor.Id, new DateOnly(2026, 6, 1), [new BillLineDraft(_services.Id, 2_500m)])));
        await In<BillPaymentService, IReadOnlyList<BillPayment>>(s => s.PayAsync(new PayBillsCommand(new DateOnly(2026, 6, 2), _checking.Id, [new ApplyToBill(bill.Id, 2_500m)])));
    }

    private Task<JanuaryFiling> January(DateOnly? today = null) => In<JanuaryService, JanuaryFiling>(s => s.ForAsync(2026, today ?? Jan5, withPayroll: false, withSalesTax: true));

    [Theory]
    [InlineData(2026, 10, 31, 2025)]
    [InlineData(2026, 12, 25, 2026)]
    [InlineData(2027, 1, 5, 2026)]
    public void The_year_shown_turns_in_November(int year, int month, int day, int shown) => Assert.Equal(shown, JanuaryService.YearFor(new DateOnly(year, month, day)));

    [Theory] // IRS, General Instructions for Certain Information Returns, section 5: January 31, February 28 and March 31, the next business day after a weekend.
    [InlineData(2026, "2027-02-01", "2027-03-01", "2027-03-31")]
    [InlineData(2027, "2028-01-31", "2028-02-28", "2028-03-31")]
    [InlineData(2028, "2029-01-31", "2029-02-28", "2029-04-02")]
    public void Due_dates_move_past_a_weekend(int year, string nec, string paper, string electronic) =>
        Assert.Equal((nec, paper, electronic), ($"{JanuaryService.Due1099(year):yyyy-MM-dd}", $"{JanuaryService.DueMisc(year, true):yyyy-MM-dd}", $"{JanuaryService.DueMisc(year, false):yyyy-MM-dd}"));

    [Fact]
    public async Task Nine_forms_may_go_on_paper_and_ten_may_not()
    {
        for (var i = 1; i <= 8; i++)
            await Pay($"Studio {i}", Form1099Box.NecNonemployeeCompensation);
        await Pay("Oak Street Partners", Form1099Box.MiscRents);

        var nine = await January();
        Assert.Equal((8, 1, 9, true), (nine.Nec, nine.Misc, nine.Forms, nine.PaperAllowed));
        Assert.Empty(nine.Missing);
        Assert.Equal([(new DateOnly(2027, 2, 1), "Vendors' copies of their 1099s"), (new DateOnly(2027, 2, 1), "1099-NEC to the IRS"), (new DateOnly(2027, 3, 1), "1099-MISC to the IRS, on paper")],
            nine.Dates.Select(d => (d.Due, d.What)));

        await Pay("Studio 9", Form1099Box.NecNonemployeeCompensation);
        var ten = await January();
        Assert.False(ten.PaperAllowed);
        Assert.Equal((new DateOnly(2027, 3, 31), "1099-MISC to the IRS"), ten.Dates.Select(d => (d.Due, d.What)).Last());
        Assert.All(ten.Dates, d => Assert.Null(d.FiledOn));

        await In<Filing1099Service, int>(s => s.MarkFiledAsync(2026, Jan5));
        Assert.Equal([null, Jan5, Jan5], (await January()).Dates.Select(d => d.FiledOn));
        // A vendor added since is still to file.
        await Pay("Studio 10", Form1099Box.NecNonemployeeCompensation);
        Assert.Equal([null, null, Jan5], (await January()).Dates.Select(d => d.FiledOn));
    }

    [Fact]
    public async Task What_a_form_needs_and_lacks_is_named_with_where_to_put_it_right()
    {
        await Company("5 Elm Rd", null, null);
        await Pay("Studio", Form1099Box.NecNonemployeeCompensation, taxId: null, address: null);

        var missing = (await January()).Missing;
        Assert.Contains(missing, m => m is { Who: "Your business", Page: "/settings/company" } && m.What.Contains("employer ID", StringComparison.Ordinal));
        Assert.Contains(missing, m => m.Who == "Your business" && m.What.Contains("phone", StringComparison.Ordinal));
        Assert.Contains(missing, m => m.Who == "Studio" && m.What.Contains("W-9", StringComparison.Ordinal) && m.Page.StartsWith("/vendors/", StringComparison.Ordinal));
        Assert.Contains(missing, m => m.Who == "Studio" && m.What.Contains("no address", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_sales_tax_return_still_to_file_is_on_the_list_already_in_December()
    {
        var agency = await In<SalesTaxService, TaxAgency>(s => s.CreateAgencyAsync(new TaxAgencyDetails("State Revenue", FilingFrequency.Monthly)));
        await _db.InScope(sp => sp.GetRequiredService<Application.Ledger.PostingEngine>().PostAsync(new Application.Ledger.PostJournalEntryCommand(new DateOnly(2026, 12, 10),
            [Domain.Ledger.JournalLineDraft.Dr(_checking.Id, 60m), Domain.Ledger.JournalLineDraft.Cr(agency.LiabilityAccountId, 60m)], "Tax collected")));

        foreach (var today in new[] { new DateOnly(2026, 12, 25), new DateOnly(2027, 2, 3) })
            Assert.Equal([(new DateOnly(2027, 1, 20), "Sales tax return to State Revenue")], (await January(today)).Dates.Select(d => (d.Due, d.What)));
        Assert.Empty((await In<JanuaryService, JanuaryFiling>(s => s.ForAsync(2026, Jan5, withPayroll: false, withSalesTax: false))).Dates);
    }
}

/// <summary>The page itself, and the year-end pages it leads to.</summary>
public sealed class JanuaryPageTests(EmptyCompanyApp app) : IClassFixture<EmptyCompanyApp>
{
    private static string Text(string html) => WebUtility.HtmlDecode(html);

    [Fact]
    public async Task The_page_counts_the_forms_and_shows_dates_and_gaps()
    {
        using (var scope = app.App.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var accounts = sp.GetRequiredService<AccountService>();
            var bank = await accounts.CreateAsync(new CreateAccountCommand("January checking", AccountType.Bank));
            var cost = await accounts.CreateAsync(new CreateAccountCommand("January contractors", AccountType.Expense));
            var vendor = await sp.GetRequiredService<VendorService>().CreateAsync(new VendorDetails("Dana Designs", Track1099: true));
            await sp.GetRequiredService<Application.Banking.BankingService>().RecordAsync(new Application.Banking.RecordBankTransactionCommand(
                Domain.Banking.BankTransactionKind.Spend, bank.Id, new DateOnly(2026, 3, 1), [new Domain.Banking.BankSplit(cost.Id, 5_000m)], VendorId: vendor.Id));
        }

        var page = Text(await app.Browser.GetStringAsync("/reports/january?year=2026"));
        Assert.Contains("January filing for 2026", page, StringComparison.Ordinal);
        Assert.Contains("1 form in all", page, StringComparison.Ordinal);
        Assert.Contains("You may file on paper.", page, StringComparison.Ordinal);
        Assert.Contains("1099-NEC to the IRS", page, StringComparison.Ordinal);
        Assert.Contains("There's no tax ID. Ask them for a W-9.", page, StringComparison.Ordinal);
        Assert.Contains("There's no employer ID.", page, StringComparison.Ordinal);
        Assert.Contains("href=\"/reports/january\"", await app.Browser.GetStringAsync("/reports"), StringComparison.Ordinal);

        var none = Text(await app.Browser.GetStringAsync("/reports/january?year=2020"));
        Assert.Contains("No 1099s", none, StringComparison.Ordinal);
        Assert.Contains("Nothing to file.", none, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Someone_who_cant_open_payroll_is_told_the_W2s_arent_counted()
    {
        using (var scope = app.App.Services.CreateScope())
        {
            var settings = scope.ServiceProvider.GetRequiredService<CompanySettingsService>();
            var c = await settings.GetAsync();
            await settings.UpdateAsync(new UpdateCompanySettingsCommand(c.Name, c.BusinessType, null, null, null, c.Address, c.FiscalYearStartMonth, false, c.DefaultReportBasis, UsesPayroll: true));
            await scope.ServiceProvider.GetRequiredService<UserService>().CreateAsync("january-clerk", "a long password here", UserRole.Standard);
        }

        using var clerk = app.App.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var login = await clerk.GetStringAsync("/login");
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["_handler"] = "login", ["__RequestVerificationToken"] = Text(PageSmokeTests.Token().Match(login).Groups[1].Value),
            ["Input.Username"] = "january-clerk", ["Input.Password"] = "a long password here",
        });
        Assert.Equal(HttpStatusCode.Redirect, (await clerk.PostAsync("/login", form)).StatusCode);

        var page = Text(await clerk.GetStringAsync("/reports/january?year=2026"));
        Assert.Contains("Payroll isn't open to you", page, StringComparison.Ordinal);
        Assert.DoesNotContain("/payroll/years", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Payroll isn't open to you", Text(await app.Browser.GetStringAsync("/reports/january?year=2026")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_sales_tax_page_keeps_an_earlier_return_with_its_own_tax()
    {
        var today = Application.CompanyTime.Today;
        var last = FilingPeriods.LastCompleted(FilingFrequency.Monthly, today);
        var before = FilingPeriods.LastCompleted(FilingFrequency.Monthly, last.From);
        Guid agencyId;
        using (var scope = app.App.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var bank = await sp.GetRequiredService<AccountService>().CreateAsync(new CreateAccountCommand("Tax checking", AccountType.Bank));
            var agency = await sp.GetRequiredService<SalesTaxService>().CreateAgencyAsync(new TaxAgencyDetails("Coast Revenue", FilingFrequency.Monthly));
            agencyId = agency.Id;
            foreach (var (date, amount) in new[] { (before.From, 41.10m), (last.From, 52.20m), (today, 63.30m) })
            {
                await sp.GetRequiredService<Application.Ledger.PostingEngine>().PostAsync(new Application.Ledger.PostJournalEntryCommand(date,
                    [Domain.Ledger.JournalLineDraft.Dr(bank.Id, amount), Domain.Ledger.JournalLineDraft.Cr(agency.LiabilityAccountId, amount)], "Tax"));
            }
        }

        var page = await app.Browser.GetStringAsync("/sales-tax");
        Assert.Contains("Earlier returns not filed yet", page, StringComparison.Ordinal);
        Assert.Contains("value=\"41.10\"", page, StringComparison.Ordinal);
        Assert.Contains("value=\"52.20\"", page, StringComparison.Ordinal);
        Assert.Contains("156.60", page, StringComparison.Ordinal); // Owed today, which isn't what either return reports.
        Assert.DoesNotContain("value=\"156.60\"", page, StringComparison.Ordinal);

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = Text(PageSmokeTests.Token().Match(page).Groups[1].Value),
            ["agencyId"] = agencyId.ToString(), ["periodTo"] = $"{before.To:yyyy-MM-dd}", ["filedOn"] = $"{today:yyyy-MM-dd}", ["amount"] = "41.10",
        });
        Assert.Equal("/sales-tax", (await app.Browser.PostAsync("/sales-tax/filings", form)).Headers.Location?.ToString());
        Assert.DoesNotContain("Earlier returns not filed yet", await app.Browser.GetStringAsync("/sales-tax"), StringComparison.Ordinal);

        // Pay opens on the period asked for.
        Assert.Contains($"value=\"{before.To:yyyy-MM-dd}\"", await app.Browser.GetStringAsync($"/sales-tax/pay?agency={agencyId}&period={before.To:yyyy-MM-dd}"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Previewing_depreciation_over_two_years_says_what_goes_in_each()
    {
        using (var scope = app.App.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var accounts = sp.GetRequiredService<AccountService>();
            var bank = await accounts.CreateAsync(new CreateAccountCommand("Van checking", AccountType.Bank));
            var van = await accounts.CreateAsync(new CreateAccountCommand("Vans", AccountType.FixedAsset));
            await sp.GetRequiredService<Application.Ledger.PostingEngine>().PostAsync(new Application.Ledger.PostJournalEntryCommand(new DateOnly(2025, 1, 15),
                [Domain.Ledger.JournalLineDraft.Dr(van.Id, 3_600m), Domain.Ledger.JournalLineDraft.Cr(bank.Id, 3_600m)], "Van"));
            await sp.GetRequiredService<Application.Assets.FixedAssetService>().CreateAsync(new Domain.Assets.FixedAssetDetails(
                "Van", van.Id, Guid.Empty, Guid.Empty, new DateOnly(2025, 1, 15), 3_600m, Domain.Assets.DepreciationMethod.StraightLine, 36));
        }

        var page = Text(await app.Browser.GetStringAsync("/assets?through=2026-02-28"));
        Assert.Contains("posted as 2 entries", page, StringComparison.Ordinal);
        Assert.Contains("1,200.00 on ", page, StringComparison.Ordinal);
        Assert.Contains("200.00 on ", page, StringComparison.Ordinal);
    }
}
