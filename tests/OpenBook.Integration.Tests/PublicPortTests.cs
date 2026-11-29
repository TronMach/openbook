using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application;
using OpenBook.Infrastructure.Net;
using OpenBook.Web.Hosting;
using OpenBook.Web.Security;

namespace OpenBook.Integration.Tests;

/// <summary>
/// <c>OpenBook:PublicPort</c> (2026-11-29): a second port that answers customers' pages, payment webhooks and static
/// files only, for a tunnel or proxy to face the internet while staff reach the ordinary port privately; and the
/// connection check on Settings → System, which opens the customers' address and says which port it came back to.
/// </summary>
public sealed partial class PublicPortTests : IAsyncLifetime
{
    private const string PortHeader = "X-Test-Port";
    private const int Public = 8081;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"openbook-public-port-{Guid.NewGuid():N}");
    private readonly ForwardToApp _forward = new();
    private WebTestDatabase _database = null!;
    private WebApplicationFactory<Program> _app = null!;
    private HttpClient _browser = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_folder);
        _database = new WebTestDatabase(_folder, "public-port.db");
        await _database.CreateAsync();
        _app = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            _database.Apply(b);
            b.UseSetting("OpenBook:DataProtectionKeys", Path.Combine(_folder, "keys"));
            b.UseSetting(PublicPort.Key, Public.ToString(CultureInfo.InvariantCulture));
            b.ConfigureServices(s =>
            {
                // The test server listens on no port; requests here say which one they came in on.
                s.AddSingleton<IStartupFilter, TestPorts>();
                // The connection check's calls come back to this app, as through a tunnel.
                s.AddHttpClient(ConnectionCheck.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => _forward);
            });
        });
        _browser = await PageSmokeTests.SetUpAsync(_app);
        _forward.App = _app;
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        SqliteConnection.ClearAllPools();
        await _database.DropAsync();
        TestFolder.Delete(_folder);
    }

    private sealed class TestPorts : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((http, go) =>
            {
                if (int.TryParse(http.Request.Headers[PortHeader], CultureInfo.InvariantCulture, out var port))
                    http.Connection.LocalPort = port;
                return go(http);
            });
            next(app);
        };
    }

    /// <summary>Sends the check's request to the test app, on the port <see cref="Port"/> says.</summary>
    private sealed class ForwardToApp : HttpMessageHandler
    {
        public WebApplicationFactory<Program>? App { get; set; }

        public int? Port { get; set; } = Public;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            using var invoker = new HttpMessageInvoker(App!.Server.CreateHandler(), disposeHandler: true);
            if (Port is { } port)
                request.Headers.Add(PortHeader, port.ToString(CultureInfo.InvariantCulture));
            return await invoker.SendAsync(request, cancellationToken);
        }
    }

    private async Task<HttpResponseMessage> OnPublicAsync(HttpMethod method, string path, HttpContent? content = null)
    {
        using var request = new HttpRequestMessage(method, path) { Content = content };
        request.Headers.Add(PortHeader, Public.ToString(CultureInfo.InvariantCulture));
        return await _browser.SendAsync(request);
    }

    private async Task AssertRefusedAsync(HttpMethod method, string path)
    {
        using var response = await OnPublicAsync(method, path, method == HttpMethod.Post ? new FormUrlEncodedContent([]) : null);
        Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{method} {path} answered {(int)response.StatusCode} on the public port.");
        Assert.Equal("Not found.", await response.Content.ReadAsStringAsync());
    }

    // Relative to the page's <base href="/">, as @Assets writes them.
    [GeneratedRegex("(?:href|src)=\"/?([^\":]+\\.(?:css|js))\"")]
    private static partial Regex Asset();

    [Fact]
    public async Task The_public_port_answers_customers_pages_only()
    {
        // The browser is signed in as the owner, which counts for nothing there.
        foreach (var path in new[] { "/", "/login", "/setup", "/settings", "/settings/system", "/customers", "/api/customers", "/api/openapi/v1.json",
            "/healthz", "/account/passkeys", "/invite/abc", "/capture/device-status/" + Guid.NewGuid(), "/not-a-page" })
            await AssertRefusedAsync(HttpMethod.Get, path);
        foreach (var path in new[] { "/login", "/logout", "/settings/system/connection-check", "/hooks/somewhere-else" })
            await AssertRefusedAsync(HttpMethod.Post, path);
        // Webhooks are posted, never opened.
        await AssertRefusedAsync(HttpMethod.Get, "/hooks/stripe");

        using var payment = await OnPublicAsync(HttpMethod.Get, "/pay/unavailable");
        Assert.Equal(HttpStatusCode.OK, payment.StatusCode);
        var page = await payment.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Sign out", page, StringComparison.Ordinal);

        // The page's styles and scripts come from the same port.
        var assets = Asset().Matches(page).Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.Contains(assets, a => a.Contains("blazor.web", StringComparison.Ordinal));
        Assert.Contains(assets, a => a.EndsWith(".css", StringComparison.Ordinal));
        foreach (var asset in assets)
        {
            using var file = await OnPublicAsync(HttpMethod.Get, "/" + asset);
            Assert.True(file.StatusCode == HttpStatusCode.OK, $"{asset} answered {(int)file.StatusCode} on the public port.");
        }

        // A customer's link that isn't valid is the app's own answer, not the gate's.
        using var portal = await OnPublicAsync(HttpMethod.Get, "/portal/not-a-token");
        Assert.NotEqual("Not found.", await portal.Content.ReadAsStringAsync());
        using var view = await OnPublicAsync(HttpMethod.Get, "/view/not-a-token");
        Assert.NotEqual("Not found.", await view.Content.ReadAsStringAsync());
        using var hook = await OnPublicAsync(HttpMethod.Post, "/hooks/stripe", new StringContent("{}"));
        Assert.NotEqual("Not found.", await hook.Content.ReadAsStringAsync());

        // The ordinary port is as before.
        Assert.Equal(HttpStatusCode.OK, (await _browser.GetAsync("/settings/system")).StatusCode);
    }

    [Fact]
    public async Task Reach_says_which_port_a_request_came_in_on()
    {
        var check = _app.Services.GetRequiredService<ConnectionCheck>();
        using var onPublic = await OnPublicAsync(HttpMethod.Get, PublicPort.ReachPath);
        var answer = await onPublic.Content.ReadFromJsonAsync<ConnectionCheck.Answer>();
        Assert.Equal(new ConnectionCheck.Answer(check.Instance, "public"), answer);
        Assert.Equal("no-store", onPublic.Headers.CacheControl?.ToString());

        using var anonymous = _app.CreateClient();
        Assert.Equal(new ConnectionCheck.Answer(check.Instance, "ordinary"), await anonymous.GetFromJsonAsync<ConnectionCheck.Answer>(PublicPort.ReachPath));
    }

    [Fact]
    public async Task The_connection_check_says_where_the_customers_address_leads()
    {
        var token = WebUtility.HtmlDecode(PageSmokeTests.Token().Match(await _browser.GetStringAsync("/settings/system")).Groups[1].Value);
        async Task<string> CheckAsync()
        {
            var posted = await _browser.PostAsync("/settings/system/connection-check", new FormUrlEncodedContent([new("__RequestVerificationToken", token)]));
            Assert.Equal(HttpStatusCode.Redirect, posted.StatusCode);
            Assert.Equal("/settings/system#connection", posted.Headers.Location?.OriginalString);
            return await _browser.GetStringAsync("/settings/system");
        }

        var page = await CheckAsync();
        Assert.Contains("There&#x27;s no address for customers&#x27; links yet", page, StringComparison.Ordinal);
        Assert.Contains("8081: customers&#x27; pages and payment webhooks only", page, StringComparison.Ordinal);

        await SaveLinkAddressAsync("https://books.example.test");
        page = await CheckAsync();
        Assert.Contains("https://books.example.test reaches OpenBook&#x27;s public port", page, StringComparison.Ordinal);
        Assert.Contains("alert success", page, StringComparison.Ordinal);

        _forward.Port = null;
        page = await CheckAsync();
        Assert.Contains("https://books.example.test reaches the whole of OpenBook, sign-in included", page, StringComparison.Ordinal);

        await SaveLinkAddressAsync("http://books.example.test");
        _forward.Port = Public;
        page = await CheckAsync();
        Assert.Contains("It isn&#x27;t HTTPS", page, StringComparison.Ordinal);
        Assert.DoesNotContain("alert success", page, StringComparison.Ordinal);
    }

    private async Task SaveLinkAddressAsync(string address)
    {
        using var scope = _app.Services.CreateScope();
        var email = scope.ServiceProvider.GetRequiredService<OpenBook.Application.Forms.EmailService>();
        await email.SaveSettingsAsync(new OpenBook.Application.Forms.EmailSettingsCommand(
            OpenBook.Domain.Companies.EmailDelivery.None, null, 587, default, null, null, false, null, null, null, address));
    }

    [Fact]
    public async Task The_check_never_opens_a_private_address_and_says_so()
    {
        var check = new ConnectionCheck(new OneClient(new HttpClient(PublicNetwork.Handler(new OutboundPolicy()))), new FixedClock());
        Assert.Equal(ReachOutcome.NoAddress, (await check.RunAsync(null, default)).Outcome);
        Assert.Equal(ReachOutcome.NotAnAddress, (await check.RunAsync("books.example.test", default)).Outcome);
        Assert.Equal(ReachOutcome.NotAnAddress, (await check.RunAsync("ftp://books.example.test", default)).Outcome);
        foreach (var address in new[] { "http://127.0.0.1:9", "https://192.168.1.20", "http://[::1]:9", "https://100.101.102.103" })
        {
            var result = await check.RunAsync(address, default);
            Assert.Equal(ReachOutcome.PrivateNetwork, result.Outcome);
            Assert.False(result.Reached);
        }

        Assert.Equal(ReachOutcome.PrivateNetwork, check.Last?.Outcome);
    }

    private sealed class OneClient(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private sealed class FixedClock : IClock
    {
        public DateTimeOffset UtcNow { get; } = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
    }

    [Theory]
    [InlineData(null, "8080", null, "http://*:8080;http://*:8081")]
    [InlineData(null, "8080;8443", null, "http://*:8080;http://*:8443;http://*:8081")]
    [InlineData("http://localhost:5188", "8080", null, "http://localhost:5188;http://localhost:8081")]
    [InlineData("https://+:443;http://+:80", null, null, "https://+:443;http://+:80;http://+:8081")]
    [InlineData(null, null, "8443", "https://*:8443;http://*:8081")]
    [InlineData(null, null, null, "http://localhost:5000;http://localhost:8081")]
    public void The_public_port_is_added_to_the_addresses_OpenBook_listens_on(string? urls, string? httpPorts, string? httpsPorts, string expected)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["urls"] = urls, ["http_ports"] = httpPorts, ["https_ports"] = httpsPorts,
        }).Build();
        Assert.Equal(expected, PublicPort.Urls(configuration, Public));
    }

    [Theory]
    [InlineData("http://*:8081")]
    [InlineData("http://localhost:5000;http://+:8081")]
    public void The_public_port_cant_be_one_OpenBook_already_uses_for_everything(string urls)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["urls"] = urls }).Build();
        var refused = Assert.Throws<InvalidOperationException>(() => PublicPort.Urls(configuration, Public));
        Assert.Contains("such as 8082", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("65536")]
    [InlineData("-1")]
    [InlineData("8081a")]
    [InlineData("http://*:8081")]
    public void A_setting_that_isnt_a_port_stops_OpenBook_starting(string value)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [PublicPort.Key] = value }).Build();
        Assert.Throws<InvalidOperationException>(() => PublicPort.Read(configuration));
        Assert.Null(PublicPort.Read(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [PublicPort.Key] = " " }).Build()));
    }
}
