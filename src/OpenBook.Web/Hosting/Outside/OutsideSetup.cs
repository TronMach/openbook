using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenBook.Web.Security;

namespace OpenBook.Web.Hosting.Outside;

/// <summary>Where Tailscale and OpenBook stand, for the setup helper's pages (<c>outside-status</c>).</summary>
/// <param name="Installed">Tailscale is installed on this computer.</param>
/// <param name="Backend">Tailscale's state: <c>Running</c>, <c>NeedsLogin</c>, <c>Stopped</c>…; null when it doesn't answer.</param>
/// <param name="Port">OpenBook's ordinary port, the one its own people use.</param>
/// <param name="PublicPort">The port for customers' pages; null when the settings have none yet.</param>
/// <param name="LoopbackTrusted">OpenBook believes the addresses a proxy on this computer passes on (Tailscale's).</param>
/// <param name="Staff">The address OpenBook's own people open over Tailscale, once it's published.</param>
/// <param name="Customers">The address customers' links use, once Funnel publishes it.</param>
/// <param name="Problem">Something the helper can't put right itself, in words for the person.</param>
public sealed record OutsideStatus(
    bool Installed, string? Backend, string? Machine, string? Tailnet, string? DnsName, bool HttpsReady,
    int Port, int? PublicPort, bool LoopbackTrusted, string? Staff, string? Customers, string? Problem)
{
    public bool SignedIn => Backend == "Running";
}

/// <summary>How connecting or disconnecting went.</summary>
/// <param name="Done">It's set up as asked (or turned off).</param>
/// <param name="Message">What happened, or what the person does next, in plain words.</param>
/// <param name="PageToOpen">A page the person opens to do that next thing (Tailscale's DNS page, say), if there is one.</param>
/// <param name="Notes">Other things worth knowing: OpenBook restarted, "Run unattended" needs turning on by hand.</param>
public sealed record OutsideResult(bool Done, string Message, string? PageToOpen, string? Staff, string? Customers, IReadOnlyList<string> Notes);

/// <summary>
/// What the setup helper has published, kept in <see cref="Installation.DataFolder"/> as <c>outside.json</c> so the
/// Settings → System → Reach from outside page can show the addresses (the service can't ask Tailscale itself).
/// </summary>
public sealed record OutsideState(string? Staff, string? Customers, DateTimeOffset At)
{
    public const string FileName = "outside.json";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static string? PathOf(Installation installation) =>
        installation?.DataFolder is { } folder && installation.IsWindowsServer ? System.IO.Path.Combine(folder, FileName) : null;

