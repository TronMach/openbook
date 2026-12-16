using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OpenBook.Web.Hosting.Outside;

/// <summary>Runs Cloudflare's connector program for the set-up; tests give a pretend one.</summary>
public interface ICloudflared
{
    /// <summary>The program came with this copy of OpenBook.</summary>
    bool Present { get; }

    /// <summary>
    /// Runs it with <paramref name="home"/> as its home folder, so what it keeps (the sign-in file) lands there and nowhere
    /// else, and passes each line it writes to <paramref name="line"/> as it comes.
    /// </summary>
    Task<ProcessResult> RunAsync(IReadOnlyList<string> arguments, string home, Func<string, Task>? line, TimeSpan timeout, CancellationToken ct);
}

/// <summary>
/// <c>cloudflared.exe</c> beside OpenBook (<see cref="ConnectorService.Program"/>), never one from the path: this runs as
/// administrator. It's given no path to search, so it can't open a browser itself; the helper opens the page it names, in
/// the person's own browser, not as administrator.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class CloudflaredRunner : ICloudflared
{
    public bool Present => File.Exists(ConnectorService.Program);

    public async Task<ProcessResult> RunAsync(IReadOnlyList<string> arguments, string home, Func<string, Task>? line, TimeSpan timeout, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        if (!Present)
            throw new InvalidOperationException($"Cloudflare's connector isn't beside OpenBook ({ConnectorService.Program}). Run the OpenBook installer again, then try once more.");
        var start = new ProcessStartInfo(ConnectorService.Program)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = home,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        // Its own folder is ~\.cloudflared; HOME first, then USERPROFILE.
        start.Environment["HOME"] = home;
        start.Environment["USERPROFILE"] = home;
        start.Environment["PATH"] = home;

        var output = new StringBuilder();
        var lines = System.Threading.Channels.Channel.CreateUnbounded<string>();
        using var process = new Process { StartInfo = start };
        void Take(string? text)
        {
            if (text is null)
                return;
            lock (output)
                output.AppendLine(text);
            lines.Writer.TryWrite(text);
        }

        process.OutputDataReceived += (_, e) => Take(e.Data);
        process.ErrorDataReceived += (_, e) => Take(e.Data);
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        var passing = Task.Run(async () =>
        {
            await foreach (var text in lines.Reader.ReadAllAsync(CancellationToken.None))
            {
                if (line is not null)
                    await line(text);
            }
        }, CancellationToken.None);
        var timedOut = false;
        try
        {
            await process.WaitForExitAsync(limit.Token);
            // The last lines arrive after the exit.
            process.WaitForExit();
        }
        catch (OperationCanceledException)
        {
            timedOut = !ct.IsCancellationRequested;
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None);
        }
        finally
        {
            lines.Writer.TryComplete();
            await passing;
        }

        ct.ThrowIfCancellationRequested();
        lock (output)
            return new ProcessResult(timedOut ? -1 : process.ExitCode, output.ToString(), timedOut);
    }
}

/// <summary>The sign-in file Cloudflare gives the connector: the domain chosen, its account, and access to make tunnels and their addresses there.</summary>
public sealed record ConnectorSignIn(string Zone, string Account, string Token, string File);

/// <summary>What <c>cloudflared tunnel route dns</c> did.</summary>
/// <param name="Name">The name it made or found, which can differ from the one asked for (see <see cref="Cloudflared.ParseRoute"/>).</param>
public sealed record RouteResult(bool Made, bool Already, string? Name);

/// <summary>
/// Reaching OpenBook through Cloudflare with Cloudflare's own sign-in for its connector (<c>cloudflared tunnel login</c>),
/// which needs no registration of OpenBook's: the person signs in in their browser and picks the domain, and the connector
/// gets a file that can make tunnels and addresses on that domain. Reading what it writes; anything odd counts as not there.
/// </summary>
public static partial class Cloudflared
{
    /// <summary>The pages it names are Cloudflare's own and nothing else.</summary>
    public static string? LoginPage(string? line) =>
        line is null || line.Length > 16 * 1024 ? null : LoginUrl().Match(line) is { Success: true } found && found.Value.Length < 4096 ? found.Value : null;

