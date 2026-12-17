using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Companies;
using OpenBook.Domain.Companies;
using OpenBook.Infrastructure.Persistence;
using OpenBook.Web.Hosting;
using OpenBook.Web.Security;

namespace OpenBook.Integration.Tests;

/// <summary>
/// <c>OpenBook:OutsidePort</c> (L24 C5): the door for OpenBook's own people from the internet. What someone with a stolen
/// password, a copied API key, or only a username can do there, with no device rule chosen at all.
/// </summary>
public sealed partial class OutsidePortTests : IAsyncLifetime
{
    private const string PortHeader = "X-Test-Port";
    private const string AddressHeader = "X-Test-Address";
    private const int Outside = 8082;

    // The one PageSmokeTests.SetUpAsync chooses.
    private const string Password = "correct horse battery";
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"openbook-outside-port-{Guid.NewGuid():N}");
    private WebTestDatabase _database = null!;
    private WebApplicationFactory<Program> _app = null!;
    private HttpClient _browser = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_folder);
        _database = new WebTestDatabase(_folder, "outside-port.db");
        await _database.CreateAsync();
        _app = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            _database.Apply(b);
            b.UseSetting("OpenBook:DataProtectionKeys", Path.Combine(_folder, "keys"));
            b.UseSetting("OpenBook:RateLimits:SignInPerMinute", "0");
            b.UseSetting(OutsidePort.Key, Outside.ToString(CultureInfo.InvariantCulture));
            b.ConfigureServices(s => s.AddSingleton<IStartupFilter, TestConnections>());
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

    // The test server has no ports or addresses; requests here say theirs.
    private sealed class TestConnections : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((http, go) =>
            {
                if (int.TryParse(http.Request.Headers[PortHeader], CultureInfo.InvariantCulture, out var port))
                    http.Connection.LocalPort = port;
                if (IPAddress.TryParse(http.Request.Headers[AddressHeader], out var address))
                    http.Connection.RemoteIpAddress = address;
                return go(http);
            });
            next(app);
        };
    }

    private static HttpRequestMessage From(HttpMethod method, string path, bool outside = true, string address = "198.51.100.7", HttpContent? content = null)
    {
        var request = new HttpRequestMessage(method, path) { Content = content };
        if (outside)
            request.Headers.Add(PortHeader, Outside.ToString(CultureInfo.InvariantCulture));
        request.Headers.Add(AddressHeader, address);
        return request;
    }

    private async Task<HttpResponseMessage> GetAsync(string path, bool outside = true)
    {
        using var request = From(HttpMethod.Get, path, outside);
        return await _browser.SendAsync(request);
    }

    private async Task InDb(Func<OpenBookDbContext, Task> work)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        await work(scope.ServiceProvider.GetRequiredService<OpenBookDbContext>());
    }

    private static string? Goes(HttpResponseMessage response) => response.Headers.Location?.OriginalString;

    [Fact]
    public async Task A_password_alone_only_gets_as_far_as_adding_a_passkey_whatever_the_rule()
    {
        // No device rule: the same session is at home on the ordinary port.
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/settings", outside: false)).StatusCode);

        foreach (var path in new[] { "/", "/settings", "/reports", "/settings/sign-in", "/inventory/items.csv", "/_blazor/negotiate" })
            Assert.Equal("/account/passkeys?device=required", Goes(await GetAsync(path)));
        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync("/api/accounts")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/account/passkeys")).StatusCode);

        // A passkey that waits changes nothing; an approved one opens it.
        await InDb(async db =>
        {
            var session = await db.UserSessions.SingleAsync(s => s.EndedAt == null);
            var passkey = UserPasskey.Create(session.UserId, Guid.NewGuid().ToString("N"), [1, 2, 3], -7, 0, "Laptop", "localhost", DateTimeOffset.UtcNow, approved: false);
            db.UserPasskeys.Add(passkey);
            session.UsePasskey(passkey.Id);
            await db.SaveChangesAsync();
        });
        Assert.Equal("/account/passkeys?device=required", Goes(await GetAsync("/settings")));
        await InDb(async db =>
        {
            (await db.UserPasskeys.SingleAsync()).Approve("owner", DateTimeOffset.UtcNow);
            await db.SaveChangesAsync();
        });
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/settings")).StatusCode);
    }

    [Fact]
    public async Task A_passkey_added_from_outside_always_waits_for_an_admin()
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var session = await scope.ServiceProvider.GetRequiredService<OpenBookDbContext>().UserSessions.SingleAsync(s => s.EndedAt == null);
        var devices = scope.ServiceProvider.GetRequiredService<TrustedDeviceService>();
        Assert.False(await devices.ApprovesOwnPasskeysAsync(session.Id, IPAddress.Parse("198.51.100.7"), fromOutside: true));
        Assert.True(await devices.ApprovesOwnPasskeysAsync(session.Id, IPAddress.Parse("198.51.100.7"), fromOutside: false));
    }

    [Fact]
    public async Task Someone_with_only_the_password_cant_turn_two_factor_on_for_the_owner()
    {
        await InDb(async db =>
        {
            var settings = SignInSettings.Create();
            settings.RequireTwoFactor(UserRole.ViewOnly);
            db.SignInSettings.Add(settings);
            await db.SaveChangesAsync();
        });
        using var thief = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await SignInAsync(thief, Password, outside: true);

        foreach (var path in new[] { "/account/two-factor", "/account/two-factor?required=true", "/" })
        {
            using var request = From(HttpMethod.Get, path);
            Assert.Equal("/account/passkeys?device=required", Goes(await thief.SendAsync(request)));
        }

        // Inside, the role's two-factor comes first, as before.
        using var inside = From(HttpMethod.Get, "/", outside: false);
        Assert.Equal("/account/two-factor?required=true", Goes(await thief.SendAsync(inside)));
    }

    [Fact]
    public async Task Where_the_admin_allows_it_a_two_factor_code_stands_in_for_an_approved_device()
    {
        var secret = await OwnerWithTwoFactorAsync();
        using var away = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        // Not allowed: the code is asked for, then only adding a passkey is open, as with a password alone.
        Assert.EndsWith("/login/two-factor", Goes(await SignInAsync(away, Password, outside: true)), StringComparison.Ordinal);
        Assert.EndsWith("/", Goes(await PostOutsideAsync(away, "/login/two-factor", "two-factor", ("Input.Code", Code(secret, 1)))), StringComparison.Ordinal);
        Assert.Equal("/account/passkeys?device=required", Goes(await SendAsync(away, "/settings")));

        // Allowed: the session that passed the code goes everywhere...
        await InDb(async db =>
        {
            var settings = SignInSettings.Create();
            settings.AllowOutsideTwoFactor(true);
            db.SignInSettings.Add(settings);
            await db.SaveChangesAsync();
        });
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(away, "/settings")).StatusCode);
        // (one signed in with the password alone is told the code would work)
        Assert.Contains("a two-factor code also works", await (await GetAsync("/account/passkeys")).Content.ReadAsStringAsync(), StringComparison.Ordinal);

        // ...but a passkey it adds still waits for an admin.
        await using (var scope = _app.Services.CreateAsyncScope())
        {
            var session = await scope.ServiceProvider.GetRequiredService<OpenBookDbContext>().UserSessions.SingleAsync(s => s.EndedAt == null && s.WithTwoFactor);
            var devices = scope.ServiceProvider.GetRequiredService<TrustedDeviceService>();
            Assert.False(await devices.NeedsDeviceAsync(session.Id, IPAddress.Parse("198.51.100.7"), fromOutside: true));
            Assert.False(await devices.ApprovesOwnPasskeysAsync(session.Id, IPAddress.Parse("198.51.100.7"), fromOutside: true));
        }

        // A password alone still isn't enough, and nor is the code once two-factor sign-in is turned off.
        await InDb(async db =>
        {
            var owner = await db.Users.SingleAsync();
            var plain = UserSession.Start(owner.Id, owner.SecurityStamp, "Edge on Windows", "198.51.100.7", DateTimeOffset.UtcNow);
            db.UserSessions.Add(plain);
            await db.SaveChangesAsync();
            await using var scope = _app.Services.CreateAsyncScope();
            var devices = scope.ServiceProvider.GetRequiredService<TrustedDeviceService>();
            Assert.True(await devices.NeedsDeviceAsync(plain.Id, IPAddress.Parse("198.51.100.7"), fromOutside: true));
            var coded = await db.UserSessions.SingleAsync(s => s.EndedAt == null && s.WithTwoFactor);
            owner.DisableTwoFactor();
            await db.SaveChangesAsync();
            Assert.True(await devices.NeedsDeviceAsync(coded.Id, IPAddress.Parse("198.51.100.7"), fromOutside: true));
        });
    }

    [Fact]
    public async Task A_two_factor_code_never_loosens_a_rule_that_asks_for_approved_devices_from_outside()
    {
        var settings = SignInSettings.Create();
        settings.AllowOutsideTwoFactor(true);
        Assert.True(settings.OutsideTwoFactor);
        settings.RequireDevices(DeviceRule.Everywhere, null);
        Assert.False(settings.OutsideTwoFactor);
        Assert.Equal("device.outside_two_factor_rule", Assert.Throws<OpenBook.Domain.Common.DomainException>(() => settings.AllowOutsideTwoFactor(true)).Code);

        // A session that passed the code from outside, under a rule that asks for approved devices: still held back.
        await InDb(async db =>
        {
            var owner = await db.Users.SingleAsync();
            var coded = UserSession.Start(owner.Id, owner.SecurityStamp, "Edge on Windows", "198.51.100.7", DateTimeOffset.UtcNow, withTwoFactor: true);
            db.UserSessions.Add(coded);
            db.SignInSettings.Add(settings);
            await db.SaveChangesAsync();
            await using var scope = _app.Services.CreateAsyncScope();
            Assert.True(await scope.ServiceProvider.GetRequiredService<TrustedDeviceService>().NeedsDeviceAsync(coded.Id, IPAddress.Parse("198.51.100.7"), fromOutside: true));
        });
    }

    private async Task<string> OwnerWithTwoFactorAsync()
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var owner = await scope.ServiceProvider.GetRequiredService<OpenBookDbContext>().Users.SingleAsync();
        var twoFactor = scope.ServiceProvider.GetRequiredService<TwoFactorService>();
        var setup = await twoFactor.NewSetupAsync(owner.Id);
        await twoFactor.EnableAsync(owner.Id, setup.Secret, Code(setup.Secret, 0));
        return setup.Secret;
    }

    // A code for a step from now: each step's code is taken only once.
    private static string Code(string secret, int ahead) => Totp.Code(Base32.Decode(secret)!, Totp.Step(DateTimeOffset.UtcNow) + ahead);

    private static async Task<HttpResponseMessage> SendAsync(HttpClient browser, string path)
    {
        using var request = From(HttpMethod.Get, path);
        return await browser.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> PostOutsideAsync(HttpClient browser, string path, string handler, params (string Name, string Value)[] fields)
    {
        var page = await (await SendAsync(browser, path)).Content.ReadAsStringAsync();
        using var post = From(HttpMethod.Post, path, content: new FormUrlEncodedContent(
            [new("_handler", handler), new("__RequestVerificationToken", System.Net.WebUtility.HtmlDecode(Token().Match(page).Groups[1].Value)),
                .. fields.Select(f => new KeyValuePair<string, string>(f.Name, f.Value))]));
        return await browser.SendAsync(post);
    }

    [Fact]
    public async Task Guessing_from_the_internet_never_shuts_anyone_out_in_the_office()
    {
        using var guesser = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        // From many addresses, so no one of them is paused first.
        for (var i = 0; i < User.MaxFailedLoginsEverywhere; i++)
            await SignInAsync(guesser, "not the password", outside: true, $"198.51.100.{(i / 4) + 1}");

        // The internet's door is shut to the password for a while, the right one included...
        using var outside = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        Assert.Equal(HttpStatusCode.OK, (await SignInAsync(outside, Password, outside: true, "203.0.113.9")).StatusCode);
        // ...the office's isn't, and nor are passkeys (they go by the user's own lock).
        using var office = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        Assert.Equal(HttpStatusCode.Redirect, (await SignInAsync(office, Password, outside: false, "192.168.1.20")).StatusCode);
        await InDb(async db =>
        {
            Assert.Null((await db.Users.SingleAsync()).LockedUntil);
            Assert.Contains(await db.AuditRecords.Select(a => a.After).ToListAsync(), a => a?.Contains("wrong passwords from the internet", StringComparison.Ordinal) == true);
        });
    }

    [Fact]
    public async Task An_api_key_needs_an_address_list_there()
    {
        var (open, listed) = (await KeyAsync(null), await KeyAsync("198.51.100.0/24"));
        Assert.Equal(HttpStatusCode.OK, await ApiAsync(open, outside: false));
        Assert.Equal(HttpStatusCode.Unauthorized, await ApiAsync(open, outside: true));
        Assert.Equal(HttpStatusCode.OK, await ApiAsync(listed, outside: true));
        Assert.Equal(HttpStatusCode.Unauthorized, await ApiAsync(listed, outside: true, "203.0.113.9"));

        async Task<string> KeyAsync(string? networks)
        {
            await using var scope = _app.Services.CreateAsyncScope();
            var owner = await scope.ServiceProvider.GetRequiredService<OpenBookDbContext>().Users.SingleAsync();
            return (await scope.ServiceProvider.GetRequiredService<ApiKeyService>().CreateAsync(owner.Id, "Key " + networks, null, allowedNetworks: networks)).Token;
        }

        async Task<HttpStatusCode> ApiAsync(string key, bool outside, string address = "198.51.100.7")
        {
            using var program = _app.CreateClient();
            using var request = From(HttpMethod.Get, "/api/accounts", outside, address);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            return (await program.SendAsync(request)).StatusCode;
        }
    }

    [Fact]
    public async Task Setup_the_health_probe_and_the_api_description_arent_there()
    {
        foreach (var path in new[] { "/setup", "/Setup?code=x", "/healthz", "/api/openapi/v1.json" })
        {
            var response = await GetAsync(path);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("Not found.", await response.Content.ReadAsStringAsync());
        }

        var login = await GetAsync("/login");
        Assert.Contains("noindex", login.Headers.GetValues("X-Robots-Tag").Single(), StringComparison.Ordinal);
        // As the helper asks: not signed in.
        using var anyone = _app.CreateClient();
        using var reach = From(HttpMethod.Get, "/reach");
        Assert.Contains("\"port\":\"outside\"", await (await anyone.SendAsync(reach)).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/healthz", outside: false)).StatusCode);
    }

    [Fact]
    public async Task Downloads_and_pages_are_never_kept_by_a_proxy_and_static_files_may_be()
    {
        foreach (var path in new[] { "/inventory/items.csv", "/accountant/requests.csv", "/settings", "/api/accounts" })
        {
            var cache = (await GetAsync(path, outside: false)).Headers.CacheControl;
            Assert.True(cache is { Private: true } or { NoStore: true }, $"{path}: {cache}");
        }

        var page = await (await GetAsync("/login")).Content.ReadAsStringAsync();
        var style = Style().Match(page).Groups[1].Value;
        var asset = (await GetAsync("/" + style)).Headers.CacheControl;
        Assert.False(asset is { Private: true }, $"{style}: {asset}");
    }

    [Fact]
    public void The_port_is_its_own_and_listened_on_beside_the_others()
    {
        static IConfiguration Settings(string? value) => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [OutsidePort.Key] = value, ["urls"] = "http://localhost:5000" }).Build();
        Assert.Equal(8082, OutsidePort.Read(Settings("8082")));
        Assert.Null(OutsidePort.Read(Settings(" ")));
        Assert.Throws<InvalidOperationException>(() => OutsidePort.Read(Settings("front")));
        var both = PublicPort.Urls(Settings(null), 8082, PublicPort.Urls(Settings(null), 8081));
        Assert.Equal("http://localhost:5000;http://localhost:8081;http://localhost:8082", both);
        Assert.Contains(OutsidePort.Key, Assert.Throws<InvalidOperationException>(() => PublicPort.Urls(Settings(null), 5000, same: OutsidePort.SamePort(5000))).Message, StringComparison.Ordinal);
    }

    private static async Task<HttpResponseMessage> SignInAsync(HttpClient browser, string password, bool outside, string address = "198.51.100.7")
    {
        using var open = From(HttpMethod.Get, "/login", outside, address);
        var page = await (await browser.SendAsync(open)).Content.ReadAsStringAsync();
        using var post = From(HttpMethod.Post, "/login", outside, address, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["_handler"] = "login",
            ["__RequestVerificationToken"] = Token().Match(page).Groups[1].Value,
            ["Input.Username"] = "owner",
            ["Input.Password"] = password,
        }));
        return await browser.SendAsync(post);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex Token();

    [GeneratedRegex("href=\"/?([^\":]+\\.css)\"")]
    private static partial Regex Style();
}
