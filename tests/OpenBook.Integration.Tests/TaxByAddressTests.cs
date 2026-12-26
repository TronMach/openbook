using System.IO.Compression;
using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Sales;
using OpenBook.Application.SalesTax;
using OpenBook.Domain.Common;
using OpenBook.Domain.Sales;
using OpenBook.Domain.SalesTax;

namespace OpenBook.Integration.Tests;

/// <summary>Sales tax by address (2026-12-26): a state's files brought in, the codes made from them, and customers given theirs.</summary>
public sealed class TaxByAddressTests : IAsyncLifetime
{
    internal static string Rates(string fulton = "0.0300", string later = "") =>
        "13,45,13,0.0400,0.0400,0.0000,0.0000,20040101,29991231\n" +
        $"13,00,121,{fulton},{fulton},0.0300,0.0300,20040101,{(later.Length > 0 ? "20270331" : "29991231")}\n" + later +
        "13,00,089,0.0300,0.0300,0.0300,0.0300,20040101,29991231\n" +
        "13,01,04000,0.0190,0.0190,0.0000,0.0000,20200101,29991231\n";

    internal static readonly string Boundaries =
        Row("Z", "30303", "", "30303", "", "121", "04000") + Row("Z", "30030", "", "30030", "", "089", "") +
        Row("4", "30303", "0001", "30303", "9999", "121", "04000") + Row("4", "30030", "0001", "30030", "2000", "089", "") + Row("4", "30030", "2001", "30030", "3000", "089", "04000");

    private readonly LedgerDatabase _db = new();

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _db.Clock.UtcNow = new DateTimeOffset(2027, 1, 15, 15, 0, 0, TimeSpan.Zero);
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private static string Row(string type, string low, string lowExt, string high, string highExt, string county, string place) =>
        string.Join(',', new[] { type, "20200101", "29991231" }.Concat(Enumerable.Repeat("", 14)).Concat([low, lowExt, high, highExt, "", "13", "13", county, place, "", "", ""])) + "\n";

    private Task<T> Areas<T>(Func<TaxAreaService, Task<T>> work) => _db.InScope(sp => work(sp.GetRequiredService<TaxAreaService>()));

    private Task<T> Tax<T>(Func<SalesTaxService, Task<T>> work) => _db.InScope(sp => work(sp.GetRequiredService<SalesTaxService>()));

    private Task<TaxAreaImport> Import(string rates, string name = "GAR2027Q1DEC10") => Areas(async s =>
    {
        using var zipped = new MemoryStream();
        using (var zip = new ZipArchive(zipped, ZipArchiveMode.Create, leaveOpen: true))
        {
            await using var entry = zip.CreateEntry($"{name}.csv").Open();
            await entry.WriteAsync(Encoding.UTF8.GetBytes(rates));
        }

        zipped.Position = 0;
        using var boundaries = new MemoryStream(Encoding.UTF8.GetBytes(Boundaries));
        return await s.ImportAsync(zipped, $"{name}.zip", boundaries, "GAB2027Q1DEC10.csv");
    });

    private Task<Customer> Customer(string name, string? address, Guid? code = null, string? exemption = null) =>
        _db.InScope(sp => sp.GetRequiredService<CustomerService>().CreateAsync(new CustomerDetails(name, BillingAddress: address, TaxCodeId: code, ExemptionCertificate: exemption, ExemptionReason: exemption is null ? null : ExemptionReason.Resale)));