    /// <summary>The domain, account and access in <c>cert.pem</c>: a block of base64 JSON. Older files carry a certificate and key too, which aren't needed.</summary>
    public static ConnectorSignIn? ParseSignIn(string? pem, string file)
    {
        if (pem is null || pem.Length > 64 * 1024)
            return null;
        var block = TokenBlock().Match(pem);
        if (!block.Success)
            return null;
        try
        {
            using var document = JsonDocument.Parse(Convert.FromBase64String(Regex.Replace(block.Groups[1].Value, @"\s", "")));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;
            var (zone, account, token) = (Text(root, "zoneID"), Text(root, "accountID"), Text(root, "apiToken"));
            return Cloudflare.IsId(zone) && Cloudflare.IsId(account) && token is { Length: > 0 and < 8192 } && token.All(c => c is > ' ' and < (char)127)
                ? new ConnectorSignIn(zone, account, token, file)
                : null;
        }
        catch (Exception ex) when (ex is FormatException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>The tunnel's credentials file, as <c>tunnel create</c> writes it: whose it is, which tunnel, and its secret.</summary>
    public static (string Account, string Tunnel)? ParseCredentials(string? json)
    {
        if (json is null || json.Length > 16 * 1024)
            return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;
            var (account, tunnel, secret) = (Text(root, "AccountTag"), Text(root, "TunnelID"), Text(root, "TunnelSecret"));
            return Cloudflare.IsId(account) && Cloudflare.IsTunnelId(tunnel) && Cloudflare.ParseKey(secret) is not null ? (account, tunnel) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// What <c>tunnel route dns</c> said. A name that isn't on the domain chosen at sign-in is made in front of that domain
    /// instead (<c>pay.other.com.chosen.com</c>), so the name it gives has to be checked against the one asked for.
    /// </summary>
    public static RouteResult ParseRoute(string? output)
    {
        if (output is null)
            return new RouteResult(false, false, null);
        // Only the end counts: it says one or two lines, and reading more would only let a damaged file run on.
        if (output.Length > 16 * 1024)
            output = output[^(16 * 1024)..];
        if (Added().Match(output) is { Success: true } added)
            return new RouteResult(true, false, Name(added.Groups[1].Value));
        var already = output.IndexOf(" is already configured to route to your tunnel", StringComparison.Ordinal);
        if (already > 0)
        {
            var start = output.LastIndexOfAny([' ', '\t', '\r', '\n'], already - 1) + 1;
            return new RouteResult(false, true, already - start is > 0 and <= 260 ? Name(output[start..already]) : null);
        }

        return new RouteResult(false, false, null);

        static string? Name(string found) => found.TrimEnd('.').ToLowerInvariant() is var name && Cloudflare.IsHost(name) ? name : null;
    }

    /// <summary>The record at that name is there already, made by someone else.</summary>
    public static bool RecordTaken(string? output) => output is not null && output[Math.Max(0, output.Length - 16 * 1024)..].Contains("record with that host already exists", StringComparison.OrdinalIgnoreCase);

    /// <summary>The last thing it said, without its time and level, to pass on when it fails.</summary>
    public static string LastWords(string? output)
    {
        var last = (output ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "";
        last = Prefix().Replace(last.Length > 1000 ? last[..1000] : last, "");
        return last.Length == 0 ? "it didn't say why" : last.Length > 300 ? last[..300] + "…" : last;
    }

    /// <summary>
    /// The connector's settings: this tunnel, its credentials, each address to its own port on this computer, and "not found"
    /// for anything else. Single quotes, in which YAML reads a backslash as itself.
    /// </summary>
    public static string Config(string tunnel, string credentials, IEnumerable<(string Host, int Port)> addresses)
    {
        ArgumentNullException.ThrowIfNull(addresses);
        if (!Cloudflare.IsTunnelId(tunnel))
            throw new ArgumentException("Not a tunnel.", nameof(tunnel));
        var text = new StringBuilder()
            .Append("tunnel: ").Append(tunnel).Append('\n')
            .Append("credentials-file: '").Append(credentials.Replace("'", "''", StringComparison.Ordinal)).Append("'\n")
            .Append("no-autoupdate: true\n")
            .Append("ingress:\n");
        foreach (var (host, port) in addresses)
        {
            if (!Cloudflare.IsHost(host) || port is < 1 or > 65535)
                throw new ArgumentException("Not an address.", nameof(addresses));
            text.Append("  - hostname: ").Append(host).Append('\n')
                .Append("    service: http://").Append(OutsideSettings.Loopback).Append(':').Append(port.ToString(CultureInfo.InvariantCulture)).Append('\n');
        }

        return text.Append("  - service: http_status:404\n").ToString();
    }

    /// <summary>A web name as typed, in lower case, without any <c>https://</c> or page after it; null when it isn't one.</summary>
    public static string? DomainOf(string? typed)
    {
        var text = typed?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(text) || text.Length > 2048)
            return null;
        if (text.Contains("://", StringComparison.Ordinal))
            text = text[(text.IndexOf("://", StringComparison.Ordinal) + 3)..];
        text = text.Split('/', '?', '#')[0].TrimEnd('.');
        return Cloudflare.IsHost(text) ? text : null;
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    [GeneratedRegex(@"https://dash\.cloudflare\.com/argotunnel\?[A-Za-z0-9\-._~%&=+/]+", RegexOptions.CultureInvariant)]
    private static partial Regex LoginUrl();

    [GeneratedRegex(@"-----BEGIN ARGO TUNNEL TOKEN-----([A-Za-z0-9+/=\s]+)-----END ARGO TUNNEL TOKEN-----", RegexOptions.CultureInvariant)]
    private static partial Regex TokenBlock();

    [GeneratedRegex(@"Added CNAME (\S{1,260}) which will route to this tunnel", RegexOptions.CultureInvariant)]
    private static partial Regex Added();

    [GeneratedRegex(@"^\S*\d{4}-\d\d-\d\dT\S+\s+(INF|ERR|WRN|DBG)\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Prefix();
}
