using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Companies;
using OpenBook.Application.Projects;
using OpenBook.Application.Sales;
using OpenBook.Domain.Companies;
using OpenBook.Domain.Projects;
using OpenBook.Infrastructure.Persistence;
using OpenBook.Web.Security;

namespace OpenBook.Integration.Tests;

/// <summary>
/// L22 S2: someone whose permission set reaches only their own customers walks every page and API answer of the
/// sales area, and every link from them, in a company with a year of history, and never sees another customer's name;
/// another customer's records answer "not found" (<c>docs/dev/sales-access-plan.md</c>).
/// </summary>
public sealed partial class CustomerScopeTests : IAsyncLifetime
{
    private const string Password = "a long password";
    private const string Sales = "sales";
    private const string Reports = "reports";
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"openbook-customer-scope-{Guid.NewGuid():N}");
    private WebTestDatabase _database = null!;
    private WebApplicationFactory<Program> _app = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_folder);
        _database = new WebTestDatabase(_folder, "scope.db");
        await _database.CreateAsync();
        _app = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            _database.Apply(b);
            b.UseSetting("OpenBook:DataProtectionKeys", Path.Combine(_folder, "keys"));
            b.UseSetting("OpenBook:BackupDirectory", Path.Combine(_folder, "backups"));
            b.UseSetting("OpenBook:RateLimits:SignInPerMinute", "0");
        });
        _ = _app.Server;
        await using var scope = _app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<CompanySetupService>().SetUpAsync(
            new SetUpCompanyCommand("Scope Co", BusinessType.SoleProprietorship, "USD", 1, "owner", Password));
        await OpenBook.Web.Cli.DemoCompanyCommand.FillAsync(_app.Services, years: 1, perMonth: 4);
        await Browser.EveryRecordKind.AddAsync(_app.Services);
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        SqliteConnection.ClearAllPools();
        await _database.DropAsync();
        TestFolder.Delete(_folder);
    }

    private async Task<T> In<T>(Func<IServiceProvider, Task<T>> work)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")]
    private static partial Regex Token();

    [GeneratedRegex("href=\"(/[^\"#]*)\"")]
    private static partial Regex Link();

    private async Task<HttpClient> SignInAsync(string username)
    {
        var browser = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var page = await browser.GetStringAsync("/login");
        var response = await browser.PostAsync("/login", new FormUrlEncodedContent(
        [
            new("_handler", "login"), new("__RequestVerificationToken", WebUtility.HtmlDecode(Token().Match(page).Groups[1].Value)),
            new("Input.Username", username), new("Input.Password", Password),
        ]));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return browser;
    }

    /// <summary>
    /// A salesperson reaching only their own customers, linked to a person who looks after <paramref name="own"/> and covers
    /// the territory <paramref name="shared"/> is in (L22 S7); <paramref name="elsewhere"/> is in a territory they don't cover.
    /// </summary>
    private async Task SalespersonAsync(Guid own, Guid? shared = null, Guid? elsewhere = null)
    {
        var set = await In(sp => sp.GetRequiredService<PermissionSetService>().CreateAsync(
            "Salespeople", null, new Dictionary<string, UserRole> { [Sales] = UserRole.Standard, [Reports] = UserRole.ViewOnly }, CustomerScope.Own));
        var user = await In(sp => sp.GetRequiredService<UserService>().CreateAsync("rep", Password, UserRole.ViewOnly));
        await In(sp => sp.GetRequiredService<UserService>().AssignPermissionSetAsync(user.Id, set.Id));
        var rep = await In(sp => sp.GetRequiredService<WorkerService>().CreateAsync(new WorkerDetails("Robin Rep", Username: "rep")));
        await In(sp => sp.GetRequiredService<ProjectService>().SetResponsibleAsync(own, rep.Id));
        if (shared is { } inTerritory)
        {
            var route = await In(sp => sp.GetRequiredService<TerritoryService>().CreateAsync("Route Nine"));
            await In(sp => sp.GetRequiredService<TerritoryService>().SetCustomerTerritoryAsync(inTerritory, route.Id));
            await In(sp => sp.GetRequiredService<TerritoryService>().SetCoveredAsync(rep.Id, [route.Id]));
        }

        if (elsewhere is { } other)
        {
            var harbour = await In(sp => sp.GetRequiredService<TerritoryService>().CreateAsync("Harbour"));
            await In(sp => sp.GetRequiredService<TerritoryService>().SetCustomerTerritoryAsync(other, harbour.Id));
        }
    }

    private IEnumerable<RouteEndpoint> SalesRoutes() =>
        _app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<IHttpMethodMetadata>() is not { } methods || methods.HttpMethods.Contains("GET"))
            .Where(e => AccessRules.AreaOf(new PathString(Literal(e))) is Sales or Reports);

    // The route with its parameters as "{name}", for its area.
    private static string Literal(RouteEndpoint endpoint) =>
        "/" + string.Join('/', endpoint.RoutePattern.PathSegments.Select(segment => string.Concat(segment.Parts.Select(part => part switch
        {
            RoutePatternLiteralPart literal => literal.Content,
            RoutePatternParameterPart p => "{" + p.Name + "}",
            _ => string.Empty,
        }))));

    [Fact]
    public async Task A_salesperson_limited_to_their_own_customers_never_sees_anyone_elses()
    {
        var customers = await In(sp => sp.GetRequiredService<OpenBookDbContext>().Customers.AsNoTracking().ToListAsync());
        var invoiced = await In(sp => sp.GetRequiredService<OpenBookDbContext>().Invoices.AsNoTracking()
            .GroupBy(i => i.CustomerId).Select(g => new { Id = g.Key, Count = g.Count() }).ToListAsync());
        var candidates = customers.Where(c => c.ParentId is null && !customers.Any(x => x.ParentId == c.Id))
            .OrderByDescending(c => invoiced.FirstOrDefault(i => i.Id == c.Id)?.Count ?? 0).ToList();
        var own = candidates[0];
        // L22 S7: a customer they reach through a territory they cover, and one in a territory they don't.
        var shared = candidates[1];
        var elsewhere = candidates[2];
        await SalespersonAsync(own.Id, shared.Id, elsewhere.Id);
        var others = customers.Where(c => c.Id != own.Id && c.Id != shared.Id).OrderBy(c => c.Id == elsewhere.Id ? 0 : 1).ToList();
        // Price lists: theirs, and one only someone else's customer is on, which must never show.
        var hiddenList = await In(sp => sp.GetRequiredService<OpenBook.Application.Pricing.PricingService>().CreateLevelAsync(
            new OpenBook.Application.Pricing.PriceLevelDetails("Quartermaine Wholesale", OpenBook.Domain.Pricing.PriceLevelKind.FixedPercent, -20m)));
        var ownList = await In(sp => sp.GetRequiredService<OpenBook.Application.Pricing.PricingService>().CreateLevelAsync(
            new OpenBook.Application.Pricing.PriceLevelDetails("Robin's List", OpenBook.Domain.Pricing.PriceLevelKind.FixedPercent, -5m)));
        await In(sp => sp.GetRequiredService<CustomerService>().SetPriceLevelAsync(hiddenList.Id, [others[0].Id], []));
        await In(sp => sp.GetRequiredService<CustomerService>().SetPriceLevelAsync(ownList.Id, [own.Id], []));
        Assert.True(others.Count > 3, "The demo company should have several customers.");
        var hidden = others.Select(c => c.DisplayName).Where(n => n.Length >= 4 && !own.DisplayName.Contains(n, StringComparison.OrdinalIgnoreCase)
                && !shared.DisplayName.Contains(n, StringComparison.OrdinalIgnoreCase))
            .Append(hiddenList.Name).ToList();

        // Each kind of record made out to someone else, which must answer as if it didn't exist.
        var foreign = await In(async sp =>
        {
            var db = sp.GetRequiredService<OpenBookDbContext>();
            var otherIds = others.Select(c => c.Id).ToList();
            return new List<Guid?>
            {
                others[0].Id,
                await db.Invoices.Where(d => otherIds.Contains(d.CustomerId)).Select(d => (Guid?)d.Id).FirstOrDefaultAsync(),
                await db.Estimates.Where(d => otherIds.Contains(d.CustomerId)).Select(d => (Guid?)d.Id).FirstOrDefaultAsync(),
                await db.SalesOrders.Where(d => otherIds.Contains(d.CustomerId)).Select(d => (Guid?)d.Id).FirstOrDefaultAsync(),
                await db.SalesReceipts.Where(d => d.CustomerId != null && otherIds.Contains(d.CustomerId.Value)).Select(d => (Guid?)d.Id).FirstOrDefaultAsync(),
                await db.CreditMemos.Where(d => otherIds.Contains(d.CustomerId)).Select(d => (Guid?)d.Id).FirstOrDefaultAsync(),
                await db.CustomerPayments.Where(d => otherIds.Contains(d.CustomerId)).Select(d => (Guid?)d.Id).FirstOrDefaultAsync(),
                await db.CustomerRefunds.Where(d => otherIds.Contains(d.CustomerId)).Select(d => (Guid?)d.Id).FirstOrDefaultAsync(),
                await db.Retainers.Where(d => otherIds.Contains(d.CustomerId)).Select(d => (Guid?)d.Id).FirstOrDefaultAsync(),
                await db.RecurringInvoices.Where(d => otherIds.Contains(d.CustomerId)).Select(d => (Guid?)d.Id).FirstOrDefaultAsync(),
            }.OfType<Guid>().ToList();
        });
        Assert.True(foreign.Count >= 6, $"Only {foreign.Count} kinds of someone else's records to try.");

        var rep = await SignInAsync("rep");
        var problems = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        var answered = new List<string>();
        void Visit(string path)
        {
            if (seen.Count < 2500 && seen.Add(path))
                queue.Enqueue(path);
        }

        // Every page and API answer of the area, then every link they lead to within it.
        foreach (var route in SalesRoutes())
        {
            var literal = Literal(route);
            if (route.RoutePattern.Parameters.Count == 0)
                Visit(literal);
            else if (route.RoutePattern.Parameters.Count == 1 && route.RoutePattern.Parameters[0].ParameterPolicies.Any(p => p.Content == "guid"))
                foreach (var id in foreign)
                    Visit(Regex.Replace(literal, "\\{[^}]+\\}", id.ToString()));
        }

        Visit($"/customers/{own.Id}");
        // The reports about customers, on screen, as tables and as files, with their detail where they have it.
        foreach (var key in OpenBook.Application.Reporting.CustomerScopedReports.Keys)
        {
            Visit($"/reports/{key}");
            Visit($"/reports/{key}?detail=true");
            Visit($"/reports/{key}?preset=AllDates");
            Visit($"/api/reports/{key}/table?preset=AllDates");
            Visit($"/api/reports/{key}/export?format=csv&preset=AllDates&detail=true");
        }

        // Search, open to everyone, and the pages everyone starts from.
        Visit("/");
        Visit("/home");
        foreach (var name in hidden.Take(5))
        {
            Visit($"/search?q={Uri.EscapeDataString(name)}");
            Visit($"/api/search?q={Uri.EscapeDataString(name)}");
        }

        while (queue.TryDequeue(out var path))
        {
            using var response = await rep.GetAsync(path);
            var status = (int)response.StatusCode;
            if (status >= 500)
                problems.Add($"{path}: {status}");
            if (response.StatusCode != HttpStatusCode.OK)
                continue;
            if (path.Contains("format=csv", StringComparison.Ordinal) && response.Content.Headers.ContentType?.MediaType != "text/csv")
                problems.Add($"{path}: not a CSV file ({response.Content.Headers.ContentType})");
            answered.Add(path);
            // Text answers only: pages, JSON and CSV (files such as PDFs and workbooks are made from the same tables).
            var media = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
            if (media is not ("text/html" or "application/json" or "text/csv" or "text/plain"))
                continue;
            var text = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
            if (media == "application/json")
                text = Regex.Unescape(text);
            // A search repeats what was asked.
            if (path.Split("q=") is [_, var asked])
                text = text.Replace(Uri.UnescapeDataString(asked.Split('&')[0]), "", StringComparison.OrdinalIgnoreCase);
            foreach (var name in hidden.Where(n => text.Contains(n, StringComparison.OrdinalIgnoreCase)))
                problems.Add($"{path}: shows '{name}'");
            if (response.Content.Headers.ContentType?.MediaType == "text/html")
                foreach (Match link in Link().Matches(text))
                {
                    var target = link.Groups[1].Value.Split('?')[0];
                    if (AccessRules.AreaOf(new PathString(target)) is Sales or Reports && !target.Contains("/pdf", StringComparison.Ordinal))
                        Visit(link.Groups[1].Value);
                }
        }

        Assert.True(seen.Count > 100, $"Only {seen.Count} pages walked.");
        Assert.Contains("/api/customers", answered);
        Assert.Contains("/api/sales/invoices", answered);

        // An answer about someone else's record is the answer about one that doesn't exist: the same status, and for
        // programs word for word.
        var nobody = Guid.CreateVersion7().ToString();
        foreach (var path in seen)
        {
            if (foreign.Select(id => id.ToString()).FirstOrDefault(id => path.Contains(id, StringComparison.Ordinal)) is not { } id)
                continue;
            using var other = await rep.GetAsync(path);
            using var none = await rep.GetAsync(path.Replace(id, nobody, StringComparison.Ordinal));
            var answer = await other.Content.ReadAsStringAsync();
            if (other.StatusCode != none.StatusCode
                || (path.StartsWith("/api/", StringComparison.Ordinal) && (await none.Content.ReadAsStringAsync()).Replace(nobody, id, StringComparison.Ordinal) != answer))
                problems.Add($"{path}: answers {(int)other.StatusCode}, unlike a record that doesn't exist ({(int)none.StatusCode}): {answer[..Math.Min(200, answer.Length)]}");
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems.Distinct().Take(80)));
        // The walk reached their own documents through the links on their pages.
        var ownInvoices = await In(sp => sp.GetRequiredService<OpenBookDbContext>().Invoices.Where(i => i.CustomerId == own.Id).Select(i => i.Id).ToListAsync());
        Assert.NotEmpty(ownInvoices);
        Assert.Contains(seen, p => ownInvoices.Any(id => p.Contains(id.ToString(), StringComparison.Ordinal)));
        Assert.Contains($"/customers/{own.Id}", seen);
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems.Distinct().Take(80)));

        // Reports about the whole business are refused, not shown in part; the ones about customers are theirs alone.
        foreach (var page in new[] { "/reports/profit-and-loss", "/reports/general-ledger", "/reports/trial-balance", "/dashboard", "/reports/builder", "/sales-tax", "/sales-tax/nexus",
            "/pricing", $"/pricing/levels/{ownList.Id}" })
        {
            var refused = await rep.GetAsync(page);
            Assert.Equal(HttpStatusCode.Redirect, refused.StatusCode);
            Assert.Contains("reason=own-customers", refused.Headers.Location?.OriginalString, StringComparison.Ordinal);
            Assert.Contains("covers the whole business", WebUtility.HtmlDecode(await rep.GetStringAsync(refused.Headers.Location!.OriginalString)),
                StringComparison.Ordinal);
        }

        foreach (var path in new[] { "/api/reports/profit-and-loss/table", "/api/reports/kpis", "/api/sales-tax/liability", "/api/sales-tax/exempt-customers",
            "/api/pricing/levels", "/api/pricing/rules", $"/api/pricing/levels/{ownList.Id}" })
        {
            var api = await rep.GetAsync(path);
            Assert.Equal(HttpStatusCode.Forbidden, api.StatusCode);
            Assert.Contains("auth.own_customers", await api.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        Assert.Equal(HttpStatusCode.OK, (await rep.GetAsync("/api/sales-tax/codes")).StatusCode);

        // Their customer's own list shows on its page, without a way to change it.
        var customerPage = WebUtility.HtmlDecode(await rep.GetStringAsync($"/customers/{own.Id}"));
        Assert.Contains("Robin's List", customerPage, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"price-level\"", customerPage, StringComparison.Ordinal);
        var item = await In(sp => sp.GetRequiredService<OpenBook.Infrastructure.Persistence.OpenBookDbContext>().Items.Select(i => i.Id).FirstAsync());
        var quote = await rep.GetStringAsync($"/api/pricing/quote?itemId={item}&customerId={own.Id}");
        Assert.Contains("Robin", quote, StringComparison.Ordinal);
        var hub = WebUtility.HtmlDecode(await rep.GetStringAsync("/reports"));
        Assert.Contains("Sales by customer", hub, StringComparison.Ordinal);
        Assert.DoesNotContain("Profit and loss", hub, StringComparison.Ordinal);
        var byCustomer = WebUtility.HtmlDecode(await rep.GetStringAsync("/reports/sales-by-customer?preset=AllDates"));
        Assert.Contains(own.DisplayName, byCustomer, StringComparison.Ordinal);
        Assert.DoesNotContain("Income not from sales forms", byCustomer, StringComparison.Ordinal);

        // Their own customer still opens, with its name.
        var mine = WebUtility.HtmlDecode(await rep.GetStringAsync($"/customers/{own.Id}"));
        Assert.Contains(own.DisplayName, mine, StringComparison.Ordinal);
        // So does the one in the territory they cover, with the territory shown but not theirs to change (L22 S7).
        var territoryCustomer = WebUtility.HtmlDecode(await rep.GetStringAsync($"/customers/{shared.Id}"));
        Assert.Contains(shared.DisplayName, territoryCustomer, StringComparison.Ordinal);
        Assert.Contains("Route Nine", territoryCustomer, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"territory-choice\"", territoryCustomer, StringComparison.Ordinal);
        Assert.Contains(shared.DisplayName, WebUtility.HtmlDecode(await rep.GetStringAsync("/customers")), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await rep.GetAsync($"/api/customers/{elsewhere.Id}")).StatusCode);
        // Someone else's answers exactly as a customer that doesn't exist does, so ids can't be probed.
        var missing = await rep.GetAsync($"/customers/{Guid.CreateVersion7()}");
        var theirs = await rep.GetAsync($"/customers/{others[0].Id}");
        Assert.Equal(missing.StatusCode, theirs.StatusCode);
        // What hangs off a record goes with it, even where its own query isn't filtered (emails sent to the customer).
        Assert.Equal(HttpStatusCode.NotFound, (await rep.GetAsync($"/api/customers/{others[0].Id}/emails")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await rep.GetAsync($"/api/customers/{own.Id}/emails")).StatusCode);

        // An interactive page's action (a picker loading customers) runs in a scope of its own, filtered the same way.
        var signedIn = (await In(sp => sp.GetRequiredService<AuthService>().SignInAsync("rep", Password))).User!;
        var circuit = new CircuitUser
        {
            Principal = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(WebSecurity.Claims(signedIn), "test")),
        };
        var operations = ActivatorUtilities.CreateInstance<Operations>(_app.Services, circuit);
        var picked = await operations.RunAsync<ISalesStore, IReadOnlyList<OpenBook.Domain.Sales.Customer>>(s => s.ListCustomersAsync(default));
        Assert.Equal(new HashSet<Guid> { own.Id, shared.Id }, picked.Select(c => c.Id).ToHashSet());
        Assert.Equal(
            (await missing.Content.ReadAsStringAsync()).Replace(missing.RequestMessage!.RequestUri!.AbsolutePath, "", StringComparison.Ordinal).Length,
            (await theirs.Content.ReadAsStringAsync()).Replace(theirs.RequestMessage!.RequestUri!.AbsolutePath, "", StringComparison.Ordinal).Length);
    }

    [GeneratedRegex("""<th[^>]*>\s*(?:<[^>]+>\s*)*(Cost|Unit cost|Unit cost \(increases\)|Average cost|Purchase cost|Value|Value change|Asset value|Profit|Gross profit|Margin|Markup|Landed cost)\s*<|<dt>\s*(Cost|Average cost|Purchase cost|Value)\s*</dt>|id="purchase-cost"|class="label">\s*(Cost|Average cost|Value)\s*<""")]
    private static partial Regex CostOnPage();

    [GeneratedRegex("\"(purchaseCost|averageCost|unitCost|cost|stockValue|valueChange)\"\\s*:\\s*-?\\d")]
    private static partial Regex CostInJson();

    /// <summary>
    /// L22 S5: someone whose permission set hides what items cost walks every page, API answer and report of sales,
    /// inventory and reports, and every link from them, and sees no cost, stock value or margin; what is about cost is refused.
    /// </summary>
    [Fact]
    public async Task Someone_whose_set_hides_cost_never_sees_what_items_cost()
    {
        var set = await In(sp => sp.GetRequiredService<PermissionSetService>().CreateAsync("Warehouse", null,
            new Dictionary<string, UserRole> { [Sales] = UserRole.Standard, ["inventory"] = UserRole.Standard, [Reports] = UserRole.ViewOnly }, hideCost: true));
        var user = await In(sp => sp.GetRequiredService<UserService>().CreateAsync("clerk", Password, UserRole.ViewOnly));
        await In(sp => sp.GetRequiredService<UserService>().AssignPermissionSetAsync(user.Id, set.Id));
        var (items, records) = await In(async sp =>
        {
            var db = sp.GetRequiredService<OpenBookDbContext>();
            var stocked = await db.Items.Where(i => i.Type == OpenBook.Domain.Sales.ItemType.Inventory).Select(i => i.Id).ToListAsync();
            var more = new List<Guid?>
            {
                await db.InventoryAdjustments.Select(a => (Guid?)a.Id).FirstOrDefaultAsync(),
                await db.AssemblyBuilds.Select(a => (Guid?)a.Id).FirstOrDefaultAsync(),
                await db.StockTransfers.Select(a => (Guid?)a.Id).FirstOrDefaultAsync(),
                await db.Invoices.Select(a => (Guid?)a.Id).FirstOrDefaultAsync(),
            }.OfType<Guid>().ToList();
            return (stocked, more);
        });
        Assert.NotEmpty(items);
        string[] areas = [Sales, "inventory", Reports];
        var clerk = await SignInAsync("clerk");
        var problems = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        void Visit(string path)
        {
            if (seen.Count < 2500 && seen.Add(path))
                queue.Enqueue(path);
        }

        foreach (var route in _app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<IHttpMethodMetadata>() is not { } methods || methods.HttpMethods.Contains("GET"))
            .Where(e => areas.Contains(AccessRules.AreaOf(new PathString(Literal(e))))))
        {
            var literal = Literal(route);
            if (route.RoutePattern.Parameters.Count == 0)
                Visit(literal);
            else if (route.RoutePattern.Parameters.Count == 1 && route.RoutePattern.Parameters[0].ParameterPolicies.Any(p => p.Content == "guid"))
                foreach (var id in items.Take(3).Concat(records))
                    Visit(Regex.Replace(literal, "\\{[^}]+\\}", id.ToString()));
        }

        foreach (var key in new[] { "product-list", "inventory-stock", "sales-by-item", "physical-inventory-worksheet" })
        {
            Visit($"/reports/{key}");
            Visit($"/api/reports/{key}/table");
            Visit($"/api/reports/{key}/export?format=csv");
        }

        while (queue.TryDequeue(out var path))
        {
            using var response = await clerk.GetAsync(path);
            if ((int)response.StatusCode >= 500)
                problems.Add($"{path}: {(int)response.StatusCode}");
            if (response.StatusCode != HttpStatusCode.OK)
                continue;
            var media = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
            var text = await response.Content.ReadAsStringAsync();
            if (media == "text/html")
            {
                if (CostOnPage().Match(text) is { Success: true } m)
                    problems.Add($"{path}: shows {m.Value}");
                foreach (Match link in Link().Matches(text))
                {
                    var target = link.Groups[1].Value.Split('?')[0];
                    if (areas.Contains(AccessRules.AreaOf(new PathString(target))) && !target.Contains("/pdf", StringComparison.Ordinal))
                        Visit(WebUtility.HtmlDecode(link.Groups[1].Value));
                }
            }
            else if (media == "application/json" && CostInJson().Match(text) is { Success: true } j)
                problems.Add($"{path}: answers {j.Value}");
            else if (media == "text/csv" && text.Split('\n')[0].Split(',').Select(h => h.Trim().Trim('"')).FirstOrDefault(OpenBook.Application.Reporting.CostHiddenReports.Columns.Contains) is { } column)
                problems.Add($"{path}: has the column {column}");
        }

        Assert.True(seen.Count > 100, $"Only {seen.Count} pages walked.");
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems.Distinct().Take(80)));

        // What is about cost is refused, with the reason.
        foreach (var page in new[] { "/inventory/landed-costs/new", "/items/batch", "/inventory/items/import", "/reports/inventory-valuation", "/reports/profit-by-product" })
        {
            var refused = await clerk.GetAsync(page);
            Assert.Equal(HttpStatusCode.Redirect, refused.StatusCode);
            Assert.Contains("reason=hide-cost", refused.Headers.Location?.OriginalString, StringComparison.Ordinal);
        }

        var api = await clerk.GetAsync($"/api/inventory/items/{items[0]}/layers");
        Assert.Equal(HttpStatusCode.Forbidden, api.StatusCode);
        Assert.Contains("auth.hide_cost", await api.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        // Saving an item keeps the cost they never saw.
        var before = await In(sp => sp.GetRequiredService<OpenBookDbContext>().Items.AsNoTracking().SingleAsync(i => i.Id == items[0]));
        var circuit = new CircuitUser
        {
            Principal = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
                WebSecurity.Claims((await In(sp => sp.GetRequiredService<AuthService>().SignInAsync("clerk", Password))).User!), "test")),
        };
        var operations = ActivatorUtilities.CreateInstance<Operations>(_app.Services, circuit);
        var saved = await operations.RunAsync<ItemService, OpenBook.Domain.Sales.Item>(s => s.UpdateAsync(before.Id,
            new OpenBook.Domain.Sales.ItemDetails(before.Name + " (renamed)", before.Type, before.IncomeAccountId, before.Rate, InventoryAssetAccountId: before.InventoryAssetAccountId,
                CostAccountId: before.CostAccountId, PurchaseCost: 0m)));
        Assert.Equal(before.PurchaseCost, saved.PurchaseCost);
        Assert.True(before.PurchaseCost > 0m);
    }
}
