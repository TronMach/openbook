using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using OpenBook.Web.Hosting;
using OpenBook.Web.Hosting.Outside;

namespace OpenBook.Integration.Tests;

/// <summary>
/// Reaching OpenBook through Cloudflare (L24): the whole set-up, sign-in included, against a pretend Cloudflare and a
/// pretend connector. The real ones are tried by hand, and the connector's Windows service by tools/test-server-install.ps1.
/// </summary>
public sealed class CloudflareSetupTests : IDisposable
{
    private const string Account = "0123456789abcdef0123456789abcdef";
    private const string Zone = "abcdefabcdefabcdefabcdefabcdefab";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"openbook-cloudflare-{Guid.NewGuid():N}");
    private readonly PretendCloudflare _cloudflare = new();
    private readonly PretendConnector _connector = new();
    private readonly Window _window;
    private readonly HttpClient _http;
    private int _restarts;

    public CloudflareSetupTests()
    {
        Directory.CreateDirectory(_folder);
        _http = new HttpClient(_cloudflare);
        _window = new Window(_cloudflare);
        _cloudflare.Connected = () => _connector.State == ConnectorState.Running;
        Settings("""{ "OpenBook": { "WindowsServer": { "Port": 5190 }, "PublicPort": 8081, "TrustedProxies": "127.0.0.1" } }""");
    }

    public void Dispose()
    {
        _http.Dispose();
        _cloudflare.Dispose();
        TestFolder.Delete(_folder);
    }

    private Installation Install() => Installation.Read(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["OpenBook:Install"] = "WindowsServer",
        ["OpenBook:WindowsServer:Folder"] = _folder,
    }).Build());

    private void Settings(string json) => File.WriteAllText(Path.Combine(_folder, "settings.json"), json);

    private CloudflareSetup Setup(string? client = "client-1") =>
        new(Install(), client, _http, _connector, _ => { _restarts++; return Task.CompletedTask; }, FreePort()) { Pause = TimeSpan.FromMilliseconds(1), Tries = 10 };

    private static int FreePort()
    {
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private Task<OutsideResult> Connect(bool customers = true, bool staff = false) => Setup().ConnectAsync(_window, customers, staff, CancellationToken.None);

    [Fact]
    public async Task Connecting_publishes_the_public_port_only_and_gives_the_access_up()
    {
        // A server installed before L23: its settings file has only the port.
        Settings("""{ "OpenBook": { "WindowsServer": { "Port": 5190 } } }""");

        var outcome = await Connect();

        Assert.True(outcome.Done, outcome.Message);
        Assert.Equal("https://pay.example.com", outcome.Customers);
        Assert.Null(outcome.Staff);
        Assert.Equal(1, _restarts);
        var tunnel = Assert.Single(_cloudflare.Tunnels);
        var port = new ConfigurationBuilder().AddJsonFile(Path.Combine(_folder, "settings.json")).Build()["OpenBook:PublicPort"];
        // The ordinary port, with the sign-in page, is never given to Cloudflare.
        Assert.Contains($"\"hostname\":\"pay.example.com\",\"service\":\"http://127.0.0.1:{port}\"", tunnel.Value, StringComparison.Ordinal);
        Assert.DoesNotContain("5190", tunnel.Value, StringComparison.Ordinal);
        Assert.EndsWith("{\"service\":\"http_status:404\"}]}}", tunnel.Value, StringComparison.Ordinal);
        var record = Assert.Single(_cloudflare.Records);
        Assert.Equal(("pay.example.com", "CNAME", tunnel.Key + ".cfargotunnel.com"), (record.Value.Name, record.Value.Type, record.Value.Content));
        Assert.Equal(PretendCloudflare.Key, _connector.Key);

        // Only what's needed is asked for, with no secret, and it's given up at the end and kept nowhere.
        Assert.Equal("zone.read dns.write teams-connectors.write", _window.Asked["scope"]);
        Assert.True(_cloudflare.Revoked);
        foreach (var file in Directory.GetFiles(_folder))
        {
            Assert.DoesNotContain(PretendCloudflare.Token, File.ReadAllText(file), StringComparison.Ordinal);
            Assert.DoesNotContain(PretendCloudflare.Key, File.ReadAllText(file), StringComparison.Ordinal);
        }

        Assert.DoesNotContain(_window.Said, m => JsonSerializer.Serialize(m).Contains(PretendCloudflare.Token, StringComparison.Ordinal) || JsonSerializer.Serialize(m).Contains(PretendCloudflare.Key, StringComparison.Ordinal));
        Assert.Equal("https://pay.example.com", OutsideState.Read(Install())!.Customers);
        Assert.Equal(new CloudflareStatus(true, "https://pay.example.com", false, true, Domain: "example.com"), Setup().Status());

        // Again: the same address and tunnel, put right without asking.
        _window.Choices = 0;
        _cloudflare.Revoked = false;
        Assert.True((await Connect()).Done);
        Assert.Equal(0, _window.Choices);
        Assert.Single(_cloudflare.Tunnels);
        Assert.Single(_cloudflare.Records);
        Assert.Equal(1, _restarts);
    }

    [Fact]
    public async Task OpenBooks_own_people_get_the_outside_port_never_the_ordinary_one()
    {
        Settings("""{ "OpenBook": { "WindowsServer": { "Port": 5190 }, "PublicPort": 8081, "OutsidePort": 8282, "TrustedProxies": "127.0.0.1" } }""");
        var outcome = await Connect(customers: true, staff: true);

        Assert.True(outcome.Done, outcome.Message);
        Assert.Equal("https://books.example.com", outcome.Staff);
        Assert.Equal("https://pay.example.com", outcome.Customers);
        var tunnel = Assert.Single(_cloudflare.Tunnels);
        Assert.Contains("\"hostname\":\"pay.example.com\",\"service\":\"http://127.0.0.1:8081\"", tunnel.Value, StringComparison.Ordinal);
        Assert.Contains("\"hostname\":\"books.example.com\",\"service\":\"http://127.0.0.1:8282\"", tunnel.Value, StringComparison.Ordinal);
        Assert.DoesNotContain("5190", tunnel.Value, StringComparison.Ordinal);
        Assert.Equal(2, _cloudflare.Records.Count);
        var state = OutsideState.Read(Install())!;
        Assert.Equal(("https://books.example.com", "https://pay.example.com"), (state.Staff, state.Customers));

        // Tailscale stays out of the way: one address for each.
        var tailscale = new OutsideSetup(Install(), new NoTailscale(installed: true), _ => Task.CompletedTask);
        Assert.Contains("already come in through Cloudflare", (await tailscale.ConnectAsync(customers: false, CancellationToken.None)).Message, StringComparison.Ordinal);

        // Staff no longer asked for: their address goes, the customers' stays as it was.
        _window.Choices = 0;
        outcome = await Connect(customers: true, staff: false);
        Assert.True(outcome.Done, outcome.Message);
        Assert.Null(outcome.Staff);
        Assert.Equal(0, _window.Choices);
        Assert.Equal("pay.example.com", Assert.Single(_cloudflare.Records).Value.Name);
        Assert.DoesNotContain("books.example.com", Assert.Single(_cloudflare.Tunnels).Value, StringComparison.Ordinal);
        Assert.Null(OutsideState.Read(Install())!.Staff);

        // And asked for again: only their name is asked, on the same domain and tunnel.
        outcome = await Connect(customers: true, staff: true);
        Assert.True(outcome.Done, outcome.Message);
        var asked = _window.Said.Last(m => m.Step == "choose");
        Assert.True(asked is { NeedsName: false, NeedsStaffName: true, Domains.Count: 1 });
        Assert.Single(_cloudflare.Tunnels);

        Assert.True((await Setup().DisconnectAsync(_window, hereOnly: false, CancellationToken.None)).Done);
        Assert.Empty(_cloudflare.Records);
        Assert.Empty(_cloudflare.Tunnels);
        Assert.Null(OutsideState.Read(Install()));
    }

    [Fact]
    public async Task The_outside_port_is_added_to_the_settings_only_for_staff_and_the_names_must_differ()
    {
        Assert.True((await Connect()).Done);
        Assert.DoesNotContain("OutsidePort", File.ReadAllText(Path.Combine(_folder, "settings.json")), StringComparison.Ordinal);
        Assert.Equal(0, _restarts);

        var settings = new OutsideSettings(Install());
        var (changed, port, publicPort, outsidePort) = settings.Ensure(outside: true);
        Assert.True(changed);
        Assert.Equal((5190, 8081), (port, publicPort));
        Assert.InRange(outsidePort!.Value, OutsideSettings.DefaultOutsidePort, OutsideSettings.DefaultOutsidePort + 100);
        Assert.False(settings.Ensure(outside: true).Changed);

        Assert.False((await Connect(customers: false, staff: false)).Done);
        Assert.True((await Setup().DisconnectAsync(_window, hereOnly: false, CancellationToken.None)).Done);
        Settings("""{ "OpenBook": { "WindowsServer": { "Port": 5190 }, "PublicPort": 8081, "OutsidePort": 8282, "TrustedProxies": "127.0.0.1" } }""");
        _window.Replies.Enqueue(new OutsideReply("example.com", "same", StaffName: "same"));
        Assert.True((await Connect(customers: true, staff: true)).Done);
        Assert.Contains(_window.Said, m => m.Text?.Contains("need different names", StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task Stopping_takes_away_what_openbook_made_and_nothing_else()
    {
        Assert.True((await Connect()).Done);
        _cloudflare.Records["ffffffffffffffffffffffffffffffff"] = ("www.example.com", "A", "203.0.113.5");
        _cloudflare.Tunnels[Guid.NewGuid().ToString()] = "someone else's";
        _cloudflare.Revoked = false;

        var outcome = await Setup().DisconnectAsync(_window, hereOnly: false, CancellationToken.None);

        Assert.True(outcome.Done, outcome.Message);
        Assert.Empty(outcome.Notes);
        Assert.Equal("www.example.com", Assert.Single(_cloudflare.Records).Value.Name);
        Assert.Equal("someone else's", Assert.Single(_cloudflare.Tunnels).Value);
        Assert.Equal(ConnectorState.None, _connector.State);
        Assert.True(_cloudflare.Revoked);
        Assert.Null(OutsideState.Read(Install()));
    }

    [Fact]
    public async Task The_connector_can_be_stopped_without_cloudflare()
    {
        Assert.True((await Connect()).Done);
        _cloudflare.Down = true;
        var outcome = await Setup(client: null).DisconnectAsync(_window, hereOnly: true, CancellationToken.None);
        Assert.True(outcome.Done);
        Assert.Contains("in your Cloudflare account: delete them there", outcome.Message, StringComparison.Ordinal);
        Assert.Equal(ConnectorState.None, _connector.State);
        Assert.Null(OutsideState.Read(Install()));
    }

    [Fact]
    public async Task A_name_in_use_is_left_alone_and_another_asked_for()
    {
        _cloudflare.Records["ffffffffffffffffffffffffffffffff"] = ("pay.example.com", "A", "203.0.113.5");
        _window.Replies.Enqueue(new OutsideReply("example.com", "pay"));
        _window.Replies.Enqueue(new OutsideReply("example.com", "not a name"));
        _window.Replies.Enqueue(new OutsideReply("elsewhere.example", "pay"));
        _window.Replies.Enqueue(new OutsideReply(null, null, Again: true));
        _window.Replies.Enqueue(new OutsideReply("example.com", " Invoices "));

        var outcome = await Connect();

        Assert.True(outcome.Done, outcome.Message);
        Assert.Equal("https://invoices.example.com", outcome.Customers);
        Assert.Equal("203.0.113.5", _cloudflare.Records["ffffffffffffffffffffffffffffffff"].Content);
        Assert.Contains(_window.Said, m => m.Step == "choose" && m.Text?.Contains("already used", StringComparison.Ordinal) == true);
        Assert.Equal(5, _window.Choices);
    }

    [Fact]
    public async Task Saying_no_or_closing_the_window_changes_nothing()
    {
        _window.Allow = false;
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Connect());
        Assert.Contains("wasn't allowed", refused.Message, StringComparison.Ordinal);

        _window.Allow = true;
        using var closed = new CancellationTokenSource();
        _window.OnChoose = closed.Cancel;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Setup().ConnectAsync(_window, customers: true, staff: false, closed.Token));

        Assert.True(_cloudflare.Revoked);
        Assert.Empty(_cloudflare.Tunnels);
        Assert.Empty(_cloudflare.Records);
        Assert.Equal(ConnectorState.None, _connector.State);
        Assert.Equal(0, _restarts);
        Assert.Null(OutsideState.Read(Install()));
    }

    [Fact]
    public async Task A_try_that_stopped_part_way_is_picked_up_by_the_next()
    {
        _cloudflare.RefuseRecords = true;
        var failed = await Assert.ThrowsAsync<InvalidOperationException>(() => Connect());
        Assert.Contains("No DNS for you", failed.Message, StringComparison.Ordinal);
        Assert.True(_cloudflare.Revoked);
        Assert.True(Setup().Status().Unfinished);
        Assert.Null(Setup().Status().Address);
        Assert.Null(OutsideState.Read(Install())!.Customers);

        _cloudflare.RefuseRecords = false;
        Assert.True((await Connect()).Done);
        Assert.Single(_cloudflare.Tunnels);

        // The tunnel deleted at Cloudflare by hand: a new one, and the same address points to it.
        _cloudflare.Tunnels.Clear();
        Assert.True((await Connect()).Done);
        Assert.Equal(Assert.Single(_cloudflare.Tunnels).Key + ".cfargotunnel.com", Assert.Single(_cloudflare.Records).Value.Content);
    }

    [Fact]
    public async Task A_connector_that_cant_get_out_is_said_and_a_slow_address_only_noted()
    {
        _cloudflare.Connected = () => false;
        var outcome = await Connect();
        Assert.False(outcome.Done);
        Assert.Contains("7844", outcome.Message, StringComparison.Ordinal);

        _cloudflare.Connected = () => true;
        _cloudflare.AddressKnown = false;
        outcome = await Connect();
        Assert.True(outcome.Done);
        Assert.Contains(outcome.Notes, n => n.Contains("can't be opened from this computer yet", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Tailscale_for_staff_and_cloudflare_for_customers_live_side_by_side()
    {
        new OutsideState("https://openbook.tail1234.ts.net", null, DateTimeOffset.UtcNow).Write(Install());
        Assert.True((await Connect()).Done);
        var state = OutsideState.Read(Install())!;
        Assert.Equal("https://openbook.tail1234.ts.net", state.Staff);
        Assert.Equal("https://pay.example.com", state.Customers);

        // Customers have one way in at a time, and turning Tailscale off leaves theirs.
        var tailscale = new OutsideSetup(Install(), new NoTailscale(installed: true), _ => Task.CompletedTask);
        Assert.Contains("through Cloudflare", (await tailscale.ConnectAsync(customers: true, CancellationToken.None)).Message, StringComparison.Ordinal);
        await new OutsideSetup(Install(), new NoTailscale(installed: false), _ => Task.CompletedTask).DisconnectAsync(CancellationToken.None);
        state = OutsideState.Read(Install())!;
        Assert.Null(state.Staff);
        Assert.Equal("https://pay.example.com", state.Customers);
        Assert.NotNull(state.Cloudflare);
    }

    [Fact]
    public async Task Without_a_registration_or_the_connector_it_isnt_offered()
    {
        Assert.False(Setup(client: null).Status().Offered);
        Assert.False((await Setup(client: null).ConnectAsync(_window, customers: true, staff: false, CancellationToken.None)).Done);
        _connector.Present = false;
        Assert.False(Setup().Status().Offered);
        Assert.Contains("installer", (await Connect()).Message, StringComparison.Ordinal);
        Assert.Empty(_window.Said);
    }

    [Fact]
    public void Only_our_own_answer_is_taken_from_the_browser()
    {
        Assert.Equal((true, "abc", null), CloudflareSignIn.ReadCallback("GET /callback?code=abc&state=s1 HTTP/1.1", "s1"));
        Assert.Equal((true, null, "access_denied"), CloudflareSignIn.ReadCallback("GET /callback?error=access_denied&state=s1 HTTP/1.1", "s1"));
        foreach (var line in new[] { "", "GET /favicon.ico HTTP/1.1", "GET /callback?code=abc HTTP/1.1", "GET /callback?code=abc&state=other HTTP/1.1", "POST /callback?code=abc&state=s1 HTTP/1.1", "GET /callback?code=abc&state=s1&state=s1 HTTP/1.1" })
            Assert.False(CloudflareSignIn.ReadCallback(line, "s1").Mine, line);
    }

    [Fact]
    public void A_state_file_with_anything_odd_in_it_names_nothing_at_cloudflare()
    {
        var good = new CloudflareLink(Account, Zone, "example.com", Guid.NewGuid().ToString(), "pay.example.com");
        Assert.True(good.IsValid);
        Assert.False((good with { Account = "../zones" }).IsValid);
        Assert.False((good with { Tunnel = "x/y" }).IsValid);
        Assert.False((good with { Host = "pay.other.com" }).IsValid);
        Assert.False((good with { StaffHost = "books.other.com" }).IsValid);
        Assert.False((good with { StaffHost = "pay.example.com" }).IsValid);
        Assert.False((good with { StaffRecord = new string('a', 32) }).IsValid);
        Assert.False((good with { Record = "1?a=b" }).IsValid);
        new OutsideState(null, "https://pay.example.com", DateTimeOffset.UtcNow, good with { Zone = "*" }).Write(Install());
        Assert.Null(OutsideState.Read(Install())!.Cloudflare);
    }

    /// <summary>The person and their browser: presses Allow (or not), and answers what's asked.</summary>
    private sealed class Window(PretendCloudflare cloudflare) : IOutsideConversation
    {
        public bool Allow { get; set; } = true;
        public int Choices { get; set; }
        public Action? OnChoose { get; set; }
        public Queue<OutsideReply> Replies { get; } = new();
        public List<OutsideMessage> Said { get; } = [];
        public Dictionary<string, string> Asked { get; private set; } = [];

        public async Task SayAsync(OutsideMessage message, CancellationToken ct)
        {
            Said.Add(message);
            if (message.Step != "open")
                return;
            Asked = QueryHelpers.ParseQuery(new Uri(message.Url!).Query).ToDictionary(p => p.Key, p => p.Value.ToString());
            cloudflare.Challenge = Asked["code_challenge"];
            using var browser = new HttpClient();
            // Another page guessing first, and a connection that says nothing: neither gets in the way.
            using var silent = new System.Net.Sockets.TcpClient();
            await silent.ConnectAsync(IPAddress.Loopback, new Uri(Asked["redirect_uri"]).Port, ct);
            Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(new Uri(Asked["redirect_uri"] + "?code=evil&state=guess"), ct)).StatusCode);
            var page = await browser.GetAsync(new Uri($"{Asked["redirect_uri"]}?{(Allow ? "code=good" : "error=access_denied")}&state={Uri.EscapeDataString(Asked["state"])}"), ct);
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        }

        public Task<OutsideReply> AskAsync(OutsideMessage message, CancellationToken ct)
        {
            Said.Add(message);
            Choices++;
            OnChoose?.Invoke();
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(Replies.Count > 0 ? Replies.Dequeue() : new OutsideReply("example.com", "pay", StaffName: "books"));
        }
    }

    private sealed class PretendConnector : IConnector
    {
        public bool Present { get; set; } = true;
        public ConnectorState State { get; private set; }
        public string? Key { get; private set; }

        public string? LocalTunnel => null;

        public void Install(string key) => (Key, State) = (key, ConnectorState.Running);

        public void Install(string tunnel, string? credentials, IReadOnlyList<(string Host, int Port)> addresses) =>
            throw new InvalidOperationException("Not with OpenBook's own registration.");

        public void Remove() => (Key, State) = (null, ConnectorState.None);
    }

    private sealed class NoTailscale(bool installed) : ITailscaleRunner
    {
        public string? Program => installed ? @"C:\tailscale.exe" : null;

        public Task<ProcessResult> RunAsync(IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken ct) => Task.FromResult(new ProcessResult(1, "", false));
    }

    /// <summary>Cloudflare's sign-in and API, and what <c>/reach</c> answers here and at the new address.</summary>
    private sealed class PretendCloudflare : HttpMessageHandler
    {
        public const string Token = "access-token-that-stays-in-memory";
        public const string Key = "ZXlKaElqb2lkR2hsSUd0bGVTQnZaaUIwYUdVZ2RIVnVibVZz";

        public Dictionary<string, string> Tunnels { get; } = [];
        public Dictionary<string, (string Name, string Type, string Content)> Records { get; } = [];
        public string? Challenge { get; set; }
        public bool Revoked { get; set; }
        public bool Down { get; set; }
        public bool RefuseRecords { get; set; }
        public bool AddressKnown { get; set; } = true;
        public Func<bool> Connected { get; set; } = () => true;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Down)
                throw new HttpRequestException("down");
            var url = request.RequestUri!;
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            if (url.AbsolutePath == "/reach")
            {
                if (url.Host == "127.0.0.1")
                    return Json($$"""{"openBook":"me","port":"{{(url.Port is >= 8200 ? "outside" : "public")}}"}""");
                // As the tunnel sends it on: to the port its settings name for the host.
                var service = Tunnels.Values.Select(v => System.Text.RegularExpressions.Regex.Match(v, $"\"hostname\":\"{System.Text.RegularExpressions.Regex.Escape(url.Host)}\",\"service\":\"http://127.0.0.1:(\\d+)\"")).FirstOrDefault(m => m.Success);
                return AddressKnown && Connected() && service is not null && Records.Values.Any(r => r.Name == url.Host)
                    ? Json($$"""{"openBook":"me","port":"{{(int.Parse(service.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) >= 8200 ? "outside" : "public")}}"}""")
                    : throw new HttpRequestException("no such host");
            }

            if (url.Host == "dash.cloudflare.com")
            {
                var form = QueryHelpers.ParseQuery(body);
                if (url.AbsolutePath.EndsWith("/revoke", StringComparison.Ordinal))
                {
                    Revoked = form["token"] == Token;
                    return Json("{}");
                }

                var challenge = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"].ToString())));
                return form["code"] == "good" && challenge == Challenge && !form.ContainsKey("client_secret")
                    ? Json($$"""{"access_token":"{{Token}}","expires_in":3600}""")
                    : Json("""{"error":"invalid_grant"}""", HttpStatusCode.BadRequest);
            }

            Assert.Equal("api.cloudflare.com", url.Host);
            Assert.Equal(Token, request.Headers.Authorization?.Parameter);
            var path = url.AbsolutePath["/client/v4".Length..];
            var last = path.Split('/')[^1];
            if (path == "/zones")
                return Ok(JsonSerializer.Serialize(new object[]
                {
                    new { id = Zone, name = "example.com", status = "active", account = new { id = Account, name = "Office" } },
                    new { id = Account, name = "new.example", status = "pending", account = new { id = Account, name = "Office" } },
                }));
            if (path == $"/zones/{Zone}/dns_records" && request.Method == HttpMethod.Get)
            {
                var name = QueryHelpers.ParseQuery(url.Query)["name"].ToString();
                return Ok(JsonSerializer.Serialize(Records.Where(r => r.Value.Name == name).Select(r => new { id = r.Key, type = r.Value.Type, name = r.Value.Name, content = r.Value.Content })));
            }

            if (path == $"/zones/{Zone}/dns_records")
            {
                if (RefuseRecords)
                    return Json("""{"success":false,"errors":[{"code":1,"message":"No DNS for you"}],"result":null}""", HttpStatusCode.Forbidden);
                using var asked = JsonDocument.Parse(body);
                var id = Guid.NewGuid().ToString("N");
                Assert.True(asked.RootElement.GetProperty("proxied").GetBoolean());
                Records[id] = (asked.RootElement.GetProperty("name").GetString()!, asked.RootElement.GetProperty("type").GetString()!, asked.RootElement.GetProperty("content").GetString()!);
                return Ok($$"""{"id":"{{id}}"}""");
            }

            if (path.StartsWith($"/zones/{Zone}/dns_records/", StringComparison.Ordinal) && request.Method == HttpMethod.Delete)
                return Records.Remove(last) ? Ok("{}") : Json("{}", HttpStatusCode.NotFound);

            var tunnels = $"/accounts/{Account}/cfd_tunnel";
            if (path == tunnels)
            {
                var id = Guid.NewGuid().ToString();
                Tunnels[id] = "";
                return Ok($$"""{"id":"{{id}}","token":"{{Key}}","status":"inactive"}""");
            }

            Assert.StartsWith(tunnels, path, StringComparison.Ordinal);
            var tunnel = path.Split('/')[4];
            if (!Tunnels.ContainsKey(tunnel))
                return Json("""{"success":false,"errors":[{"message":"not found"}]}""", HttpStatusCode.NotFound);
            if (last == "token")
                return Ok($"\"{Key}\"");
            if (last == "configurations")
            {
                Tunnels[tunnel] = body;
                return Ok("{}");
            }

            if (request.Method == HttpMethod.Delete)
            {
                // Refused while the connector is connected, as the real one does.
                if (Connected())
                    return Json("""{"success":false,"errors":[{"message":"active connections"}]}""", HttpStatusCode.BadRequest);
                Tunnels.Remove(tunnel);
                return Ok("{}");
            }

            return Ok($$"""{"id":"{{tunnel}}","status":"{{(Connected() ? "healthy" : "down")}}"}""");
        }

        private static HttpResponseMessage Ok(string result) => Json("""{"success":true,"errors":[],"messages":[],"result":""" + result + "}");

        private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
            new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }
}
