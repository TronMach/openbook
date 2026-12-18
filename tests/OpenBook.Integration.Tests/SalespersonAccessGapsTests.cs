using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Attachments;
using OpenBook.Application.Companies;
using OpenBook.Application.Notes;
using OpenBook.Application.Projects;
using OpenBook.Application.Sales;
using OpenBook.Domain.Companies;
using OpenBook.Domain.Projects;
using OpenBook.Infrastructure.Persistence;
using OpenBook.Web.Security;
using Xunit.Abstractions;

namespace OpenBook.Integration.Tests;

/// <summary>A year-long demo company for <see cref="SalespersonAccessGapsTests"/>: access gaps found by the 0.30.0 audit (B2-1 to B2-4).</summary>
public sealed class SalespersonGapsFixture : IAsyncLifetime
{
    public const string Password = "a long password";
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"openbook-gaps-{Guid.NewGuid():N}");
    private WebTestDatabase _database = null!;
    public WebApplicationFactory<Program> App { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_folder);
        _database = new WebTestDatabase(_folder, "gaps.db");
        await _database.CreateAsync();
        App = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            _database.Apply(b);
            b.UseSetting("OpenBook:DataProtectionKeys", Path.Combine(_folder, "keys"));
            b.UseSetting("OpenBook:BackupDirectory", Path.Combine(_folder, "backups"));
            b.UseSetting("OpenBook:RateLimits:SignInPerMinute", "0");
            b.UseSetting("OpenBook:RateLimits:LinksPerMinute", "0");
        });
        _ = App.Server;
        await using var scope = App.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<CompanySetupService>().SetUpAsync(
            new SetUpCompanyCommand("Gaps Co", BusinessType.SoleProprietorship, "USD", 1, "owner", Password));
        await OpenBook.Web.Cli.DemoCompanyCommand.FillAsync(App.Services, years: 1, perMonth: 3);
        await Browser.EveryRecordKind.AddAsync(App.Services);
    }

    public async Task DisposeAsync()
    {
        await App.DisposeAsync();
        SqliteConnection.ClearAllPools();
        await _database.DropAsync();
        TestFolder.Delete(_folder);
    }
}

/// <summary>Access gaps the 0.30.0 audit found: offline capture and own customers, projects for them, notes by area, the print queue.</summary>
public sealed partial class SalespersonAccessGapsTests(SalespersonGapsFixture fixture, ITestOutputHelper output) : IClassFixture<SalespersonGapsFixture>
{
    private const string Password = SalespersonGapsFixture.Password;
    private WebApplicationFactory<Program> App => fixture.App;

