using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Companies;
using OpenBook.Domain.Companies;
using OpenBook.Web.Security;

namespace OpenBook.Integration.Tests;

/// <summary>The whole web app on a temporary company file: API keys, role checks, OpenAPI and the health probe.</summary>
public sealed class ApiAccessTests : IAsyncLifetime
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"openbook-api-{Guid.NewGuid():N}");
    private WebTestDatabase _database = null!;
    private WebApplicationFactory<Program> _app = null!;
    private readonly Dictionary<UserRole, string> _tokens = [];

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_folder);
        _database = new WebTestDatabase(_folder, "api.db");
        await _database.CreateAsync();
        _app = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            _database.Apply(b);
            b.UseSetting("OpenBook:DataProtectionKeys", Path.Combine(_folder, "keys"));
            b.UseEnvironment("Development");
        });
        _ = _app.Server; // starts the host, which migrates the database

        await using var scope = _app.Services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var owner = await sp.GetRequiredService<CompanySetupService>().SetUpAsync(
            new SetUpCompanyCommand("Api Co", BusinessType.SoleProprietorship, "USD", 1, "owner", "correct horse battery"));
        _tokens[UserRole.Admin] = (await sp.GetRequiredService<ApiKeyService>().CreateAsync(owner.Id, "admin")).Token;
        foreach (var role in new[] { UserRole.ViewOnly, UserRole.Standard, UserRole.Accountant })
        {
            var user = await sp.GetRequiredService<UserService>().CreateAsync(role.ToString().ToLowerInvariant(), "a long password", role);
            _tokens[role] = (await sp.GetRequiredService<ApiKeyService>().CreateAsync(user.Id, "test")).Token;
        }
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        SqliteConnection.ClearAllPools();
        await _database.DropAsync();
        TestFolder.Delete(_folder);
    }

    private HttpClient Client(UserRole? role)
    {
        var client = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        if (role is { } r)
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _tokens[r]);
        return client;
    }

    [Fact]
    public async Task A_key_of_a_user_with_a_permission_set_reaches_only_its_areas()
    {
        string token;
        await using (var scope = _app.Services.CreateAsyncScope())
        {
            var sp = scope.ServiceProvider;
            var set = await sp.GetRequiredService<PermissionSetService>().CreateAsync("Sales clerk", null,
                new Dictionary<string, UserRole> { ["sales"] = UserRole.Standard, ["reports"] = UserRole.ViewOnly });
            var pat = await sp.GetRequiredService<UserService>().CreateAsync("pat", "a long password", UserRole.ViewOnly);
            await sp.GetRequiredService<UserService>().AssignPermissionSetAsync(pat.Id, set.Id);
            token = (await sp.GetRequiredService<ApiKeyService>().CreateAsync(pat.Id, "script")).Token;
        }

        var client = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/customers")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/api/customers", new { displayName = "Shop" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/me")).StatusCode);
        var banking = await client.GetAsync("/api/banking/rules");
        Assert.Equal(HttpStatusCode.Forbidden, banking.StatusCode);
        Assert.Contains("access to banking", await banking.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/users")).StatusCode);
        Assert.Equal("/access-denied?needed=ViewOnly&area=banking", (await client.GetAsync("/banking")).Headers.Location!.OriginalString);

        // Search answers everyone, leaving out what the set can't view.
        Assert.Equal(HttpStatusCode.Created, (await Client(UserRole.Accountant).PostAsJsonAsync("/api/accounts", new { name = "Shop fittings", type = "Expense" })).StatusCode);
        var found = await client.GetStringAsync("/api/search?q=shop");
        Assert.Contains("\"Shop\"", found, StringComparison.Ordinal);
        Assert.DoesNotContain("Shop fittings", found, StringComparison.Ordinal);
        Assert.Contains("Shop fittings", await Client(UserRole.ViewOnly).GetStringAsync("/api/search?q=shop"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Requests_without_a_valid_key_are_refused()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client(null).GetAsync("/api/customers")).StatusCode);

        var bad = Client(null);
        bad.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "obk_not-a-real-key");
        var response = await bad.GetAsync("/api/customers");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Bearer", response.Headers.WwwAuthenticate.Single().Scheme);
    }

    [Theory]
    [InlineData(UserRole.ViewOnly, HttpStatusCode.OK, HttpStatusCode.Forbidden)]
    [InlineData(UserRole.Standard, HttpStatusCode.OK, HttpStatusCode.Created)]
    public async Task Reading_needs_any_role_and_changing_needs_standard(UserRole role, HttpStatusCode read, HttpStatusCode write)
    {
        var client = Client(role);
        Assert.Equal(read, (await client.GetAsync("/api/customers")).StatusCode);
        var created = await client.PostAsJsonAsync("/api/customers", new { displayName = $"Customer of {role}" });
        Assert.Equal(write, created.StatusCode);
    }

    [Fact]
    public async Task Journal_entries_posted_through_the_api_carry_classes_locations_and_tags()
    {
        Guid bank, sales, consulting, east, rush;
        await using (var scope = _app.Services.CreateAsyncScope())
        {
            var sp = scope.ServiceProvider;
            var accounts = sp.GetRequiredService<OpenBook.Application.Accounts.AccountService>();
            bank = (await accounts.CreateAsync(new OpenBook.Application.Accounts.CreateAccountCommand("Api Checking", OpenBook.Domain.Accounts.AccountType.Bank))).Id;
            sales = (await accounts.CreateAsync(new OpenBook.Application.Accounts.CreateAccountCommand("Api Sales", OpenBook.Domain.Accounts.AccountType.Income))).Id;
            var segments = sp.GetRequiredService<OpenBook.Application.Segments.SegmentService>();
            consulting = (await segments.CreateAsync(OpenBook.Domain.Segments.SegmentKind.Class, "Consulting")).Id;
            east = (await segments.CreateAsync(OpenBook.Domain.Segments.SegmentKind.Location, "East")).Id;
            rush = (await segments.CreateAsync(OpenBook.Domain.Segments.SegmentKind.Tag, "Rush")).Id;
        }

        var response = await Client(UserRole.Accountant).PostAsJsonAsync("/api/journal-entries", new
        {
            date = "2026-10-01",
            lines = new object[] { new { accountId = bank, debit = 50m, credit = 0m }, new { accountId = sales, debit = 0m, credit = 50m, classId = consulting } },
            locationId = east,
            tagIds = new[] { rush },
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var id = (await response.Content.ReadFromJsonAsync<Dictionary<string, System.Text.Json.JsonElement>>())!["id"].GetGuid();

        await using var check = _app.Services.CreateAsyncScope();
        var store = check.ServiceProvider.GetRequiredService<OpenBook.Application.ILedgerStore>();
        var lineSegments = await store.GetLineSegmentsAsync([id], default);
        Assert.Equal(2, lineSegments.Count);
        Assert.All(lineSegments, s => Assert.Equal(east, s.LocationId));
        Assert.Single(lineSegments, s => s.ClassId == consulting);
        Assert.Equal(rush, (await store.GetEntryTagsAsync([id], default)).Single().TagId);
    }

    [Fact]
    public async Task The_books_need_an_accountant_and_people_need_an_admin()
    {
        var entry = new { date = "2026-10-01", lines = Array.Empty<object>() };
        Assert.Equal(HttpStatusCode.Forbidden, (await Client(UserRole.Standard).PostAsJsonAsync("/api/journal-entries", entry)).StatusCode);
        // An accountant gets past the role check to validation (no lines).
        Assert.Equal(HttpStatusCode.BadRequest, (await Client(UserRole.Accountant).PostAsJsonAsync("/api/journal-entries", entry)).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await Client(UserRole.Accountant).GetAsync("/api/users")).StatusCode);
        var users = await Client(UserRole.Admin).GetFromJsonAsync<List<Dictionary<string, object>>>("/api/users");
        Assert.Equal(4, users!.Count);

        var me = await Client(UserRole.Standard).GetFromJsonAsync<Dictionary<string, object>>("/api/me");
        Assert.Equal("standard", me!["username"].ToString());
    }

    [Fact]
    public async Task Everyone_manages_their_own_api_keys()
    {
        var client = Client(UserRole.ViewOnly);
        var created = await client.PostAsJsonAsync("/api/api-keys", new { name = "Script" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await created.Content.ReadFromJsonAsync<Dictionary<string, System.Text.Json.JsonElement>>();
        var token = body!["token"].GetString()!;

        var other = Client(null);
        other.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync("/api/me")).StatusCode);
        Assert.Equal(2, (await client.GetFromJsonAsync<List<object>>("/api/api-keys"))!.Count);

        var id = body["key"].GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/api-keys/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await other.GetAsync("/api/me")).StatusCode);
    }

    [Fact]
    public async Task The_openapi_description_and_health_probe_are_public()
    {
        var spec = await Client(null).GetStringAsync("/api/openapi/v1.json");
        Assert.Contains("OpenBook API", spec, StringComparison.Ordinal);
        Assert.Contains("\"bearer\"", spec, StringComparison.Ordinal);
        Assert.Contains("/api/sales/invoices", spec, StringComparison.Ordinal);
        Assert.Equal("\"ok\"", await Client(null).GetStringAsync("/healthz"));
    }

    [Fact]
    public async Task Every_response_refuses_framing_by_other_sites_and_sniffing()
    {
        var login = await Client(null).GetAsync("/login");
        Assert.Equal("nosniff", login.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("same-origin", login.Headers.GetValues("Referrer-Policy").Single());
        Assert.Equal("SAMEORIGIN", login.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal("frame-ancestors 'self'; base-uri 'self'; object-src 'none'", login.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("same-origin", login.Headers.GetValues("Cross-Origin-Opener-Policy").Single());
        Assert.StartsWith("camera=(self), microphone=()", login.Headers.GetValues("Permissions-Policy").Single(), StringComparison.Ordinal);
        // Which web server answers isn't anyone's business (the test server never says; Kestrel would).
        Assert.False(_app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.Server.Kestrel.Core.KestrelServerOptions>>().Value.AddServerHeader);
    }

    [Fact]
    public async Task Another_site_cannot_write_through_the_api_with_the_browsers_sign_in()
    {
        var browser = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var page = await browser.GetStringAsync("/login");
        var token = System.Text.RegularExpressions.Regex.Match(page, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
        var signIn = await browser.PostAsync("/login", new FormUrlEncodedContent(
        [
            new("_handler", "login"), new("__RequestVerificationToken", WebUtility.HtmlDecode(token)),
            new("Input.Username", "owner"), new("Input.Password", "correct horse battery"),
        ]));
        Assert.Equal(HttpStatusCode.Redirect, signIn.StatusCode);

        HttpRequestMessage Write(string? site)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "/api/accounts") { Content = JsonContent.Create(new { name = "Cross " + site, type = "Income" }) };
            if (site is not null)
                request.Headers.Add("Sec-Fetch-Site", site);
            return request;
        }

        // A form or script on another site, even one under the same domain: refused before anything is read.
        foreach (var site in new[] { "cross-site", "same-site" })
        {
            var refused = await browser.SendAsync(Write(site));
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.Contains("auth.cross_site", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        // OpenBook's own pages (capture.js), and a browser that doesn't say.
        Assert.Equal(HttpStatusCode.Created, (await browser.SendAsync(Write("same-origin"))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await browser.SendAsync(Write(null))).StatusCode);
        // Reading is unaffected, and so is a program with an API key, whatever it sends.
        var read = new HttpRequestMessage(HttpMethod.Get, "/api/accounts");
        read.Headers.Add("Sec-Fetch-Site", "cross-site");
        Assert.Equal(HttpStatusCode.OK, (await browser.SendAsync(read)).StatusCode);
        var program = Write("cross-site");
        program.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _tokens[UserRole.Accountant]);
        Assert.Equal(HttpStatusCode.Created, (await Client(null).SendAsync(program)).StatusCode);
    }

    [Fact]
    public async Task Many_items_change_at_once_through_the_api()
    {
        var client = Client(UserRole.Standard);
        var account = await (await Client(UserRole.Accountant).PostAsJsonAsync("/api/accounts", new { name = "Sales", type = "Income" }))
            .Content.ReadFromJsonAsync<Dictionary<string, System.Text.Json.JsonElement>>();
        var ids = new List<Guid>();
        foreach (var name in new[] { "Cup", "Saucer" })
        {
            var item = await (await client.PostAsJsonAsync("/api/items", new { name, type = "NonInventory", incomeAccountId = account!["id"].GetGuid(), rate = 10 }))
                .Content.ReadFromJsonAsync<Dictionary<string, System.Text.Json.JsonElement>>();
            ids.Add(item!["id"].GetGuid());
        }

        var body = new { itemIds = ids, change = new { type = "Inventory", price = new { kind = "Percent", value = 5 } } };
        var preview = await (await client.PostAsJsonAsync("/api/items/batch?dryRun=true", body)).Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        Assert.Equal(2, preview.GetProperty("changedCount").GetInt32());
        Assert.Equal("NonInventory", (await client.GetFromJsonAsync<System.Text.Json.JsonElement>($"/api/items/{ids[0]}")).GetProperty("type").GetString());

        var applied = await client.PostAsJsonAsync("/api/items/batch", body);
        Assert.Equal(HttpStatusCode.OK, applied.StatusCode);
        var cup = await client.GetFromJsonAsync<System.Text.Json.JsonElement>($"/api/items/{ids[0]}");
        Assert.Equal(("Inventory", 10.5m), (cup.GetProperty("type").GetString(), cup.GetProperty("rate").GetDecimal()));

        var empty = await client.PostAsJsonAsync("/api/items/batch", new { itemIds = ids, change = new { } });
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Client(UserRole.ViewOnly).PostAsJsonAsync("/api/items/batch", body)).StatusCode);
    }

    [Fact]
    public async Task Price_levels_and_rules_work_through_the_api()
    {
        var client = Client(UserRole.Standard);
        var level = await (await client.PostAsJsonAsync("/api/pricing/levels", new { name = "Wholesale", kind = "FixedPercent", percent = -10 }))
            .Content.ReadFromJsonAsync<Dictionary<string, System.Text.Json.JsonElement>>();
        var account = await (await Client(UserRole.Accountant).PostAsJsonAsync("/api/accounts", new { name = "Sales", type = "Income" }))
            .Content.ReadFromJsonAsync<Dictionary<string, System.Text.Json.JsonElement>>();
        var item = await (await client.PostAsJsonAsync("/api/items", new { name = "Widget", type = "Service", incomeAccountId = account!["id"].GetGuid(), rate = 50 }))
            .Content.ReadFromJsonAsync<Dictionary<string, System.Text.Json.JsonElement>>();
        var customer = await (await client.PostAsJsonAsync("/api/customers", new { displayName = "Shop", priceLevelId = level!["id"].GetGuid() }))
            .Content.ReadFromJsonAsync<Dictionary<string, System.Text.Json.JsonElement>>();

        var rule = await client.PostAsJsonAsync("/api/pricing/rules", new { name = "Sale", adjustment = "Amount", value = -5, items = Array.Empty<Guid>() });
        Assert.Equal(HttpStatusCode.Created, rule.StatusCode);
        var quote = await client.GetFromJsonAsync<Dictionary<string, System.Text.Json.JsonElement>>(
            $"/api/pricing/quote?itemId={item!["id"].GetGuid()}&customerId={customer!["id"].GetGuid()}");
        Assert.Equal(40m, quote!["price"].GetDecimal());
        Assert.Equal("Wholesale (-10%) + Sale (-5)", quote["source"].GetString());

        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync("/api/pricing/rounding", new { rounding = "Dollar" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Client(UserRole.Accountant).PutAsJsonAsync("/api/pricing/rounding", new { rounding = "Dollar" })).StatusCode);
    }

    [Fact]
    public async Task Classes_work_through_the_api()
    {
        var client = Client(UserRole.Standard);
        var created = await client.PostAsJsonAsync("/api/segments", new { kind = "Class", name = "Retail" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var parent = (await created.Content.ReadFromJsonAsync<Dictionary<string, System.Text.Json.JsonElement>>())!["id"].GetGuid();
        await client.PostAsJsonAsync("/api/segments", new { kind = "Class", name = "Stores", parentId = parent });
        var classes = await client.GetFromJsonAsync<List<Dictionary<string, System.Text.Json.JsonElement>>>("/api/segments?kind=Class");
        Assert.Contains(classes!, c => c["fullName"].GetString() == "Retail:Stores");

        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync("/api/segments/tracking", new { classes = true, locations = false, locationLabel = "Store" })).StatusCode);
        var tracking = await Client(UserRole.Accountant).PutAsJsonAsync("/api/segments/tracking", new { classes = true, locations = true, locationLabel = "Store" });
        Assert.Equal(HttpStatusCode.OK, tracking.StatusCode);
    }

    [Fact]
    public async Task Pages_send_users_without_the_role_to_the_access_denied_page()
    {
        // Sign in as the view-only user with the real form flow is long; the middleware is shared, so an API
        // key on a page request shows the same behaviour.
        var response = await Client(UserRole.ViewOnly).GetAsync("/settings/users");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/access-denied?needed=Admin", response.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task A_limited_key_reaches_only_its_areas()
    {
        string token;
        await using (var scope = _app.Services.CreateAsyncScope())
        {
            var sp = scope.ServiceProvider;
            var owner = (await sp.GetRequiredService<UserService>().ListAsync()).Single(u => u.Username == "owner");
            token = (await sp.GetRequiredService<ApiKeyService>().CreateAsync(owner.Id, "shop", scopes: ["sales:read", "reports:write"])).Token;
        }

        var client = Client(null);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/customers")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/reports/catalog")).StatusCode);
        var refused = await client.PostAsJsonAsync("/api/customers", new { displayName = "Not allowed" });
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Contains("auth.scope", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/vendors")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/api-keys", new { name = "escalate" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/users")).StatusCode);
    }

    [Fact]
    public async Task A_limited_key_of_an_admin_cannot_change_sign_in_settings()
    {
        string token;
        await using (var scope = _app.Services.CreateAsyncScope())
        {
            var sp = scope.ServiceProvider;
            var owner = (await sp.GetRequiredService<UserService>().ListAsync()).Single(u => u.Username == "owner");
            token = (await sp.GetRequiredService<ApiKeyService>().CreateAsync(owner.Id, "journal", scopes: ["ledger:write"])).Token;
        }

        var client = Client(null);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/accounts")).StatusCode);
        foreach (var path in new[] { "/api/settings/sign-in", "/api/settings/email", "/api/settings/online-payments", "/api/settings/document-reading", "/api/settings/plaid" })
        {
            var refused = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.Contains("auth.scope", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        var change = await client.PutAsJsonAsync("/api/settings/sign-in", new { twoFactorRequiredFrom = (string?)null });
        Assert.Equal(HttpStatusCode.Forbidden, change.StatusCode);
    }

    [Fact]
    public async Task A_device_can_ask_whether_it_was_removed_without_signing_in()
    {
        var response = await Client(null).GetAsync($"/capture/device-status/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("{\"revoked\":false}", await response.Content.ReadAsStringAsync());
    }
}

/// <summary>The access rules on their own: a pure function of path and method, so no web app or database.</summary>
public sealed class AccessRulesTests
{
    [Theory]
    [InlineData("/sales/invoices/new", "GET", UserRole.Standard)]
    [InlineData("/sales/invoices/0190a7a2-0000-7000-8000-000000000000", "GET", UserRole.ViewOnly)]
    [InlineData("/sales/invoices/0190a7a2-0000-7000-8000-000000000000", "POST", UserRole.Standard)]
    [InlineData("/sales/invoices/0190a7a2-0000-7000-8000-000000000000/charge-card", "POST", UserRole.Standard)]
    [InlineData("/sales/invoices/0190a7a2-0000-7000-8000-000000000000/auto-charge", "POST", UserRole.Standard)]
    [InlineData("/sales/invoices/0190a7a2-0000-7000-8000-000000000000/shipping", "POST", UserRole.Standard)]
    [InlineData("/api/sales/invoices/0190a7a2-0000-7000-8000-000000000000/shipping", "PUT", UserRole.Standard)]
    [InlineData("/sales/orders/pick", "GET", UserRole.ViewOnly)]
    [InlineData("/customers/0190a7a2-0000-7000-8000-000000000000/items", "POST", UserRole.Standard)]
    [InlineData("/api/customers/0190a7a2-0000-7000-8000-000000000000/items", "GET", UserRole.ViewOnly)]
    [InlineData("/api/customers/0190a7a2-0000-7000-8000-000000000000/items", "PUT", UserRole.Standard)]
    [InlineData("/purchases/orders/drop-ship/0190a7a2-0000-7000-8000-000000000000", "POST", UserRole.Standard)]
    [InlineData("/api/purchases/drop-ship/0190a7a2-0000-7000-8000-000000000000", "GET", UserRole.ViewOnly)]
    [InlineData("/api/purchases/drop-ship/0190a7a2-0000-7000-8000-000000000000", "POST", UserRole.Standard)]
    [InlineData("/sales/returns", "GET", UserRole.ViewOnly)]
    [InlineData("/sales/returns/save", "POST", UserRole.Standard)]
    [InlineData("/sales/returns/0190a7a2-0000-7000-8000-000000000000/receive", "POST", UserRole.Standard)]
    [InlineData("/sales/returns/0190a7a2-0000-7000-8000-000000000000/close", "POST", UserRole.Standard)]
    [InlineData("/api/sales/returns", "GET", UserRole.ViewOnly)]
    [InlineData("/api/sales/returns/0190a7a2-0000-7000-8000-000000000000/receive", "POST", UserRole.Standard)]
    [InlineData("/purchases/returns/save", "POST", UserRole.Standard)]
    [InlineData("/purchases/returns/0190a7a2-0000-7000-8000-000000000000/ship", "POST", UserRole.Standard)]
    [InlineData("/purchases/returns/0190a7a2-0000-7000-8000-000000000000/close", "POST", UserRole.Standard)]
    [InlineData("/api/purchases/returns", "POST", UserRole.Standard)]
    [InlineData("/api/purchases/returns/0190a7a2-0000-7000-8000-000000000000/ship", "POST", UserRole.Standard)]
    [InlineData("/api/sales/orders/shipping", "GET", UserRole.ViewOnly)]
    [InlineData("/sales/orders/0190a7a2-0000-7000-8000-000000000000/invoice", "POST", UserRole.Standard)]
    [InlineData("/sales/payments/0190a7a2-0000-7000-8000-000000000000/online-refund", "POST", UserRole.Standard)]
    [InlineData("/customers/0190a7a2-0000-7000-8000-000000000000/card/remove", "POST", UserRole.Standard)]
    [InlineData("/api/sales/payments/0190a7a2-0000-7000-8000-000000000000/online-refund", "POST", UserRole.Standard)]
    [InlineData("/api/sales/payments/0190a7a2-0000-7000-8000-000000000000/online-refunds", "GET", UserRole.ViewOnly)]
    [InlineData("/api/sales/invoices/0190a7a2-0000-7000-8000-000000000000/charge-card", "POST", UserRole.Standard)]
    [InlineData("/portal/obp_abc/card", "GET", UserRole.ViewOnly)]
    [InlineData("/portal/obp_abc/card/stop", "POST", UserRole.ViewOnly)]
    [InlineData("/pay/card", "GET", UserRole.ViewOnly)]
    [InlineData("/sales/invoices/0190a7a2-0000-7000-8000-000000000000/edit", "GET", UserRole.Standard)]
    [InlineData("/purchases/bills/0190a7a2-0000-7000-8000-000000000000/edit", "GET", UserRole.Standard)]
    [InlineData("/sales/receipts/0190a7a2-0000-7000-8000-000000000000/edit", "GET", UserRole.Standard)]
    [InlineData("/sales/credit-memos/0190a7a2-0000-7000-8000-000000000000/edit", "GET", UserRole.Standard)]
    [InlineData("/purchases/vendor-credits/0190a7a2-0000-7000-8000-000000000000/edit", "GET", UserRole.Standard)]
    [InlineData("/banking/transactions/0190a7a2-0000-7000-8000-000000000000/edit", "GET", UserRole.Standard)]
    [InlineData("/banking/transfers/0190a7a2-0000-7000-8000-000000000000/edit", "GET", UserRole.Standard)]
    [InlineData("/sales/payments/0190a7a2-0000-7000-8000-000000000000/edit", "GET", UserRole.Standard)]
    [InlineData("/purchases/payments/0190a7a2-0000-7000-8000-000000000000/edit", "GET", UserRole.Standard)]
    [InlineData("/sales/recurring/0190a7a2-0000-7000-8000-000000000000", "GET", UserRole.Standard)]
    [InlineData("/journal", "GET", UserRole.ViewOnly)]
    [InlineData("/journal/new", "GET", UserRole.Accountant)]
    [InlineData("/accounts", "POST", UserRole.Accountant)]
    [InlineData("/settings", "GET", UserRole.ViewOnly)]
    [InlineData("/settings/company", "GET", UserRole.Accountant)]
    [InlineData("/settings/company", "POST", UserRole.Accountant)]
    [InlineData("/settings/api-keys", "POST", UserRole.ViewOnly)]
    [InlineData("/settings/users", "GET", UserRole.Admin)]
    [InlineData("/drafts", "GET", UserRole.ViewOnly)]
    [InlineData("/drafts/discard", "POST", UserRole.ViewOnly)]
    [InlineData("/drafts/restore", "POST", UserRole.ViewOnly)]
    [InlineData("/drafts/everyone", "GET", UserRole.Admin)]
    [InlineData("/drafts/give", "POST", UserRole.Admin)]
    [InlineData("/drafts/clear-discarded", "POST", UserRole.Admin)]
    [InlineData("/settings/permission-sets/new", "GET", UserRole.Admin)]
    [InlineData("/api/settings/sign-in/sso", "PUT", UserRole.Admin)]
    [InlineData("/login/sso", "GET", UserRole.ViewOnly)]
    [InlineData("/login", "POST", UserRole.ViewOnly)]
    [InlineData("/login/two-factor", "POST", UserRole.ViewOnly)]
    [InlineData("/login/sso/done", "GET", UserRole.ViewOnly)]
    [InlineData("/api/users/permission-sets", "POST", UserRole.Admin)]
    [InlineData("/settings/sign-in", "GET", UserRole.Admin)]
    [InlineData("/settings/sign-in", "POST", UserRole.Admin)]
    [InlineData("/api/settings/sign-in", "GET", UserRole.Admin)]
    [InlineData("/api/settings/sign-in", "PUT", UserRole.Admin)]
    [InlineData("/api/users/0190a7a2-0000-7000-8000-000000000000/two-factor", "DELETE", UserRole.Admin)]
    [InlineData("/api/users/passkeys", "GET", UserRole.Admin)]
    [InlineData("/api/users/0190a7a2-0000-7000-8000-000000000000/passkeys/0190a7a2-0000-7000-8000-000000000001/approve", "POST", UserRole.Admin)]
    [InlineData("/api/users/0190a7a2-0000-7000-8000-000000000000/passkeys/0190a7a2-0000-7000-8000-000000000001", "DELETE", UserRole.Admin)]
    [InlineData("/settings/sign-in/devices/0190a7a2-0000-7000-8000-000000000000/0190a7a2-0000-7000-8000-000000000001/approve", "POST", UserRole.Admin)]
    [InlineData("/settings/sign-in/devices/0190a7a2-0000-7000-8000-000000000000/0190a7a2-0000-7000-8000-000000000001/remove", "POST", UserRole.Admin)]
    [InlineData("/account/two-factor", "POST", UserRole.ViewOnly)]
    [InlineData("/invite/obi_x", "POST", UserRole.ViewOnly)]
    [InlineData("/companies/arrive", "POST", UserRole.ViewOnly)]
    [InlineData("/settings/companies", "GET", UserRole.Admin)]
    [InlineData("/settings/companies/open", "POST", UserRole.Admin)]
    [InlineData("/settings/companies/new", "POST", UserRole.Admin)]
    [InlineData("/settings/companies/connections-on", "POST", UserRole.Admin)]
    [InlineData("/settings/users/0190a7a2-0000-7000-8000-000000000000", "POST", UserRole.Admin)]
    [InlineData("/api/users/invites", "POST", UserRole.Admin)]
    [InlineData("/api/users/0190a7a2-0000-7000-8000-000000000000/details", "PUT", UserRole.Admin)]
    [InlineData("/backup/download", "GET", UserRole.Admin)]
    [InlineData("/reports/profit-and-loss", "GET", UserRole.ViewOnly)]
    [InlineData("/reports/saved", "POST", UserRole.ViewOnly)]
    [InlineData("/reports/budgets/0190a7a2-0000-7000-8000-000000000000", "POST", UserRole.Accountant)]
    [InlineData("/api/sales/invoices", "GET", UserRole.ViewOnly)]
    [InlineData("/api/sales/invoices", "POST", UserRole.Standard)]
    [InlineData("/api/sales/invoices/0190a7a2-0000-7000-8000-000000000000", "PUT", UserRole.Standard)]
    [InlineData("/api/purchases/bills/0190a7a2-0000-7000-8000-000000000000", "PUT", UserRole.Standard)]
    [InlineData("/api/purchases/bills/0190a7a2-0000-7000-8000-000000000000/from-order", "PUT", UserRole.Standard)]
    [InlineData("/api/sales/receipts/0190a7a2-0000-7000-8000-000000000000", "PUT", UserRole.Standard)]
    [InlineData("/api/sales/credit-memos/0190a7a2-0000-7000-8000-000000000000", "PUT", UserRole.Standard)]
    [InlineData("/api/purchases/vendor-credits/0190a7a2-0000-7000-8000-000000000000", "PUT", UserRole.Standard)]
    [InlineData("/api/banking/transactions/0190a7a2-0000-7000-8000-000000000000", "PUT", UserRole.Standard)]
    [InlineData("/api/banking/transfers/0190a7a2-0000-7000-8000-000000000000", "PUT", UserRole.Standard)]
    [InlineData("/api/sales/payments/0190a7a2-0000-7000-8000-000000000000", "PUT", UserRole.Standard)]
    [InlineData("/api/purchases/payments/0190a7a2-0000-7000-8000-000000000000", "PUT", UserRole.Standard)]
    [InlineData("/api/accounts", "GET", UserRole.ViewOnly)]
    [InlineData("/api/accounts", "POST", UserRole.Accountant)]
    [InlineData("/api/webhooks", "GET", UserRole.Admin)]
    [InlineData("/api/backup", "GET", UserRole.Admin)]
    [InlineData("/journal/import", "GET", UserRole.Accountant)]
    [InlineData("/import/quickbooks", "GET", UserRole.Accountant)]
    [InlineData("/api/import/iif", "POST", UserRole.Accountant)]
    [InlineData("/export/download", "GET", UserRole.Admin)]
    [InlineData("/api/export", "GET", UserRole.Admin)]
    [InlineData("/erase/customers/0190a7a2-0000-7000-8000-000000000000", "GET", UserRole.Admin)]
    [InlineData("/erase/vendors/0190a7a2-0000-7000-8000-000000000000/confirm", "POST", UserRole.Admin)]
    [InlineData("/api/erase/customers/0190a7a2-0000-7000-8000-000000000000", "POST", UserRole.Admin)]
    [InlineData("/api/erase/vendors/0190a7a2-0000-7000-8000-000000000000", "POST", UserRole.Admin)]
    [InlineData("/notes", "POST", UserRole.Standard)]
    [InlineData("/api/notes/invoice/0190a7a2-0000-7000-8000-000000000000", "GET", UserRole.ViewOnly)]
    [InlineData("/accounts/0190a7a2-0000-7000-8000-000000000000/register", "GET", UserRole.ViewOnly)]
    [InlineData("/accounts/0190a7a2-0000-7000-8000-000000000000/register", "POST", UserRole.Accountant)]
    [InlineData("/pricing", "GET", UserRole.ViewOnly)]
    [InlineData("/pricing/levels/new", "GET", UserRole.Standard)]
    [InlineData("/pricing/levels/0190a7a2-0000-7000-8000-000000000000/prices", "POST", UserRole.Standard)]
    [InlineData("/pricing/levels/0190a7a2-0000-7000-8000-000000000000/add", "POST", UserRole.Standard)]
    [InlineData("/pricing/levels/0190a7a2-0000-7000-8000-000000000000/customers", "POST", UserRole.Standard)]
    [InlineData("/api/pricing/levels/0190a7a2-0000-7000-8000-000000000000/customers", "PUT", UserRole.Standard)]
    [InlineData("/pricing/rounding", "POST", UserRole.Accountant)]
    [InlineData("/api/pricing/rules", "POST", UserRole.Standard)]
    [InlineData("/api/pricing/quote", "GET", UserRole.ViewOnly)]
    [InlineData("/api/pricing/rounding", "PUT", UserRole.Accountant)]
    [InlineData("/import/migrate", "GET", UserRole.Accountant)]
    [InlineData("/api/import/migrate/GnuCash", "POST", UserRole.Accountant)]
    [InlineData("/backup/schedule", "POST", UserRole.Admin)]
    [InlineData("/backup/schedule/cloud", "POST", UserRole.Admin)]
    [InlineData("/api/backup/schedule", "PUT", UserRole.Admin)]
    [InlineData("/segments", "GET", UserRole.ViewOnly)]
    [InlineData("/segments", "POST", UserRole.Standard)]
    [InlineData("/segments/tags", "POST", UserRole.Standard)]
    [InlineData("/segments/tracking", "POST", UserRole.Accountant)]
    [InlineData("/segments/reclassify", "GET", UserRole.Accountant)]
    [InlineData("/api/segments", "POST", UserRole.Standard)]
    [InlineData("/api/segments/tracking", "PUT", UserRole.Accountant)]
    [InlineData("/api/segments/reclassify", "POST", UserRole.Accountant)]
    [InlineData("/purchases/orders/0190a7a2-0000-7000-8000-000000000000", "GET", UserRole.ViewOnly)]
    [InlineData("/purchases/orders/0190a7a2-0000-7000-8000-000000000000/receive", "POST", UserRole.Standard)]
    [InlineData("/sales/approvals", "GET", UserRole.Accountant)]
    [InlineData("/sales/approvals/estimates/0190a7a2-0000-7000-8000-000000000000", "POST", UserRole.Accountant)]
    [InlineData("/api/sales/approvals", "GET", UserRole.Accountant)]
    [InlineData("/api/sales/approvals/orders/0190a7a2-0000-7000-8000-000000000000/approve", "POST", UserRole.Accountant)]
    [InlineData("/sales/estimates/0190a7a2-0000-7000-8000-000000000000", "GET", UserRole.ViewOnly)]
    [InlineData("/payroll", "GET", UserRole.Accountant)]
    [InlineData("/payroll/employees/0190a7a2-0000-7000-8000-000000000000", "GET", UserRole.Accountant)]
    [InlineData("/payroll/paychecks/0190a7a2-0000-7000-8000-000000000000/approve", "POST", UserRole.Accountant)]
    [InlineData("/payroll/turn-on", "POST", UserRole.Accountant)]
    [InlineData("/payroll/runs/0190a7a2-0000-7000-8000-000000000000/approve", "POST", UserRole.Accountant)]
    [InlineData("/payroll/runs/0190a7a2-0000-7000-8000-000000000000/email", "POST", UserRole.Accountant)]
    [InlineData("/payroll/paychecks/0190a7a2-0000-7000-8000-000000000000/stub", "GET", UserRole.Accountant)]
    [InlineData("/payroll/liabilities", "GET", UserRole.Accountant)]
    [InlineData("/payroll/direct-deposit", "GET", UserRole.Accountant)]
    [InlineData("/payroll/direct-deposit/file", "POST", UserRole.Accountant)]
    [InlineData("/payroll/direct-deposit/files/0190a7a2-0000-7000-8000-000000000000", "GET", UserRole.Accountant)]
    [InlineData("/payroll/employees/0190a7a2-0000-7000-8000-000000000000/direct-deposit", "POST", UserRole.Accountant)]
    [InlineData("/payroll/payments", "POST", UserRole.Accountant)]
    [InlineData("/payroll/quarters/2026/1/filed", "POST", UserRole.Accountant)]
    [InlineData("/payroll/quarters/2026/1/dol4.csv", "GET", UserRole.Accountant)]
    [InlineData("/payroll/settings/filing", "POST", UserRole.Accountant)]
    [InlineData("/payroll/years/2026", "GET", UserRole.Accountant)]
    [InlineData("/payroll/years/2026/w2.txt", "GET", UserRole.Accountant)]
    [InlineData("/payroll/years/2026/w2-copies.pdf", "GET", UserRole.Accountant)]
    [InlineData("/payroll/years/2026/filed", "POST", UserRole.Accountant)]
    [InlineData("/payroll/years/2026/email-w2s", "POST", UserRole.Accountant)]
    [InlineData("/payroll/settings/w2", "POST", UserRole.Accountant)]
    [InlineData("/payroll/settings/state", "POST", UserRole.Accountant)]
    [InlineData("/payroll/settings/efile", "POST", UserRole.Accountant)]
    [InlineData("/payroll/settings/employer", "POST", UserRole.Accountant)]
    [InlineData("/payroll/import", "GET", UserRole.Accountant)]
    [InlineData("/payroll/compare", "GET", UserRole.Accountant)]
    [InlineData("/payroll/compare", "POST", UserRole.Accountant)]
    [InlineData("/payroll/quarters/2026/1/941.xml", "GET", UserRole.Accountant)]
    [InlineData("/payroll/years/2026/940.xml", "GET", UserRole.Accountant)]
    [InlineData("/payroll/employees/0190a7a2-0000-7000-8000-000000000000/w2-consent", "POST", UserRole.Accountant)]
    [InlineData("/api/payroll/paychecks", "GET", UserRole.Accountant)]
    [InlineData("/sales/territories", "GET", UserRole.ViewOnly)]
    [InlineData("/sales/territories", "POST", UserRole.Accountant)]
    [InlineData("/sales/territories/0190a7a2-0000-7000-8000-000000000000/customers", "POST", UserRole.Accountant)]
    [InlineData("/sales/territories/customer", "POST", UserRole.Accountant)]
    [InlineData("/api/sales/territories", "GET", UserRole.ViewOnly)]
    [InlineData("/api/sales/territories/customers/0190a7a2-0000-7000-8000-000000000000", "PUT", UserRole.Accountant)]
    [InlineData("/api/projects/workers/0190a7a2-0000-7000-8000-000000000000/territories", "PUT", UserRole.Accountant)]
    [InlineData("/purchases/approvals", "GET", UserRole.Accountant)]
    [InlineData("/purchases/approvals/settings", "POST", UserRole.Accountant)]
    [InlineData("/purchases/ach", "GET", UserRole.Accountant)]
    [InlineData("/purchases/ach/vendors/0190a7a2-0000-7000-8000-000000000000", "POST", UserRole.Accountant)]
    [InlineData("/api/purchases/ach/files", "GET", UserRole.Accountant)]
    [InlineData("/purchases/backup-withholding/vendors/0190a7a2-0000-7000-8000-000000000000", "POST", UserRole.Accountant)]
    [InlineData("/api/purchases/backup-withholding/vendors/0190a7a2-0000-7000-8000-000000000000", "PUT", UserRole.Accountant)]
    [InlineData("/settings/online-payments", "GET", UserRole.Admin)]
    [InlineData("/api/settings/online-payments", "PUT", UserRole.Admin)]
    [InlineData("/settings/plaid", "GET", UserRole.Admin)]
    [InlineData("/settings/plaid", "POST", UserRole.Admin)]
    [InlineData("/api/settings/plaid", "PUT", UserRole.Admin)]
    [InlineData("/settings/texts", "GET", UserRole.Admin)]
    [InlineData("/settings/texts", "POST", UserRole.Admin)]
    [InlineData("/settings/texts/test", "POST", UserRole.Admin)]
    [InlineData("/api/settings/texts", "GET", UserRole.Admin)]
    [InlineData("/api/settings/texts", "PUT", UserRole.Admin)]
    [InlineData("/settings/document-reading", "GET", UserRole.Admin)]
    [InlineData("/settings/custom-fields", "GET", UserRole.Accountant)]
    [InlineData("/settings/forms/0190a7a2-0000-7000-8000-000000000000", "POST", UserRole.Accountant)]
    [InlineData("/settings/forms/preview", "POST", UserRole.Accountant)]
    [InlineData("/customers/0190a7a2-0000-7000-8000-000000000000/form-design", "POST", UserRole.Standard)]
    [InlineData("/api/settings/form-designs", "POST", UserRole.Accountant)]
    [InlineData("/print", "GET", UserRole.ViewOnly)]
    [InlineData("/print/pdf", "POST", UserRole.Standard)]
    [InlineData("/print/queue", "POST", UserRole.Standard)]
    [InlineData("/api/print/queue", "GET", UserRole.ViewOnly)]
    [InlineData("/settings/forms/fonts/google", "POST", UserRole.Accountant)]
    [InlineData("/api/settings/form-fonts/google", "POST", UserRole.Accountant)]
    [InlineData("/api/customers/0190a7a2-0000-7000-8000-000000000000/form-design", "PUT", UserRole.Standard)]
    [InlineData("/settings/custom-fields/presets", "POST", UserRole.Accountant)]
    [InlineData("/custom-fields", "POST", UserRole.Standard)]
    [InlineData("/api/custom-fields/item/0190a7a2-0000-7000-8000-000000000000", "GET", UserRole.ViewOnly)]
    [InlineData("/api/custom-fields/item/0190a7a2-0000-7000-8000-000000000000", "PUT", UserRole.Standard)]
    [InlineData("/api/settings/custom-fields", "GET", UserRole.ViewOnly)]
    [InlineData("/api/settings/custom-fields", "POST", UserRole.Accountant)]
    [InlineData("/api/settings/document-reading", "PUT", UserRole.Admin)]
    [InlineData("/documents", "GET", UserRole.ViewOnly)]
    [InlineData("/documents/upload", "POST", UserRole.Standard)]
    [InlineData("/documents/0190a7a2-0000-7000-8000-000000000000/check", "POST", UserRole.Standard)]
    [InlineData("/documents/0190a7a2-0000-7000-8000-000000000000/columns", "POST", UserRole.Standard)]
    [InlineData("/api/documents/0190a7a2-0000-7000-8000-000000000000/columns", "POST", UserRole.Standard)]
    [InlineData("/documents/0190a7a2-0000-7000-8000-000000000000/products", "POST", UserRole.Standard)]
    [InlineData("/api/documents/0190a7a2-0000-7000-8000-000000000000/products", "POST", UserRole.Standard)]
    [InlineData("/api/documents/0190a7a2-0000-7000-8000-000000000000/check", "PUT", UserRole.Standard)]
    [InlineData("/documents/0190a7a2-0000-7000-8000-000000000000/check/payer", "POST", UserRole.Standard)]
    [InlineData("/api/documents/0190a7a2-0000-7000-8000-000000000000/check/payer", "PUT", UserRole.Standard)]
    [InlineData("/api/documents/0190a7a2-0000-7000-8000-000000000000/check/suggestion", "GET", UserRole.ViewOnly)]
    [InlineData("/api/documents/0190a7a2-0000-7000-8000-000000000000/payment", "POST", UserRole.Standard)]
    [InlineData("/api/documents/0190a7a2-0000-7000-8000-000000000000/gift", "POST", UserRole.Standard)]
    [InlineData("/sales/payments/new", "GET", UserRole.Standard)]
    [InlineData("/sales/payments/scan", "GET", UserRole.ViewOnly)]
    [InlineData("/sales/payments/scan", "POST", UserRole.Standard)]
    [InlineData("/api/documents", "POST", UserRole.Standard)]
    [InlineData("/portal/obp_abc/invoices/0190a7a2-0000-7000-8000-000000000000/pay", "POST", UserRole.ViewOnly)]
    [InlineData("/hooks/stripe", "POST", UserRole.ViewOnly)]
    [InlineData("/purchases/receipts/upload", "POST", UserRole.Standard)]
    [InlineData("/purchases/receipts/new", "GET", UserRole.Standard)]
    [InlineData("/purchases/receipts/new", "POST", UserRole.Standard)]
    [InlineData("/sales/collections", "GET", UserRole.ViewOnly)]
    [InlineData("/sales/collections/late-fees", "POST", UserRole.Standard)]
    [InlineData("/sales/collections/settings", "GET", UserRole.Accountant)]
    [InlineData("/sales/collections/settings/reminders", "POST", UserRole.Accountant)]
    [InlineData("/api/sales/collections/settings", "GET", UserRole.ViewOnly)]
    [InlineData("/api/sales/collections/settings/late-fees", "PUT", UserRole.Accountant)]
    [InlineData("/sales/write-offs/new", "GET", UserRole.Standard)]
    [InlineData("/sales/commissions", "GET", UserRole.Accountant)]
    [InlineData("/sales/commissions/settings", "GET", UserRole.Accountant)]
    [InlineData("/sales/commissions/runs", "POST", UserRole.Accountant)]
    [InlineData("/sales/commissions/rates", "POST", UserRole.Accountant)]
    [InlineData("/api/sales/commissions/runs", "GET", UserRole.Accountant)]
    [InlineData("/api/sales/commissions/runs", "POST", UserRole.Accountant)]
    [InlineData("/api/sales/reminders/send", "POST", UserRole.Standard)]
    [InlineData("/banking/connections", "GET", UserRole.Accountant)]
    [InlineData("/banking/connections/connect", "POST", UserRole.Accountant)]
    [InlineData("/banking/connections/plaid", "POST", UserRole.Accountant)]
    [InlineData("/banking/connections/plaid/link-token", "POST", UserRole.Accountant)]
    [InlineData("/banking/connections/0190a7a2-0000-7000-8000-000000000000/plaid/sign-in-token", "POST", UserRole.Accountant)]
    [InlineData("/banking/connections/0190a7a2-0000-7000-8000-000000000000/plaid/signed-in", "POST", UserRole.Accountant)]
    [InlineData("/api/banking/connections/0190a7a2-0000-7000-8000-000000000000/plaid/link-token", "POST", UserRole.Accountant)]
    [InlineData("/api/banking/connections/0190a7a2-0000-7000-8000-000000000000/plaid/signed-in", "POST", UserRole.Accountant)]
    [InlineData("/api/banking/connections/plaid", "POST", UserRole.Accountant)]
    [InlineData("/api/banking/connections", "GET", UserRole.Accountant)]
    [InlineData("/banking/positive-pay", "GET", UserRole.ViewOnly)]
    [InlineData("/banking/positive-pay/export", "POST", UserRole.Standard)]
    [InlineData("/banking/petty-cash", "GET", UserRole.ViewOnly)]
    [InlineData("/banking/petty-cash/new", "POST", UserRole.Standard)]
    [InlineData("/api/banking/petty-cash", "POST", UserRole.Standard)]
    [InlineData("/projects", "GET", UserRole.ViewOnly)]
    [InlineData("/projects", "POST", UserRole.Standard)]
    [InlineData("/projects/0190a7a2-0000-7000-8000-000000000000/milestones/1/bill", "POST", UserRole.Standard)]
    [InlineData("/projects/0190a7a2-0000-7000-8000-000000000000/budget-lines", "POST", UserRole.Standard)]
    [InlineData("/sales/channels/0190a7a2-0000-7000-8000-000000000000/payouts/move-tax", "POST", UserRole.Standard)]
    [InlineData("/nonprofit/grants/0190a7a2-0000-7000-8000-000000000000/federal", "POST", UserRole.Accountant)]
    [InlineData("/nonprofit/gifts/history/import", "POST", UserRole.Standard)]
    [InlineData("/give", "POST", UserRole.ViewOnly)]
    [InlineData("/time/claims", "POST", UserRole.Standard)]
    [InlineData("/time/claims/0190a7a2-0000-7000-8000-000000000000", "POST", UserRole.Standard)]
    [InlineData("/time/review/claims/0190a7a2-0000-7000-8000-000000000000/approve", "POST", UserRole.Accountant)]
    [InlineData("/time/review/claims/0190a7a2-0000-7000-8000-000000000000/return", "POST", UserRole.Accountant)]
    [InlineData("/sales/estimates/0190a7a2-0000-7000-8000-000000000000/retainage", "POST", UserRole.Standard)]
    [InlineData("/nonprofit/pledges/0190a7a2-0000-7000-8000-000000000000/email", "POST", UserRole.Standard)]
    [InlineData("/time/abc/stop", "POST", UserRole.Standard)]
    [InlineData("/mileage/rates", "POST", UserRole.Accountant)]
    [InlineData("/api/projects/mileage-rates", "PUT", UserRole.Accountant)]
    [InlineData("/api/projects/time", "POST", UserRole.Standard)]
    [InlineData("/nonprofit", "GET", UserRole.ViewOnly)]
    [InlineData("/nonprofit/releases", "POST", UserRole.Accountant)]
    [InlineData("/nonprofit/gifts", "POST", UserRole.Standard)]
    [InlineData("/nonprofit/gifts/0190a7a2-0000-7000-8000-000000000000/return", "POST", UserRole.Standard)]
    [InlineData("/nonprofit/gifts/0190a7a2-0000-7000-8000-000000000000/return/undo", "POST", UserRole.Standard)]
    [InlineData("/nonprofit/recurring", "POST", UserRole.Standard)]
    [InlineData("/nonprofit/pledges/new", "GET", UserRole.Standard)]
    [InlineData("/nonprofit/settings", "POST", UserRole.Accountant)]
    [InlineData("/nonprofit/grants/new", "GET", UserRole.Accountant)]
    [InlineData("/nonprofit/grants", "GET", UserRole.ViewOnly)]
    [InlineData("/api/nonprofit/gifts", "POST", UserRole.Standard)]
    [InlineData("/api/nonprofit/releases", "POST", UserRole.Accountant)]
    [InlineData("/api/nonprofit/purposes", "GET", UserRole.ViewOnly)]
    [InlineData("/assets", "GET", UserRole.ViewOnly)]
    [InlineData("/assets/depreciation", "POST", UserRole.Accountant)]
    [InlineData("/api/assets/loans", "GET", UserRole.ViewOnly)]
    [InlineData("/loans/abc/pay", "POST", UserRole.Accountant)]
    [InlineData("/dashboard/panels", "POST", UserRole.ViewOnly)]
    [InlineData("/reports/schedules", "GET", UserRole.Accountant)]
    [InlineData("/api/reports/schedules", "POST", UserRole.Accountant)]
    [InlineData("/reports/builder", "GET", UserRole.ViewOnly)]
    [InlineData("/settings/plugins", "GET", UserRole.Admin)]
    [InlineData("/settings/system", "GET", UserRole.Admin)]
    [InlineData("/settings/system/quit", "POST", UserRole.Admin)]
    [InlineData("/settings/system/connection-check", "POST", UserRole.Admin)]
    [InlineData("/settings/system/outside", "GET", UserRole.Admin)]
    [InlineData("/settings/system/outside/link-address", "POST", UserRole.Admin)]
    [InlineData("/settings/system/support-file", "GET", UserRole.Admin)]
    [InlineData("/account/sessions/end-others", "POST", UserRole.ViewOnly)]
    [InlineData("/time/rates", "GET", UserRole.ViewOnly)]
    [InlineData("/sales/channels", "GET", UserRole.ViewOnly)]
    [InlineData("/sales/channels/payouts/0190a7a2-0000-7000-8000-000000000000/post", "POST", UserRole.Standard)]
    [InlineData("/api/channels", "POST", UserRole.Standard)]
    [InlineData("/api/channels/connections/0190a7a2-0000-7000-8000-000000000000", "PUT", UserRole.Accountant)]
    [InlineData("/sales/channels/connections/0190a7a2-0000-7000-8000-000000000000/sync", "POST", UserRole.Accountant)]
    [InlineData("/settlements", "GET", UserRole.ViewOnly)]
    [InlineData("/settlements/new", "GET", UserRole.Standard)]
    [InlineData("/settlements/0190a7a2-0000-7000-8000-000000000000/edit", "GET", UserRole.Standard)]
    [InlineData("/settlements/0190a7a2-0000-7000-8000-000000000000/post", "POST", UserRole.Standard)]
    [InlineData("/settlements/carriers", "GET", UserRole.ViewOnly)]
    [InlineData("/settlements/carriers", "POST", UserRole.Accountant)]
    [InlineData("/settlements/carriers/0190a7a2-0000-7000-8000-000000000000/codes", "POST", UserRole.Accountant)]
    [InlineData("/settlements/import", "POST", UserRole.Standard)]
    [InlineData("/settlements/carriers/0190a7a2-0000-7000-8000-000000000000/shares", "POST", UserRole.Accountant)]
    [InlineData("/settlements/new/statement", "GET", UserRole.Standard)]
    [InlineData("/settlements/0190a7a2-0000-7000-8000-000000000000/confirm", "POST", UserRole.Standard)]
    [InlineData("/api/settlements/read", "POST", UserRole.Standard)]
    [InlineData("/api/settlements/import", "POST", UserRole.Standard)]
    [InlineData("/api/settlements", "POST", UserRole.Standard)]
    [InlineData("/api/settlements/carriers", "GET", UserRole.ViewOnly)]
    [InlineData("/api/settlements/carriers", "POST", UserRole.Accountant)]
    [InlineData("/api/settlements/carriers/0190a7a2-0000-7000-8000-000000000000/codes", "PUT", UserRole.Accountant)]
    [InlineData("/settlements/receipts", "GET", UserRole.ViewOnly)]
    [InlineData("/settlements/receipts/0190a7a2-0000-7000-8000-000000000000", "GET", UserRole.ViewOnly)]
    [InlineData("/settlements/receipts/new", "GET", UserRole.Standard)]
    [InlineData("/settlements/receipts/new", "POST", UserRole.Standard)]
    [InlineData("/settlements/receipts/0190a7a2-0000-7000-8000-000000000000/void", "POST", UserRole.Standard)]
    [InlineData("/api/settlements/receipts", "GET", UserRole.ViewOnly)]
    [InlineData("/api/settlements/receipts", "POST", UserRole.Standard)]
    [InlineData("/api/settlements/receipts/0190a7a2-0000-7000-8000-000000000000/void", "POST", UserRole.Standard)]
    [InlineData("/dispatch", "GET", UserRole.ViewOnly)]
    [InlineData("/dispatch/owners", "GET", UserRole.ViewOnly)]
    [InlineData("/dispatch/owners", "POST", UserRole.Accountant)]
    [InlineData("/dispatch/owners/0190a7a2-0000-7000-8000-000000000000/reserves", "POST", UserRole.Accountant)]
    [InlineData("/dispatch/trucks", "POST", UserRole.Standard)]
    [InlineData("/dispatch/trucks/0190a7a2-0000-7000-8000-000000000000", "POST", UserRole.Standard)]
    [InlineData("/dispatch/charges", "POST", UserRole.Standard)]
    [InlineData("/dispatch/charges/0190a7a2-0000-7000-8000-000000000000/void", "POST", UserRole.Standard)]
    [InlineData("/api/dispatch/owners", "POST", UserRole.Accountant)]
    [InlineData("/api/dispatch/owners/0190a7a2-0000-7000-8000-000000000000/reserves/0", "PUT", UserRole.Accountant)]
    [InlineData("/api/dispatch/trucks", "POST", UserRole.Standard)]
    [InlineData("/api/dispatch/charges", "POST", UserRole.Standard)]
    [InlineData("/dispatch/settlements/new", "GET", UserRole.Standard)]
    [InlineData("/dispatch/owners/0190a7a2-0000-7000-8000-000000000000/deductions", "POST", UserRole.Accountant)]
    [InlineData("/dispatch/interest", "POST", UserRole.Standard)]
    [InlineData("/dispatch/loads", "GET", UserRole.ViewOnly)]
    [InlineData("/dispatch/loads/new", "GET", UserRole.Standard)]
    [InlineData("/dispatch/loads/0190a7a2-0000-7000-8000-000000000000/edit", "GET", UserRole.Standard)]
    [InlineData("/dispatch/loads/0190a7a2-0000-7000-8000-000000000000/stops/1", "POST", UserRole.Standard)]
    [InlineData("/dispatch/loads/0190a7a2-0000-7000-8000-000000000000/status", "POST", UserRole.Standard)]
    [InlineData("/api/dispatch/loads", "POST", UserRole.Standard)]
    [InlineData("/dispatch/loads/0190a7a2-0000-7000-8000-000000000000/invoice", "POST", UserRole.Standard)]
    [InlineData("/dispatch/loads/0190a7a2-0000-7000-8000-000000000000/detention", "POST", UserRole.Standard)]
    [InlineData("/dispatch/owners/0190a7a2-0000-7000-8000-000000000000/pay", "POST", UserRole.Accountant)]
    [InlineData("/dispatch/charges/import", "GET", UserRole.Standard)]
    [InlineData("/dispatch/settlements/0190a7a2-0000-7000-8000-000000000000/pdf", "GET", UserRole.ViewOnly)]
    [InlineData("/dispatch/settlements/0190a7a2-0000-7000-8000-000000000000/email", "GET", UserRole.Standard)]
    [InlineData("/dispatch/charges/import", "POST", UserRole.Standard)]
    [InlineData("/api/dispatch/charges/import", "POST", UserRole.Standard)]
    [InlineData("/api/dispatch/owners/0190a7a2-0000-7000-8000-000000000000/pay", "PUT", UserRole.Accountant)]
    [InlineData("/dispatch/interest/0190a7a2-0000-7000-8000-000000000000/void", "POST", UserRole.Standard)]
    [InlineData("/api/dispatch/owners/0190a7a2-0000-7000-8000-000000000000/deductions/0", "PUT", UserRole.Accountant)]
    [InlineData("/api/dispatch/interest", "POST", UserRole.Standard)]
    [InlineData("/dispatch/settlements/0190a7a2-0000-7000-8000-000000000000/void", "POST", UserRole.Standard)]
    [InlineData("/api/dispatch/settlements/run", "POST", UserRole.Standard)]
    [InlineData("/api/dispatch/settlements/preview", "POST", UserRole.Standard)]
    [InlineData("/time/rates", "POST", UserRole.Accountant)]
    [InlineData("/time/people", "GET", UserRole.ViewOnly)]
    [InlineData("/time/people", "POST", UserRole.Accountant)]
    [InlineData("/time/lock", "POST", UserRole.Accountant)]
    [InlineData("/time/people/abc", "POST", UserRole.Accountant)]
    [InlineData("/api/projects/workers", "GET", UserRole.ViewOnly)]
    [InlineData("/api/projects/workers", "POST", UserRole.Accountant)]
    [InlineData("/api/projects/rates", "POST", UserRole.Accountant)]
    [InlineData("/api/projects/time/reprice", "POST", UserRole.Accountant)]
    [InlineData("/time/rates/reprice", "POST", UserRole.Accountant)]
    [InlineData("/account/sessions/0190a7a2-0000-7000-8000-000000000000/end", "POST", UserRole.ViewOnly)]
    [InlineData("/settings/plugins/sample/disable", "POST", UserRole.Admin)]
    [InlineData("/accountant/package", "GET", UserRole.Accountant)]
    [InlineData("/accountant/requests", "GET", UserRole.Accountant)]
    [InlineData("/accountant/requests.csv", "GET", UserRole.Accountant)]
    [InlineData("/accountant/requests/import", "POST", UserRole.Accountant)]
    [InlineData("/accountant/requests/0190a7a2-0000-7000-8000-000000000000/delete", "POST", UserRole.Accountant)]
    [InlineData("/api/accountant/1099-filing", "GET", UserRole.Accountant)]
    [InlineData("/api/accountant/1099-copies", "GET", UserRole.Accountant)]
    [InlineData("/reports/trial-balance-worksheet", "GET", UserRole.Accountant)]
    [InlineData("/reports/cash-forecast", "GET", UserRole.ViewOnly)]
    [InlineData("/reports/cash-forecast/scenarios", "POST", UserRole.Standard)]
    [InlineData("/sales/email/invoices/0190a7a2-0000-7000-8000-000000000000", "GET", UserRole.Standard)]
    [InlineData("/sales/email/invoices/0190a7a2-0000-7000-8000-000000000000/preview", "POST", UserRole.Standard)]
    [InlineData("/sales/email/invoices/0190a7a2-0000-7000-8000-000000000000/draft", "POST", UserRole.Standard)]
    [InlineData("/sales/text/invoices/0190a7a2-0000-7000-8000-000000000000", "GET", UserRole.Standard)]
    [InlineData("/sales/text/receipts/0190a7a2-0000-7000-8000-000000000000/preview", "POST", UserRole.Standard)]
    [InlineData("/customers/0190a7a2-0000-7000-8000-000000000000/text-settings", "POST", UserRole.Standard)]
    [InlineData("/api/sales/invoices/0190a7a2-0000-7000-8000-000000000000/text", "POST", UserRole.Standard)]
    [InlineData("/api/sales/invoices/0190a7a2-0000-7000-8000-000000000000/texts", "GET", UserRole.ViewOnly)]
    [InlineData("/api/customers/0190a7a2-0000-7000-8000-000000000000/text-settings", "PUT", UserRole.Standard)]
    [InlineData("/purchases/orders/0190a7a2-0000-7000-8000-000000000000/email", "GET", UserRole.Standard)]
    [InlineData("/nonprofit/statements/2026/0190a7a2-0000-7000-8000-000000000000/email/test", "POST", UserRole.Standard)]
    [InlineData("/settings/email-templates", "GET", UserRole.Accountant)]
    [InlineData("/settings/email-templates/invoice/preview", "POST", UserRole.Accountant)]
    [InlineData("/settings/email", "GET", UserRole.Admin)]
    [InlineData("/api/settings/email-templates/invoice", "GET", UserRole.ViewOnly)]
    [InlineData("/api/settings/email-templates/invoice", "PUT", UserRole.Accountant)]
    [InlineData("/sales/collections/settings/preview", "POST", UserRole.Accountant)]
    [InlineData("/sales/email-links/0190a7a2-0000-7000-8000-000000000000/revoke", "POST", UserRole.Standard)]
    [InlineData("/customers/0190a7a2-0000-7000-8000-000000000000/email-settings", "POST", UserRole.Standard)]
    [InlineData("/view/obd_token", "GET", UserRole.ViewOnly)]
    [InlineData("/_blazor/negotiate", "POST", UserRole.ViewOnly)]
    [InlineData("/_blazor", "GET", UserRole.ViewOnly)]
    [InlineData("/pay/done", "GET", UserRole.ViewOnly)]
    [InlineData("/api/reports/trial-balance-worksheet/table", "GET", UserRole.Accountant)]
    [InlineData("/api/reports/adjusting-entries/export", "GET", UserRole.Accountant)]
    [InlineData("/inventory/items.csv", "GET", UserRole.ViewOnly)]
    [InlineData("/nonprofit/households", "POST", UserRole.Standard)]
    [InlineData("/nonprofit/households/0190a7a2-0000-7000-8000-000000000000/members", "POST", UserRole.Standard)]
    [InlineData("/nonprofit/gifts/0190a7a2-0000-7000-8000-000000000000/soft-credits", "POST", UserRole.Standard)]
    [InlineData("/nonprofit/gifts/online/0190a7a2-0000-7000-8000-000000000000/check", "POST", UserRole.Standard)]
    [InlineData("/api/nonprofit/households", "POST", UserRole.Standard)]
    [InlineData("/api/nonprofit/gifts/0190a7a2-0000-7000-8000-000000000000/soft-credits", "POST", UserRole.Standard)]
    [InlineData("/items/batch", "GET", UserRole.Standard)]
    [InlineData("/items/batch", "POST", UserRole.Standard)]
    [InlineData("/items/0190a7a2-0000-7000-8000-000000000000/variants", "POST", UserRole.Standard)]
    [InlineData("/api/inventory/items/0190a7a2-0000-7000-8000-000000000000/variants", "POST", UserRole.Standard)]
    [InlineData("/api/items/batch", "POST", UserRole.Standard)]
    [InlineData("/inventory/scan", "GET", UserRole.ViewOnly)]
    [InlineData("/api/inventory/scan", "GET", UserRole.ViewOnly)]
    [InlineData("/inventory/receive", "GET", UserRole.ViewOnly)]
    [InlineData("/inventory/receive/start", "POST", UserRole.Standard)]
    [InlineData("/inventory/receive/0190a7a2-0000-7000-8000-000000000000/scan", "POST", UserRole.Standard)]
    [InlineData("/inventory/scanning", "GET", UserRole.ViewOnly)]
    [InlineData("/inventory/scanning/0190a7a2-0000-7000-8000-000000000000/check", "GET", UserRole.ViewOnly)]
    [InlineData("/inventory/warehouses/labels", "GET", UserRole.ViewOnly)]
    [InlineData("/inventory/scanning/start", "POST", UserRole.Standard)]
    [InlineData("/inventory/scanning/0190a7a2-0000-7000-8000-000000000000/scan", "POST", UserRole.Standard)]
    [InlineData("/inventory/scanning/0190a7a2-0000-7000-8000-000000000000/places", "POST", UserRole.Standard)]
    [InlineData("/inventory/scanning/0190a7a2-0000-7000-8000-000000000000/finish", "POST", UserRole.Standard)]
    [InlineData("/inventory/picking", "GET", UserRole.ViewOnly)]
    [InlineData("/inventory/picking/start", "POST", UserRole.Standard)]
    [InlineData("/inventory/picking/0190a7a2-0000-7000-8000-000000000000/scan", "POST", UserRole.Standard)]
    [InlineData("/inventory/picking/0190a7a2-0000-7000-8000-000000000000/drop", "POST", UserRole.Standard)]
    [InlineData("/purchases/scanned/0190a7a2-0000-7000-8000-000000000000", "GET", UserRole.ViewOnly)]
    [InlineData("/purchases/scanned/0190a7a2-0000-7000-8000-000000000000/finish", "POST", UserRole.Standard)]
    [InlineData("/items/0190a7a2-0000-7000-8000-000000000000/barcodes", "POST", UserRole.Standard)]
    [InlineData("/items/0190a7a2-0000-7000-8000-000000000000/barcodes/add", "POST", UserRole.Standard)]
    [InlineData("/inventory/items/import", "GET", UserRole.Standard)]
    [InlineData("/help/feedback/send", "POST", UserRole.ViewOnly)]
    [InlineData("/api/inventory/items/file", "GET", UserRole.ViewOnly)]
    [InlineData("/api/inventory/items/file", "POST", UserRole.Standard)]
    public void Access_rules_map_paths_to_roles(string path, string method, UserRole needed) =>
        Assert.Equal(needed, AccessRules.Required(new PathString(path), method));

    [Theory]
    [InlineData("/sales/invoices/new", "sales")]
    [InlineData("/sales/approvals", "sales")]
    [InlineData("/sales/channels/payouts/x", "channels")]
    [InlineData("/settlements/carriers", "settlements")]
    [InlineData("/api/settlements", "settlements")]
    [InlineData("/api/settlements/receipts", "settlements")]
    [InlineData("/settlements/receipts/new", "settlements")]
    [InlineData("/dispatch/owners", "settlements")]
    [InlineData("/payroll/paychecks/new", "payroll")]
    [InlineData("/payroll/runs/new", "payroll")]
    [InlineData("/payroll/quarters/2026/1", "payroll")]
    [InlineData("/api/payroll", "payroll")]
    [InlineData("/api/dispatch/charges", "settlements")]
    [InlineData("/customers", "sales")]
    [InlineData("/banking/reconciliations", "banking")]
    [InlineData("/documents/abc", "documents")]
    [InlineData("/documents/abc/review", "documents")]
    [InlineData("/documents/abc/check", "documents")]
    [InlineData("/documents/abc/columns", "documents")]
    [InlineData("/documents/abc/new-products", "documents")]
    [InlineData("/documents/abc/products", "sales")]
    [InlineData("/api/documents/abc/products", "sales")]
    [InlineData("/api/documents/abc/check", "documents")]
    [InlineData("/documents/abc/check/payer", "documents")]
    [InlineData("/api/documents/abc/check/suggestion", "documents")]
    [InlineData("/sales/payments/scan", "sales")]
    [InlineData("/documents/abc/bill", "purchases")]
    [InlineData("/documents/abc/receive", "purchases")]
    [InlineData("/documents/abc/purchase-order", "purchases")]
    [InlineData("/documents/abc/sales-order", "sales")]
    [InlineData("/api/documents/abc/bill", "purchases")]
    [InlineData("/api/documents/abc/sales-order", "sales")]
    [InlineData("/api/documents/abc/payment", "sales")]
    [InlineData("/api/documents/abc/gift", "nonprofit")]
    [InlineData("/api/documents/abc", "documents")]
    [InlineData("/erase/customers/x", "data")]
    [InlineData("/api/erase/customers/x", "data")]
    [InlineData("/journal/new", "ledger")]
    [InlineData("/settings/close-books", "ledger")]
    [InlineData("/settings/company", "ledger")]
    [InlineData("/settings", null)]
    [InlineData("/settings/api-keys", null)]
    [InlineData("/reports/profit-and-loss", "reports")]
    [InlineData("/api/sales/invoices", "sales")]
    [InlineData("/api/accounts", "ledger")]
    [InlineData("/api/audit", "ledger")]
    [InlineData("/api/me", null)]
    [InlineData("/api/search", null)]
    [InlineData("/", null)]
    [InlineData("/search", null)]
    [InlineData("/go", null)]
    [InlineData("/go/find", null)]
    public void Paths_belong_to_areas(string path, string? area) => Assert.Equal(area, AccessRules.AreaOf(new PathString(path)));

    /// <summary>Pages outside every area are open to a permission set only for viewing, so each one is listed here on purpose.</summary>
    [Fact]
    public void Every_page_belongs_to_an_area_or_needs_none()
    {
        string[] withoutArea =
        [
            "/", "/Error", "/access-denied", "/not-found", "/login", "/setup", "/search", "/go", "/account", "/invite", "/my-pay", "/portal", "/pay", "/give", "/help", "/shortcuts", "/drafts",
            "/settings", // the index only; its subpages have areas
            "/settings/api-keys", "/settings/users", "/settings/sign-in", "/settings/permission-sets", "/settings/webhooks",
            "/settings/plugins", "/settings/system", "/settings/email", "/settings/online-payments", "/settings/document-reading", "/settings/plaid",
        ];
        var routes = typeof(Program).Assembly.GetTypes()
            .SelectMany(t => t.GetCustomAttributes(typeof(Microsoft.AspNetCore.Components.RouteAttribute), false).Cast<Microsoft.AspNetCore.Components.RouteAttribute>())
            .Select(r => "/" + string.Join('/', r.Template.Split('/', StringSplitOptions.RemoveEmptyEntries).TakeWhile(s => !s.StartsWith('{'))))
            .Distinct()
            .ToList();
        Assert.True(routes.Count > 100);
        var unlisted = routes.Where(r => AccessRules.AreaOf(new PathString(r)) is null
            && !withoutArea.Any(w => w is "/" or "/settings" ? r == w : new PathString(r).StartsWithSegments(w, StringComparison.OrdinalIgnoreCase))).ToList();
        Assert.Empty(unlisted);
    }

    private static System.Security.Claims.ClaimsPrincipal Principal(UserRole role, IReadOnlyDictionary<string, UserRole>? areas = null) =>
        new(new System.Security.Claims.ClaimsIdentity(WebSecurity.Claims(new AuthenticatedUser(Guid.NewGuid(), "pat", "stamp", role, areas)), "test"));

    [Theory]
    [InlineData("/sales/payments/scan", false)]
    [InlineData("/sales/payments/new", true)]
    [InlineData("/documents", true)]
    public void Scanned_checks_are_closed_to_someone_limited_to_their_own_customers(string path, bool open) =>
        Assert.Equal(open, AccessRules.OpenToOwnCustomers(new PathString(path)));

    [Fact]
    public void Someone_with_inventory_only_scans_a_delivery_and_someone_with_purchases_finishes_it()
    {
        var warehouse = Principal(UserRole.Standard, new Dictionary<string, UserRole> { ["inventory"] = UserRole.Standard });
        var buyer = Principal(UserRole.Standard, new Dictionary<string, UserRole> { ["purchases"] = UserRole.Standard });
        Assert.True(AccessRules.Allows(warehouse, "/inventory/receive/x/scan", "POST", out _));
        Assert.True(AccessRules.Allows(warehouse, "/inventory/receive/x/ready", "POST", out _));
        Assert.False(AccessRules.Allows(warehouse, "/purchases/scanned/x/finish", "POST", out _));
        Assert.True(AccessRules.Allows(buyer, "/purchases/scanned/x", "GET", out _));
        Assert.True(AccessRules.Allows(buyer, "/purchases/scanned/x/finish", "POST", out _));
        Assert.False(AccessRules.Allows(buyer, "/inventory/receive/x/scan", "POST", out _));
        // A count or a move is the warehouse's own from start to finish.
        Assert.True(AccessRules.Allows(warehouse, "/inventory/scanning/x/finish", "POST", out _));
        Assert.False(AccessRules.Allows(buyer, "/inventory/scanning/x/finish", "POST", out _));
        // An order is picked by the warehouse and invoiced by someone with sales.
        var seller = Principal(UserRole.Standard, new Dictionary<string, UserRole> { ["sales"] = UserRole.Standard });
        Assert.True(AccessRules.Allows(warehouse, "/inventory/picking/x/scan", "POST", out _));
        Assert.False(AccessRules.Allows(warehouse, "/sales/orders/x/invoice", "POST", out _));
        Assert.False(AccessRules.Allows(seller, "/inventory/picking/x/scan", "POST", out _));
        Assert.True(AccessRules.Allows(seller, "/sales/orders/x/invoice", "POST", out _));
        // What a phone sends once its connection is back goes by the same area.
        Assert.True(AccessRules.Allows(warehouse, "/api/inventory/scan/entries", "POST", out _));
        Assert.False(AccessRules.Allows(buyer, "/api/inventory/scan/entries", "POST", out _));
        Assert.False(AccessRules.Allows(Principal(UserRole.ViewOnly), "/api/inventory/scan/entries", "POST", out _));
    }

    [Fact]
    public void A_permission_set_can_open_the_connection_of_interactive_pages()
    {
        var clerk = Principal(UserRole.Standard, new Dictionary<string, UserRole> { ["sales"] = UserRole.Standard });
        Assert.True(AccessRules.Allows(clerk, "/_blazor/negotiate", "POST", out _));
    }

    [Theory]
    [InlineData("/api/settings/sign-in", "GET", true)]
    [InlineData("/api/settings/sign-in", "PUT", true)]
    [InlineData("/api/settings/sign-in/sso", "PUT", true)]
    [InlineData("/api/settings/email", "PUT", true)]
    [InlineData("/api/settings/online-payments", "PUT", true)]
    [InlineData("/api/settings/plaid", "PUT", true)]
    [InlineData("/api/settings/texts", "PUT", true)]
    [InlineData("/api/settings/document-reading", "PUT", true)]
    [InlineData("/api/users", "GET", true)]
    [InlineData("/api/webhooks", "GET", true)]
    [InlineData("/api/backup", "GET", false)]
    [InlineData("/api/export", "GET", false)]
    [InlineData("/api/settings/form-designs", "PUT", false)]
    [InlineData("/api/customers", "POST", false)]
    public void Limited_keys_are_kept_off_what_only_admins_may_do(string path, string method, bool closed) =>
        Assert.Equal(closed, AccessRules.ClosedToLimitedKeys(new PathString(path), method));

    [Theory]
    [InlineData("/api/settings/custom-fields", "data")]
    [InlineData("/api/settings/custom-fields/presets", "data")]
    [InlineData("/api/settings/forms", "ledger")]
    [InlineData("/api/custom-fields/customer/1", "data")]
    [InlineData("/api/users", null)]
    public void An_api_path_belongs_to_its_longest_prefix(string path, string? area) => Assert.Equal(area, ApiScopes.AreaOf(path));

    [Fact]
    public void A_permission_set_decides_by_area()
    {
        var clerk = Principal(UserRole.Standard, new Dictionary<string, UserRole> { ["sales"] = UserRole.Standard, ["reports"] = UserRole.ViewOnly });
        Assert.True(AccessRules.Allows(clerk, "/sales/invoices/new", "GET", out _));
        Assert.True(AccessRules.Allows(clerk, "/api/sales/invoices", "POST", out _));
        Assert.True(AccessRules.Allows(clerk, "/reports/profit-and-loss", "GET", out _));
        Assert.False(AccessRules.Allows(clerk, "/reports/budgets/x", "POST", out var needed));
        Assert.Equal(UserRole.Accountant, needed);
        Assert.False(AccessRules.Allows(clerk, "/banking", "GET", out _));
        Assert.False(AccessRules.Allows(clerk, "/api/banking/transactions", "GET", out _));
        Assert.True(AccessRules.Allows(clerk, "/", "GET", out _));
        Assert.True(AccessRules.Allows(clerk, "/account/password", "POST", out _));
        Assert.False(AccessRules.Allows(clerk, "/settings/users", "GET", out _));
        Assert.True(clerk.CanReach("/sales?tab=open"));
        Assert.False(clerk.CanReach("/purchases"));
        // Panels on record pages (notes, custom fields, printing) post to the data area.
        Assert.False(clerk.CanPost("/notes"));
        Assert.True(Principal(UserRole.Standard, new Dictionary<string, UserRole> { ["sales"] = UserRole.Standard, ["data"] = UserRole.Standard }).CanPost("/notes"));
        Assert.True(Principal(UserRole.Standard).CanPost("/notes"));
        Assert.False(Principal(UserRole.ViewOnly).CanPost("/custom-fields"));

        // Accountant in the books still never reaches admin things.
        var books = Principal(UserRole.Accountant, new Dictionary<string, UserRole> { ["ledger"] = UserRole.Accountant });
        Assert.True(AccessRules.Allows(books, "/journal/new", "GET", out _));
        Assert.False(AccessRules.Allows(books, "/backup/download", "GET", out _));

        // A built-in role works as before.
        Assert.True(AccessRules.Allows(Principal(UserRole.Standard), "/banking", "POST", out _));
        Assert.False(AccessRules.Allows(Principal(UserRole.Standard), "/journal/new", "GET", out _));
    }
}