    [Fact]
    public async Task Customers_get_the_code_their_address_needs_and_later_files_change_its_rates()
    {
        var flat = await Tax(s => s.CreateAgencyAsync(new TaxAgencyDetails("Georgia DOR", FilingFrequency.Monthly, Region: "GA")));
        var seven = await Tax(s => s.CreateRateAsync(new TaxRateDetails("Georgia 7%", flat.Id, 7m)));
        var all = await Tax(s => s.CreateCodeAsync(new TaxCodeDetails("Georgia", [seven.Id])));
        var imported = await Import(Rates());
        Assert.Equal(("GA", 4, 2, 3), (imported.State, imported.Rates, imported.Zips, imported.Plus4Ranges));
        Assert.Empty(imported.Changed);

        var atlanta = await Customer("Atlanta Shop", "1 Peachtree St\nAtlanta, GA 30303-1234", all.Id);
        var second = await Customer("Second Shop", "9 Marietta St\nAtlanta, GA 30303");
        var decatur = await Customer("Decatur Shop", "2 Main St\nDecatur, GA 30030-1000", all.Id);
        await Customer("Split Shop", "3 Main St\nDecatur, GA 30030", all.Id);
        await Customer("Church", "4 Peachtree St\nAtlanta, GA 30303", exemption: "GA-1");
        await Customer("Unknown", "5 Elm St\nMacon, GA 31201");
        await Customer("Texan", "6 Elm St\nAustin, TX 78701");
        await Customer("No address", null);

        var found = (await Areas(s => s.CustomersAsync())).ToDictionary(c => c.Name);
        Assert.Equal(6, found.Count);
        Assert.Equal((8.9m, 7m, true), (found["Atlanta Shop"].Match!.Total, found["Atlanta Shop"].Charged, found["Atlanta Shop"].Suggested));
        Assert.True(found["Second Shop"].Suggested);
        Assert.True(found["Decatur Shop"].Agrees);
        Assert.True(found["Split Shop"].Match!.NeedsPlus4);
        Assert.False(found["Split Shop"].Suggested);
        Assert.False(found["Church"].Suggested);
        Assert.Null(found["Unknown"].Match);

        Assert.Equal(2, await Areas(s => s.ApplyAsync([atlanta.Id, second.Id])));
        var codes = await Tax(s => s.ListCodesAsync());
        var made = Assert.Single(codes, c => c.Name == "Atlanta, GA");
        Assert.Equal([made.Id, made.Id, all.Id], await _db.InDb(d => d.Customers.Where(c => c.Id == atlanta.Id || c.Id == second.Id || c.Id == decatur.Id).OrderBy(c => c.DisplayName).Select(c => c.TaxCodeId).ToListAsync()));
        var rates = (await Tax(s => s.ListRatesAsync())).Where(r => r.AreaKey is not null).ToDictionary(r => r.AreaKey!);
        Assert.Equal([("GA:C:121", 3m), ("GA:P:04000", 1.9m), ("GA:S", 4m)], rates.OrderBy(r => r.Key, StringComparer.Ordinal).Select(r => (r.Key, r.Value.Percent)));
        // The same address again finds the code instead of making another.
        Assert.Equal(made.Id, (await Areas(async s => await s.CodeForAsync((await s.FindZipAsync("30303"))!, "Atlanta"))).Id);

        // The next quarter: the county goes to 3.25% on April 1.
        _db.Clock.UtcNow = new DateTimeOffset(2027, 4, 2, 15, 0, 0, TimeSpan.Zero);
        Assert.Equal(["GA"], await Areas(s => s.OldAsync()));
        var next = await Import(Rates(later: "13,00,121,0.0325,0.0325,0.0300,0.0300,20270401,29991231\n"), "GAR2027Q2MAR10");
        Assert.Equal("GA county 121: 3.25%", Assert.Single(next.Changed).Split(" from ")[0]);
        Assert.Empty(await Areas(s => s.OldAsync()));
        var county = (await Tax(s => s.ListRatesAsync())).Single(r => r.AreaKey == "GA:C:121");
        Assert.Equal((3m, 3.25m), (county.PercentOn(new DateOnly(2027, 3, 31)), county.PercentOn(new DateOnly(2027, 4, 1))));
        Assert.True((await Areas(s => s.CustomersAsync())).Single(c => c.Name == "Atlanta Shop").Agrees);
        // The same files again change nothing.
        Assert.Empty((await Import(Rates(later: "13,00,121,0.0325,0.0325,0.0300,0.0300,20270401,29991231\n"), "GAR2027Q2MAR10")).Changed);
        Assert.Single(await Areas(s => s.ListFilesAsync()));
    }

