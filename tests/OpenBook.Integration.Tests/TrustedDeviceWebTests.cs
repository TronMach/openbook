using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Companies;
using OpenBook.Domain.Common;
using OpenBook.Domain.Companies;
using OpenBook.Infrastructure.Persistence;

namespace OpenBook.Integration.Tests;

/// <summary>
/// Trusted devices (2026-11-29): where the device rule asks for an approved passkey, a session without one may only
/// add one or sign out, worked out on every request from where it comes; and the guards that keep admins from shutting
/// themselves out. The rule doesn't care how a session signed in (password, two-factor, single sign-on, an invitation):
/// only whether it's on an approved passkey, so a password session stands for them all.
/// </summary>
public sealed class TrustedDeviceWebTests : IAsyncLifetime
{
    private const string AddressHeader = "X-Test-Address";
    private static readonly string[] ShopNetworks = ["203.0.113.0/24"];
    private static readonly string[] Loopback = ["127.0.0.1"];
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"openbook-devices-{Guid.NewGuid():N}");
    private WebTestDatabase _database = null!;
    private WebApplicationFactory<Program> _app = null!;
    private HttpClient _browser = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_folder);
        _database = new WebTestDatabase(_folder, "devices.db");
        await _database.CreateAsync();
        _app = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            _database.Apply(b);
            b.UseSetting("OpenBook:DataProtectionKeys", Path.Combine(_folder, "keys"));
            // The test server has no client address; requests here say where they come from.
            b.ConfigureServices(s => s.AddSingleton<IStartupFilter, TestAddresses>());
        });
        _browser = await PageSmokeTests.SetUpAsync(_app);
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        SqliteConnection.ClearAllPools();
        await _database.DropAsync();
        TestFolder.Delete(_folder);
    }

    private sealed class TestAddresses : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((http, go) =>
            {
                if (IPAddress.TryParse(http.Request.Headers[AddressHeader], out var address))
                    http.Connection.RemoteIpAddress = address;
                return go(http);
            });
            next(app);
        };
    }

    private async Task<T> InScope<T>(Func<IServiceProvider, Task<T>> work)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider);
    }

    private async Task InScope(Func<IServiceProvider, Task> work)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        await work(scope.ServiceProvider);
    }

    /// <summary>Sets the rule straight in the database, past the guard that keeps the saver from shutting themselves out.</summary>
    private Task SetRuleAsync(DeviceRule rule, string? networks = null) => InScope(async sp =>
    {
        var db = sp.GetRequiredService<OpenBookDbContext>();
        var settings = await db.SignInSettings.FirstOrDefaultAsync();
        if (settings is null)
            db.SignInSettings.Add(settings = SignInSettings.Create());
        settings.RequireDevices(rule, networks);
        await db.SaveChangesAsync();
    });

    private Task<UserSession> OwnerSessionAsync() => InScope(sp =>
        sp.GetRequiredService<OpenBookDbContext>().UserSessions.SingleAsync(s => s.EndedAt == null));

    /// <summary>A passkey for the owner, made straight in the database (a real one needs a browser: <c>TrustedDeviceBrowserTests</c>).</summary>
    private Task<UserPasskey> AddPasskeyAsync(string name, bool approved, string username = "owner") => InScope(async sp =>
    {
        var db = sp.GetRequiredService<OpenBookDbContext>();
        var user = await db.Users.SingleAsync(u => u.Username == username);
        var passkey = UserPasskey.Create(user.Id, Guid.NewGuid().ToString("N"), [1, 2, 3], -7, 0, name, "localhost", DateTimeOffset.UtcNow, approved);
        db.UserPasskeys.Add(passkey);
        await db.SaveChangesAsync();
        return passkey;
    });

    private Task UseOnBrowserSessionAsync(Guid passkeyId) => InScope(async sp =>
    {
        var db = sp.GetRequiredService<OpenBookDbContext>();
        (await db.UserSessions.SingleAsync(s => s.EndedAt == null)).UsePasskey(passkeyId);
        await db.SaveChangesAsync();
    });

    private async Task<HttpResponseMessage> GetAsync(string path, string? from = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (from is not null)
            request.Headers.Add(AddressHeader, from);
        return await _browser.SendAsync(request);
    }

    private static void AssertHeldToPasskeys(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/account/passkeys?device=required", response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task Without_a_rule_every_session_goes_where_its_role_allows() =>
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/settings", "203.0.113.7")).StatusCode);

    [Fact]
    public async Task Everywhere_a_session_without_an_approved_passkey_may_only_add_one()
    {
        await SetRuleAsync(DeviceRule.Everywhere);

        AssertHeldToPasskeys(await GetAsync("/", "192.168.1.20"));
        AssertHeldToPasskeys(await GetAsync("/settings"));
        AssertHeldToPasskeys(await GetAsync("/_blazor/negotiate"));
        var api = await GetAsync("/api/customers");
        Assert.Equal(HttpStatusCode.Forbidden, api.StatusCode);
        Assert.Equal("auth.device_required", JsonDocument.Parse(await api.Content.ReadAsStringAsync()).RootElement.GetProperty("code").GetString());

        var passkeys = await GetAsync("/account/passkeys?device=required");
        Assert.Equal(HttpStatusCode.OK, passkeys.StatusCode);
        var page = await passkeys.Content.ReadAsStringAsync();
        Assert.Contains("only lets in devices an admin has approved", page, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/passkeys.js")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/app.css")).StatusCode);

        // Removing a passkey isn't among what's left: someone with only the password mustn't sign the owner's devices out.
        var approved = await AddPasskeyAsync("Office laptop", approved: true);
        var token = WebUtility.HtmlDecode(PageSmokeTests.Token().Match(page).Groups[1].Value);
        var remove = await _browser.PostAsync($"/account/passkeys/{approved.Id}/remove", new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }));
        AssertHeldToPasskeys(remove);
        Assert.True(await InScope(sp => sp.GetRequiredService<OpenBookDbContext>().UserPasskeys.AnyAsync(p => p.Id == approved.Id)));
    }

    [Fact]
    public async Task Outside_the_trusted_networks_only_an_approved_passkey_gets_in()
    {
        await SetRuleAsync(DeviceRule.OutsideTrustedNetworks, "192.168.1.0/24");

        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/settings", "192.168.1.20")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/settings", "::ffff:192.168.1.20")).StatusCode);
        AssertHeldToPasskeys(await GetAsync("/settings", "203.0.113.7"));
        // No address, or this computer's (a proxy that passes on no client address), counts as outside.
        AssertHeldToPasskeys(await GetAsync("/settings"));
        AssertHeldToPasskeys(await GetAsync("/settings", "127.0.0.1"));
        // The laptop carried back into the office is let in again at once.
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/settings", "192.168.1.20")).StatusCode);
    }

    [Fact]
    public async Task A_session_on_an_approved_passkey_gets_in_and_loses_it_with_the_approval_or_the_passkey()
    {
        await SetRuleAsync(DeviceRule.Everywhere);
        var waiting = await AddPasskeyAsync("New phone", approved: false);
        await UseOnBrowserSessionAsync(waiting.Id);
        AssertHeldToPasskeys(await GetAsync("/settings", "203.0.113.7"));

        await InScope(sp => sp.GetRequiredService<TrustedDeviceService>().ApproveAsync(waiting.UserId, waiting.Id));
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/settings", "203.0.113.7")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/api/customers", "203.0.113.7")).StatusCode);

        // Removed behind the session's back (the database clears the link), it's held to the passkeys page again.
        await InScope(async sp =>
        {
            var db = sp.GetRequiredService<OpenBookDbContext>();
            await db.UserPasskeys.Where(p => p.Id == waiting.Id).ExecuteDeleteAsync();
        });
        Assert.Null((await OwnerSessionAsync()).PasskeyId);
        AssertHeldToPasskeys(await GetAsync("/settings", "203.0.113.7"));
    }

    [Fact]
    public async Task Saving_a_rule_that_would_shut_out_the_saver_is_refused()
    {
        var session = await OwnerSessionAsync();
        var outside = IPAddress.Parse("203.0.113.7");
        Task<SignInSettings> Save(DeviceRule rule, string? networks, IPAddress? from) =>
            InScope(sp => sp.GetRequiredService<TrustedDeviceService>().SetRuleAsync(rule, networks, session.Id, from));

        var refused = await Assert.ThrowsAsync<DomainException>(() => Save(DeviceRule.Everywhere, null, IPAddress.Parse("192.168.1.20")));
        Assert.Equal("device.would_lock_out", refused.Code);
        refused = await Assert.ThrowsAsync<DomainException>(() => Save(DeviceRule.OutsideTrustedNetworks, "192.168.1.0/24", outside));
        Assert.Contains("203.0.113.7", refused.Message, StringComparison.Ordinal);
        Assert.Null(await InScope(sp => sp.GetRequiredService<OpenBookDbContext>().SignInSettings.AsNoTracking().FirstOrDefaultAsync()));

        // From inside the trusted networks it's fine; and everywhere, once the saver is on an approved passkey.
        var saved = await Save(DeviceRule.OutsideTrustedNetworks, "192.168.1.9/24", IPAddress.Parse("192.168.1.20"));
        Assert.Equal((DeviceRule.OutsideTrustedNetworks, "192.168.1.0/24"), (saved.DeviceRule, saved.TrustedNetworks));
        var passkey = await AddPasskeyAsync("Office laptop", approved: true);
        await UseOnBrowserSessionAsync(passkey.Id);
        Assert.Equal(DeviceRule.Everywhere, (await Save(DeviceRule.Everywhere, null, outside)).DeviceRule);

        var audits = await InScope(sp => sp.GetRequiredService<OpenBookDbContext>().AuditRecords.AsNoTracking()
            .Where(a => a.EntityType == "sign_in_settings").ToListAsync());
        Assert.Equal(2, audits.Count);
        Assert.Contains(audits, a => a.After!.Contains("\"DeviceRule\":\"Everywhere\"", StringComparison.Ordinal));

        Assert.True(await InScope(sp => sp.GetRequiredService<TrustedDeviceService>().AllowAnyDeviceAsync("console:test")));
        Assert.False(await InScope(sp => sp.GetRequiredService<TrustedDeviceService>().AllowAnyDeviceAsync("console:test")));
        Assert.Equal(DeviceRule.AnyDevice, (await InScope(sp => sp.GetRequiredService<OpenBookDbContext>().SignInSettings.AsNoTracking().SingleAsync())).DeviceRule);
    }

    [Fact]
    public async Task The_last_admin_device_stays_while_approved_devices_are_needed_everywhere()
    {
        var laptop = await AddPasskeyAsync("Office laptop", approved: true);
        var phone = await AddPasskeyAsync("Phone", approved: false);
        await UseOnBrowserSessionAsync(laptop.Id);
        await SetRuleAsync(DeviceRule.Everywhere);
        Task Remove(Guid id, Guid? keep = null) => InScope(sp => sp.GetRequiredService<PasskeyService>().RemoveAsync(laptop.UserId, id, keep));

        Assert.Equal("passkey.last_admin_device", (await Assert.ThrowsAsync<DomainException>(() => Remove(laptop.Id))).Code);
        await Remove(phone.Id);

        Assert.Empty(await InScope(sp => sp.GetRequiredService<TrustedDeviceService>().WaitingAsync()));

        // Another admin device approved: the laptop can go, and the browser signed in with it is signed out with it.
        await AddPasskeyAsync("Desk", approved: true);
        await Remove(laptop.Id);
        var after = await GetAsync("/settings");
        Assert.Equal(HttpStatusCode.Redirect, after.StatusCode);
        Assert.Contains("/login", after.Headers.Location?.OriginalString, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_session_removing_a_passkey_it_signed_in_with_stays_signed_in()
    {
        var laptop = await AddPasskeyAsync("Office laptop", approved: true);
        await UseOnBrowserSessionAsync(laptop.Id);
        var session = await OwnerSessionAsync();
        await InScope(sp => sp.GetRequiredService<PasskeyService>().RemoveAsync(laptop.UserId, laptop.Id, session.Id));
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/settings")).StatusCode);
        Assert.Null((await OwnerSessionAsync()).PasskeyId);
    }

    private async Task<HttpResponseMessage> PostAsync(string path, Dictionary<string, string> fields, string? from = null)
    {
        var page = await (await GetAsync("/settings/sign-in", from)).Content.ReadAsStringAsync();
        fields["__RequestVerificationToken"] = WebUtility.HtmlDecode(PageSmokeTests.Token().Match(page).Groups[1].Value);
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(fields) };
        if (from is not null)
            request.Headers.Add(AddressHeader, from);
        return await _browser.SendAsync(request);
    }

    [Fact]
    public async Task The_settings_page_says_where_the_browser_is_and_saves_the_rule_only_if_it_lets_the_saver_in()
    {
        var page = await (await GetAsync("/settings/sign-in", "203.0.113.7")).Content.ReadAsStringAsync();
        Assert.Contains("Trusted devices", page, StringComparison.Ordinal);
        Assert.Contains("OpenBook sees this browser at 203.0.113.7: outside the trusted networks.", page, StringComparison.Ordinal);
        Assert.Contains("Nobody has a passkey yet.", page, StringComparison.Ordinal);

        var refused = await PostAsync("/settings/sign-in", new() { ["_handler"] = "devices", ["DeviceRule"] = "Everywhere", ["TrustedNetworks"] = "" }, "203.0.113.7");
        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        Assert.Contains("this would shut you out", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var saved = await PostAsync("/settings/sign-in", new() { ["_handler"] = "devices", ["DeviceRule"] = "OutsideTrustedNetworks", ["TrustedNetworks"] = "192.168.1.9/24\n10.0.0.5" }, "192.168.1.20");
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.EndsWith("/settings/sign-in?saved=true#devices", saved.Headers.Location?.OriginalString, StringComparison.Ordinal);
        page = await (await GetAsync("/settings/sign-in", "192.168.1.20")).Content.ReadAsStringAsync();
        Assert.Contains("192.168.1.20: inside the trusted networks.", page, StringComparison.Ordinal);
        Assert.Contains("192.168.1.0/24\n10.0.0.5/32", WebUtility.HtmlDecode(page), StringComparison.Ordinal);
        Assert.Matches("value=\"OutsideTrustedNetworks\" checked", page);

        // The API reads it back; choosing it stays on the page, whose guard needs a browser session.
        var api = JsonDocument.Parse(await (await GetAsync("/api/settings/sign-in", "192.168.1.20")).Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("OutsideTrustedNetworks", api.GetProperty("deviceRule").GetString());
    }

    [Fact]
    public async Task Admins_approve_and_remove_devices_on_the_page_and_through_the_api()
    {
        var phone = await AddPasskeyAsync("Phone", approved: false);
        var tablet = await AddPasskeyAsync("Tablet", approved: false);

        Assert.Contains("Devices waiting for approval", await (await GetAsync("/")).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Contains("2 devices wait for an admin to approve them.", await (await GetAsync("/settings/users")).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        var page = await (await GetAsync("/settings/sign-in")).Content.ReadAsStringAsync();
        Assert.Contains("Approve Phone for owner", page, StringComparison.Ordinal);

        var approved = await PostAsync($"/settings/sign-in/devices/{phone.UserId}/{phone.Id}/approve", []);
        Assert.Equal("/settings/sign-in?devices=approved#devices", approved.Headers.Location?.OriginalString);
        var again = await PostAsync($"/settings/sign-in/devices/{phone.UserId}/{phone.Id}/approve", []);
        Assert.StartsWith("/settings/sign-in?devicesError=", again.Headers.Location?.OriginalString, StringComparison.Ordinal);
        var removed = await PostAsync($"/settings/sign-in/devices/{phone.UserId}/{phone.Id}/remove", []);
        Assert.Equal("/settings/sign-in?devices=removed#devices", removed.Headers.Location?.OriginalString);

        var list = JsonDocument.Parse(await (await GetAsync("/api/users/passkeys")).Content.ReadAsStringAsync()).RootElement;
        var only = Assert.Single(list.EnumerateArray());
        Assert.Equal(("Tablet", false, "owner"), (only.GetProperty("name").GetString(), only.GetProperty("approved").GetBoolean(), only.GetProperty("username").GetString()));
        Assert.False(only.TryGetProperty("publicKey", out _));
        var viaApi = await _browser.PostAsync($"/api/users/{tablet.UserId}/passkeys/{tablet.Id}/approve", null);
        Assert.Equal(HttpStatusCode.OK, viaApi.StatusCode);
        Assert.True(JsonDocument.Parse(await viaApi.Content.ReadAsStringAsync()).RootElement.GetProperty("approved").GetBoolean());
        Assert.Equal(HttpStatusCode.NoContent, (await _browser.DeleteAsync($"/api/users/{tablet.UserId}/passkeys/{tablet.Id}")).StatusCode);
        Assert.DoesNotContain("Devices waiting for approval", await (await GetAsync("/")).Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    private async Task<HttpResponseMessage> WithKeyAsync(string token, string path, string? from, HttpContent? body = null)
    {
        using var client = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        using var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, path) { Content = body };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        if (from is not null)
            request.Headers.Add(AddressHeader, from);
        return await client.SendAsync(request);
    }

    [Fact]
    public async Task An_api_key_with_an_address_list_is_refused_anywhere_else()
    {
        var owner = await InScope(sp => sp.GetRequiredService<OpenBookDbContext>().Users.SingleAsync(u => u.Username == "owner"));
        var listed = await InScope(sp => sp.GetRequiredService<ApiKeyService>().CreateAsync(owner.Id, "Shop", allowedNetworks: "198.51.100.0/24"));
        var open = await InScope(sp => sp.GetRequiredService<ApiKeyService>().CreateAsync(owner.Id, "Script"));

        Assert.Equal(HttpStatusCode.OK, (await WithKeyAsync(listed.Token, "/api/me", "198.51.100.5")).StatusCode);
        var refused = await WithKeyAsync(listed.Token, "/api/me", "203.0.113.7");
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Equal("auth.key_address", JsonDocument.Parse(await refused.Content.ReadAsStringAsync()).RootElement.GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await WithKeyAsync(listed.Token, "/api/me", null)).StatusCode);
        // Not held to the device rule, and noted where it was used.
        await SetRuleAsync(DeviceRule.Everywhere);
        Assert.Equal(HttpStatusCode.OK, (await WithKeyAsync(open.Token, "/api/me", "203.0.113.7")).StatusCode);
        var keys = await InScope(sp => sp.GetRequiredService<OpenBookDbContext>().ApiKeys.AsNoTracking().ToListAsync());
        Assert.Equal("198.51.100.5", keys.Single(k => k.Name == "Shop").LastUsedAddress);
        Assert.Equal("203.0.113.7", keys.Single(k => k.Name == "Script").LastUsedAddress);

        // The page suggests a list for the key used from outside; the API makes one.
        var passkey = await AddPasskeyAsync("Office laptop", approved: true);
        await UseOnBrowserSessionAsync(passkey.Id);
        Assert.Contains("Script (owner, 203.0.113.7)", WebUtility.HtmlDecode(await (await GetAsync("/settings/sign-in")).Content.ReadAsStringAsync()), StringComparison.Ordinal);
        var made = await WithKeyAsync(open.Token, "/api/api-keys", "203.0.113.7", JsonContent.Create(new { name = "Sync", allowedNetworks = ShopNetworks }));
        Assert.Equal(HttpStatusCode.Created, made.StatusCode);
        var key = JsonDocument.Parse(await made.Content.ReadAsStringAsync()).RootElement.GetProperty("key");
        Assert.Equal("203.0.113.0/24", key.GetProperty("allowedNetworks")[0].GetString());
        var bad = await WithKeyAsync(open.Token, "/api/api-keys", "203.0.113.7", JsonContent.Create(new { name = "Here", allowedNetworks = Loopback }));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    [Fact]
    public async Task Passkeys_waiting_for_an_admin_are_listed_oldest_first()
    {
        var first = await AddPasskeyAsync("Phone", approved: false);
        await AddPasskeyAsync("Laptop", approved: true);
        var second = await AddPasskeyAsync("Tablet", approved: false);
        var waiting = await InScope(sp => sp.GetRequiredService<TrustedDeviceService>().WaitingAsync());
        Assert.Equal([first.Id, second.Id], waiting.Select(w => w.Passkey.Id));
        Assert.All(waiting, w => Assert.Equal("owner", w.Owner.Username));

        await InScope(sp => sp.GetRequiredService<TrustedDeviceService>().ApproveAsync(first.UserId, first.Id));
        Assert.Equal("passkey.approved_already", (await Assert.ThrowsAsync<DomainException>(() =>
            InScope(sp => sp.GetRequiredService<TrustedDeviceService>().ApproveAsync(first.UserId, first.Id)))).Code);
        Assert.Equal([second.Id], (await InScope(sp => sp.GetRequiredService<TrustedDeviceService>().WaitingAsync())).Select(w => w.Passkey.Id));
    }
}
