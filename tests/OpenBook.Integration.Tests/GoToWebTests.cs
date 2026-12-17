using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Sales;
using OpenBook.Domain.Sales;
using OpenBook.Web.Components.GoToAnything;

namespace OpenBook.Integration.Tests;

// Go to anything (Ctrl + K, 2026-12-17): the box in the top bar, what it finds, and the page that works without scripts.
public sealed partial class SimpleViewWebTests
{
    [Fact]
    public async Task Go_to_anything_finds_pages_reports_settings_and_records()
    {
        var browser = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        // Signed out, it finds nothing and sends the browser to sign in.
        var signedOut = await browser.GetAsync("/go/find?q=rosa");
        Assert.NotEqual(HttpStatusCode.OK, signedOut.StatusCode);

        await SetUp(browser, ("Input.DefaultViewMode", "Full"));
        Guid customerId;
        await using (var scope = _app.Services.CreateAsyncScope())
            customerId = (await scope.ServiceProvider.GetRequiredService<CustomerService>().CreateAsync(new CustomerDetails("Rosa Delgado"))).Id;

        // The top bar has the large Go to button, which opens the box (and, without scripts, the Go to page).
        var home = await browser.GetStringAsync("/");
        Assert.Contains("data-goto-open", home, StringComparison.Ordinal);
        Assert.Contains("id=\"goto-box\"", home, StringComparison.Ordinal);
        Assert.Contains("aria-keyshortcuts=\"Control&#x2B;K\"", home, StringComparison.Ordinal);
        Assert.Contains("action=\"/go\"", home, StringComparison.Ordinal);

        async Task<(List<(string Href, string Label, string Where)> Places, List<(string Href, string Label, string Where)> Records, bool More)> Find(string q)
        {
            var response = await browser.GetAsync($"/go/find?q={Uri.EscapeDataString(q)}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("no-store", response.Headers.CacheControl?.ToString() ?? string.Empty, StringComparison.Ordinal);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            static List<(string, string, string)> Read(JsonElement list) =>
                [.. list.EnumerateArray().Select(p => (p.GetProperty("href").GetString()!, p.GetProperty("label").GetString()!, p.GetProperty("where").GetString()!))];
            return (Read(json.RootElement.GetProperty("places")), Read(json.RootElement.GetProperty("records")), json.RootElement.GetProperty("more").GetBoolean());
        }

        // A report by its name, first.
        var trial = await Find("trial balance");
        Assert.Equal("/reports/trial-balance", trial.Places[0].Href);
        Assert.StartsWith("Reports", trial.Places[0].Where, StringComparison.Ordinal);

        // A setting by its name, and by a word only its keywords have.
        var company = await Find("company details");
        Assert.Equal("/settings/company", company.Places[0].Href);
        Assert.StartsWith("Settings", company.Places[0].Where, StringComparison.Ordinal);

        // Their own account's pages.
        Assert.Contains((await Find("passkeys")).Places, p => p.Href == "/account/passkeys");

        // A customer by part of their name, with where it lives.
        var rosa = await Find("rosa");
        var hit = Assert.Single(rosa.Records);
        Assert.Equal($"/customers/{customerId}", hit.Href);
        Assert.Equal("Rosa Delgado", hit.Label);
        Assert.StartsWith("Customers", hit.Where, StringComparison.Ordinal);
        Assert.False(rosa.More);

        // Each address once, and no more than the box shows.
        var sales = await Find("sales");
        Assert.InRange(sales.Places.Count, 1, GoToFinder.BoxPlaces);
        Assert.Equal(sales.Places.Count, sales.Places.Select(p => p.Href).Distinct().Count());

        // Nothing typed, or only punctuation, finds nothing.
        Assert.Empty((await Find("  ")).Places);
        Assert.Empty((await Find("/.")).Places);

        // The Go to page shows the same, without scripts.
        var page = await browser.GetStringAsync("/go?q=rosa");
        Assert.Contains($"href=\"/customers/{customerId}\"", page, StringComparison.Ordinal);
        Assert.Contains("Customers, vendors, products and documents", page, StringComparison.Ordinal);
        Assert.Contains("Nothing matches &quot;qqzzqqzz&quot;", await browser.GetStringAsync("/go?q=qqzzqqzz"), StringComparison.Ordinal);
        Assert.DoesNotContain("Nothing matches &quot;", await browser.GetStringAsync("/go"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Go_to_anything_offers_only_what_a_person_can_open()
    {
        var browser = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await SetUp(browser, ("Input.DefaultViewMode", "Full"));

        // The owner can open the accountant's worksheet; every place offered is one the person can reach.
        var owner = await browser.GetStringAsync("/go/find?q=worksheet");
        Assert.Contains("/reports/trial-balance-worksheet", owner, StringComparison.Ordinal);
        await using var scope = _app.Services.CreateAsyncScope();
        var finder = scope.ServiceProvider.GetRequiredService<GoToFinder>();
        var standard = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
            [new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Role, nameof(OpenBook.Domain.Companies.UserRole.Standard))], "test"));
        var found = await finder.FindAsync(standard, "worksheet", 30, 0);
        Assert.DoesNotContain(found.Places, p => p.Href == "/reports/trial-balance-worksheet");
    }

    [Theory]
    [InlineData("trial balance", "Trial balance", 100)]
    [InlineData("trial", "Trial balance", 90)]
    [InlineData("tri bal", "Trial balance", 75)]
    [InlineData("bal", "Trial balance", 70)]
    [InlineData("rial", "Trial balance", 50)]
    [InlineData("debit", "Trial balance", 30)]
    [InlineData("payroll", "Trial balance", 0)]
    [InlineData("ar aging", "A/R aging", 100)]
    [InlineData("cafe", "Café rewards", 90)]
    public void Go_to_anything_scores_names_before_keywords(string query, string label, int score) =>
        Assert.Equal(score, GoToFinder.Score(query, label, "Every account's debit or credit balance"));

    [Fact]
    public void Go_to_anything_folds_case_accents_and_punctuation() =>
        Assert.Equal("ar aging resume dont", GoToFinder.Fold("  A/R — Aging: Résumé, don't "));
}
