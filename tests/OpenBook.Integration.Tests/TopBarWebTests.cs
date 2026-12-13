using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Infrastructure.Persistence;

namespace OpenBook.Integration.Tests;

// A person's own top bar (2026-12-13), through the real pages: Pin this page, the Customize page and its forms.
public sealed partial class SimpleViewWebTests
{
    [Fact]
    public async Task Each_person_picks_the_pages_on_their_own_top_bar()
    {
        var browser = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await SetUp(browser, ("Input.DefaultViewMode", "Full"));

        Task<HttpResponseMessage> Post(string page, string action, params (string Name, string Value)[] fields)
        {
            var form = new Dictionary<string, string> { ["__RequestVerificationToken"] = TokenIn(page), ["returnUrl"] = "/account/top-bar" };
            foreach (var (name, value) in fields)
                form[name] = value;
            return browser.PostAsync($"/account/top-bar/{action}", new FormUrlEncodedContent(form));
        }

        // Until they change it, the bar is the edition's: the Customer Center isn't on it, and the page offers to pin it.
        var center = await browser.GetStringAsync("/customers/center");
        Assert.DoesNotContain(BarLink("/customers/center"), Bar(center), StringComparison.Ordinal);
        Assert.Contains("Pin this page to the top bar", center, StringComparison.Ordinal);
        Assert.Contains("href=\"/account/top-bar\"", center, StringComparison.Ordinal);

        var pinned = await Post(center, "pin", ("path", "/customers/center"), ("name", "Something else"));
        Assert.Equal("/account/top-bar", pinned.Headers.Location?.OriginalString);
        center = await browser.GetStringAsync("/customers/center");
        var bar = Bar(center);
        Assert.Contains(BarLink("/customers/center"), bar, StringComparison.Ordinal);
        Assert.Contains("Customer Center", bar, StringComparison.Ordinal);
        // The menus name it, so the name posted with it isn't kept: the page stays in the person's language.
        Assert.DoesNotContain("Something else", bar, StringComparison.Ordinal);
        Assert.Contains("Unpin this page from the top bar", center, StringComparison.Ordinal);
        // The rest of the usual bar stays, Home first and Settings last.
        Assert.True(bar.IndexOf(BarLink("/sales"), StringComparison.Ordinal) < bar.IndexOf(BarLink("/customers/center"), StringComparison.Ordinal));
        Assert.True(bar.IndexOf(BarLink("/customers/center"), StringComparison.Ordinal) < bar.IndexOf(BarLink("/settings"), StringComparison.Ordinal));

        // On the Customize page: move it to the front, rename it, take Banking off.
        var customize = await browser.GetStringAsync("/account/top-bar");
        Assert.Contains("Customize the top bar", customize, StringComparison.Ordinal);
        for (var i = 0; i < 10; i++)
            await Post(customize, "move", ("path", "/customers/center"), ("by", "up"));
        await Post(customize, "rename", ("path", "/customers/center"), ("name", "Customers"));
        await Post(customize, "unpin", ("path", "/banking"));
        bar = Bar(await browser.GetStringAsync("/"));
        var links = Regex.Matches(bar, "href=\"([^\"]*)\"").Select(m => m.Groups[1].Value).Where(h => h.StartsWith('/')).ToList();
        Assert.Equal("/", links[0]);
        Assert.Equal("/customers/center", links[1]);
        Assert.Equal("/settings", links[^1]);
        Assert.DoesNotContain("/banking", links);
        Assert.Contains(">Customers</span>", bar, StringComparison.Ordinal);

        // What can't go on the bar is refused and said so, and the return address must be OpenBook's own.
        customize = await browser.GetStringAsync("/account/top-bar");
        var refused = await Post(customize, "pin", ("path", "/logout"));
        Assert.Equal("/account/top-bar?error=topbar.cant_pin", refused.Headers.Location?.OriginalString);
        Assert.Contains("can&#x27;t go on the top bar", await browser.GetStringAsync("/account/top-bar?error=topbar.cant_pin"), StringComparison.Ordinal);
        refused = await Post(customize, "pin", ("path", "https://example.com/"));
        Assert.StartsWith("/account/top-bar?error=", refused.Headers.Location?.OriginalString, StringComparison.Ordinal);
        var away = await browser.PostAsync("/account/top-bar/pin", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = TokenIn(customize),
            ["path"] = "/vendors/center",
            ["returnUrl"] = "https://example.com/",
        }));
        Assert.DoesNotContain("example.com", away.Headers.Location?.OriginalString ?? string.Empty, StringComparison.Ordinal);

        // A page the menus don't name keeps the name it came with.
        await Post(customize, "pin", ("path", "/reports/sales-by-state"), ("name", "Nexus check"));
        Assert.Contains(">Nexus check</span>", Bar(await browser.GetStringAsync("/")), StringComparison.Ordinal);

        await using (var scope = _app.Services.CreateAsyncScope())
        {
            var own = await scope.ServiceProvider.GetRequiredService<OpenBookDbContext>().ViewPreferences.SingleAsync();
            Assert.True(own.OwnBar);
            Assert.Equal("Customers", own.Pins[0].Name);
        }

        // Going back to the usual bar takes their pages off.
        await Post(await browser.GetStringAsync("/account/top-bar"), "reset");
        bar = Bar(await browser.GetStringAsync("/"));
        Assert.Contains(BarLink("/banking"), bar, StringComparison.Ordinal);
        Assert.DoesNotContain(BarLink("/customers/center"), bar, StringComparison.Ordinal);
        await using (var scope = _app.Services.CreateAsyncScope())
        {
            var own = await scope.ServiceProvider.GetRequiredService<OpenBookDbContext>().ViewPreferences.SingleAsync();
            Assert.False(own.OwnBar);
            Assert.Empty(own.Pins);
        }
    }

    [Fact]
    public async Task The_simple_view_has_no_pin_button()
    {
        var browser = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await SetUp(browser);
        var home = await browser.GetStringAsync("/customers");
        Assert.DoesNotContain("Pin this page", home, StringComparison.Ordinal);
        Assert.DoesNotContain("href=\"/account/top-bar\"", home, StringComparison.Ordinal);
        // The page itself still opens, and says the bar shows in the full view.
        Assert.Contains("full view", await browser.GetStringAsync("/account/top-bar"), StringComparison.Ordinal);
    }

    // The full view's menu bar: the first <nav> of the top bar.
    private static string Bar(string page)
    {
        var start = page.IndexOf("<nav", StringComparison.Ordinal);
        Assert.True(start >= 0, "The page has no menu bar.");
        return page[start..page.IndexOf("</nav>", start, StringComparison.Ordinal)];
    }

    private static string BarLink(string href) => $"href=\"{href}\"";
}
