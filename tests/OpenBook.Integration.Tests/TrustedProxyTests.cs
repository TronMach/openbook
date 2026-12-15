using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace OpenBook.Integration.Tests;

/// <summary>
/// <c>OpenBook:TrustedProxies</c> (2026-11-29): forwarded client addresses are believed from the listed proxies only, so
/// someone reaching OpenBook's port directly can't claim to be in the office. The settings page says where it sees the
/// browser, which is what the device rule and the key lists go by.
/// </summary>
public sealed class TrustedProxyTests : IAsyncLifetime
{
    private const string AddressHeader = "X-Test-Address";
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"openbook-proxies-{Guid.NewGuid():N}");
    private WebTestDatabase _database = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_folder);
        _database = new WebTestDatabase(_folder, "proxies.db");
        await _database.CreateAsync();
    }

    public async Task DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        await _database.DropAsync();
        TestFolder.Delete(_folder);
    }

    private WebApplicationFactory<Program> App(string? proxies) => new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
    {
        _database.Apply(b);
        b.UseSetting("OpenBook:DataProtectionKeys", Path.Combine(_folder, "keys"));
        if (proxies is not null)
            b.UseSetting("OpenBook:TrustedProxies", proxies);
        b.ConfigureServices(s => s.AddSingleton<IStartupFilter, TestAddresses>());
    });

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

    private static async Task<string> SeenAsync(HttpClient browser, string from, string forwardedFor)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/settings/sign-in");
        request.Headers.Add(AddressHeader, from);
        request.Headers.Add("X-Forwarded-For", forwardedFor);
        var page = await (await browser.SendAsync(request)).Content.ReadAsStringAsync();
        var at = page.IndexOf("OpenBook sees this browser at ", StringComparison.Ordinal);
        Assert.True(at >= 0, "The page doesn't say where it sees the browser.");
        return page[(at + "OpenBook sees this browser at ".Length)..].Split(':')[0];
    }

    [Fact]
    public async Task Forwarded_addresses_count_only_from_a_listed_proxy()
    {
        await using var app = App("10.9.9.9, 172.18.0.0/16");
        var browser = await PageSmokeTests.SetUpAsync(app);

        Assert.Equal("203.0.113.7", await SeenAsync(browser, "10.9.9.9", "203.0.113.7"));
        Assert.Equal("198.51.100.4", await SeenAsync(browser, "172.18.0.3", "198.51.100.4"));
        // Straight to the port, claiming to be in the office: its own address counts.
        Assert.Equal("203.0.113.50", await SeenAsync(browser, "203.0.113.50", "192.168.1.20"));
        Assert.DoesNotContain("believed from anyone", await (await browser.GetAsync("/settings/sign-in")).Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_device_rule_goes_by_the_forwarded_address_not_the_proxys()
    {
        await using var app = App("10.9.9.9");
        var browser = await PageSmokeTests.SetUpAsync(app);
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OpenBook.Infrastructure.Persistence.OpenBookDbContext>();
            var settings = OpenBook.Domain.Companies.SignInSettings.Create();
            // The proxy's own network is trusted: that mustn't let in what it passes on from elsewhere.
            settings.RequireDevices(OpenBook.Domain.Companies.DeviceRule.OutsideTrustedNetworks, "10.9.9.0/24\n192.168.1.0/24");
            db.SignInSettings.Add(settings);
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.OK, await SettingsAsync("192.168.1.20"));
        Assert.Equal(HttpStatusCode.Redirect, await SettingsAsync("203.0.113.7"));

        async Task<HttpStatusCode> SettingsAsync(string forwardedFor)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/settings");
            request.Headers.Add(AddressHeader, "10.9.9.9");
            request.Headers.Add("X-Forwarded-For", forwardedFor);
            return (await browser.SendAsync(request)).StatusCode;
        }
    }

    [Fact]
    public async Task An_api_keys_address_list_goes_by_the_forwarded_address_not_the_proxys()
    {
        await using var app = App("10.9.9.9");
        await PageSmokeTests.SetUpAsync(app);
        await using var scope = app.Services.CreateAsyncScope();
        var owner = scope.ServiceProvider.GetRequiredService<OpenBook.Infrastructure.Persistence.OpenBookDbContext>().Users.Single();
        var keys = scope.ServiceProvider.GetRequiredService<OpenBook.Application.Companies.ApiKeyService>();
        var key = (await keys.CreateAsync(owner.Id, "Shop", allowedNetworks: "203.0.113.0/24")).Token;
        using var program = app.CreateClient();

        Assert.Equal(HttpStatusCode.OK, await AccountsAsync("203.0.113.7"));
        Assert.Equal(HttpStatusCode.Unauthorized, await AccountsAsync("198.51.100.4"));

        async Task<HttpStatusCode> AccountsAsync(string forwardedFor)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/accounts");
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key);
            request.Headers.Add(AddressHeader, "10.9.9.9");
            request.Headers.Add("X-Forwarded-For", forwardedFor);
            return (await program.SendAsync(request)).StatusCode;
        }
    }

    [Fact]
    public async Task Downloads_and_pages_are_never_kept_by_a_proxy()
    {
        await using var app = App(null);
        var browser = await PageSmokeTests.SetUpAsync(app);
        foreach (var path in new[] { "/inventory/items.csv", "/accountant/requests.csv", "/settings", "/api/accounts" })
        {
            var cache = (await browser.GetAsync(path)).Headers.CacheControl;
            Assert.True(cache is { Private: true } or { NoStore: true }, $"{path}: {cache}");
        }
    }

    [Fact]
    public async Task Without_a_list_forwarded_addresses_are_ignored()
    {
        await using var app = App(null);
        var browser = await PageSmokeTests.SetUpAsync(app);
        Assert.Equal("10.9.9.9", await SeenAsync(browser, "10.9.9.9", "203.0.113.7"));
    }

    [Fact]
    public void A_list_that_cant_be_read_stops_OpenBook_starting()
    {
        using var app = App("10.9.9.9, office");
        var refused = Assert.Throws<InvalidOperationException>(() => app.Server);
        Assert.Contains("OpenBook:TrustedProxies", refused.Message, StringComparison.Ordinal);
    }
}
