using System.Security.Cryptography;

namespace OpenBook.Web.Hosting.Outside;

/// <summary>Where reaching OpenBook through Cloudflare stands, for the helper (<c>outside-status</c>).</summary>
/// <param name="Offered">This copy can set it up: it has the connector.</param>
/// <param name="Address">Where customers' links go, when they come this way.</param>
/// <param name="Staff">Where OpenBook's own people go, when they come this way.</param>
/// <param name="Unfinished">An earlier try stopped part way; running it again goes on from there.</param>
/// <param name="ByConnector">
/// It signs in with Cloudflare's own sign-in for its connector, where the person types the web name, rather than with
/// OpenBook's registration (which it doesn't have yet).
/// </param>
/// <param name="Domain">The web name OpenBook's addresses are on, once there are any.</param>
public sealed record CloudflareStatus(bool Offered, string? Address, bool Unfinished, bool Connected, string? Staff = null, bool ByConnector = false, string? Domain = null);

/// <summary>
/// Reaching OpenBook with only a browser, through the company's own Cloudflare account (L24, 2026-12-15): a tunnel from this
/// computer, and a web address each on a domain the person has there. Customers' links go to the public port
/// (<see cref="Security.PublicPort"/>), OpenBook's own people, if chosen, to the outside port
/// (<see cref="Security.OutsidePort"/>), where an approved device is always needed. The ordinary port is never given to
/// Cloudflare. Run by the helper as administrator.
/// <para>What's made is written to <c>outside.json</c> as it's made, so a run that stops part way is picked up by the next,
/// and only what's written there is ever changed or removed. DNS records OpenBook didn't make are left alone.</para>
/// <para>Without OpenBook's registration it signs in the way Cloudflare's connector does on its own (<see cref="Cloudflared"/>):
/// the person picks their domain in the browser, and the connector makes the tunnel and the addresses. That sign-in is a file,
/// kept in a folder of its own for the run and deleted after it. OpenBook never buys a web name: the person gets one at
/// Cloudflare first and types it in.</para>
/// </summary>
public sealed class CloudflareSetup(Installation installation, string? clientId, HttpClient http, IConnector connector,
    Func<CancellationToken, Task> restartOpenBook, int signInPort = CloudflareSignIn.RegisteredPort, ICloudflared? cloudflared = null)
{
    /// <summary>OpenBook's registration with Cloudflare, by its setting or the one built in. Not a secret.</summary>
    public const string ClientIdKey = "OpenBook:Cloudflare:ClientId";

    /// <summary>
    /// The public registration every install uses. Null until there is one (making it public can't be undone, and neither can
    /// its domain be changed): until then the helper offers Cloudflare only where the setting above is given.
    /// </summary>
    public const string? BuiltInClientId = null;

    private readonly OutsideSettings _settings = new(installation);

    /// <summary>Between looks at whether the address answers yet, and how many.</summary>
    public TimeSpan Pause { get; init; } = TimeSpan.FromSeconds(3);

    public int Tries { get; init; } = 40;

    public static string? ClientId(IConfiguration settings) =>
        settings[ClientIdKey] is { } id && !string.IsNullOrWhiteSpace(id) ? id.Trim() : BuiltInClientId;

    /// <summary>How long the person has to sign in and choose their domain.</summary>
    public TimeSpan SignInPatience { get; init; } = TimeSpan.FromMinutes(15);

    private bool ByConnector => clientId is null;

    public CloudflareStatus Status()
    {
        var link = OutsideState.Read(installation)?.Cloudflare;
        return new CloudflareStatus(connector.Present && (clientId is not null || cloudflared is { Present: true }), link?.CustomersAddress,
            link is { Unfinished: true }, link is not null && connector.State == ConnectorState.Running, link?.StaffAddress, ByConnector, link?.Domain);
    }

    /// <summary>Makes it so: the addresses asked for are there and work, and one no longer asked for is taken away.</summary>
    /// <param name="domain">The web name the person typed; used when signing in with Cloudflare's own sign-in.</param>
    /// <param name="name">The name in front of it for customers' links, the same way (<see cref="Cloudflare.DefaultName"/> when not given).</param>
    /// <param name="staffName">The same for OpenBook's own people.</param>
    public async Task<OutsideResult> ConnectAsync(IOutsideConversation window, bool customers, bool staff, CancellationToken ct,
        string? domain = null, string? name = null, string? staffName = null)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (!customers && !staff)
            return Stop("Choose who reaches OpenBook this way: customers, your own people, or both.");
        if (ByConnector)
            return await ConnectByConnectorAsync(window, customers, staff, domain, name, staffName, ct);
        if (!connector.Present)
            return Stop("Cloudflare's connector isn't beside OpenBook. Run the OpenBook installer again, then try once more.");
        if (OutsideSettings.HasOwnEndpoints(_settings.Read()))
            return Stop(OutsideSettings.OwnEndpoints);

        return await WithAccessAsync(window, async (cloudflare) =>
        {
            var earlier = OutsideState.Read(installation)?.Cloudflare;
            var domains = await cloudflare.DomainsAsync(ct);
            // Set up before: the same addresses again, since customers have links to one and passkeys work only at the other.
            var (host, staffHost) = (customers && earlier?.Record is not null ? earlier.Host : null, staff && earlier?.StaffRecord is not null ? earlier.StaffHost : null);
            CloudflareDomain domain;
            if (earlier is { Record: not null } or { StaffRecord: not null })
            {
                domain = domains.FirstOrDefault(d => d.Zone == earlier.Zone)
                    ?? throw new InvalidOperationException($"This Cloudflare sign-in can't change {earlier.Domain}, which OpenBook's addresses are on. Sign in with the account that has it, or press Stop to start afresh.");
                domains = [domain];
            }
            else
            {
                domain = domains.Count > 0 ? domains[0] : null!;
            }

            if ((customers && host is null) || (staff && staffHost is null))
                (domain, host, staffHost) = await ChooseAsync(window, cloudflare, domains, earlier, customers, host, staff, staffHost, ct);

            // Anything else at those names stops it before anything changes.
            var own = new Dictionary<string, CloudflareRecord>(StringComparer.Ordinal);
            foreach (var name in new[] { host, staffHost }.OfType<string>())
            {
                foreach (var record in await cloudflare.RecordsAsync(domain.Zone, name, ct))
                {
                    if (!IsOwn(record, earlier))
                        return Stop(Taken(name, record));
                    own[name] = record;
                }
            }

            var notes = new List<string>();
            var (changed, _, publicPort, outsidePort) = _settings.Ensure(staff);
            if (changed)
            {
                await window.SayAsync(new OutsideMessage("progress", "Restarting OpenBook with its separate doors…"), ct);
                await restartOpenBook(ct);
                notes.Add($"OpenBook's settings file now has port {publicPort} for customers' pages{(staff ? $" and port {outsidePort} for your own people from outside" : "")} (for this computer's connector), and believes addresses the connector passes on; OpenBook restarted to use them. The old file is kept as settings.json.bak.");
            }

            await window.SayAsync(new OutsideMessage("progress", "Making the connection at Cloudflare…"), ct);
            // From here each thing made is written down before anything else happens, closed window or not.
            var tunnel = earlier is not null && earlier.Account == domain.Account ? await cloudflare.TunnelAsync(earlier.Account, earlier.Tunnel, ct) : null;
            ct.ThrowIfCancellationRequested();
            tunnel ??= await cloudflare.CreateTunnelAsync(domain.Account, $"openbook-{domain.Name.Replace('.', '-')}-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(3))}", CancellationToken.None);
            var link = new CloudflareLink(domain.Account, domain.Zone, domain.Name, tunnel.Id, host, null, staffHost, null);
            // A record for a tunnel that's gone is ours to point at the new one.
            foreach (var (name, record) in own.Where(r => r.Value.Content != link.Target).ToList())
            {
                await cloudflare.DeleteRecordAsync(domain.Zone, record.Id, CancellationToken.None);
                own.Remove(name);
            }

            link = link with { Record = RecordOf(host), StaffRecord = RecordOf(staffHost) };
            string? RecordOf(string? name) => name is not null && own.TryGetValue(name, out var record) ? record.Id : null;
            // What's no longer asked for goes first, while it's still written down whose it is.
            foreach (var gone in new[] { earlier?.Host, earlier?.StaffHost }.OfType<string>().Where(h => h != host && h != staffHost))
            {
                foreach (var record in (await cloudflare.RecordsAsync(domain.Zone, gone, CancellationToken.None)).Where(r => IsOwn(r, earlier)))
                {
                    await cloudflare.DeleteRecordAsync(domain.Zone, record.Id, CancellationToken.None);
                    notes.Add($"https://{gone} is gone.");
                }
            }

            Save(link);
            (string Address, int Port, string Door)[] wanted =
            [
                .. host is null ? [] : new[] { (host, publicPort, "public") },
                .. staffHost is null ? [] : new[] { (staffHost, outsidePort!.Value, "outside") },
            ];
            await cloudflare.SetAddressesAsync(link.Account, link.Tunnel, wanted.Select(w => (w.Address, w.Port)), ct);
            var key = tunnel.Key ?? await cloudflare.TunnelKeyAsync(link.Account, link.Tunnel, ct);

            await window.SayAsync(new OutsideMessage("progress", "Starting the connector on this computer…"), ct);
            connector.Install(key);

            if (link is { Host: { } newHost, Record: null })
            {
                ct.ThrowIfCancellationRequested();
                Save(link = link with { Record = (await cloudflare.CreateRecordAsync(link.Zone, newHost, link.Target, CancellationToken.None)).Id });
            }

            if (link is { StaffHost: { } newStaffHost, StaffRecord: null })
            {
                ct.ThrowIfCancellationRequested();
                Save(link = link with { StaffRecord = (await cloudflare.CreateRecordAsync(link.Zone, newStaffHost, link.Target, CancellationToken.None)).Id });
            }

            var waiting = wanted.ToList();
            await window.SayAsync(new OutsideMessage("progress", $"Checking that {string.Join(" and ", waiting.Select(w => "https://" + w.Address))} come{(waiting.Count == 1 ? "s" : "")} back to this OpenBook. This can take a couple of minutes…"), ct);
            var healthy = false;
            for (var i = 0; i < Tries; i++)
            {
                for (var w = waiting.Count - 1; w >= 0; w--)
                {
                    if (await AnswersAsync("https://" + waiting[w].Address, waiting[w].Port, waiting[w].Door, ct))
                        waiting.RemoveAt(w);
                }

                if (waiting.Count == 0)
                    return Result(true, "Done. It works from anywhere, in any browser.");
                if (!healthy && i % 5 == 4)
                    healthy = (await cloudflare.TunnelAsync(link.Account, link.Tunnel, ct))?.Status == "healthy";
                await Task.Delay(Pause, ct);
            }

            if (!healthy)
                return Result(false, "The connector on this computer hasn't reached Cloudflare. A firewall may be stopping it: it needs to make outgoing connections to port 7844. Allow that (or ask whoever looks after your network), then press the button again.");

            notes.Add($"{string.Join(" and ", waiting.Select(w => "https://" + w.Address))} can't be opened from this computer yet. A new web address can take up to an hour to be known everywhere: press the button again later to check it before relying on it.");
            return Result(true, "It's set up, and the connector is connected to Cloudflare.");

            OutsideResult Result(bool done, string message) => new(done, message, null, link.StaffAddress, link.CustomersAddress, notes);
        }, ct);
    }

    /// <summary>Takes OpenBook off Cloudflare: the addresses, the tunnel and the connector.</summary>
    /// <param name="hereOnly">Without Cloudflare: only the connector on this computer, which is enough to close the door.</param>
    public async Task<OutsideResult> DisconnectAsync(IOutsideConversation window, bool hereOnly, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(window);
        var link = OutsideState.Read(installation)?.Cloudflare;
        if (link is null || hereOnly)
        {
            connector.Remove();
            Save(null);
            return new OutsideResult(true, link is null
                ? "OpenBook isn't published through Cloudflare."
                : $"The connector is gone from this computer, so {Addresses(link)} no longer opens OpenBook. What's left is the address and the tunnel (its name starts with openbook-) in your Cloudflare account: delete them there.", null, null, null, []);
        }

        if (link.ByConnector || ByConnector)
            return await DisconnectByConnectorAsync(window, link, ct);
        return await WithAccessAsync(window, async cloudflare =>
        {
            if ((await cloudflare.DomainsAsync(ct)).All(d => d.Zone != link.Zone))
                return Stop($"This Cloudflare sign-in can't change {link.Domain}. Sign in with the account that has it, or stop only the connector on this computer.");

            await window.SayAsync(new OutsideMessage("progress", "Stopping the connector and removing what OpenBook made…"), ct);
            // All of it or as much as Cloudflare lets go of, closed window or not.
            connector.Remove();
            foreach (var host in new[] { link.Host, link.StaffHost }.OfType<string>())
            {
                foreach (var record in (await cloudflare.RecordsAsync(link.Zone, host, CancellationToken.None)).Where(r => IsOwn(r, link)))
                    await cloudflare.DeleteRecordAsync(link.Zone, record.Id, CancellationToken.None);
            }

            var gone = false;
            for (var i = 0; i < Tries && !(gone = await cloudflare.DeleteTunnelAsync(link.Account, link.Tunnel, CancellationToken.None)); i++)
                await Task.Delay(Pause, CancellationToken.None);
            Save(null);
            return new OutsideResult(true, $"OpenBook is no longer published through Cloudflare, and {Addresses(link)} is gone.{(link.Host is null ? "" : " If links OpenBook sends still use it, change that in OpenBook under Settings → Email.")}", null, null, null,
                gone ? [] : ["Cloudflare still has the (now unused) tunnel: delete the one whose name starts with openbook- in your Cloudflare account."]);
        }, ct);
    }

    // ---- With Cloudflare's own sign-in for its connector ----

    private async Task<OutsideResult> ConnectByConnectorAsync(IOutsideConversation window, bool customers, bool staff,
        string? typedDomain, string? name, string? staffName, CancellationToken ct)
    {
        if (cloudflared is not { Present: true } || !connector.Present)
            return Stop("Cloudflare's connector isn't beside OpenBook. Run the OpenBook installer again, then try once more.");
        if (OutsideSettings.HasOwnEndpoints(_settings.Read()))
            return Stop(OutsideSettings.OwnEndpoints);
        var earlier = OutsideState.Read(installation)?.Cloudflare;
        if (earlier is { ByConnector: false })
            return Stop("OpenBook was connected to Cloudflare another way. Press Stop using Cloudflare first, then connect again.");
        if (Cloudflared.DomainOf(typedDomain) is not { } domain)
            return Stop("Type your web name, such as smithbooks.com, on the \"Your web name\" page.");
        if (earlier is not null && earlier.Domain != domain)
            return Stop($"OpenBook's addresses are on {earlier.Domain}. To move them to {domain}, press Stop using Cloudflare first, then connect again; or type {earlier.Domain}.");
        var host = customers ? HostOf(name, Cloudflare.DefaultName) : null;
        var staffHost = staff ? HostOf(staffName, Cloudflare.DefaultStaffName) : null;
        if ((customers && host is null) || (staff && staffHost is null))
            return Stop("A name in front of the web name can have letters, digits and hyphens, such as pay or books.");
        if (host is not null && host == staffHost)
            return Stop("Customers and your own people need different names, such as pay and books.");

        string? HostOf(string? typed, string fallback) =>
            (string.IsNullOrWhiteSpace(typed) ? fallback : typed.Trim().ToLowerInvariant()) is var label && Cloudflare.IsLabel(label) && Cloudflare.IsHost($"{label}.{domain}") ? $"{label}.{domain}" : null;

        return await WithConnectorSignInAsync(window, async (signIn, folder) =>
        {
            if (earlier is not null && earlier.Zone != signIn.Zone)
                return Stop($"At Cloudflare you chose another web name than {earlier.Domain}, which OpenBook's addresses are on. Press the button again and choose {earlier.Domain} in Cloudflare's list. Nothing was changed.");
            // Its access may or may not cover reading the domain and its records; when it does, a mistake stops here, before anything is made.
            var api = new CloudflareClient(http, signIn.Token);
            if (await MaybeAsync(() => api.ZoneNameAsync(signIn.Zone, ct)) is { } chosen && chosen != domain)
                return Stop($"At Cloudflare you chose {chosen}, but you typed {domain} here. Press the button again and choose {domain} in Cloudflare's list (or type {chosen} here). Nothing was changed.");
            foreach (var asked in new[] { host, staffHost }.OfType<string>())
            {
                if ((await MaybeAsync(() => api.RecordsAsync(signIn.Zone, asked, ct)))?.FirstOrDefault(r => !IsOwn(r, earlier)) is { } taken)
                    return Stop(Taken(asked, taken));
            }

            var notes = new List<string>();
            var (changed, _, publicPort, outsidePort) = _settings.Ensure(staff);
            if (changed)
            {
                await window.SayAsync(new OutsideMessage("progress", "Restarting OpenBook with its separate doors…"), ct);
                await restartOpenBook(ct);
                notes.Add($"OpenBook's settings file now has port {publicPort} for customers' pages{(staff ? $" and port {outsidePort} for your own people from outside" : "")} (for this computer's connector), and believes addresses the connector passes on; OpenBook restarted to use them. The old file is kept as settings.json.bak.");
            }

            await window.SayAsync(new OutsideMessage("progress", "Making the connection at Cloudflare…"), ct);
            // The same tunnel again where the connector still has it; otherwise a new one.
            string tunnel;
            string? credentials = null;
            if (earlier is not null && connector.LocalTunnel == earlier.Tunnel && earlier.Account == signIn.Account)
            {
                tunnel = earlier.Tunnel;
            }
            else
            {
                ct.ThrowIfCancellationRequested();
                var file = Path.Combine(folder, "tunnel.json");
                var made = await RunAsync(["tunnel", "--origincert", signIn.File, "create", "--credentials-file", file,
                    $"openbook-{domain.Replace('.', '-')}-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(3))}"], folder, CancellationToken.None);
                credentials = File.Exists(file) ? await File.ReadAllTextAsync(file, CancellationToken.None) : null;
                if (!made.Succeeded || Cloudflared.ParseCredentials(credentials) is not { } created)
                    return Stop($"Cloudflare didn't make the connection (tunnel): {Cloudflared.LastWords(made.Output)}.");
                tunnel = created.Tunnel;
            }

            var sameTunnel = earlier?.Tunnel == tunnel;
            var link = new CloudflareLink(signIn.Account, signIn.Zone, domain, tunnel, host, sameTunnel && host == earlier!.Host ? earlier.Record : null,
                staffHost, sameTunnel && staffHost == earlier!.StaffHost ? earlier.StaffRecord : null, ByConnector: true);
            // What's no longer asked for goes first, while it's still written down whose it is.
            foreach (var gone in new[] { earlier?.Host, earlier?.StaffHost }.OfType<string>().Where(h => h != host && h != staffHost))
            {
                if (await RemoveRecordsAsync(api, earlier!, gone))
                    notes.Add($"https://{gone} is gone.");
                else
                    notes.Add($"https://{gone} no longer opens OpenBook. Its record is still in your Cloudflare account: delete it on the domain's DNS page (a CNAME named {gone[..^(domain.Length + 1)]}).");
            }

            Save(link);
            (string Address, int Port, string Door)[] wanted =
            [
                .. host is null ? [] : new[] { (host, publicPort, "public") },
                .. staffHost is null ? [] : new[] { (staffHost, outsidePort!.Value, "outside") },
            ];

            await window.SayAsync(new OutsideMessage("progress", "Starting the connector on this computer…"), ct);
            connector.Install(tunnel, credentials, [.. wanted.Select(w => (w.Address, w.Port))]);

            foreach (var (address, _, _) in wanted)
            {
                if ((address == host ? link.Record : link.StaffRecord) is not null)
                    continue;
                ct.ThrowIfCancellationRequested();
                // Pointing an address of OpenBook's own at the new tunnel is fine; anyone else's is left alone.
                var ours = earlier is not null && (address == earlier.Host || address == earlier.StaffHost);
                var routed = await RunAsync(["tunnel", "--origincert", signIn.File, "route", "dns", .. ours ? ["--overwrite-dns"] : Array.Empty<string>(), tunnel, address], folder, CancellationToken.None);
                var route = Cloudflared.ParseRoute(routed.Output);
                if (route.Name is { } made && made != address)
                    return Result(false, $"Cloudflare made {made} rather than {address}: the web name you chose at Cloudflare isn't {domain}. Delete {made} on that domain's DNS page in Cloudflare, then press the button again and choose {domain} in Cloudflare's list.");
                if (!routed.Succeeded || !(route.Made || route.Already))
                    return Result(false, Cloudflared.RecordTaken(routed.Output) ? $"{address} is already used for something else at Cloudflare. OpenBook leaves it alone: choose another name on the \"Your web name\" page." : $"Cloudflare didn't make {address}: {Cloudflared.LastWords(routed.Output)}.");
                Save(link = address == host ? link with { Record = Cloudflare.Routed } : link with { StaffRecord = Cloudflare.Routed });
            }

            var waiting = wanted.ToList();
            await window.SayAsync(new OutsideMessage("progress", $"Checking that {string.Join(" and ", waiting.Select(w => "https://" + w.Address))} come{(waiting.Count == 1 ? "s" : "")} back to this OpenBook. This can take a couple of minutes…"), ct);
            bool? healthy = null;
            for (var i = 0; i < Tries; i++)
            {
                for (var w = waiting.Count - 1; w >= 0; w--)
                {
                    if (await AnswersAsync("https://" + waiting[w].Address, waiting[w].Port, waiting[w].Door, ct))
                        waiting.RemoveAt(w);
                }

                if (waiting.Count == 0)
                    return Result(true, "Done. It works from anywhere, in any browser.");
                if (healthy is not true && i % 5 == 4)
                    healthy = await MaybeAsync<bool?>(async () => (await api.TunnelAsync(link.Account, link.Tunnel, ct))?.Status == "healthy") ?? healthy;
                await Task.Delay(Pause, ct);
            }

            if (healthy is false || connector.State != ConnectorState.Running)
                return Result(false, "The connector on this computer hasn't reached Cloudflare. A firewall may be stopping it: it needs to make outgoing connections to port 7844. Allow that (or ask whoever looks after your network), then press the button again.");

            notes.Add($"{string.Join(" and ", waiting.Select(w => "https://" + w.Address))} can't be opened from this computer yet. A new web address can take up to an hour to be known everywhere: press the button again later to check it before relying on it.");
            return Result(true, "It's set up, and the connector is running.");

            OutsideResult Result(bool done, string message) => new(done, message, null, link.StaffAddress, link.CustomersAddress, notes);
        }, ct);
    }

    private async Task<OutsideResult> DisconnectByConnectorAsync(IOutsideConversation window, CloudflareLink link, CancellationToken ct)
    {
        if (cloudflared is not { Present: true })
            return Stop("Cloudflare's connector isn't beside OpenBook. Stop only this computer's connector instead.");
        return await WithConnectorSignInAsync(window, async (signIn, folder) =>
        {
            if (signIn.Zone != link.Zone)
                return Stop($"At Cloudflare you chose another web name than {link.Domain}. Press the button again and choose {link.Domain} in Cloudflare's list, or stop only this computer's connector. Nothing was changed.");

            await window.SayAsync(new OutsideMessage("progress", "Stopping the connector and removing what OpenBook made…"), ct);
            // All of it or as much as Cloudflare lets go of, closed window or not.
            connector.Remove();
            var notes = new List<string>();
            var api = new CloudflareClient(http, signIn.Token);
            foreach (var host in new[] { link.Host, link.StaffHost }.OfType<string>())
            {
                if (!await RemoveRecordsAsync(api, link, host))
                    notes.Add($"Delete the record for {host} in your Cloudflare account: on {link.Domain}'s DNS page, the CNAME named {host[..^(link.Domain.Length + 1)]}. It points at nothing now, so it opens only Cloudflare's error page.");
            }

            ProcessResult? deleted = null;
            for (var i = 0; i < Math.Min(Tries, 5) && deleted is not { Succeeded: true }; i++)
            {
                if (i > 0)
                    await Task.Delay(Pause, CancellationToken.None);
                await RunAsync(["tunnel", "--origincert", signIn.File, "cleanup", link.Tunnel], folder, CancellationToken.None);
                deleted = await RunAsync(["tunnel", "--origincert", signIn.File, "delete", link.Tunnel], folder, CancellationToken.None);
            }

            if (deleted is not { Succeeded: true })
                notes.Add($"Cloudflare still has the (now unused) tunnel: delete the one whose name starts with openbook- in your Cloudflare account, under Networks → Tunnels.");
            Save(null);
            return new OutsideResult(true, $"OpenBook is no longer published through Cloudflare, and {Addresses(link)} no longer opens it.{(link.Host is null ? "" : " If links OpenBook sends still use it, change that in OpenBook under Settings → Email.")}", null, null, null, notes);
        }, ct);
    }

    /// <summary>
    /// Signs in the connector's way: the person picks the domain in the browser and the file lands in a folder only
    /// administrators can open, which is deleted however the work ends.
    /// </summary>
    private async Task<OutsideResult> WithConnectorSignInAsync(IOutsideConversation window, Func<ConnectorSignIn, string, Task<OutsideResult>> work, CancellationToken ct)
    {
        var folder = Path.Combine(installation.DataFolder ?? throw new InvalidOperationException("This is for OpenBook Server for Windows."), $"cloudflare-sign-in-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6))}");
        CreatePrivateFolder(folder);
        try
        {
            var opened = false;
            var run = await cloudflared!.RunAsync(["tunnel", "login"], folder, async line =>
            {
                if (!opened && Cloudflared.LoginPage(line) is { } page)
                {
                    opened = true;
                    await window.SayAsync(new OutsideMessage("open", Url: page), ct);
                }
            }, SignInPatience, ct);
            var file = Path.Combine(folder, ".cloudflared", "cert.pem");
            var signIn = File.Exists(file) ? Cloudflared.ParseSignIn(await File.ReadAllTextAsync(file, ct), file) : null;
            if (signIn is null)
            {
                throw new InvalidOperationException(run.TimedOut
                    ? "Nothing came back from Cloudflare in time, so nothing was changed. Press the button again, sign in, choose your web name and press Authorize."
                    : !opened ? $"Cloudflare's connector couldn't start the sign-in: {Cloudflared.LastWords(run.Output)}. Check this computer's internet connection and try again."
                    : $"Cloudflare's sign-in didn't finish ({Cloudflared.LastWords(run.Output)}). Nothing was changed. Try again.");
            }

            await window.SayAsync(new OutsideMessage("progress", "Signed in to Cloudflare."), ct);
            return await work(signIn, folder);
        }
        finally
        {
            DeleteFolder(folder);
        }
    }

    private Task<ProcessResult> RunAsync(IReadOnlyList<string> arguments, string folder, CancellationToken ct) =>
        cloudflared!.RunAsync(arguments, folder, null, TimeSpan.FromMinutes(2), ct);

    /// <summary>Removes this OpenBook's records at the name, where the sign-in's access allows reading and deleting them.</summary>
    private static async Task<bool> RemoveRecordsAsync(CloudflareClient api, CloudflareLink link, string host)
    {
        if (await MaybeAsync(() => api.RecordsAsync(link.Zone, host, CancellationToken.None)) is not { } records)
            return false;
        foreach (var record in records.Where(r => IsOwn(r, link)))
        {
            if (await MaybeAsync(async () => { await api.DeleteRecordAsync(link.Zone, record.Id, CancellationToken.None); return true; }) is not true)
                return false;
        }

        return true;
    }

    /// <summary>A call the connector's sign-in may not be allowed to make: null when it wasn't.</summary>
    private static async Task<T?> MaybeAsync<T>(Func<Task<T>> call)
    {
        try
        {
            return await call();
        }
        catch (InvalidOperationException)
        {
            return default;
        }
    }

    private static void CreatePrivateFolder(string folder)
    {
        if (OperatingSystem.IsWindows())
        {
            var administrators = new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.BuiltinAdministratorsSid, null);
            var security = new System.Security.AccessControl.DirectorySecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.SetOwner(administrators);
            var inherit = System.Security.AccessControl.InheritanceFlags.ContainerInherit | System.Security.AccessControl.InheritanceFlags.ObjectInherit;
            foreach (var who in new[] { administrators, new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.LocalSystemSid, null) })
                security.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(who, System.Security.AccessControl.FileSystemRights.FullControl, inherit,
                    System.Security.AccessControl.PropagationFlags.None, System.Security.AccessControl.AccessControlType.Allow));
            System.IO.FileSystemAclExtensions.Create(new DirectoryInfo(folder), security);
        }
        else
        {
            Directory.CreateDirectory(folder);
        }
    }

    private static void DeleteFolder(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A file still held a moment after the connector ended: once more, then leave it to the next run's folder.
            Thread.Sleep(500);
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception again) when (again is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static string Addresses(CloudflareLink link) =>
        new[] { link.Host, link.StaffHost }.OfType<string>().Select(h => "https://" + h).ToList() is { Count: > 0 } made ? string.Join(" or ", made) : "Cloudflare";

    private static string Taken(string host, CloudflareRecord record) =>
        $"{host} is already used for something else at Cloudflare (a {record.Type} record). OpenBook leaves it alone: choose another name.";

    /// <summary>Asks for the domain and the names still missing, until they can be used.</summary>
    private static async Task<(CloudflareDomain Domain, string? Host, string? StaffHost)> ChooseAsync(IOutsideConversation window, CloudflareClient cloudflare,
        IReadOnlyList<CloudflareDomain> domains, CloudflareLink? earlier, bool customers, string? host, bool staff, string? staffHost, CancellationToken ct)
    {
        var (needsName, needsStaffName) = (customers && host is null, staff && staffHost is null);
        var locked = earlier is { Record: not null } or { StaffRecord: not null };
        string? problem = null;
        while (true)
        {
            var reply = await window.AskAsync(new OutsideMessage("choose", problem, Domains: domains, NeedsName: needsName, NeedsStaffName: needsStaffName), ct);
            if (reply.Again)
            {
                if (!locked)
                    domains = await cloudflare.DomainsAsync(ct);
                problem = null;
                continue;
            }

            if (domains.FirstOrDefault(d => d.Name == reply.Domain) is not { } domain)
            {
                problem = "Choose one of the domains in the list.";
                continue;
            }

            var chosen = needsName ? HostOf(reply.Name, domain) : host;
            var chosenStaff = needsStaffName ? HostOf(reply.StaffName, domain) : staffHost;
            if ((needsName && chosen is null) || (needsStaffName && chosenStaff is null))
                problem = "A name can have letters, digits and hyphens, such as pay or books.";
            else if (chosen is not null && chosen == chosenStaff)
                problem = "Customers and your own people need different names, such as pay and books.";
            else
                problem = (needsName ? await ProblemAsync(chosen!, domain) : null) ?? (needsStaffName ? await ProblemAsync(chosenStaff!, domain) : null);
            if (problem is null)
                return (domain, chosen, chosenStaff);
        }

        async Task<string?> ProblemAsync(string name, CloudflareDomain domain) =>
            (await cloudflare.RecordsAsync(domain.Zone, name, ct)).FirstOrDefault(r => !IsOwn(r, earlier)) is { } taken ? Taken(name, taken) : null;

        static string? HostOf(string? name, CloudflareDomain domain) =>
            name?.Trim().ToLowerInvariant() is { } label && Cloudflare.IsLabel(label) && Cloudflare.IsHost($"{label}.{domain.Name}") ? $"{label}.{domain.Name}" : null;
    }

    /// <summary>Signs in, does the work, and gives the access up however it ends.</summary>
    private async Task<OutsideResult> WithAccessAsync(IOutsideConversation window, Func<CloudflareClient, Task<OutsideResult>> work, CancellationToken ct)
    {
        var signIn = new CloudflareSignIn(http, clientId!, signInPort);
        var token = await signIn.RunAsync(url => window.SayAsync(new OutsideMessage("open", Url: url), ct), ct);
        try
        {
            await window.SayAsync(new OutsideMessage("progress", "Connected to Cloudflare."), ct);
            return await work(new CloudflareClient(http, token));
        }
        finally
        {
            await signIn.RevokeAsync(token);
        }
    }

    /// <summary>The record at the address is this OpenBook's: one to its tunnel.</summary>
    private static bool IsOwn(CloudflareRecord record, CloudflareLink? link) =>
        link is not null && record.Type == "CNAME" && record.Content == link.Target;

    private void Save(CloudflareLink? link)
    {
        var now = OutsideState.Read(installation);
        // Whoever comes in at a Tailscale address still does when Cloudflare is turned off; otherwise the address follows it.
        var customers = link?.CustomersAddress ?? (now?.Customers == now?.Cloudflare?.CustomersAddress ? null : now?.Customers);
        var staff = link?.StaffAddress ?? (now?.Staff == now?.Cloudflare?.StaffAddress ? null : now?.Staff);
        new OutsideState(staff, customers, DateTimeOffset.UtcNow, link).WriteOrRemove(installation);
    }

    /// <summary>The address opens this very OpenBook, by the door it should.</summary>
    private async Task<bool> AnswersAsync(string address, int port, string door, CancellationToken ct)
    {
        var here = await ReachAsync($"http://{OutsideSettings.Loopback}:{port}", ct);
        return here.OpenBook is not null && here.Port == door && await ReachAsync(address, ct) == here;
    }

    private async Task<(string? OpenBook, string? Port)> ReachAsync(string address, CancellationToken ct)
    {
        try
        {
            using var response = await http.GetAsync(new Uri(address + Security.PublicPort.ReachPath), ct);
            return response.IsSuccessStatusCode ? Cloudflare.ParseReach(await response.Content.ReadAsStringAsync(ct)) : (null, null);
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return (null, null);
        }
    }

    private static OutsideResult Stop(string message) => new(false, message, null, null, null, []);
}