    private async Task<T> In<T>(Func<IServiceProvider, Task<T>> work)
    {
        await using var scope = App.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")]
    private static partial Regex Token();

    private async Task<HttpClient> SignInAsync(string username)
    {
        var browser = App.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var page = await browser.GetStringAsync("/login");
        var response = await browser.PostAsync("/login", new FormUrlEncodedContent(
        [
            new("_handler", "login"), new("__RequestVerificationToken", WebUtility.HtmlDecode(Token().Match(page).Groups[1].Value)),
            new("Input.Username", username), new("Input.Password", Password),
        ]));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return browser;
    }

    private async Task<User> UserWithSetAsync(string username, Dictionary<string, UserRole> levels, CustomerScope scope = CustomerScope.All)
    {
        var set = await In(sp => sp.GetRequiredService<PermissionSetService>().CreateAsync("Set " + username, null, levels, scope));
        var user = await In(sp => sp.GetRequiredService<UserService>().CreateAsync(username, Password, UserRole.ViewOnly));
        await In(sp => sp.GetRequiredService<UserService>().AssignPermissionSetAsync(user.Id, set.Id));
        return user;
    }


    // A salesperson limited to their own customers, with Capture and Projects, linked to a worker responsible for one customer.
    private async Task<(HttpClient Rep, Guid WorkerId, Domain.Sales.Customer Own, Domain.Sales.Customer Other)> RepAsync(string username)
    {
        var customers = await In(sp => sp.GetRequiredService<OpenBookDbContext>().Customers.AsNoTracking().Where(c => c.ParentId == null && c.IsActive).ToListAsync());
        var withChildren = await In(sp => sp.GetRequiredService<OpenBookDbContext>().Customers.AsNoTracking().Where(c => c.ParentId != null).Select(c => c.ParentId).ToListAsync());
        var own = customers.First(c => !withChildren.Contains(c.Id));
        var other = customers.First(c => c.Id != own.Id && !withChildren.Contains(c.Id) && c.DisplayName.Length >= 5 && !own.DisplayName.Contains(c.DisplayName, StringComparison.OrdinalIgnoreCase));
        await UserWithSetAsync(username, new() { ["sales"] = UserRole.Standard, ["capture"] = UserRole.Standard, ["projects"] = UserRole.Standard }, CustomerScope.Own);
        var worker = await In(sp => sp.GetRequiredService<WorkerService>().CreateAsync(new WorkerDetails("Worker " + username, Username: username)));
        await In(sp => sp.GetRequiredService<ProjectService>().SetResponsibleAsync(own.Id, worker.Id));
        var rep = await SignInAsync(username);
        Assert.Equal(HttpStatusCode.NotFound, (await rep.GetAsync($"/api/customers/{other.Id}")).StatusCode);
        return (rep, worker.Id, own, other);
    }

    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    private static string Day => DateTime.UtcNow.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public async Task Offline_capture_lists_name_only_the_salespersons_own_customers()
    {
        var (rep, _, own, other) = await RepAsync("caplists");
        var lists = Regex.Unescape(await rep.GetStringAsync("/api/capture/lists"));
        Assert.Contains(own.DisplayName, lists, StringComparison.Ordinal);
        Assert.DoesNotContain(other.DisplayName, lists, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Offline_capture_refuses_drafts_for_a_customer_out_of_reach_and_an_admin_retry_enters_them()
    {
        var (rep, workerId, own, other) = await RepAsync("capsync");
        var item = await In(sp => sp.GetRequiredService<OpenBookDbContext>().Items.AsNoTracking()
            .Where(i => i.IsActive && (i.Type == Domain.Sales.ItemType.Service || i.Type == Domain.Sales.ItemType.NonInventory)).Select(i => i.Id).FirstAsync());
        var device = await rep.PostAsync("/api/capture/devices", Json("{\"name\":\"Phone\"}"));
        var deviceId = Regex.Match(await device.Content.ReadAsStringAsync(), "\"id\":\"([0-9a-f-]+)\"").Groups[1].Value;
        string Payload(string kind, Guid customer) => kind switch
        {
            "Invoice" or "Estimate" => $"{{\"customerId\":\"{customer}\",\"date\":\"{Day}\",\"lines\":[{{\"itemId\":\"{item}\",\"quantity\":1,\"rate\":12.34}}]}}",
            "Time" => $"{{\"workerId\":\"{workerId}\",\"date\":\"{Day}\",\"hours\":1.5,\"customerId\":\"{customer}\",\"itemId\":\"{item}\",\"billable\":true}}",
            _ => $"{{\"date\":\"{Day}\",\"miles\":12,\"purpose\":\"Visit\",\"workerId\":\"{workerId}\",\"customerId\":\"{customer}\",\"billable\":false}}",
        };

        string[] kinds = ["Invoice", "Estimate", "Time", "Mileage"];
        var ids = kinds.ToDictionary(k => k, _ => (Mine: Guid.NewGuid(), Theirs: Guid.NewGuid()));
        var drafts = string.Join(",", kinds.SelectMany(k => new[] { (ids[k].Mine, k, own.Id), (ids[k].Theirs, k, other.Id) })
            .Select(d => $"{{\"id\":\"{d.Item1}\",\"kind\":\"{d.k}\",\"capturedAt\":\"{DateTimeOffset.UtcNow:O}\",\"payload\":{Payload(d.k, d.Item3)}}}"));
        using var sync = await rep.PostAsync("/api/capture/sync", Json($"{{\"deviceId\":\"{deviceId}\",\"drafts\":[{drafts}]}}"));
        var outcome = Regex.Unescape(await sync.Content.ReadAsStringAsync());
        output.WriteLine(outcome);
        Assert.Equal(HttpStatusCode.OK, sync.StatusCode);
        var outcomes = System.Text.Json.JsonDocument.Parse(outcome).RootElement.EnumerateArray().ToDictionary(e => e.GetProperty("id").GetGuid());
        foreach (var kind in kinds)
        {
            Assert.Equal("Entered", outcomes[ids[kind].Mine].GetProperty("status").GetString());
            var refused = outcomes[ids[kind].Theirs];
            Assert.Equal("NeedsAttention", refused.GetProperty("status").GetString());
            Assert.Contains("isn't one of yours", refused.GetProperty("error").GetString(), StringComparison.Ordinal);
        }

        Assert.Equal(0, await In(sp => sp.GetRequiredService<OpenBookDbContext>().Invoices.AsNoTracking().CountAsync(i => i.CustomerId == other.Id && i.Total == 12.34m)));
        Assert.Equal(0, await In(sp => sp.GetRequiredService<OpenBookDbContext>().Estimates.AsNoTracking().CountAsync(i => i.CustomerId == other.Id && i.Total == 12.34m)));
        Assert.Equal(0, await In(sp => sp.GetRequiredService<OpenBookDbContext>().TimeEntries.AsNoTracking().CountAsync(t => t.CustomerId == other.Id && t.WorkerId == workerId)));
        Assert.Equal(0, await In(sp => sp.GetRequiredService<OpenBookDbContext>().MileageTrips.AsNoTracking().CountAsync(t => t.CustomerId == other.Id && t.WorkerId == workerId)));

        // The salesperson's own retry is refused the same way: the draft stays as needing attention, not a "not found".
        using (var retry = await rep.PostAsync($"/api/capture/drafts/{ids["Invoice"].Theirs}/retry", Json("{}")))
        {
            var text = Regex.Unescape(await retry.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
            Assert.Contains("NeedsAttention", text, StringComparison.Ordinal);
            Assert.Contains("isn't one of yours", text, StringComparison.Ordinal);
        }

        // Someone who reaches every customer (the office, here a scope with no person limited) enters it on retry.
        var retried = await In(sp => sp.GetRequiredService<OpenBook.Application.Capture.CaptureService>().RetryAsync(ids["Invoice"].Theirs, null));
        Assert.Equal(OpenBook.Domain.Capture.CaptureStatus.Entered, retried.Status);
        Assert.Equal(1, await In(sp => sp.GetRequiredService<OpenBookDbContext>().Invoices.AsNoTracking().CountAsync(i => i.CustomerId == other.Id && i.Total == 12.34m)));
    }

    [Fact]
    public async Task Projects_open_for_an_own_customers_person_without_naming_other_customers()
    {
        var (rep, _, _, _) = await RepAsync("projrep");
        var (projects, names) = await In(async sp =>
        {
            var db = sp.GetRequiredService<OpenBookDbContext>();
            return (await db.Set<Project>().AsNoTracking().ToListAsync(), await db.Customers.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.DisplayName));
        });
        var reach = await In(sp => sp.GetRequiredService<OpenBookDbContext>().Customers.AsNoTracking().Where(c => c.ResponsibleWorkerId != null).Select(c => c.Id).ToListAsync());
        var foreign = projects.First(p => !reach.Contains(p.CustomerId) && names[p.CustomerId].Length >= 5);
        var hidden = names[foreign.CustomerId];
        foreach (var path in new[] { "/projects", $"/projects/{foreign.Id}", "/api/projects", $"/api/projects/{foreign.Id}", $"/api/projects/{foreign.Id}/figures" })
        {
            using var r = await rep.GetAsync(path);
            var text = WebUtility.HtmlDecode(Regex.Unescape(await r.Content.ReadAsStringAsync()));
            Assert.True(r.StatusCode == HttpStatusCode.OK, $"{path}: {(int)r.StatusCode}");
            Assert.DoesNotContain(hidden, text, StringComparison.Ordinal);
        }

        Assert.Contains(ProjectService.AnotherCustomer, Regex.Unescape(await rep.GetStringAsync($"/api/projects/{foreign.Id}")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Notes_follow_the_area_of_their_record_as_files_do()
    {
        var (bill, entry, invoice) = await In(async sp =>
        {
            var db = sp.GetRequiredService<OpenBookDbContext>();
            return (await db.Bills.Select(b => b.Id).FirstAsync(), await db.JournalEntries.Select(j => j.Id).FirstAsync(), await db.Invoices.Select(i => i.Id).FirstAsync());
        });
        await In(sp => sp.GetRequiredService<NoteService>().AddAsync("bill", bill, "Bill note"));
        var entryNote = await In(sp => sp.GetRequiredService<NoteService>().AddAsync("journal_entry", entry, "Entry note"));
        await In(sp => sp.GetRequiredService<NoteService>().AddAsync("invoice", invoice, "Invoice note"));
        await UserWithSetAsync("clerk", new() { ["sales"] = UserRole.Standard, ["data"] = UserRole.Standard });
        var clerk = await SignInAsync("clerk");
        Assert.Equal(HttpStatusCode.Forbidden, (await clerk.GetAsync($"/api/attachments?entityType=bill&entityId={bill}")).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await clerk.GetAsync($"/api/notes/bill/{bill}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clerk.GetAsync($"/api/notes/journal_entry/{entry}")).StatusCode);
        Assert.Contains("Invoice note", await clerk.GetStringAsync($"/api/notes/invoice/{invoice}"), StringComparison.Ordinal);
        using (var add = await clerk.PostAsync("/api/notes", Json($"{{\"entityType\":\"journal_entry\",\"entityId\":\"{entry}\",\"text\":\"added by clerk\"}}")))
            Assert.Equal(HttpStatusCode.Forbidden, add.StatusCode);
        using (var add = await clerk.PostAsync("/api/notes", Json($"{{\"entityType\":\"invoice\",\"entityId\":\"{invoice}\",\"text\":\"added by clerk\"}}")))
            Assert.Equal(HttpStatusCode.Created, add.StatusCode);
        using (var remove = await clerk.DeleteAsync($"/api/notes/{entryNote.Id}"))
            Assert.Equal(HttpStatusCode.NotFound, remove.StatusCode);
        Assert.Equal(0, await In(sp => sp.GetRequiredService<OpenBookDbContext>().Set<Domain.Notes.Note>().CountAsync(n => n.EntityId == entry && n.Text == "added by clerk")));
        Assert.Equal(1, await In(sp => sp.GetRequiredService<OpenBookDbContext>().Set<Domain.Notes.Note>().CountAsync(n => n.Id == entryNote.Id)));
    }

    [Fact]
    public async Task The_print_queue_shows_purchase_orders_only_to_people_with_purchases()
    {
        var (order, vendor) = await In(async sp =>
        {
            var db = sp.GetRequiredService<OpenBookDbContext>();
            var po = await db.PurchaseOrders.AsNoTracking().FirstAsync();
            var v = await db.Vendors.AsNoTracking().SingleAsync(x => x.Id == po.VendorId);
            return (po, v.DisplayName);
        });
        await In(sp => sp.GetRequiredService<OpenBook.Application.Forms.PrintService>().AddAsync(FormDocuments.PurchaseOrder, order.Id));
        await UserWithSetAsync("seller", new() { ["sales"] = UserRole.Standard });
        var seller = await SignInAsync("seller");
        Assert.DoesNotContain(vendor, Regex.Unescape(await seller.GetStringAsync("/api/print/queue")), StringComparison.Ordinal);
        Assert.DoesNotContain(vendor, WebUtility.HtmlDecode(await seller.GetStringAsync("/print")), StringComparison.Ordinal);
        await UserWithSetAsync("buyer", new() { ["sales"] = UserRole.Standard, ["purchases"] = UserRole.ViewOnly });
        var buyer = await SignInAsync("buyer");
        Assert.Contains(vendor, Regex.Unescape(await buyer.GetStringAsync("/api/print/queue")), StringComparison.Ordinal);
    }
}
