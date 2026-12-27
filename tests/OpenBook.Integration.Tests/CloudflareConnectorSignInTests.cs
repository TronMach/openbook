using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using OpenBook.Web.Hosting;
using OpenBook.Web.Hosting.Outside;

namespace OpenBook.Integration.Tests;

/// <summary>
/// Reaching OpenBook through Cloudflare with Cloudflare's own sign-in for its connector (2026-12-16), which needs no
/// registration of OpenBook's: the person types a web name they already have at Cloudflare, signs in in the browser, and the
/// connector makes the tunnel and the address. Against a pretend <c>cloudflared</c>, Cloudflare and connector; the real
/// ones are tried on a Windows PC by hand.
/// </summary>
public sealed class CloudflareConnectorSignInTests : IDisposable
{
    private const string Account = "0123456789abcdef0123456789abcdef";
    private const string Zone = "abcdefabcdefabcdefabcdefabcdefab";
    private const string OtherZone = "fedcbafedcbafedcbafedcbafedcbafe";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"openbook-cloudflared-{Guid.NewGuid():N}");
    private readonly PretendCloudflare _cloudflare;
    private readonly PretendCloudflared _cloudflared;
    private readonly PretendConnector _connector = new();
    private readonly Window _window = new();
    private readonly HttpClient _http;
    private int _restarts;

    public CloudflareConnectorSignInTests()
    {
        Directory.CreateDirectory(_folder);
        _cloudflare = new PretendCloudflare(_connector);
        _cloudflared = new PretendCloudflared(_cloudflare, _connector);
        _http = new HttpClient(_cloudflare);
        File.WriteAllText(Path.Combine(_folder, "settings.json"), """{ "OpenBook": { "WindowsServer": { "Port": 5190 }, "PublicPort": 8081, "TrustedProxies": "127.0.0.1" } }""");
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

    private CloudflareSetup Setup() =>
        new(Install(), clientId: null, _http, _connector, _ => { _restarts++; return Task.CompletedTask; }, cloudflared: _cloudflared) { Pause = TimeSpan.FromMilliseconds(1), Tries = 10 };

    private Task<OutsideResult> Connect(bool customers = true, bool staff = false, string domain = "example.com", string? name = null, string? staffName = null) =>
        Setup().ConnectAsync(_window, customers, staff, CancellationToken.None, domain, name, staffName);

    private bool SignInLeftBehind => Directory.EnumerateFileSystemEntries(_folder, "cloudflare-sign-in-*").Any() || _cloudflared.Homes.Any(Directory.Exists);

    [AdministratorFact]
    public async Task The_web_name_typed_in_gets_an_address_to_the_public_port_and_the_sign_in_is_deleted()
    {
        var status = Setup().Status();
        Assert.True(status.Offered);
        Assert.True(status.ByConnector);

        var outcome = await Connect(domain: "https://Example.com/");

        Assert.True(outcome.Done, outcome.Message);
        Assert.Equal("https://pay.example.com", outcome.Customers);
        Assert.Null(outcome.Staff);
        // The browser is sent to Cloudflare's own page, and nowhere else; nothing is bought or paid for.
        var open = Assert.Single(_window.Said, m => m.Step == "open");
        Assert.StartsWith("https://dash.cloudflare.com/argotunnel?", open.Url, StringComparison.Ordinal);
        Assert.DoesNotContain(_cloudflared.Commands, c => c.Contains("registrar", StringComparison.Ordinal));
        // One tunnel, the customers' address to the public port only, and the ordinary port nowhere.
        Assert.Single(_cloudflared.Tunnels);
        Assert.Equal([("pay.example.com", 8081)], _connector.Addresses);
        Assert.NotNull(_connector.Credentials);
        Assert.Equal(Cloudflare.TargetOf(_connector.Tunnel!), _cloudflare.Records["pay.example.com"]);
        Assert.False(SignInLeftBehind);
        Assert.Equal(0, _restarts);

        var link = OutsideState.Read(Install())!.Cloudflare!;
        Assert.True(link.ByConnector);
        Assert.Equal((Account, Zone, "example.com", Cloudflare.Routed), (link.Account, link.Zone, link.Domain, link.Record));
        Assert.Equal("https://pay.example.com", OutsideState.Read(Install())!.Customers);
        Assert.Equal(("https://pay.example.com", "example.com", true), (Setup().Status().Address, Setup().Status().Domain, Setup().Status().Connected));
    }

    [AdministratorFact]
    public async Task Staff_get_the_outside_port_and_their_own_name()
    {
        var outcome = await Connect(staff: true, name: "links", staffName: "office");

        Assert.True(outcome.Done, outcome.Message);
        Assert.Equal(("https://links.example.com", "https://office.example.com"), (outcome.Customers, outcome.Staff));
        Assert.Equal(1, _restarts);
        var outside = int.Parse(new ConfigurationBuilder().AddJsonFile(Path.Combine(_folder, "settings.json")).Build()["OpenBook:OutsidePort"]!, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal([("links.example.com", 8081), ("office.example.com", outside)], _connector.Addresses);
        Assert.DoesNotContain(_connector.Addresses, a => a.Port == 5190);
    }

    [Fact]
    public async Task What_is_typed_is_checked_before_the_browser_opens()
    {
        Assert.Contains("Type your web name", (await Connect(domain: "not a name")).Message, StringComparison.Ordinal);
        Assert.Contains("hyphens", (await Connect(name: "pay.me")).Message, StringComparison.Ordinal);
        Assert.Contains("different names", (await Connect(staff: true, name: "pay", staffName: "PAY")).Message, StringComparison.Ordinal);
        Assert.Empty(_window.Said);
        Assert.Empty(_cloudflared.Commands);
    }

    [AdministratorFact]
    public async Task Another_web_name_chosen_at_cloudflare_stops_before_anything_is_made()
    {
        _cloudflared.ChosenZone = OtherZone;

        var outcome = await Connect();

        Assert.False(outcome.Done);
        Assert.Contains("you chose other.com, but you typed example.com", outcome.Message, StringComparison.Ordinal);
        Assert.Empty(_cloudflared.Tunnels);
        Assert.Null(_connector.Tunnel);
        Assert.False(SignInLeftBehind);
        Assert.Null(OutsideState.Read(Install()));
    }

    [AdministratorFact]
    public async Task Where_the_sign_in_cant_read_the_domain_a_name_made_on_another_one_is_said()
    {
        _cloudflared.ChosenZone = OtherZone;
        _cloudflare.ApiAllowed = false;

        var outcome = await Connect();

        Assert.False(outcome.Done);
        Assert.Contains("Cloudflare made pay.example.com.other.com rather than pay.example.com", outcome.Message, StringComparison.Ordinal);
        Assert.Null(OutsideState.Read(Install())!.Cloudflare!.Record);
    }

    [AdministratorFact]
    public async Task A_name_someone_else_uses_is_left_alone()
    {
        _cloudflare.Records["pay.example.com"] = "192.0.2.1";

        var outcome = await Connect();

        Assert.False(outcome.Done);
        Assert.Contains("already used for something else", outcome.Message, StringComparison.Ordinal);
        Assert.Equal("192.0.2.1", _cloudflare.Records["pay.example.com"]);
        Assert.Empty(_cloudflared.Tunnels);

        // The same when the sign-in can't look first: the connector refuses to replace it.
        _cloudflare.ApiAllowed = false;
        outcome = await Connect();
        Assert.False(outcome.Done);
        Assert.Contains("already used for something else", outcome.Message, StringComparison.Ordinal);
        Assert.Equal("192.0.2.1", _cloudflare.Records["pay.example.com"]);
        Assert.DoesNotContain(_cloudflared.Commands, c => c.Contains("--overwrite-dns", StringComparison.Ordinal));
    }

    [AdministratorFact]
    public async Task Running_it_again_keeps_the_tunnel_and_the_address_and_can_add_staff()
    {
        Assert.True((await Connect()).Done);
        var tunnel = _connector.Tunnel;

        var again = await Connect(staff: true);

        Assert.True(again.Done, again.Message);
        Assert.Single(_cloudflared.Tunnels);
        Assert.Equal(tunnel, _connector.Tunnel);
        Assert.Equal("https://pay.example.com", again.Customers);
        Assert.Equal("https://books.example.com", again.Staff);
        Assert.Single(_cloudflared.Commands, c => c.Contains(" create ", StringComparison.Ordinal));
        Assert.Contains("move them to other.com", (await Connect(domain: "other.com")).Message, StringComparison.Ordinal);
    }

    [AdministratorFact]
    public async Task Stopping_takes_away_the_address_the_tunnel_and_the_connector()
    {
        Assert.True((await Connect()).Done);

        var stopped = await Setup().DisconnectAsync(_window, hereOnly: false, CancellationToken.None);

        Assert.True(stopped.Done, stopped.Message);
        Assert.Empty(stopped.Notes);
        Assert.Empty(_cloudflare.Records);
        Assert.Empty(_cloudflared.Tunnels);
        Assert.Equal(ConnectorState.None, _connector.State);
        Assert.Null(OutsideState.Read(Install()));
        Assert.False(SignInLeftBehind);
    }

    [AdministratorFact]
    public async Task What_the_sign_in_cant_remove_is_left_to_the_person_with_its_name()
    {
        _cloudflare.Records["other.example.com"] = "192.0.2.1";
        Assert.True((await Connect()).Done);
        _cloudflare.ApiAllowed = false;

        var stopped = await Setup().DisconnectAsync(_window, hereOnly: false, CancellationToken.None);

        Assert.True(stopped.Done);
        Assert.Contains(stopped.Notes, n => n.Contains("the CNAME named pay", StringComparison.Ordinal));
        Assert.Equal("192.0.2.1", _cloudflare.Records["other.example.com"]);
        Assert.Empty(_cloudflared.Tunnels);
    }

    [AdministratorFact]
    public async Task Stopping_with_another_web_name_chosen_changes_nothing()
    {
        Assert.True((await Connect()).Done);
        _cloudflared.ChosenZone = OtherZone;

        var stopped = await Setup().DisconnectAsync(_window, hereOnly: false, CancellationToken.None);

        Assert.False(stopped.Done);
        Assert.Equal(ConnectorState.Running, _connector.State);
        Assert.Single(_cloudflared.Tunnels);
    }

    [AdministratorFact]
    public async Task No_sign_in_in_time_changes_nothing()
    {
        _cloudflared.SignIn = false;

        await Assert.ThrowsAsync<InvalidOperationException>(() => Connect());

        Assert.Empty(_cloudflared.Tunnels);
        Assert.False(SignInLeftBehind);
        Assert.Null(OutsideState.Read(Install()));
    }

    [Fact]
    public void What_the_connector_writes_is_read_carefully()
    {
        Assert.Equal("https://dash.cloudflare.com/argotunnel?aud=&callback=https%3A%2F%2Flogin.cloudflareaccess.org%2Fabc",
            Cloudflared.LoginPage("2026-12-16T10:00:00Z INF https://dash.cloudflare.com/argotunnel?aud=&callback=https%3A%2F%2Flogin.cloudflareaccess.org%2Fabc"));
        Assert.Null(Cloudflared.LoginPage("Please open https://evil.example/argotunnel?x=1"));
        Assert.Null(Cloudflared.LoginPage("https://dash.cloudflare.com.evil.example/argotunnel?x=1"));

        var signIn = Cloudflared.ParseSignIn(PretendCloudflared.Pem(Zone), "cert.pem");
        Assert.Equal((Zone, Account, PretendCloudflared.Token), (signIn!.Zone, signIn.Account, signIn.Token));
        Assert.Null(Cloudflared.ParseSignIn("-----BEGIN ARGO TUNNEL TOKEN-----\nnot base64!\n-----END ARGO TUNNEL TOKEN-----", "f"));
        Assert.Null(Cloudflared.ParseSignIn(PretendCloudflared.Pem("../zone"), "f"));

        Assert.Equal(new RouteResult(true, false, "pay.example.com"), Cloudflared.ParseRoute("2026-12-16T10:00:00Z INF Added CNAME pay.example.com which will route to this tunnel tunnelID=x"));
        Assert.Equal(new RouteResult(false, true, "pay.example.com"), Cloudflared.ParseRoute("INF pay.example.com is already configured to route to your tunnel tunnelID=x"));
        Assert.Equal(new RouteResult(false, false, null), Cloudflared.ParseRoute("ERR Failed to add route"));
        Assert.Equal("Failed to add route", Cloudflared.LastWords("a\n2026-12-16T10:00:00Z ERR Failed to add route\n"));

        Assert.Equal("example.com", Cloudflared.DomainOf(" HTTPS://Example.com/path?x "));
        Assert.Null(Cloudflared.DomainOf("example"));
        Assert.Null(Cloudflared.DomainOf("exa mple.com"));

        var config = Cloudflared.Config("6f1d1a0e-0000-4000-8000-000000000001", @"C:\Program Data\O'Book\connector-tunnel.json", [("pay.example.com", 8081)]);
        Assert.Contains(@"credentials-file: 'C:\Program Data\O''Book\connector-tunnel.json'", config, StringComparison.Ordinal);
        Assert.EndsWith("  - hostname: pay.example.com\n    service: http://127.0.0.1:8081\n  - service: http_status:404\n", config, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => Cloudflared.Config("6f1d1a0e-0000-4000-8000-000000000001", "f", [("pay.example.com\n  - service: x", 8081)]));
    }

    /// <summary>The person: their browser goes to Cloudflare's page, where <see cref="PretendCloudflared"/> stands in for Cloudflare.</summary>
    private sealed class Window : IOutsideConversation
    {
        public List<OutsideMessage> Said { get; } = [];

        public Task SayAsync(OutsideMessage message, CancellationToken ct)
        {
            Said.Add(message);
            return Task.CompletedTask;
        }

        public Task<OutsideReply> AskAsync(OutsideMessage message, CancellationToken ct) => throw new InvalidOperationException("Nothing is asked: the web name was typed in.");
    }

    private sealed class PretendConnector : IConnector
    {
        public bool Present => true;
        public ConnectorState State { get; private set; }
        public string? Tunnel { get; private set; }
        public string? Credentials { get; private set; }
        public IReadOnlyList<(string Host, int Port)> Addresses { get; private set; } = [];
        public string? LocalTunnel => Credentials is null ? null : Tunnel;

        public void Install(string key) => throw new InvalidOperationException("Not with the connector's own sign-in.");

        public void Install(string tunnel, string? credentials, IReadOnlyList<(string Host, int Port)> addresses)
        {
            Assert.True(credentials is not null || LocalTunnel == tunnel);
            (Tunnel, Credentials, Addresses, State) = (tunnel, credentials ?? Credentials, addresses, ConnectorState.Running);
        }

        public void Remove() => (Tunnel, Credentials, Addresses, State) = (null, null, [], ConnectorState.None);
    }

    /// <summary>Cloudflare: its DNS records, its API where the sign-in's access reaches, and what <c>/reach</c> answers.</summary>
    private sealed class PretendCloudflare(PretendConnector connector) : HttpMessageHandler
    {
        public Dictionary<string, string> Records { get; } = [];
        public bool ApiAllowed { get; set; } = true;
        public HashSet<string> Healthy { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!;
            if (url.AbsolutePath == "/reach")
            {
                if (url.Host == "127.0.0.1")
                    return Task.FromResult(Json($$"""{"openBook":"me","port":"{{(url.Port == 8081 ? "public" : url.Port == 5190 ? "ordinary" : "outside")}}"}"""));
                var to = connector.Addresses.Where(a => a.Host == url.Host).Select(a => (int?)a.Port).FirstOrDefault();
                return connector.State == ConnectorState.Running && to is { } port && Records.TryGetValue(url.Host, out var target) && target == Cloudflare.TargetOf(connector.Tunnel!)
                    ? Task.FromResult(Json($$"""{"openBook":"me","port":"{{(port == 8081 ? "public" : "outside")}}"}"""))
                    : throw new HttpRequestException("no such host");
            }

            Assert.Equal("api.cloudflare.com", url.Host);
            Assert.Equal(PretendCloudflared.Token, request.Headers.Authorization?.Parameter);
            if (!ApiAllowed)
                return Task.FromResult(Json("""{"success":false,"errors":[{"code":10000,"message":"Authentication error"}]}""", HttpStatusCode.Forbidden));
            var path = url.AbsolutePath["/client/v4".Length..];
            if (path == $"/zones/{Zone}")
                return Task.FromResult(Ok("""{"id":"abcdefabcdefabcdefabcdefabcdefab","name":"example.com"}"""));
            if (path == $"/zones/{OtherZone}")
                return Task.FromResult(Ok("""{"id":"fedcbafedcbafedcbafedcbafedcbafe","name":"other.com"}"""));
            if (path == $"/zones/{Zone}/dns_records" && request.Method == HttpMethod.Get)
            {
                var name = QueryHelpers.ParseQuery(url.Query)["name"].ToString();
                return Task.FromResult(Ok(JsonSerializer.Serialize(Records.Where(r => r.Key == name).Select(r => new { id = Id(r.Key), type = r.Value.EndsWith(".cfargotunnel.com", StringComparison.Ordinal) ? "CNAME" : "A", name = r.Key, content = r.Value }))));
            }

            if (path.StartsWith($"/zones/{Zone}/dns_records/", StringComparison.Ordinal) && request.Method == HttpMethod.Delete)
            {
                var id = path.Split('/')[^1];
                return Task.FromResult(Records.Remove(Records.Keys.Single(k => Id(k) == id)) ? Ok("{}") : Json("{}", HttpStatusCode.NotFound));
            }

            if (path.Contains("/cfd_tunnel/", StringComparison.Ordinal))
                return Task.FromResult(Ok($$"""{"id":"{{path.Split('/')[^1]}}","status":"{{(connector.State == ConnectorState.Running ? "healthy" : "down")}}"}"""));
            throw new InvalidOperationException("Not asked for: " + path);
        }

        private static string Id(string name) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..32];

        private static HttpResponseMessage Ok(string result) => Json("""{"success":true,"errors":[],"messages":[],"result":""" + result + "}");

        private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
            new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }

    /// <summary><c>cloudflared</c>: its sign-in (the person picks the domain in the browser), tunnels and addresses.</summary>
    private sealed class PretendCloudflared(PretendCloudflare cloudflare, PretendConnector connector) : ICloudflared
    {
        public const string Token = "the-sign-in-files-access";

        public bool Present => true;
        public bool SignIn { get; set; } = true;
        public string ChosenZone { get; set; } = Zone;
        public HashSet<string> Tunnels { get; } = [];
        public List<string> Commands { get; } = [];
        public List<string> Homes { get; } = [];

        public static string Pem(string zone) =>
            "-----BEGIN ARGO TUNNEL TOKEN-----\n" + Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { zoneID = zone, accountID = Account, apiToken = Token, endpoint = "" })))
            + "\n-----END ARGO TUNNEL TOKEN-----\n";

        public async Task<ProcessResult> RunAsync(IReadOnlyList<string> arguments, string home, Func<string, Task>? line, TimeSpan timeout, CancellationToken ct)
        {
            Commands.Add(" " + string.Join(' ', arguments) + " ");
            Homes.Add(home);
            Assert.True(Directory.Exists(home));
            if (arguments is ["tunnel", "login"])
            {
                await line!("2026-12-16T10:00:00Z INF Please open the following URL and log in with your Cloudflare account:");
                await line("https://dash.cloudflare.com/argotunnel?aud=&callback=https%3A%2F%2Flogin.cloudflareaccess.org%2Fxyz");
                if (!SignIn)
                    return new ProcessResult(-1, "Waiting for login...", TimedOut: true);
                Directory.CreateDirectory(Path.Combine(home, ".cloudflared"));
                await File.WriteAllTextAsync(Path.Combine(home, ".cloudflared", "cert.pem"), Pem(ChosenZone), ct);
                return new ProcessResult(0, "You have successfully logged in.", false);
            }

            Assert.Equal(["tunnel", "--origincert"], arguments.Take(2));
            Assert.Equal(Path.Combine(home, ".cloudflared", "cert.pem"), arguments[2]);
            Assert.True(File.Exists(arguments[2]));
            switch (arguments.Skip(3).ToArray())
            {
                case ["create", "--credentials-file", var file, var name]:
                    Assert.StartsWith(home, file, StringComparison.Ordinal);
                    Assert.StartsWith("openbook-example-com-", name, StringComparison.Ordinal);
                    var id = Guid.NewGuid().ToString();
                    Tunnels.Add(id);
                    await File.WriteAllTextAsync(file, JsonSerializer.Serialize(new { AccountTag = Account, TunnelSecret = "c2VjcmV0LXNlY3JldC1zZWNyZXQtc2VjcmV0", TunnelID = id }), ct);
                    return new ProcessResult(0, $"Created tunnel {name} with id {id}", false);
                case ["route", "dns", .. var rest]:
                    var overwrite = rest[0] == "--overwrite-dns";
                    var (tunnel, host) = (rest[^2], rest[^1]);
                    var made = ChosenZone == Zone ? host : host + ".other.com";
                    if (cloudflare.Records.TryGetValue(made, out var there) && !overwrite)
                    {
                        return there == Cloudflare.TargetOf(tunnel)
                            ? new ProcessResult(0, $"INF {made} is already configured to route to your tunnel tunnelID={tunnel}", false)
                            : new ProcessResult(1, $"Failed to add route: code: 1003, reason: Failed to create record {made} with err An A, AAAA, or CNAME record with that host already exists.", false);
                    }

                    cloudflare.Records[made] = Cloudflare.TargetOf(tunnel);
                    return new ProcessResult(0, $"2026-12-16T10:00:00Z INF Added CNAME {made} which will route to this tunnel tunnelID={tunnel}", false);
                case ["cleanup", _]:
                    return new ProcessResult(0, "", false);
                case ["delete", var gone]:
                    if (connector.State == ConnectorState.Running)
                        return new ProcessResult(1, "ERR Cannot delete tunnel because it has active connections", false);
                    Tunnels.Remove(gone);
                    return new ProcessResult(0, "Deleted tunnel", false);
                default:
                    throw new InvalidOperationException("Not expected: " + string.Join(' ', arguments));
            }
        }
    }
}
