using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OpenBook.Web.Hosting.Outside;

/// <summary>How a run of <c>tailscale.exe</c> went: its exit code and what it wrote, and whether it was stopped for taking too long.</summary>
public sealed record ProcessResult(int ExitCode, string Output, bool TimedOut)
{
    public bool Succeeded => ExitCode == 0 && !TimedOut;
}

/// <summary>Runs Tailscale's command line; tests give a fake one.</summary>
public interface ITailscaleRunner
{
    /// <summary>Where <c>tailscale.exe</c> is, or null when Tailscale isn't installed.</summary>
    string? Program { get; }

    Task<ProcessResult> RunAsync(IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken ct);
}

/// <summary>
/// The real <c>tailscale.exe</c>, from where Tailscale's installer puts it (Program Files) only, never from the path or the
/// current folder: this runs as administrator.
/// </summary>
public sealed class TailscaleRunner : ITailscaleRunner
{
    public string? Program
    {
        get
        {
            foreach (var folder in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
            {
                var root = Environment.GetFolderPath(folder);
                if (root.Length == 0)
                    continue;
                var file = Path.Combine(root, "Tailscale", "tailscale.exe");
                if (File.Exists(file))
                    return file;
            }

            return null;
        }
    }

    public async Task<ProcessResult> RunAsync(IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var program = Program ?? throw new InvalidOperationException(Tailscale.NotInstalled);
        var start = new ProcessStartInfo(program)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        var output = new StringBuilder();
        using var process = new Process { StartInfo = start };
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (output) output.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (output) output.AppendLine(e.Data); };
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Waiting for someone to allow something in their browser: what it printed says where.
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None);
            lock (output)
                return new ProcessResult(-1, output.ToString(), TimedOut: true);
        }

        // The last lines arrive after the exit.
        process.WaitForExit();
        lock (output)
            return new ProcessResult(process.ExitCode, output.ToString(), TimedOut: false);
    }
}

/// <summary>What <c>tailscale status --json</c> says about this computer.</summary>
/// <param name="Backend">Tailscale's own word: <c>Running</c>, <c>NeedsLogin</c>, <c>Stopped</c> and so on.</param>
/// <param name="DnsName">This computer's full name on the tailnet (<c>openbook.tail1234.ts.net</c>), without the final dot.</param>
/// <param name="Machine">The first part of <paramref name="DnsName"/>: the name Tailscale gives this computer.</param>
/// <param name="Tailnet">The tailnet's name (<c>tail1234.ts.net</c>).</param>
/// <param name="HttpsReady">HTTPS certificates are turned on for the tailnet (it lists certificate names).</param>
public sealed record TailscaleState(string Backend, string? DnsName, string? Machine, string? Tailnet, bool HttpsReady)
{
    public bool Running => Backend == "Running";
}

/// <summary>
/// What <c>tailscale serve status --json</c> says is published from this computer: where its HTTPS ports send requests,
/// and which of them Funnel opens to the internet.
/// </summary>
public sealed record ServeState(IReadOnlyDictionary<int, string> Targets, IReadOnlySet<int> Public)
{
    public static readonly ServeState None = new(new Dictionary<int, string>(), new HashSet<int>());

    public string? TargetOf(int port) => Targets.TryGetValue(port, out var target) ? target : null;
}

/// <summary>Reading Tailscale's answers. Its JSON is "subject to change", so anything missing counts as not there.</summary>
public static partial class Tailscale
{
    public const string NotInstalled = "Tailscale isn't installed on this computer.";

    /// <summary>Tailscale's page for Windows: the one download a person is sent to.</summary>
    public const string DownloadPage = "https://tailscale.com/download/windows";

    public const string AdminConsole = "https://login.tailscale.com/admin";
    public const string DnsPage = "https://login.tailscale.com/admin/dns";
    public const string MachinesPage = "https://login.tailscale.com/admin/machines";
    public const string UsersPage = "https://login.tailscale.com/admin/users";

