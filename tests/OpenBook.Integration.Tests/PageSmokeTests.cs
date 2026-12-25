using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components.Endpoints;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;

namespace OpenBook.Integration.Tests;

/// <summary>
/// Every page without a route parameter opens in a company with nothing in it: the "nothing yet" branches are the ones
/// a books-full test company never takes (a page that stops early inside an open element fails to render), and every
/// record page, API call and form post answers an id that doesn't exist without an error.
/// <para>
/// All of it reads, or posts what the app refuses, so the whole class shares one app, one empty company and one
/// signed-in browser (<see cref="EmptyCompanyApp"/>, T3) instead of building that for each of its ten tests.
/// </para>
/// </summary>
public sealed partial class PageSmokeTests(EmptyCompanyApp app) : IClassFixture<EmptyCompanyApp>
{
    [GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")]
    internal static partial Regex Token();

    /// <summary>Sets up an empty company (full view) through the setup page; the browser is signed in as its owner.</summary>
    internal static async Task<HttpClient> SetUpAsync(WebApplicationFactory<Program> app)
    {
        var browser = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var setup = await browser.GetStringAsync("/setup");
        var created = await browser.PostAsync("/setup", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["_handler"] = "setup",
            ["Input.SetupCode"] = WebTestDatabase.SetupCode,
            ["__RequestVerificationToken"] = WebUtility.HtmlDecode(Token().Match(setup).Groups[1].Value),
            ["Input.CompanyName"] = "Empty Books",
            ["Input.FiscalYearStartMonth"] = "1",
            ["Input.HomeCurrency"] = "USD",
            ["Input.Username"] = "owner",
            ["Input.Password"] = "correct horse battery",
            ["Input.ConfirmPassword"] = "correct horse battery",
            ["Input.DefaultViewMode"] = "Full",
        }));
        Assert.Equal(HttpStatusCode.Redirect, created.StatusCode);