    /// <summary>The state the helper left, or null when there's none or it can't be read.</summary>
    public static OutsideState? Read(Installation installation)
    {
        if (PathOf(installation) is not { } file || !File.Exists(file))
            return null;
        try
        {
            var state = JsonSerializer.Deserialize<OutsideState>(File.ReadAllText(file), Json);
            // Only web addresses are shown and linked.
            return state is null ? null : state with { Staff = WebAddress(state.Staff), Customers = WebAddress(state.Customers) };
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Write(Installation installation)
    {
        var file = PathOf(installation) ?? throw new InvalidOperationException("This is for OpenBook Server for Windows.");
        File.WriteAllText(file, JsonSerializer.Serialize(this, Json));
    }

    public static void Remove(Installation installation)
    {
        if (PathOf(installation) is { } file)
            File.Delete(file);
    }

    private static string? WebAddress(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps ? value!.TrimEnd('/') : null;
}

/// <summary>
/// Reaching OpenBook Server for Windows from outside with Tailscale (L23, 2026-12-13), for the setup helper
/// (OpenBook.ServerSetup) through the <c>outside-*</c> commands, run as administrator on the server:
/// <list type="bullet">
/// <item>its own people: <c>tailscale serve</c> publishes the ordinary port on the tailnet only, at
/// <c>https://&lt;computer&gt;.&lt;tailnet&gt;.ts.net</c>;</item>
/// <item>customers: Funnel publishes the public port (<see cref="PublicPort"/>), customers' pages only, to the internet at
/// <c>…ts.net:8443</c>. The ordinary port is never put on Funnel.</item>
/// </list>
/// Both point at this computer's loopback address, which the settings file lists as the one trusted proxy, so OpenBook
/// sees each person's own address. Something else already published at those ports is left alone and reported.
/// </summary>
public sealed class OutsideSetup(Installation installation, ITailscaleRunner tailscale, Func<CancellationToken, Task> restartOpenBook)
{
    /// <summary>The tailnet-only HTTPS port for OpenBook's own people.</summary>
    public const int StaffHttpsPort = 443;

    /// <summary>The internet-facing HTTPS port for customers (Funnel allows 443, 8443 and 10000).</summary>
    public const int CustomersHttpsPort = 8443;

    public const int DefaultPublicPort = 8081;

    /// <summary>The proxy OpenBook believes: Tailscale, on this computer.</summary>
    public const string Loopback = "127.0.0.1";

    private static readonly TimeSpan Quick = TimeSpan.FromSeconds(20);

    // Long enough for a first certificate; it waits no longer than this for a page someone must open.
    private static readonly TimeSpan Publish = TimeSpan.FromSeconds(60);

    /// <summary>The public port for a new settings file: 8081, or the next one nothing listens on that isn't the ordinary port.</summary>
    public static int FreePublicPort(int ordinaryPort)
    {
        var taken = System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Select(l => l.Port).ToHashSet();
        taken.Add(ordinaryPort);
        return Enumerable.Range(DefaultPublicPort, 100).FirstOrDefault(p => !taken.Contains(p), DefaultPublicPort + 100);
    }

    public async Task<OutsideStatus> StatusAsync(CancellationToken ct)
    {
        var settings = ReadSettings();
        var port = WindowsServerHost.Port(settings);
        var publicPort = PublicPortOf(settings);
        var loopback = LoopbackTrusted(settings);
        if (tailscale.Program is null)
            return new OutsideStatus(false, null, null, null, null, false, port, publicPort, loopback, null, null, null);

        var (state, said) = await StateAsync(ct);
        if (state is null)
            return new OutsideStatus(true, null, null, null, null, false, port, publicPort, loopback, null, null, NoAnswer(said));

        var serve = state.Running ? await ServeAsync(state.DnsName, ct) : ServeState.None;
        var (staff, customers, problem) = Published(state, serve, port, publicPort);
        if (problem is null && HasOwnEndpoints(settings))
            problem = OwnEndpoints;
        return new OutsideStatus(true, state.Backend, state.Machine, state.Tailnet, state.DnsName, state.HttpsReady,
            port, publicPort, loopback, staff, customers, problem);
    }

    /// <summary>Publishes OpenBook for its own people, and with <paramref name="customers"/> its public port for customers too.</summary>
    public async Task<OutsideResult> ConnectAsync(bool customers, CancellationToken ct)
    {
        var notes = new List<string>();
        if (tailscale.Program is null)
            return Stop("Install Tailscale on this computer first (step 2), then come back here.", Tailscale.DownloadPage);
        if (HasOwnEndpoints(ReadSettings()))
            return Stop(OwnEndpoints, null);

        var (state, said) = await StateAsync(ct);
        if (state is null)
            return Stop(NoAnswer(said), null);
        if (!state.Running)
        {
            return Stop(state.Backend == "NeedsLogin"
                ? "Tailscale isn't signed in on this computer. Click its icon by the clock (or open Tailscale from the Start menu), sign in with your Tailscale account, then try again."
                : $"Tailscale isn't connected on this computer (it says \"{state.Backend}\"). Click its icon by the clock and choose Connect, then try again.", null);
        }

        if (state.DnsName is null)
            return Stop("Tailscale hasn't given this computer a name yet. Turn on MagicDNS on Tailscale's DNS page (step 3), then try again.", Tailscale.DnsPage);
        if (!state.HttpsReady)
            return Stop("HTTPS certificates aren't turned on for your tailnet yet. On Tailscale's DNS page, turn on HTTPS Certificates (step 3), then try again.", Tailscale.DnsPage);

        // Something else already published at those ports stops it before anything changes.
        var serve = await ServeAsync(state.DnsName, ct);
        var current = ReadSettings();
        if (serve.TargetOf(StaffHttpsPort) is { } staffTarget && !Tailscale.SameTarget(staffTarget, WindowsServerHost.Port(current)))
            return Stop(Taken(state.DnsName, StaffHttpsPort, staffTarget), null);
        if (customers && serve.TargetOf(CustomersHttpsPort) is { } customersTarget
            && !(PublicPortOf(current) is { } existing && Tailscale.SameTarget(customersTarget, existing)))
            return Stop(Taken(state.DnsName, CustomersHttpsPort, customersTarget), null);

        // Then the settings: the public port and the trusted proxy, so OpenBook sees people's own addresses.
        var (changed, port, publicPort) = EnsureSettings();
        if (changed)
        {
            await restartOpenBook(ct);
            notes.Add($"OpenBook's settings file now has port {publicPort} for customers' pages (on this computer only) and believes addresses Tailscale passes on; OpenBook restarted to use them. The old file is kept as settings.json.bak.");
        }

        // So OpenBook stays reachable when nobody is signed in to Windows. A Tailscale too old for "set" says so; the menu has it too.
        var unattended = await tailscale.RunAsync(["set", "--unattended=true"], Quick, ct);
        if (!unattended.Succeeded)
            notes.Add("Tailscale's \"Run unattended\" couldn't be turned on from here. Turn it on yourself: click Tailscale's icon by the clock, open its settings (Preferences), and tick Run unattended. Without it, OpenBook can't be reached from outside while nobody is signed in to this computer.");

        // Never with Funnel: the ordinary port has the sign-in page, which stays on the tailnet.
        if (serve.Public.Contains(StaffHttpsPort))
            await tailscale.RunAsync(["funnel", $"--https={StaffHttpsPort}", "off"], Quick, ct);
        if (!Tailscale.SameTarget(serve.TargetOf(StaffHttpsPort), port) || serve.Public.Contains(StaffHttpsPort))
        {
            var staff = await tailscale.RunAsync(["serve", "--bg", "--yes", $"--https={StaffHttpsPort}", Local(port)], Publish, ct);
            if (!staff.Succeeded)
                return Failed("OpenBook couldn't be published for your own people.", staff);
        }

        if (customers)
        {
            var open = await tailscale.RunAsync(["funnel", "--bg", "--yes", $"--https={CustomersHttpsPort}", Local(publicPort)], Publish, ct);
            if (!open.Succeeded)
                return Failed("Customers' pages couldn't be published with Funnel.", open);
        }
        else if (Tailscale.SameTarget(serve.TargetOf(CustomersHttpsPort), publicPort))
        {
            await tailscale.RunAsync(["funnel", $"--https={CustomersHttpsPort}", "off"], Quick, ct);
            notes.Add("Customers' pages are no longer published to the internet.");
        }

        // What Tailscale now says, rather than what was asked for.
        var after = await ServeAsync(state.DnsName, ct);
        var (staffAddress, customersAddress, _) = Published(state, after, port, publicPort);
        if (staffAddress is null)
            return new OutsideResult(false, "Tailscale took the request, but doesn't show OpenBook published yet. Wait a minute, then press Check again.", null, null, null, notes);
        if (customers && customersAddress is null)
        {
            return new OutsideResult(false, "OpenBook is published for your own people, but Tailscale doesn't show customers' pages on Funnel. Funnel may not be allowed for your tailnet: see the page Tailscale names, or its Access controls, then try again.",
                null, staffAddress, null, notes);
        }

        new OutsideState(staffAddress, customersAddress, DateTimeOffset.UtcNow).Write(installation);
        return new OutsideResult(true, customers
            ? "Done. Your own people open OpenBook at the first address, from devices on your tailnet; customers' links use the second, from anywhere."
            : "Done. Your own people open OpenBook at this address, from devices on your tailnet.", null, staffAddress, customersAddress, notes);

        OutsideResult Stop(string message, string? page) => new(false, message, page, null, null, notes);

        OutsideResult Failed(string what, ProcessResult run)
        {
            var page = Tailscale.PageToOpen(run.Output);
            var why = run.Output.Contains("HTTPS", StringComparison.OrdinalIgnoreCase) && run.Output.Contains("enable", StringComparison.OrdinalIgnoreCase)
                ? " Tailscale says HTTPS has to be turned on for your tailnet first."
                : run.Output.Contains("funnel", StringComparison.OrdinalIgnoreCase) && run.Output.Contains("attribute", StringComparison.OrdinalIgnoreCase)
                ? " Tailscale says Funnel isn't allowed for this computer: an admin of your tailnet allows it on the page below (or in Access controls)."
                : "";
            var next = page is null
                ? run.TimedOut ? " Tailscale didn't finish in time; try again." : $" Tailscale said: {Short(run.Output)}"
                : " Open the page below, allow what it asks, then press the button again.";
            return new OutsideResult(false, what + why + next, page, null, null, notes);
        }
    }

    /// <summary>Takes OpenBook off Tailscale (its own two addresses only), and forgets the addresses.</summary>
    public async Task<OutsideResult> DisconnectAsync(CancellationToken ct)
    {
        if (tailscale.Program is null)
        {
            OutsideState.Remove(installation);
            return new OutsideResult(true, "Tailscale isn't installed, so nothing is published.", null, null, null, []);
        }

        var settings = ReadSettings();
        var port = WindowsServerHost.Port(settings);
        var publicPort = PublicPortOf(settings);
        var (state, _) = await StateAsync(ct);
        var serve = state is { Running: true } ? await ServeAsync(state.DnsName, ct) : ServeState.None;
        if (publicPort is { } open && Tailscale.SameTarget(serve.TargetOf(CustomersHttpsPort), open))
            await tailscale.RunAsync(["funnel", $"--https={CustomersHttpsPort}", "off"], Quick, ct);
        if (Tailscale.SameTarget(serve.TargetOf(StaffHttpsPort), port))
            await tailscale.RunAsync(["serve", $"--https={StaffHttpsPort}", "off"], Quick, ct);

        OutsideState.Remove(installation);
        var after = state is { Running: true } ? await ServeAsync(state.DnsName, ct) : ServeState.None;
        var left = Tailscale.SameTarget(after.TargetOf(StaffHttpsPort), port) || (publicPort is { } p && Tailscale.SameTarget(after.TargetOf(CustomersHttpsPort), p));
        return left
            ? new OutsideResult(false, "Tailscale still shows OpenBook published. Try again, or turn it off with Tailscale's own commands (tailscale serve reset).", null, null, null, [])
            : new OutsideResult(true, "OpenBook is no longer published on Tailscale. People in the office open it at its usual address.", null, null, null, []);
    }

    /// <summary>
    /// Adds the public port and loopback as a trusted proxy to the settings file when they're missing; anything already
    /// there is kept. Returns whether it changed, and the two ports.
    /// </summary>
    public (bool Changed, int Port, int PublicPort) EnsureSettings()
    {
        var file = installation.SettingsFile ?? throw new InvalidOperationException("This is for OpenBook Server for Windows.");
        var settings = ReadSettings();
        var port = WindowsServerHost.Port(settings);
        var publicPort = PublicPortOf(settings);
        var trusted = LoopbackTrusted(settings);
        if (publicPort is { } existing && trusted)
            return (false, port, existing);

        JsonObject root;
        try
        {
            root = (File.Exists(file)
                ? JsonNode.Parse(File.ReadAllText(file), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })
                : new JsonObject()) as JsonObject ?? throw new InvalidOperationException($"{file} isn't a JSON object.");
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"{file} can't be read: {ex.Message}", ex);
        }

        if (root["OpenBook"] is not JsonObject openBook)
            root["OpenBook"] = openBook = [];
        var chosen = publicPort ?? FreePublicPort(port);
        if (publicPort is null)
            openBook["PublicPort"] = chosen;
        if (!trusted)
        {
            var node = openBook["TrustedProxies"];
            if (node is not null && node.GetValueKind() != JsonValueKind.String)
                throw new InvalidOperationException($"OpenBook:TrustedProxies in {file} isn't written as text. Add {Loopback} to it by hand, then try again.");
            var listed = node?.GetValue<string>();
            openBook["TrustedProxies"] = string.IsNullOrWhiteSpace(listed) ? Loopback : $"{listed.Trim()}, {Loopback}";
        }

        if (File.Exists(file))
            File.Copy(file, file + ".bak", overwrite: true);
        File.WriteAllText(file, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine);
        return (true, port, chosen);
    }

    private const string OwnEndpoints = "OpenBook's settings file gives Kestrel endpoints of its own (Kestrel:Endpoints), so this helper can't tell where OpenBook listens. Set up access from outside by hand with the remote access guide (docs/admin/remote-access.md).";

    private IConfiguration ReadSettings()
    {
        var builder = new ConfigurationBuilder().AddEnvironmentVariables();
        WindowsServerHost.AddSettings(builder, installation);
        try
        {
            return builder.Build();
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidOperationException($"{installation.SettingsFile} can't be read: {ex.InnerException?.Message ?? ex.Message}", ex);
        }
    }

    private static int? PublicPortOf(IConfiguration settings)
    {
        try
        {
            return PublicPort.Read(settings);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static bool LoopbackTrusted(IConfiguration settings)
    {
        try
        {
            return TrustedProxies.Read(settings).Any(n => n.Contains(IPAddress.Loopback));
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static bool HasOwnEndpoints(IConfiguration settings) => settings.GetSection("Kestrel:Endpoints").GetChildren().Any();

    private async Task<(TailscaleState? State, string Output)> StateAsync(CancellationToken ct)
    {
        var run = await tailscale.RunAsync(["status", "--json"], Quick, ct);
        // "status" fails while signed out, but still prints its JSON.
        return (run.TimedOut ? null : Tailscale.ParseStatus(Json(run.Output)), run.Output);
    }

    // Tailscale on Windows answers only the Windows user who signed in to it (and Windows itself).
    private static string NoAnswer(string output) =>
        "Tailscale is installed but doesn't answer. Start it from the Start menu (Tailscale) and sign in, then try again. "
        + "If someone else signed in to Tailscale on this computer, sign in to Windows as that person and run this again: Tailscale only takes instructions from them."
        + (string.IsNullOrWhiteSpace(output) ? "" : $" Tailscale said: {Short(output)}");

    private async Task<ServeState> ServeAsync(string? dnsName, CancellationToken ct)
    {
        var run = await tailscale.RunAsync(["serve", "status", "--json"], Quick, ct);
        return run.Succeeded ? Tailscale.ParseServe(Json(run.Output), dnsName) : ServeState.None;
    }

    private static (string? Staff, string? Customers, string? Problem) Published(TailscaleState state, ServeState serve, int port, int? publicPort)
    {
        if (state.DnsName is not { } name)
            return (null, null, null);
        string? problem = null;
        var staffTarget = serve.TargetOf(StaffHttpsPort);
        var staff = Tailscale.SameTarget(staffTarget, port) ? $"https://{name}" : null;
        if (staffTarget is not null && staff is null)
            problem = Taken(name, StaffHttpsPort, staffTarget);
        if (staff is not null && serve.Public.Contains(StaffHttpsPort))
            problem = $"Funnel publishes https://{name}, OpenBook's sign-in page included, to the whole internet. Press Connect again to put it back on your tailnet only.";
        var customers = publicPort is { } open && Tailscale.SameTarget(serve.TargetOf(CustomersHttpsPort), open) && serve.Public.Contains(CustomersHttpsPort)
            ? $"https://{name}:{CustomersHttpsPort}"
            : null;
        return (staff, customers, problem);
    }

    private static string Taken(string name, int port, string target) =>
        $"Tailscale already publishes something else at https://{name}{(port == 443 ? "" : $":{port}")} (it goes to {target}). OpenBook leaves it alone: whoever set that up can turn it off (tailscale serve --https={port} off), then try again.";

    private static string Local(int port) => $"http://{Loopback}:{port}";

    // Anything before the JSON (a warning about a newer version, say) is skipped.
    private static string Json(string output)
    {
        var start = output.IndexOf('{', StringComparison.Ordinal);
        return start < 0 ? "" : output[start..];
    }

    private static string Short(string output)
    {
        var text = string.Join(' ', output.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return text.Length == 0 ? "nothing." : text.Length > 400 ? text[..400] + "…" : text;
    }
}
