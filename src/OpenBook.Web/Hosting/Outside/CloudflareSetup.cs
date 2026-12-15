using System.Security.Cryptography;

namespace OpenBook.Web.Hosting.Outside;

/// <summary>Where customers' links through Cloudflare stand, for the helper (<c>outside-status</c>).</summary>
/// <param name="Offered">This copy can set it up: it has the connector and OpenBook's Cloudflare registration.</param>
/// <param name="Unfinished">An earlier try stopped part way; running it again goes on from there.</param>
public sealed record CloudflareStatus(bool Offered, string? Address, bool Unfinished, bool Connected);

/// <summary>
/// Customers' links through the company's own Cloudflare account (L24, 2026-12-15): a tunnel from this computer, and one web
/// address on a domain the person has there, going to the public port (<see cref="Security.PublicPort"/>) and nothing else.
/// The ordinary port, with the sign-in page, is never given to Cloudflare. Run by the helper as administrator.
/// <para>What's made is written to <c>outside.json</c> as it's made, so a run that stops part way is picked up by the next,
/// and only what's written there is ever changed or removed. DNS records OpenBook didn't make are left alone.</para>
/// </summary>
public sealed class CloudflareSetup(Installation installation, string? clientId, HttpClient http, IConnector connector,
    Func<CancellationToken, Task> restartOpenBook, int signInPort = CloudflareSignIn.RegisteredPort)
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

    public CloudflareStatus Status()
    {
        var link = OutsideState.Read(installation)?.Cloudflare;
        return new CloudflareStatus(clientId is not null && connector.Present, link?.Record is null ? null : $"https://{link.Host}",
            link is { Record: null }, link is not null && connector.State == ConnectorState.Running);
    }

    public async Task<OutsideResult> ConnectAsync(IOutsideConversation window, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (clientId is null)
            return Stop("This copy of OpenBook has no Cloudflare registration, so it can't set this up.");
        if (!connector.Present)
            return Stop("Cloudflare's connector isn't beside OpenBook. Run the OpenBook installer again, then try once more.");
        if (OutsideSettings.HasOwnEndpoints(_settings.Read()))
            return Stop(OutsideSettings.OwnEndpoints);

        return await WithAccessAsync(window, async (cloudflare) =>
        {
            var earlier = OutsideState.Read(installation)?.Cloudflare;
            var domains = await cloudflare.DomainsAsync(ct);
            CloudflareDomain domain;
            string host;
            if (earlier is { Record: not null })
            {
                // Set up before: the same address again, since customers have links to it.
                domain = domains.FirstOrDefault(d => d.Zone == earlier.Zone)
                    ?? throw new InvalidOperationException($"This Cloudflare sign-in can't change {earlier.Domain}, which customers' links use. Sign in with the account that has it, or press Stop to start afresh.");
                host = earlier.Host;
            }
            else
            {
                (domain, host) = await ChooseAsync(window, cloudflare, domains, ct);
            }

            // Anything else at that name stops it before anything changes.
            var records = await cloudflare.RecordsAsync(domain.Zone, host, ct);
            var own = earlier is null ? null : records.FirstOrDefault(r => IsOwn(r, earlier));
            if (records.FirstOrDefault(r => r != own) is { } other)
                return Stop($"{host} is already used for something else at Cloudflare (a {other.Type} record). OpenBook leaves it alone: choose another name.");

            var notes = new List<string>();
            var (changed, _, publicPort) = _settings.Ensure();
            if (changed)
            {
                await window.SayAsync(new OutsideMessage("progress", "Restarting OpenBook with its separate door for customers…"), ct);
                await restartOpenBook(ct);
                notes.Add($"OpenBook's settings file now has port {publicPort} for customers' pages (on this computer only) and believes addresses the connector passes on; OpenBook restarted to use them. The old file is kept as settings.json.bak.");
            }

            await window.SayAsync(new OutsideMessage("progress", "Making the connection at Cloudflare…"), ct);
            // From here each thing made is written down before anything else happens, closed window or not.
            var tunnel = earlier is not null && earlier.Account == domain.Account ? await cloudflare.TunnelAsync(earlier.Account, earlier.Tunnel, ct) : null;
            ct.ThrowIfCancellationRequested();
            tunnel ??= await cloudflare.CreateTunnelAsync(domain.Account, $"openbook-{host.Replace('.', '-')}-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(3))}", CancellationToken.None);
            var link = new CloudflareLink(domain.Account, domain.Zone, domain.Name, host, tunnel.Id, null);
            // A record for a tunnel that's gone is ours to point at the new one.
            if (own is not null && own.Content != link.Target)
            {
                await cloudflare.DeleteRecordAsync(domain.Zone, own.Id, CancellationToken.None);
                own = null;
            }

            link = link with { Record = own?.Id };
            Save(link);
            await cloudflare.SetAddressAsync(link.Account, link.Tunnel, host, publicPort, ct);
            var key = tunnel.Key ?? await cloudflare.TunnelKeyAsync(link.Account, link.Tunnel, ct);

            await window.SayAsync(new OutsideMessage("progress", "Starting the connector on this computer…"), ct);
            connector.Install(key);

            if (link.Record is null)
            {
                ct.ThrowIfCancellationRequested();
                link = link with { Record = (await cloudflare.CreateRecordAsync(link.Zone, host, link.Target, CancellationToken.None)).Id };
                Save(link);
            }

            await window.SayAsync(new OutsideMessage("progress", $"Checking that https://{host} comes back to this OpenBook. This can take a couple of minutes…"), ct);
            var address = $"https://{host}";
            var healthy = false;
            for (var i = 0; i < Tries; i++)
            {
                if (await AnswersAsync(address, publicPort, ct))
                    return new OutsideResult(true, "Done. Customers' links can use this address, from anywhere, in any browser.", null, null, address, notes);
                if (!healthy && i % 5 == 4)
                    healthy = (await cloudflare.TunnelAsync(link.Account, link.Tunnel, ct))?.Status == "healthy";
                await Task.Delay(Pause, ct);
            }

            if (!healthy)
            {
                return new OutsideResult(false, "The connector on this computer hasn't reached Cloudflare. A firewall may be stopping it: it needs to make outgoing connections to port 7844. Allow that (or ask whoever looks after your network), then press the button again.",
                    null, null, address, notes);
            }

            notes.Add("The address doesn't open from this computer yet. A new web address can take up to an hour to be known everywhere: use \"Check the address\" in OpenBook before sending customers links.");
            return new OutsideResult(true, "It's set up, and the connector is connected to Cloudflare.", null, null, address, notes);
        }, ct);
    }

    /// <summary>Takes customers' pages off Cloudflare: the address, the tunnel and the connector.</summary>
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
                ? "Customers' pages aren't published through Cloudflare."
                : $"The connector is gone from this computer, so https://{link.Host} no longer opens OpenBook. The address and the tunnel (its name starts with openbook-) are still in your Cloudflare account: delete them there.", null, null, null, []);
        }

        if (clientId is null)
            return Stop("This copy of OpenBook has no Cloudflare registration. Stop the connector on this computer instead.");
        return await WithAccessAsync(window, async cloudflare =>
        {
            if ((await cloudflare.DomainsAsync(ct)).All(d => d.Zone != link.Zone))
                return Stop($"This Cloudflare sign-in can't change {link.Domain}. Sign in with the account that has it, or stop only the connector on this computer.");

            await window.SayAsync(new OutsideMessage("progress", "Stopping the connector and removing the address…"), ct);
            // All of it or as much as Cloudflare lets go of, closed window or not.
            connector.Remove();
            foreach (var record in (await cloudflare.RecordsAsync(link.Zone, link.Host, CancellationToken.None)).Where(r => IsOwn(r, link)))
                await cloudflare.DeleteRecordAsync(link.Zone, record.Id, CancellationToken.None);
            var gone = false;
            for (var i = 0; i < Tries && !(gone = await cloudflare.DeleteTunnelAsync(link.Account, link.Tunnel, CancellationToken.None)); i++)
                await Task.Delay(Pause, CancellationToken.None);
            Save(null);
            return new OutsideResult(true, $"Customers' pages are no longer published, and https://{link.Host} is gone. If links OpenBook sends still use it, change that in OpenBook under Settings → Email.", null, null, null,
                gone ? [] : ["Cloudflare still has the (now unused) tunnel: delete the one whose name starts with openbook- in your Cloudflare account."]);
        }, ct);
    }

    private static async Task<(CloudflareDomain Domain, string Host)> ChooseAsync(IOutsideConversation window, CloudflareClient cloudflare, IReadOnlyList<CloudflareDomain> domains, CancellationToken ct)
    {
        string? problem = null;
        while (true)
        {
            var reply = await window.AskAsync(new OutsideMessage("choose", problem, Domains: domains), ct);
            if (reply.Again)
            {
                domains = await cloudflare.DomainsAsync(ct);
                problem = null;
                continue;
            }

            var name = reply.Name?.Trim().ToLowerInvariant();
            if (domains.FirstOrDefault(d => d.Name == reply.Domain) is not { } domain)
                problem = "Choose one of the domains in the list.";
            else if (!Cloudflare.IsLabel(name) || !Cloudflare.IsHost($"{name}.{domain.Name}"))
                problem = "The name can have letters, digits and hyphens, such as pay.";
            else if ((await cloudflare.RecordsAsync(domain.Zone, $"{name}.{domain.Name}", ct)).FirstOrDefault(r => !r.Content.EndsWith(".cfargotunnel.com", StringComparison.Ordinal)) is { } taken)
                problem = $"{name}.{domain.Name} is already used for something else (a {taken.Type} record). Choose another name.";
            else
                return (domain, $"{name}.{domain.Name}");
        }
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

    /// <summary>The record at the address is this OpenBook's: the one it made, or one to its tunnel.</summary>
    private static bool IsOwn(CloudflareRecord record, CloudflareLink link) =>
        record.Type == "CNAME" && record.Content == link.Target;

    private void Save(CloudflareLink? link)
    {
        var now = OutsideState.Read(installation);
        // Customers at a Tailscale address stay there when Cloudflare is turned off; otherwise they follow it.
        var customers = link?.Record is not null ? $"https://{link.Host}"
            : now?.Cloudflare is { Record: not null } before && now.Customers == $"https://{before.Host}" ? null
            : now?.Customers;
        new OutsideState(now?.Staff, customers, DateTimeOffset.UtcNow, link).WriteOrRemove(installation);
    }

    /// <summary>The address opens this very OpenBook, by its public port.</summary>
    private async Task<bool> AnswersAsync(string address, int publicPort, CancellationToken ct)
    {
        var here = await ReachAsync($"http://{OutsideSettings.Loopback}:{publicPort}", ct);
        return here.OpenBook is not null && here.Port == "public" && await ReachAsync(address, ct) == here;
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