        // The app's first "not found" page (also drawn into an empty error answer, such as a form post's 400) costs about
        // 2.5 s once, and many times that when a full run holds the processors, so tests that time their answers start warm.
        using var warming = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync("/warming/up", warming.Token)).StatusCode);
        return browser;
    }

    /// <summary>
    /// Each area page offers its settings under Set up, from the Settings page's own list; a setting opened from there
    /// shows the way back, keeps it when a save drops the query, forgets it on any other page, and is never led
    /// anywhere but to an area page.
    /// </summary>
    [Fact]
    public async Task An_area_pages_set_up_group_opens_settings_that_lead_back()
    {
        // A browser of its own, asking for pages as browsers do: the way back is kept in a cookie.
        var browser = app.App.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var login = await browser.GetStringAsync("/login");
        var signedIn = await browser.PostAsync("/login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["_handler"] = "login",
            ["__RequestVerificationToken"] = WebUtility.HtmlDecode(Token().Match(login).Groups[1].Value),
            ["Input.Username"] = "owner",
            ["Input.Password"] = "correct horse battery",
        }));
        Assert.Equal(HttpStatusCode.Redirect, signedIn.StatusCode);
        browser.DefaultRequestHeaders.Accept.ParseAdd("text/html");

        // Every setting filed under an area is one the Settings page lists, and every area page shows its group.
        var settings = await browser.GetStringAsync("/settings");
        Assert.All(OpenBook.Web.Components.SetUpAreas.Settings, href => Assert.Contains($"href=\"{href}\"", settings, StringComparison.Ordinal));
        Assert.Contains("Also under Set up on:", settings, StringComparison.Ordinal);
        foreach (var area in OpenBook.Web.Components.SetUpAreas.Pages)
            Assert.Contains($"?setupFrom={Uri.EscapeDataString(area)}\"", await browser.GetStringAsync(area), StringComparison.Ordinal);
        Assert.Contains("href=\"/settings/email?setupFrom=%2Fsales\"", await browser.GetStringAsync("/sales"), StringComparison.Ordinal);

        const string Back = "class=\"setup-return\"";
        var opened = await browser.GetStringAsync("/settings/email?setupFrom=%2Fsales");
        Assert.Contains(Back, opened, StringComparison.Ordinal);
        Assert.Contains("Back to Sales", opened, StringComparison.Ordinal);
        Assert.Contains(Back, await browser.GetStringAsync("/settings/email?saved=true"), StringComparison.Ordinal);

        // Another page forgets it, so the setting opened some other way later shows no way back.
        Assert.DoesNotContain(Back, await browser.GetStringAsync("/customers"), StringComparison.Ordinal);
        Assert.DoesNotContain(Back, await browser.GetStringAsync("/settings/email"), StringComparison.Ordinal);

        // Only an area page is a way back.
        foreach (var elsewhere in new[] { "//example.com", "https://example.com/sales", "/settings/users", "/sales/../logout" })
            Assert.DoesNotContain(Back, await browser.GetStringAsync($"/settings/email?setupFrom={Uri.EscapeDataString(elsewhere)}"), StringComparison.Ordinal);
    }

    /// <summary>
    /// The boxes under the Settings page's search bar jump to its groups: one box for every group, in the same order,
    /// each leading to a group that's on the page, between the search bar and the first group.
    /// </summary>
    [Fact]
    public async Task The_settings_page_has_a_box_for_each_group()
    {
        var page = await app.Browser.GetStringAsync("/settings");
        var groups = Regex.Matches(page, "<section id=\"(settings-[a-z]+)\" class=\"card settings-section\"").Select(m => m.Groups[1].Value).ToList();
        var jumps = Regex.Matches(page, "<a href=\"/settings#(settings-[a-z]+)\" data-filter-jump=\"(settings-[a-z]+)\"").Select(m =>
        {
            Assert.Equal(m.Groups[1].Value, m.Groups[2].Value);
            return m.Groups[1].Value;
        }).ToList();
        Assert.True(groups.Count >= 8, $"Only {groups.Count} groups on the Settings page.");
        Assert.Equal(groups.Count, groups.Distinct().Count());
        Assert.Equal(groups, jumps);
        var search = page.IndexOf("id=\"settings-filter\"", StringComparison.Ordinal);
        var boxes = page.IndexOf("class=\"settings-jump\"", StringComparison.Ordinal);
        Assert.InRange(boxes, search + 1, page.IndexOf("id=\"settings-sections\"", StringComparison.Ordinal) - 1);
    }

    [Fact]
    public async Task Every_page_opens_in_an_empty_company()
    {
        var browser = app.Browser;
        var pages = Pages()
            .Where(e => e.RoutePattern.Parameters.Count == 0)
            .Select(e => "/" + e.RoutePattern.RawText!.TrimStart('/'))
            .Where(p => p is not "/logout" and not "/setup")
            .ToList();
        Assert.True(pages.Count > 100, $"Only {pages.Count} pages found.");
        Assert.Empty(await FailingAsync(browser, pages));
    }

    [Fact]
    public async Task Every_record_page_answers_for_a_record_that_does_not_exist()
    {
        var browser = app.Browser;
        var pages = Pages()
            .Where(e => e.RoutePattern.Parameters.Count > 0)
            .Select(Fill)
            .ToList();
        Assert.True(pages.Count > 50, $"Only {pages.Count} pages found.");
        Assert.Empty(await FailingAsync(browser, pages));
    }

    [Fact]
    public async Task A_page_that_does_not_exist_answers_at_once_every_time()
    {
        var browser = app.Browser;
        // SetUpAsync has drawn the first one, which costs about 2.5 s once; a page that never answers still fails here.
        foreach (var path in new[] { "/no/such/page", "/no/such/page", "/api/customers/01a00000-0000-7000-8000-000000000001", "/no/such/page" })
        {
            using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var response = await browser.GetAsync(path, patience.Token);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            var page = await response.Content.ReadAsStringAsync(patience.Token);
            if (path.StartsWith("/api", StringComparison.Ordinal))
            {
                Assert.Contains("http.404", page, StringComparison.Ordinal); // programs get JSON, not a page
                continue;
            }

            Assert.Contains("Page not found", page, StringComparison.Ordinal);
            Assert.Contains("href=\"/sales\"", page, StringComparison.Ordinal); // the menu, for someone signed in
        }
    }

    [Fact]
    public async Task An_address_with_a_value_that_wont_read_answers_not_found()
    {
        var browser = app.Browser;
        foreach (var path in new[] { "/reports/ar-aging?asOf=banana", "/customers?showInactive=x", "/login?restored=x", "/checks?all=maybe" })
            Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(path)).StatusCode);
    }

    [Fact]
    public async Task Dates_and_years_at_the_ends_of_the_calendar_get_a_page_or_a_refusal()
    {
        var browser = app.Browser;
        var pages = new[]
        {
            "/reports/profit-and-loss?preset=Custom&from=0001-01-01&to=9999-12-31",
            "/reports/balance-sheet?asOf=9999-12-31", "/reports/balance-sheet?asOf=0001-01-01",
            "/reports/trial-balance?asOf=9999-12-31", "/reports/trial-balance?asOf=0001-01-01",
            "/reports/ar-aging?asOf=9999-12-31", "/reports/ap-aging?asOf=0001-01-01",
            "/reports/general-ledger?preset=Custom&from=0001-01-01&to=9999-12-31",
            "/reports/depreciation-schedule?year=0", "/reports/mileage-log?year=10000",
            "/api/reports/profit-and-loss/table?preset=Custom&from=0001-01-01&to=9999-12-31",
            "/api/reports/depreciation-schedule/table?year=0", "/api/reports/kpis?asOf=9999-12-31",
            "/api/inventory/lots/expiring?days=2000000000",
        };
        Assert.Empty(await FailingAsync(browser, pages));
    }

    [Fact]
    public async Task A_link_that_cant_be_answered_goes_back_to_a_page()
    {
        var browser = app.Browser;
        Assert.Equal(HttpStatusCode.Redirect, (await browser.GetAsync("/settings/email-templates/reminder")).StatusCode);
        var statement = await browser.GetAsync("/nonprofit/statements/2031");
        Assert.Equal(HttpStatusCode.Redirect, statement.StatusCode);
        Assert.StartsWith("/nonprofit/thanks?error=", statement.Headers.Location!.OriginalString, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_post_to_a_form_the_page_no_longer_draws_goes_back_to_the_page()
    {
        var browser = app.Browser;
        var token = WebUtility.HtmlDecode(Token().Match(await browser.GetStringAsync("/settings/company")).Groups[1].Value);
        var response = await browser.PostAsync("/settings/company", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["_handler"] = "a-form-that-is-not-there",
        }));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/settings/company", response.Headers.Location!.OriginalString);
    }

    [Fact]
    public void Every_signed_in_form_post_checks_the_antiforgery_token()
    {
        // Minimal APIs check the token only when a form is bound: a post that takes nothing from its form takes IFormCollection all the same.
        string[] checkedByHand = ["logout", "account/sessions/{id:guid}/end"];
        string[] anonymous = ["hooks/stripe", "hooks/paypal", "hooks/square", "portal/{token}/invoices/{id:guid}/pay", "companies/arrive"];
        var open = app.App.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => !e.RoutePattern.RawText!.TrimStart('/').StartsWith("api/", StringComparison.Ordinal)
                        && e.Metadata.GetMetadata<ComponentTypeMetadata>() is null
                        && e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains("POST") == true
                        && e.Metadata.GetMetadata<Microsoft.AspNetCore.Antiforgery.IAntiforgeryMetadata>()?.RequiresValidation != true)
            .Select(e => e.RoutePattern.RawText!.TrimStart('/'))
            .Except(checkedByHand).Except(anonymous)
            .Where(p => !p.StartsWith('_'))
            .ToList();
        Assert.Empty(open);
    }

    /// <summary>
    /// Sign-in is asked for endpoint by endpoint (pages through <c>_Imports.razor</c>, the rest with
    /// <c>RequireAuthorization</c>), so one mapped without it would be open to the internet. Every endpoint anyone may
    /// reach without signing in is listed here; a new one is added on purpose, with the token, signature or code that
    /// protects it (docs/admin/threat-model.md).
    /// </summary>
    [Fact]
    public void Every_endpoint_needs_sign_in_unless_it_is_public_on_purpose()
    {
        string[] publicOnPurpose =
        [
            // Health probes and the API's own description.
            "healthz", "api/openapi/{documentName}.json",
            // Signing in, by password, code, passkey or single sign-on.
            "login", "login/two-factor", "login/passkey", "login/sso", "login/sso/done",
            // Setting up a new server (the setup code), accepting an invitation (its token), the connection check.
            "setup", "invite/{token}", "reach",
            // Coming back after switching companies (the one-use switch token; the closed company's cookie means nothing here).
            "companies/arrived", "companies/arrive",
            // Customers' links (their tokens), payment and giving pages, and the providers' signed webhooks.
            "hooks/stripe", "hooks/paypal", "hooks/square",
            // A lost capture device asks whether to wipe itself.
            "capture/device-status/{id:guid}",
            "not-found", "Error",
            // The framework's fallback for a missing file (a path with an extension): it only answers 404.
            "{**path:file}",
        ];
        string[] publicPrefixes = ["portal", "pay", "view", "give", "_framework", "_blazor", "_content"];
        var open = app.App.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<Microsoft.AspNetCore.Authorization.IAllowAnonymous>() is not null
                        || e.Metadata.GetMetadata<Microsoft.AspNetCore.Authorization.IAuthorizeData>() is null)
            // Files from wwwroot: scripts, styles, icons.
            .Where(e => e.Metadata.GetMetadata<Microsoft.AspNetCore.StaticAssets.StaticAssetDescriptor>() is null)
            .Select(e => e.RoutePattern.RawText!.TrimStart('/'))
            .Where(p => !publicOnPurpose.Contains(p, StringComparer.OrdinalIgnoreCase)
                        && !publicPrefixes.Any(prefix => p.Equals(prefix, StringComparison.OrdinalIgnoreCase) || p.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase)))
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();
        Assert.True(open.Count == 0, "Open without signing in: " + string.Join(", ", open));
    }

    [Fact]
    public void Every_form_that_changes_something_checks_the_antiforgery_token()
    {
        // The API takes API keys and refuses cross-site writes signed in by cookie (AccessMiddleware); webhooks are signed;
        // logout and ending a session check the token themselves; arriving after a company switch takes its one-use switch token; the portal's pay button only opens the provider's page.
        string[] checkedElsewhere = ["logout", "account/sessions/{id:guid}/end", "hooks/stripe", "hooks/paypal", "hooks/square", "companies/arrive"];
        string[] otherPrefixes = ["api", "_blazor", "portal", "pay", "give", "view"];
        var missing = app.App.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.IHttpMethodMetadata>()?.HttpMethods is { } methods
                        && methods.Any(m => m is not ("GET" or "HEAD" or "OPTIONS")))
            .Where(e => e.Metadata.GetMetadata<Microsoft.AspNetCore.Antiforgery.IAntiforgeryMetadata>() is not { RequiresValidation: true })
            .Select(e => e.RoutePattern.RawText!.TrimStart('/'))
            .Where(p => !checkedElsewhere.Contains(p, StringComparer.OrdinalIgnoreCase)
                        && !otherPrefixes.Any(prefix => p.Equals(prefix, StringComparison.OrdinalIgnoreCase) || p.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase)))
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();
        Assert.True(missing.Count == 0, "Changes without an antiforgery check: " + string.Join(", ", missing));
    }

    [Fact]
    public async Task Webhooks_take_small_bodies_and_refuse_without_saying_why()
    {
        // Anyone can call them, and the body is read before the signature is checked.
        var hooks = app.App.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.TrimStart('/').StartsWith("hooks/", StringComparison.Ordinal))
            .ToList();
        Assert.Equal(3, hooks.Count);
        Assert.All(hooks, e => Assert.True(
            e.Metadata.GetMetadata<Microsoft.AspNetCore.Http.Metadata.IRequestSizeLimitMetadata>()?.MaxRequestBodySize is { } most && most <= OpenBook.Web.Endpoints.OnlineEndpoints.MaxWebhookBytes,
            $"{e.RoutePattern.RawText} has no size limit."));

        using var anonymous = app.App.CreateClient();
        using var refused = await anonymous.PostAsync("/hooks/stripe", new StringContent("{}"));
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal("""{"code":"webhook.refused"}""", await refused.Content.ReadAsStringAsync());
    }

    [Fact]
    public void Every_api_path_belongs_to_an_area_or_is_closed_to_limited_keys_on_purpose()
    {
        string[] closed = ["/api/me", "/api/openapi", "/api/users", "/api/api-keys", "/api/webhooks", "/api/audit"];
        var outside = app.App.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Select(e => "/" + e.RoutePattern.RawText!.TrimStart('/'))
            .Where(p => p.StartsWith("/api/", StringComparison.Ordinal))
            .Where(p => OpenBook.Domain.Companies.ApiScopes.AreaOf(p) is null && !closed.Any(c => p.StartsWith(c, StringComparison.Ordinal)))
            .Distinct()
            .ToList();
        Assert.Empty(outside);
    }

    [Fact]
    public async Task Every_api_read_answers_in_an_empty_company()
    {
        var browser = app.Browser;
        var reads = app.App.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.TrimStart('/').StartsWith("api/", StringComparison.Ordinal)
                        && e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains("GET") == true)
            .Select(Fill)
            .ToList();
        Assert.True(reads.Count > 100, $"Only {reads.Count} reads found.");
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/api/me")).StatusCode); // the sign-in cookie reaches the API
        Assert.Empty(await FailingAsync(browser, reads));
    }


    [Fact]
    public async Task Every_form_post_answers_an_empty_form_about_a_record_that_does_not_exist()
    {
        var browser = app.Browser;
        var token = WebUtility.HtmlDecode(Token().Match(await browser.GetStringAsync("/settings/company")).Groups[1].Value);
        var posts = app.App.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => !e.RoutePattern.RawText!.TrimStart('/').StartsWith("api/", StringComparison.Ordinal)
                        && e.Metadata.GetMetadata<ComponentTypeMetadata>() is null
                        && e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains("POST") == true)
            .Select(Fill)
            // Signing out (this browser or its other sessions) would end the run.
            .Where(p => !p.Contains("logout", StringComparison.Ordinal) && !p.Contains("/sessions/", StringComparison.Ordinal))
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();
        Assert.True(posts.Count > 100, $"Only {posts.Count} form posts found.");

        var failed = new List<string>();
        foreach (var path in posts)
        {
            // Each post on its own clock (2026-11-26: one on PostgreSQL in CI never finished answering, and the client's
            // own 100 s timeout failed the test without saying which), so one that hangs names itself and the rest still run.
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try
            {
                var response = await browser.PostAsync(path, new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }), limit.Token);
                if ((int)response.StatusCode >= 500)
                    failed.Add($"{path} ({(int)response.StatusCode})");
            }
            catch (OperationCanceledException) when (limit.IsCancellationRequested)
            {
                failed.Add($"{path} (no answer in 30 s)");
            }
        }

        Assert.Empty(failed);
    }

    [Fact]
    public async Task Every_api_write_answers_an_empty_request_about_a_record_that_does_not_exist()
    {
        var browser = app.Browser;
        var writes = app.App.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.TrimStart('/').StartsWith("api/", StringComparison.Ordinal))
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? []).Where(m => m is "POST" or "PUT" or "DELETE").Select(m => (Method: m, Path: Fill(e))))
            .Distinct()
            .ToList();
        Assert.True(writes.Count > 200, $"Only {writes.Count} API writes found.");

        var failed = new List<string>();
        foreach (var (method, path) in writes)
        {
            foreach (var body in new[] { "{}", "" })
            {
                var response = await browser.SendAsync(new HttpRequestMessage(new HttpMethod(method), path)
                {
                    Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
                });
                if ((int)response.StatusCode >= 500)
                    failed.Add($"{method} {path} with \"{body}\" ({(int)response.StatusCode}) {(await response.Content.ReadAsStringAsync()).Split('\n')[0]}");
            }
        }

        Assert.Empty(failed);
    }

    [Fact]
    public async Task Every_api_write_refuses_an_empty_item_in_a_list()
    {
        var writes = app.App.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.TrimStart('/').StartsWith("api/", StringComparison.Ordinal))
            .Select(e => (Endpoint: e, Body: e.Metadata.GetMetadata<IAcceptsMetadata>()?.RequestType))
            .Where(x => x.Body?.Assembly.GetName().Name?.StartsWith("OpenBook.", StringComparison.Ordinal) == true)
            .SelectMany(x => x.Body!.GetProperties().Where(p => p.CanWrite && p.PropertyType.IsGenericType && p.PropertyType.GenericTypeArguments is [{ IsValueType: false }] && p.PropertyType.IsAssignableTo(typeof(System.Collections.IEnumerable)))
                .Select(p => (x.Endpoint, List: JsonNamingPolicy.CamelCase.ConvertName(p.Name))))
            .ToList();
        Assert.True(writes.Count > 40, $"Only {writes.Count} lists in API requests found.");

        var failed = new List<string>();
        foreach (var (endpoint, list) in writes)
        {
            var method = endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods[0];
            var response = await app.Browser.SendAsync(new HttpRequestMessage(new HttpMethod(method), Fill(endpoint))
            {
                Content = new StringContent($"{{\"{list}\":[null]}}", System.Text.Encoding.UTF8, "application/json"),
            });
            var answer = await response.Content.ReadAsStringAsync();
            if (response.StatusCode != HttpStatusCode.BadRequest || !answer.Contains("request.null_item", StringComparison.Ordinal))
                failed.Add($"{method} {Fill(endpoint)} {list}: {(int)response.StatusCode} {answer.Split('\n')[0]}");
        }

        Assert.Empty(failed);
    }

    [Fact]
    public async Task A_form_with_fields_left_out_or_unreadable_gets_a_message()
    {
        var browser = app.Browser;
        async Task<string> Post(string page, Dictionary<string, string> fields)
        {
            fields["__RequestVerificationToken"] = WebUtility.HtmlDecode(Token().Match(await browser.GetStringAsync("/settings/company")).Groups[1].Value);
            var response = await browser.PostAsync(page, new FormUrlEncodedContent(fields));
            Assert.True((int)response.StatusCode < 400, $"{page} answered {(int)response.StatusCode}");
            return WebUtility.UrlDecode(response.Headers.Location?.OriginalString) ?? await response.Content.ReadAsStringAsync();
        }

        // A list with no rows on the page posts nothing at all for it.
        Assert.Contains("role=\"alert\"", await Post("/sales-tax/codes/new", new() { ["_handler"] = "code", ["Input.Name"] = "Austin" }), StringComparison.Ordinal);
        Assert.Contains("role=\"alert\"", await Post("/inventory/adjustments/new", new() { ["_handler"] = "adjustment", ["Input.Date"] = "2026-03-15" }), StringComparison.Ordinal);
        Assert.Contains("role=\"alert\"", await Post("/inventory/transfers/new", new() { ["_handler"] = "transfer", ["Input.Date"] = "2026-03-15" }), StringComparison.Ordinal);

        Assert.StartsWith("/nonprofit/allocations?error=", await Post("/nonprofit/allocations/rules", new() { ["name"] = "Rent", ["percent:0"] = "a third" }), StringComparison.Ordinal);
        Assert.StartsWith("/nonprofit/grants/01a00000-0000-7000-8000-000000000001?error=",
            await Post("/nonprofit/grants/01a00000-0000-7000-8000-000000000001/budget", new() { ["account:0"] = "01a00000-0000-7000-8000-000000000001", ["amount:0"] = "a lot" }), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Go_to_answers_when_its_longest_text_ends_in_half_an_emoji()
    {
        var text = Uri.EscapeDataString(new string('a', 99) + "\U0001F600");
        Assert.Equal(HttpStatusCode.OK, (await app.Browser.GetAsync("/go/find?q=" + text)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await app.Browser.GetAsync("/go?q=" + text)).StatusCode);
    }

    // The route with an id nothing has, a year, or a word where it takes a parameter.
    private static string Fill(RouteEndpoint endpoint) =>
        "/" + string.Join('/', endpoint.RoutePattern.PathSegments.Select(segment => string.Concat(segment.Parts.Select(part => part switch
        {
            RoutePatternLiteralPart literal => literal.Content,
            RoutePatternParameterPart { ParameterPolicies: var policies } when policies.Any(p => p.Content == "guid") => "01a00000-0000-7000-8000-000000000001",
            RoutePatternParameterPart { ParameterPolicies: var policies } when policies.Any(p => p.Content == "int") => "2026",
            RoutePatternParameterPart => "nothing-here",
            _ => "",
        }))));

    private IEnumerable<RouteEndpoint> Pages() =>
        app.App.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<ComponentTypeMetadata>() is not null);

    private static async Task<List<string>> FailingAsync(HttpClient browser, IEnumerable<string> pages)
    {
        var failed = new List<string>();
        foreach (var page in pages.Distinct().Order(StringComparer.Ordinal))
        {
            var response = await browser.GetAsync(page);
            if ((int)response.StatusCode >= 500)
                failed.Add($"{page} ({(int)response.StatusCode})");
        }

        return failed;
    }
}