    public static TailscaleState? ParseStatus(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;
            var backend = Text(root, "BackendState") ?? "NoState";
            string? dns = null;
            if (root.TryGetProperty("Self", out var self) && self.ValueKind == JsonValueKind.Object)
                dns = Text(self, "DNSName")?.TrimEnd('.');
            if (string.IsNullOrEmpty(dns))
                dns = null;

            string? tailnet = null;
            if (root.TryGetProperty("CurrentTailnet", out var current) && current.ValueKind == JsonValueKind.Object)
                tailnet = Text(current, "MagicDNSSuffix");
            tailnet ??= Text(root, "MagicDNSSuffix");
            if (string.IsNullOrEmpty(tailnet) && dns is not null && dns.IndexOf('.', StringComparison.Ordinal) is var dot and > 0)
                tailnet = dns[(dot + 1)..];
            tailnet = string.IsNullOrEmpty(tailnet) ? null : tailnet.TrimEnd('.');

            var machine = dns is null ? null : dns.Split('.')[0];
            var https = root.TryGetProperty("CertDomains", out var certs) && certs.ValueKind == JsonValueKind.Array && certs.GetArrayLength() > 0;
            return new TailscaleState(backend, dns, machine, tailnet, https);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The HTTPS ports published from <paramref name="dnsName"/> and where each one's <c>/</c> goes, from the serve
    /// configuration (<c>Web</c> keyed "name:port", <c>AllowFunnel</c> keyed the same way).
    /// </summary>
    public static ServeState ParseServe(string json, string? dnsName)
    {
        if (string.IsNullOrWhiteSpace(json))
            return ServeState.None;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return ServeState.None;

            var targets = new Dictionary<int, string>();
            if (root.TryGetProperty("Web", out var web) && web.ValueKind == JsonValueKind.Object)
            {
                foreach (var site in web.EnumerateObject())
                {
                    if (Port(site.Name, dnsName) is not { } port || site.Value.ValueKind != JsonValueKind.Object
                        || !site.Value.TryGetProperty("Handlers", out var handlers) || handlers.ValueKind != JsonValueKind.Object
                        || !handlers.TryGetProperty("/", out var handler) || handler.ValueKind != JsonValueKind.Object
                        || Text(handler, "Proxy") is not { Length: > 0 } proxy)
                        continue;
                    targets[port] = proxy.TrimEnd('/');
                }
            }

            var open = new HashSet<int>();
            if (root.TryGetProperty("AllowFunnel", out var funnel) && funnel.ValueKind == JsonValueKind.Object)
            {
                foreach (var site in funnel.EnumerateObject())
                {
                    if (site.Value.ValueKind == JsonValueKind.True && Port(site.Name, dnsName) is { } port)
                        open.Add(port);
                }
            }

            return new ServeState(targets, open);
        }
        catch (JsonException)
        {
            return ServeState.None;
        }
    }

    /// <summary>The first page Tailscale asks a person to open (to allow HTTPS or Funnel, or to sign in), if it named one.</summary>
    public static string? PageToOpen(string output)
    {
        var match = TailscaleLink().Match(output ?? "");
        return match.Success ? match.Value.TrimEnd('.', ',', ')', '"', '\'') : null;
    }

    /// <summary>Whether two proxy targets are the same local address (<c>http://127.0.0.1:5190</c> and <c>http://localhost:5190</c>).</summary>
    public static bool SameTarget(string? target, int port) =>
        target is not null && Uri.TryCreate(target, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttp && uri.Port == port && (uri.IsLoopback || uri.Host == "127.0.0.1");

    private static int? Port(string key, string? dnsName)
    {
        var colon = key.LastIndexOf(':');
        if (colon <= 0 || !int.TryParse(key.AsSpan(colon + 1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var port))
            return null;
        return dnsName is null || string.Equals(key[..colon].TrimEnd('.'), dnsName, StringComparison.OrdinalIgnoreCase) ? port : null;
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    [GeneratedRegex(@"https://(login\.)?tailscale\.com/[^\s""'<>]+", RegexOptions.CultureInvariant)]
    private static partial Regex TailscaleLink();
}