    [Fact]
    public async Task No_agency_no_code_and_a_state_can_be_taken_out()
    {
        await Import(Rates());
        Assert.Equal("tax_areas.no_agency", (await Assert.ThrowsAsync<DomainException>(() => Areas(async s => await s.CodeForAsync((await s.FindZipAsync("30303"))!, null)))).Code);
        Assert.Equal("tax_areas.no_customers", (await Assert.ThrowsAsync<DomainException>(() => Areas(s => s.ApplyAsync([])))).Code);
        Assert.Empty(await Tax(s => s.ListRatesAsync()));
        await Areas(async s =>
        {
            await s.RemoveAsync("ga");
            return 0;
        });
        Assert.Empty(await Areas(s => s.ListFilesAsync()));
        Assert.Null(await Areas(s => s.FindAsync("GA", "30303")));
    }

    [Fact]
    public async Task A_damaged_zip_is_refused_and_nothing_is_kept()
    {
        var refused = await Assert.ThrowsAsync<DomainException>(() => Areas(s => s.ImportAsync(new MemoryStream([1, 2, 3, 4]), "GAR2027Q1.zip", new MemoryStream([1]), "GAB2027Q1.csv")));
        Assert.Equal("tax_areas.zip_damaged", refused.Code);
        Assert.Empty(await Areas(s => s.ListFilesAsync()));
    }
}

/// <summary>The same through the page.</summary>
public sealed class TaxByAddressPageTests(EmptyCompanyApp app) : IClassFixture<EmptyCompanyApp>
{
    private async Task<string> Post(string action, HttpContent content) => (await app.Browser.PostAsync(action, content)).Headers.Location?.OriginalString ?? "";

    private static string TokenOf(string page) => WebUtility.HtmlDecode(PageSmokeTests.Token().Match(page).Groups[1].Value);

    [Fact]
    public async Task Bring_in_files_look_up_a_zip_and_make_its_code()
    {
        const string at = "/sales-tax/by-address";
        var page = await app.Browser.GetStringAsync(at);
        Assert.Contains("rate and boundary files", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Look up an address", page, StringComparison.Ordinal);

        using (var none = new MultipartFormDataContent { { new StringContent(TokenOf(page)), "__RequestVerificationToken" } })
            Assert.StartsWith($"{at}?error=", await Post($"{at}/files", none), StringComparison.Ordinal);
        using (var files = new MultipartFormDataContent
               {
                   { new StringContent(TokenOf(page)), "__RequestVerificationToken" },
                   { new StringContent(TaxByAddressTests.Rates()), "rates", "GAR2027Q1.csv" },
                   { new StringContent(TaxByAddressTests.Boundaries), "boundaries", "GAB2027Q1.csv" },
               })
        {
            var back = await Post($"{at}/files", files);
            Assert.Equal($"{at}?state=GA&zips=2&ranges=3", back);
            Assert.Contains("2 ZIP codes and 3 ZIP+4 ranges", WebUtility.HtmlDecode(await app.Browser.GetStringAsync(back)), StringComparison.Ordinal);
        }

        page = WebUtility.HtmlDecode(await app.Browser.GetStringAsync($"{at}?zip=30303&city=Atlanta"));
        Assert.Contains("8.9%", page, StringComparison.Ordinal);
        Assert.Contains("GA county 121", page, StringComparison.Ordinal);
        Assert.Contains("more than one rate", WebUtility.HtmlDecode(await app.Browser.GetStringAsync($"{at}?zip=30030")), StringComparison.Ordinal);
        Assert.Contains("None of the files here have 90210", await app.Browser.GetStringAsync($"{at}?zip=90210"), StringComparison.Ordinal);

        FormUrlEncodedContent Code() => new(new Dictionary<string, string> { ["__RequestVerificationToken"] = TokenOf(page), ["zip"] = "30303", ["city"] = "Atlanta" });
        Assert.Contains("error=There%27s%20no%20tax%20agency%20for%20GA", await Post($"{at}/code", Code()), StringComparison.Ordinal);
        await using (var scope = app.App.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<SalesTaxService>().CreateAgencyAsync(new TaxAgencyDetails("Georgia DOR", FilingFrequency.Monthly, Region: "GA"));
        Assert.Equal($"{at}?code=Atlanta%2C%20GA", await Post($"{at}/code", Code()));
        Assert.Contains("Rates by address", await app.Browser.GetStringAsync("/sales-tax"), StringComparison.Ordinal);
    }
}
