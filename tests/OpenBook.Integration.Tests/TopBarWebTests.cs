using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Companies;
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
        // The menus call the Customer Center "Customers" since the first-look review (2026-12-21).
        Assert.Contains(">Customers</span>", bar, StringComparison.Ordinal);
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
    public async Task A_top_bar_saved_to_a_file_loads_in_again()
    {
        var browser = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await SetUp(browser, ("Input.DefaultViewMode", "Full"));
        var customize = await browser.GetStringAsync("/account/top-bar");
        Assert.Contains("href=\"/account/top-bar/export\"", customize, StringComparison.Ordinal);

        // Before any change the file holds the usual bar, without Home and Settings.
        var usual = await browser.GetAsync("/account/top-bar/export");
        Assert.Equal("application/json", usual.Content.Headers.ContentType?.MediaType);
        Assert.Equal(TopBarFile.FileName, usual.Content.Headers.ContentDisposition?.FileNameStar ?? usual.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        var usualPages = TopBarFile.Read(await usual.Content.ReadAsByteArrayAsync(), out _);
        Assert.Contains(usualPages, p => p.Path == "/sales");
        Assert.DoesNotContain(usualPages, p => p.Path is "/" or "/settings");

        Task<HttpResponseMessage> Import(string page, byte[] file)
        {
            var form = new MultipartFormDataContent { { new StringContent(TokenIn(page)), "__RequestVerificationToken" } };
            form.Add(new ByteArrayContent(file), "file", "openbook-top-bar.json");
            return browser.PostAsync("/account/top-bar/import", form);
        }

        // A file from somewhere else: a page that isn't OpenBook's, one listed twice and Settings are left off and counted.
        var file = System.Text.Encoding.UTF8.GetBytes("""
            {"format":"openbook-top-bar","version":1,"pages":[
              {"path":"/customers/center","name":"Customers"},
              {"path":"/reports/sales-by-state","name":"Nexus check"},
              {"path":"https://example.com/","name":"Away"},
              {"path":"/customers/center","name":null},
              {"path":"/settings","name":null}]}
            """);
        var imported = await Import(customize, file);
        Assert.Equal("/account/top-bar?imported=2&skipped=3", imported.Headers.Location?.OriginalString);
        var bar = Bar(await browser.GetStringAsync("/"));
        // The bar's pages, not More's link to the Customize page.
        var links = Regex.Matches(bar, "href=\"([^\"]*)\"").Select(m => m.Groups[1].Value).Where(h => h.StartsWith('/') && h != "/account/top-bar").ToList();
        Assert.Equal(["/", "/customers/center", "/reports/sales-by-state", "/settings"], links.Distinct());
        Assert.Contains(">Customers</span>", bar, StringComparison.Ordinal);
        Assert.Contains("3 pages in the file were left off", await browser.GetStringAsync(imported.Headers.Location!.OriginalString), StringComparison.Ordinal);

        // Exported again, it holds the same bar, which imports to the same.
        var again = TopBarFile.Read(await browser.GetByteArrayAsync("/account/top-bar/export"), out _);
        Assert.Equal([new BarEntry("/customers/center", "Customers"), new BarEntry("/reports/sales-by-state", "Nexus check")], again);

        // A file that isn't a top bar changes nothing.
        customize = await browser.GetStringAsync("/account/top-bar");
        var refused = await Import(customize, "a,b,c"u8.ToArray());
        Assert.Equal("/account/top-bar?error=topbar.file_invalid", refused.Headers.Location?.OriginalString);
        refused = await Import(customize, """{"format":"openbook-top-bar","version":1,"pages":[{"path":"/logout"}]}"""u8.ToArray());
        Assert.Equal("/account/top-bar?error=topbar.import_none", refused.Headers.Location?.OriginalString);
        Assert.Equal(again, TopBarFile.Read(await browser.GetByteArrayAsync("/account/top-bar/export"), out _));
    }

    [Fact]
    public void A_top_bar_file_is_read_or_refused()
    {
        var written = TopBarFile.Write([new BarEntry("/sales", null), new BarEntry("/reports/x", "Mine")]);
        Assert.Equal([new BarEntry("/sales", null), new BarEntry("/reports/x", "Mine")], TopBarFile.Read(written, out var total));
        Assert.Equal(2, total);
        // A byte order mark is fine; a name too long is cut, not refused.
        var long_ = new string('n', 60);
        var withMark = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(System.Text.Encoding.UTF8.GetBytes($$"""{"format":"openbook-top-bar","version":1,"pages":[{"path":"/sales","name":"{{long_}}"}]}""")).ToArray();
        Assert.Equal(OpenBook.Domain.Companies.TopBar.MaxNameLength, TopBarFile.Read(withMark, out _)[0].Name!.Length);

        foreach (var bad in new[] { "", "[]", "{}", """{"format":"other","version":1,"pages":[]}""", """{"format":"openbook-top-bar","version":"1","pages":[]}""",
            """{"format":"openbook-top-bar","version":1,"pages":[{"name":"x"}]}""", """{"format":"openbook-top-bar","version":1,"pages":[{"path":"/a","name":5}]}""" })
            Assert.Equal("topbar.file_invalid", Assert.Throws<OpenBook.Domain.Common.DomainException>(() => TopBarFile.Read(System.Text.Encoding.UTF8.GetBytes(bad), out _)).Code);
        Assert.Equal("topbar.file_newer", Assert.Throws<OpenBook.Domain.Common.DomainException>(() =>
            TopBarFile.Read("""{"format":"openbook-top-bar","version":2,"pages":[]}"""u8.ToArray(), out _)).Code);
    }

    [Fact]
    public async Task Each_person_chooses_one_to_three_rows_of_links_starting_at_two()
    {
        // 2026-12-21: the bar wraps to the rows chosen on Customize the top bar (two unless chosen) before More takes the
        // rest; shortcuts.js reads them from data-bar-rows. Phones keep one row whatever is chosen.
        var browser = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await SetUp(browser, ("Input.DefaultViewMode", "Full"));
        Assert.Contains("data-bar-rows=\"2\"", await browser.GetStringAsync("/"), StringComparison.Ordinal);

        var customize = await browser.GetStringAsync("/account/top-bar");
        Assert.Contains("Rows of links", customize, StringComparison.Ordinal);
        Assert.Matches("<input type=\"radio\" name=\"rows\" value=\"2\" checked", customize);

        Task<HttpResponseMessage> Rows(string rows) => browser.PostAsync("/account/top-bar/rows", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = TokenIn(customize),
            ["rows"] = rows,
            ["returnUrl"] = "/account/top-bar#rows",
        }));

        var saved = await Rows("3");
        Assert.Equal("/account/top-bar#rows", saved.Headers.Location?.OriginalString);
        Assert.Contains("data-bar-rows=\"3\"", await browser.GetStringAsync("/"), StringComparison.Ordinal);
        Assert.Matches("<input type=\"radio\" name=\"rows\" value=\"3\" checked", await browser.GetStringAsync("/account/top-bar"));

        // Rows are kept apart from the pages: going back to the usual bar keeps them.
        await browser.PostAsync("/account/top-bar/reset", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = TokenIn(customize),
            ["returnUrl"] = "/account/top-bar",
        }));
        Assert.Contains("data-bar-rows=\"3\"", await browser.GetStringAsync("/"), StringComparison.Ordinal);

        // Only 1 to 3, said so on the page; anything that isn't a number is refused outright (a bad request, which a
        // browser's form post sees as the not-found page).
        Assert.Equal("/account/top-bar?error=topbar.rows_invalid", (await Rows("4")).Headers.Location?.OriginalString);
        Assert.Equal("/account/top-bar?error=topbar.rows_invalid", (await Rows("0")).Headers.Location?.OriginalString);
        Assert.Contains("The top bar takes 1 to 3 rows.", await browser.GetStringAsync("/account/top-bar?error=topbar.rows_invalid"), StringComparison.Ordinal);
        var notANumber = await Rows("two");
        Assert.True(notANumber.StatusCode == HttpStatusCode.BadRequest || notANumber.Headers.Location?.OriginalString == "/not-found",
            $"{notANumber.StatusCode} {notANumber.Headers.Location}");
        Assert.Contains("data-bar-rows=\"3\"", await browser.GetStringAsync("/"), StringComparison.Ordinal);

        Assert.Equal("/account/top-bar#rows", (await Rows("1")).Headers.Location?.OriginalString);
        Assert.Contains("data-bar-rows=\"1\"", await browser.GetStringAsync("/"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_bar_carries_a_More_menu_and_marks_the_pages_it_may_move()
    {
        // Milestone 3 (2026-12-17): shortcuts.js keeps the bar to its rows (one, then 1 to 3 from 2026-12-21), moving the last pages that don't fit into
        // More, and g then 1 to 9 counts them. Here, what the server draws for it; the moving is BrowserTests'.
        var browser = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await SetUp(browser, ("Input.DefaultViewMode", "Full"));

        var home = await browser.GetStringAsync("/");
        var bar = Bar(home);
        Assert.Contains("data-bar=\"\"", home, StringComparison.Ordinal);
        // More is hidden until the script finds something that doesn't fit, sits after the pages and before Settings,
        // and leads to the Customize page.
        var more = bar.IndexOf("data-bar-more", StringComparison.Ordinal);
        Assert.True(more > 0);
        Assert.Matches("<details class=\"menu bar-more\" data-bar-more[^>]* hidden", bar);
        Assert.Contains("href=\"/account/top-bar\"", bar[more..], StringComparison.Ordinal);
        Assert.True(bar.LastIndexOf("bar-entry", StringComparison.Ordinal) < more);
        Assert.True(more < bar.IndexOf(BarLink("/settings"), StringComparison.Ordinal));

        // The edition's areas between Home and Settings are the pages it may move and count; Home and Settings aren't.
        var entries = Entries(bar);
        Assert.Contains("/sales", entries);
        Assert.DoesNotContain("/", entries);
        Assert.DoesNotContain("/settings", entries);

        // The person's own pages are marked the same way.
        var pinned = await browser.PostAsync("/account/top-bar/pin", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = TokenIn(home),
            ["path"] = "/customers/center",
            ["returnUrl"] = "/",
        }));
        Assert.Equal(HttpStatusCode.Redirect, pinned.StatusCode);
        bar = Bar(await browser.GetStringAsync("/"));
        entries = Entries(bar);
        Assert.Equal("/customers/center", entries[^1]);
        Assert.Contains("/sales", entries);

        // The drop-down style keeps its own menus: no More, nothing for the script to fit.
        var dropDowns = await browser.PostAsync("/account/menu", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = TokenIn(home),
            ["menu"] = "DropDowns",
            ["returnUrl"] = "/",
        }));
        Assert.Equal(HttpStatusCode.Redirect, dropDowns.StatusCode);
        home = await browser.GetStringAsync("/");
        Assert.DoesNotContain("data-bar", home, StringComparison.Ordinal);
        Assert.DoesNotContain("bar-entry", home, StringComparison.Ordinal);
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

    // The links marked as the bar's pages between Home and Settings, in order.
    private static List<string> Entries(string bar) => [.. Regex.Matches(bar, "<a\\b[^>]*>").Select(m => m.Value)
        .Where(tag => Regex.IsMatch(tag, "class=\"[^\"]*\\bbar-entry\\b"))
        .Select(tag => Regex.Match(tag, "href=\"([^\"]*)\"").Groups[1].Value)];
}
