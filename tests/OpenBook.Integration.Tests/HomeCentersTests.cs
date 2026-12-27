using System.Net;
using System.Text.RegularExpressions;
using OpenBook.Domain.Companies;

namespace OpenBook.Integration.Tests;

// Home's centers (2026-12-27): what each person can open, and nothing else.
public sealed partial class SalespersonAccessGapsTests
{
    [GeneratedRegex("<nav class=\"home-centers\".*?</nav>", RegexOptions.Singleline)]
    private static partial Regex Centers();

    [GeneratedRegex("<li><a href=\"([^\"]+)\">.*?<span>([^<]+)</span>", RegexOptions.Singleline)]
    private static partial Regex Center();

    private static async Task<Dictionary<string, string>> CentersOf(HttpClient browser) =>
        Center().Matches(Centers().Match(await browser.GetStringAsync("/")).Value).ToDictionary(m => m.Groups[1].Value, m => WebUtility.HtmlDecode(m.Groups[2].Value));

    [Fact]
    public async Task Home_shows_each_center_a_person_can_open_and_no_other()
    {
        var all = await CentersOf(await SignInAsync("owner"));
        Assert.Equal(("Customer Center", "Vendor Center", "Item Center"), (all["/customers/center"], all["/vendors/center"], all["/items/center"]));
        Assert.Equal(("Inventory", "Banking", "Payroll", "Communications center"), (all["/inventory"], all["/banking"], all["/payroll"], all["/settings/communications"]));
        Assert.True(all.ContainsKey("/reports") && all.ContainsKey("/projects") && all.ContainsKey("/accounts"));

        await UserWithSetAsync("centers-stock", new() { ["inventory"] = UserRole.Standard });
        var stock = await CentersOf(await SignInAsync("centers-stock"));
        Assert.Contains("/inventory", stock.Keys);
        Assert.DoesNotContain(stock.Keys, k => k is "/customers/center" or "/vendors/center" or "/banking" or "/payroll" or "/reports" or "/accounts" or "/settings/communications");

        await UserWithSetAsync("centers-sales", new() { ["sales"] = UserRole.Standard, ["purchases"] = UserRole.ViewOnly });
        var sales = await SignInAsync("centers-sales");
        var hers = await CentersOf(sales);
        Assert.Contains("/customers/center", hers.Keys);
        Assert.Contains("/vendors/center", hers.Keys);
        Assert.DoesNotContain("/inventory", hers.Keys);
        // Each one opens.
        foreach (var href in hers.Keys)
            Assert.Equal(HttpStatusCode.OK, (await sales.GetAsync(href)).StatusCode);
    }
}
