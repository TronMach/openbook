using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using OpenBook.Infrastructure.Net;
using OpenBook.Web.Hosting;
using OpenBook.Web.Hosting.Outside;

namespace OpenBook.Integration.Tests;

/// <summary>
/// Reaching OpenBook Server for Windows from outside (L23): reading Tailscale's answers, and what the setup helper's
/// commands ask Tailscale to do, against a pretend <c>tailscale.exe</c>. The real one is tried on a real tailnet by hand
/// (docs/dev/install-and-moving-in.md).
/// </summary>
public sealed class OutsideSetupTests : IDisposable
{
    private const string Name = "openbook.tail1234.ts.net";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"openbook-outside-{Guid.NewGuid():N}");
    private readonly FakeTailscale _tailscale = new();
    private int _restarts;

    public OutsideSetupTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => TestFolder.Delete(_folder);

    private Installation Install() => Installation.Read(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["OpenBook:Install"] = "WindowsServer",
        ["OpenBook:WindowsServer:Folder"] = _folder,
    }).Build());

    private OutsideSetup Setup() => new(Install(), _tailscale, _ => { _restarts++; return Task.CompletedTask; });

    private void Settings(string json) => File.WriteAllText(Path.Combine(_folder, "settings.json"), json);

    private static readonly string[] Addresses = ["100.101.102.103"];
    private static readonly string[] Names = [Name];

    private static string Status(string backend = "Running", bool https = true) => JsonSerializer.Serialize(new
    {
        Version = "1.90.0",
        BackendState = backend,
        Self = new { DNSName = Name + ".", HostName = "OFFICE-PC", TailscaleIPs = Addresses },
        CertDomains = https ? Names : null,
        CurrentTailnet = new { Name = "office@example.com", MagicDNSSuffix = "tail1234.ts.net" },
    });

    private static string Serve(int? staffPort = null, int? customersPort = null, bool customersPublic = false, bool staffPublic = false)
    {
        var web = new Dictionary<string, object>();
        var funnel = new Dictionary<string, bool>();
        if (staffPort is { } s)
            web[$"{Name}:443"] = new { Handlers = new Dictionary<string, object> { ["/"] = new { Proxy = $"http://127.0.0.1:{s}" } } };
        if (customersPort is { } c)
            web[$"{Name}:8443"] = new { Handlers = new Dictionary<string, object> { ["/"] = new { Proxy = $"http://127.0.0.1:{c}" } } };
        if (customersPublic)
            funnel[$"{Name}:8443"] = true;
        if (staffPublic)
            funnel[$"{Name}:443"] = true;
        return JsonSerializer.Serialize(new { TCP = new { }, Web = web, AllowFunnel = funnel });
    }

    [Fact]
    public void Tailscales_answers_are_read_and_anything_odd_counts_as_not_there()
    {
        var state = Tailscale.ParseStatus(Status())!;
        Assert.True(state.Running);
        Assert.Equal(Name, state.DnsName);
        Assert.Equal("openbook", state.Machine);
        Assert.Equal("tail1234.ts.net", state.Tailnet);
        Assert.True(state.HttpsReady);
        Assert.False(Tailscale.ParseStatus(Status("NeedsLogin", https: false))!.HttpsReady);
        Assert.Null(Tailscale.ParseStatus("not json"));

        var serve = Tailscale.ParseServe(Serve(5190, 8081, customersPublic: true), Name);
        Assert.Equal("http://127.0.0.1:5190", serve.TargetOf(443));
        Assert.Equal("http://127.0.0.1:8081", serve.TargetOf(8443));
        Assert.Contains(8443, serve.Public);
        Assert.DoesNotContain(443, serve.Public);
        // Another computer's names (a service published elsewhere) aren't this one's.
        Assert.Null(Tailscale.ParseServe(Serve(5190), "other.tail1234.ts.net").TargetOf(443));
        Assert.Same(ServeState.None, Tailscale.ParseServe("", Name));
        Assert.Empty(Tailscale.ParseServe("{}", Name).Targets);

        Assert.True(Tailscale.SameTarget("http://localhost:5190", 5190));
        Assert.True(Tailscale.SameTarget("http://127.0.0.1:5190/", 5190));
        Assert.False(Tailscale.SameTarget("http://127.0.0.1:5191", 5190));
        Assert.False(Tailscale.SameTarget("https+insecure://127.0.0.1:5190", 5190));
        Assert.False(Tailscale.SameTarget("http://192.168.1.5:5190", 5190));
        Assert.Equal("https://login.tailscale.com/f/funnel?node=abc", Tailscale.PageToOpen("Funnel is not enabled on your tailnet.\nTo enable, visit:\n\n         https://login.tailscale.com/f/funnel?node=abc\n"));
        Assert.Null(Tailscale.PageToOpen("error: something else"));
    }

    [Fact]
    public async Task Nothing_changes_until_tailscale_is_installed_signed_in_and_has_https()
    {
        Settings("""{ "OpenBook": { "WindowsServer": { "Port": 5190 } } }""");
        _tailscale.Installed = false;
        var outcome = await Setup().ConnectAsync(customers: true, CancellationToken.None);
        Assert.False(outcome.Done);
        Assert.Equal(Tailscale.DownloadPage, outcome.PageToOpen);
        Assert.False((await Setup().StatusAsync(CancellationToken.None)).Installed);

        _tailscale.Installed = true;
        _tailscale.Answer("status --json", Status("NeedsLogin", https: false), exitCode: 1);
        outcome = await Setup().ConnectAsync(customers: true, CancellationToken.None);
        Assert.Contains("isn't signed in", outcome.Message, StringComparison.Ordinal);

        _tailscale.Answer("status --json", Status(https: false));
        outcome = await Setup().ConnectAsync(customers: true, CancellationToken.None);
        Assert.Equal(Tailscale.DnsPage, outcome.PageToOpen);
        Assert.Contains("HTTPS", outcome.Message, StringComparison.Ordinal);

        Assert.DoesNotContain(_tailscale.Runs, r => r.StartsWith("serve --bg", StringComparison.Ordinal) || r.StartsWith("funnel", StringComparison.Ordinal) || r.StartsWith("set", StringComparison.Ordinal));
        Assert.Equal(0, _restarts);
        Assert.DoesNotContain("PublicPort", File.ReadAllText(Path.Combine(_folder, "settings.json")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Connecting_publishes_the_ordinary_port_on_the_tailnet_and_only_the_public_port_to_the_internet()
    {
        // A server installed before L23: its settings file has only the port.
        Settings("""{ "OpenBook": { "WindowsServer": { "Port": 5190 } } }""");
        _tailscale.Answer("status --json", Status());
        _tailscale.Answer("serve status --json", "{}");
        // The first free port from 8081: another program (an OpenBook server on this computer) may have that one.
        var port = OutsideSettings.FreePublicPort(5190);
        _tailscale.OnRun("funnel --bg", () => _tailscale.Answer("serve status --json", Serve(5190, port, customersPublic: true)));

        var outcome = await Setup().ConnectAsync(customers: true, CancellationToken.None);

        Assert.True(outcome.Done, outcome.Message);
        Assert.Equal($"https://{Name}", outcome.Staff);
        Assert.Equal($"https://{Name}:8443", outcome.Customers);
        Assert.Equal(1, _restarts);
        Assert.Contains(outcome.Notes, n => n.Contains("restarted", StringComparison.Ordinal));
        Assert.Contains("set --unattended=true", _tailscale.Runs);
        Assert.Contains("serve --bg --yes --https=443 http://127.0.0.1:5190", _tailscale.Runs);
        Assert.Contains($"funnel --bg --yes --https=8443 http://127.0.0.1:{port}", _tailscale.Runs);
        // The ordinary port, with the sign-in page, is never given to Funnel.
        Assert.DoesNotContain(_tailscale.Runs, r => r.StartsWith("funnel", StringComparison.Ordinal) && r.Contains(":5190", StringComparison.Ordinal));

        // The settings: what was there, plus the public port and this computer as the one proxy believed; the old file kept.
        var settings = new ConfigurationBuilder().AddJsonFile(Path.Combine(_folder, "settings.json")).Build();
        Assert.Equal("5190", settings["OpenBook:WindowsServer:Port"]);
        Assert.Equal(port.ToString(System.Globalization.CultureInfo.InvariantCulture), settings["OpenBook:PublicPort"]);
        Assert.Equal("127.0.0.1", settings["OpenBook:TrustedProxies"]);
        Assert.True(File.Exists(Path.Combine(_folder, "settings.json.bak")));

        // The page on the server reads what was published.
        var state = OutsideState.Read(Install())!;
        Assert.Equal($"https://{Name}", state.Staff);
        Assert.Equal($"https://{Name}:8443", state.Customers);

        // Again: nothing to change, so no restart, and the same answer.
        _tailscale.Runs.Clear();
        Assert.True((await Setup().ConnectAsync(customers: true, CancellationToken.None)).Done);
        Assert.Equal(1, _restarts);
        Assert.DoesNotContain(_tailscale.Runs, r => r.StartsWith("serve --bg", StringComparison.Ordinal));

        var status = await Setup().StatusAsync(CancellationToken.None);
        Assert.Equal($"https://{Name}", status.Staff);
        Assert.Equal($"https://{Name}:8443", status.Customers);
        Assert.True(status.LoopbackTrusted);
        Assert.Null(status.Problem);
    }

    [Fact]
    public async Task What_someone_else_published_is_left_alone_and_said()
    {
        // A server from before L23, so connecting would change its settings, but it stops first.
        Settings("""{ "OpenBook": { "WindowsServer": { "Port": 5190 } } }""");
        _tailscale.Answer("status --json", Status());
        _tailscale.Answer("serve status --json", Serve(staffPort: 3000));

        var outcome = await Setup().ConnectAsync(customers: false, CancellationToken.None);
        Assert.False(outcome.Done);
        Assert.Equal(0, _restarts);
        Assert.DoesNotContain("PublicPort", File.ReadAllText(Path.Combine(_folder, "settings.json")), StringComparison.Ordinal);
        Assert.Contains("something else", outcome.Message, StringComparison.Ordinal);
        Assert.Contains("http://127.0.0.1:3000", outcome.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(_tailscale.Runs, r => r.StartsWith("serve --bg", StringComparison.Ordinal));
        Assert.NotNull((await Setup().StatusAsync(CancellationToken.None)).Problem);
        Assert.Null(OutsideState.Read(Install()));
    }

    [Fact]
    public async Task A_page_tailscale_asks_for_is_passed_on()
    {
        Settings($$"""{ "OpenBook": { "WindowsServer": { "Port": 5190 }, "PublicPort": 8081, "TrustedProxies": "10.0.0.5" } }""");
        _tailscale.Answer("status --json", Status());
        _tailscale.Answer("serve status --json", "{}");
        _tailscale.OnRun("serve --bg", () => _tailscale.Answer("serve status --json", Serve(5190)));
        _tailscale.Answer("funnel --bg --yes --https=8443 http://127.0.0.1:8081",
            "Funnel is not enabled on your tailnet.\nTo enable, visit:\n\n         https://login.tailscale.com/f/funnel?node=n123\n", exitCode: 1);
        _tailscale.Answer("set --unattended=true", "flag provided but not defined: -unattended", exitCode: 2);

        var outcome = await Setup().ConnectAsync(customers: true, CancellationToken.None);
        Assert.False(outcome.Done);
        Assert.Equal("https://login.tailscale.com/f/funnel?node=n123", outcome.PageToOpen);
        Assert.Contains("allow Funnel", outcome.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("HTTPS", outcome.Message, StringComparison.Ordinal);
        Assert.Contains("published for your own people", outcome.Message, StringComparison.Ordinal);
        Assert.Contains(outcome.Notes, n => n.Contains("Run unattended", StringComparison.Ordinal));

        // A proxy already listed stays; this computer is added beside it.
        var settings = new ConfigurationBuilder().AddJsonFile(Path.Combine(_folder, "settings.json")).Build();
        Assert.Equal("10.0.0.5, 127.0.0.1", settings["OpenBook:TrustedProxies"]);
        Assert.Equal("8081", settings["OpenBook:PublicPort"]);
    }

    [Fact]
    public async Task Only_openbooks_own_addresses_are_turned_off()
    {
        Settings($$"""{ "OpenBook": { "WindowsServer": { "Port": 5190 }, "PublicPort": 8081, "TrustedProxies": "127.0.0.1" } }""");
        _tailscale.Answer("status --json", Status());
        _tailscale.Answer("serve status --json", Serve(5190, 8081, customersPublic: true));

        // Without customers this time: their pages come off the internet.
        _tailscale.OnRun("funnel --https=8443 off", () => _tailscale.Answer("serve status --json", Serve(5190)));
        var outcome = await Setup().ConnectAsync(customers: false, CancellationToken.None);
        Assert.True(outcome.Done, outcome.Message);
        Assert.Null(outcome.Customers);
        Assert.Contains("funnel --https=8443 off", _tailscale.Runs);
        Assert.Null(OutsideState.Read(Install())!.Customers);

        _tailscale.OnRun("serve --https=443 off", () => _tailscale.Answer("serve status --json", "{}"));
        outcome = await Setup().DisconnectAsync(CancellationToken.None);
        Assert.True(outcome.Done, outcome.Message);
        Assert.Contains("serve --https=443 off", _tailscale.Runs);
        Assert.DoesNotContain("serve reset", _tailscale.Runs);
        Assert.Null(OutsideState.Read(Install()));
    }

    [Fact]
    public async Task Funnel_on_the_sign_in_port_is_taken_back_to_the_tailnet()
    {
        Settings($$"""{ "OpenBook": { "WindowsServer": { "Port": 5190 }, "PublicPort": 8081, "TrustedProxies": "127.0.0.1" } }""");
        _tailscale.Answer("status --json", Status());
        _tailscale.Answer("serve status --json", Serve(5190, staffPublic: true));
        Assert.Contains("whole internet", (await Setup().StatusAsync(CancellationToken.None)).Problem, StringComparison.Ordinal);

        _tailscale.OnRun("funnel --https=443 off", () => _tailscale.Answer("serve status --json", "{}"));
        _tailscale.OnRun("serve --bg", () => _tailscale.Answer("serve status --json", Serve(5190)));
        Assert.True((await Setup().ConnectAsync(customers: false, CancellationToken.None)).Done);
        Assert.True(_tailscale.Runs.IndexOf("funnel --https=443 off") < _tailscale.Runs.IndexOf("serve --bg --yes --https=443 http://127.0.0.1:5190"));
    }

    [Fact]
    public void Only_tailscale_names_may_reach_tailscale_addresses_in_the_connection_check()
    {
        Assert.True(PublicNetwork.IsTailnetName("openbook.tail1234.ts.net"));
        Assert.True(PublicNetwork.IsTailnetName("OPENBOOK.TAIL1234.TS.NET."));
        Assert.False(PublicNetwork.IsTailnetName("ts.net.example.com"));
        Assert.False(PublicNetwork.IsTailnetName("evilts.net"));
        Assert.True(PublicNetwork.IsTailnet(IPAddress.Parse("100.101.102.103")));
        Assert.True(PublicNetwork.IsTailnet(IPAddress.Parse("fd7a:115c:a1e0::1")));
        Assert.False(PublicNetwork.IsTailnet(IPAddress.Parse("100.128.0.1")));
        Assert.False(PublicNetwork.IsTailnet(IPAddress.Parse("192.168.1.10")));
        Assert.False(PublicNetwork.IsTailnet(IPAddress.Parse("127.0.0.1")));
        Assert.False(PublicNetwork.IsPublic(IPAddress.Parse("100.101.102.103")));
    }

    /// <summary>A pretend <c>tailscale.exe</c>: answers by its arguments, and records each run.</summary>
    private sealed class FakeTailscale : ITailscaleRunner
    {
        private readonly Dictionary<string, ProcessResult> _answers = [];
        private readonly Dictionary<string, Action> _effects = [];

        public bool Installed { get; set; } = true;
        public List<string> Runs { get; } = [];

        public string? Program => Installed ? @"C:\Program Files\Tailscale\tailscale.exe" : null;

        public void Answer(string arguments, string output, int exitCode = 0) => _answers[arguments] = new ProcessResult(exitCode, output, false);

        /// <summary>What a run starting with <paramref name="prefix"/> changes, such as what <c>serve status</c> says afterwards.</summary>
        public void OnRun(string prefix, Action effect) => _effects[prefix] = effect;

        public Task<ProcessResult> RunAsync(IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken ct)
        {
            var line = string.Join(' ', arguments);
            Runs.Add(line);
            foreach (var (prefix, effect) in _effects)
            {
                if (line.StartsWith(prefix, StringComparison.Ordinal))
                    effect();
            }

            return Task.FromResult(_answers.TryGetValue(line, out var answer) ? answer : new ProcessResult(0, "", false));
        }
    }
}
