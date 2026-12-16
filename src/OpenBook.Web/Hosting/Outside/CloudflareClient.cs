using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace OpenBook.Web.Hosting.Outside;

/// <summary>
/// The few calls the setup makes to Cloudflare's API, always at <see cref="Api"/>, with the access the person has just
/// allowed. A refusal is an <see cref="InvalidOperationException"/> with Cloudflare's own words, never the request or token.
/// </summary>
public sealed class CloudflareClient(HttpClient http, string token)
{
    public const string Api = "https://api.cloudflare.com/client/v4";

    // 50 a page: far more domains than an office has.
    private const int MostPages = 10;

    public async Task<IReadOnlyList<CloudflareDomain>> DomainsAsync(CancellationToken ct)
    {
        var found = new List<CloudflareDomain>();
        for (var page = 1; page <= MostPages; page++)
        {
            var (_, _, result, pages) = await SendAsync(HttpMethod.Get, $"/zones?status=active&per_page=50&page={page}", null, "Cloudflare didn't list your domains", ct);
            found.AddRange(Cloudflare.ParseDomains(result));
            if (page >= pages)
                break;
        }

        return [.. found.OrderBy(d => d.Name, StringComparer.Ordinal)];
    }

    /// <summary>The domain's name, or null when the answer doesn't give one.</summary>
    public async Task<string?> ZoneNameAsync(string zone, CancellationToken ct)
    {
        var (_, _, result, _) = await SendAsync(HttpMethod.Get, $"/zones/{zone}", null, "Cloudflare didn't say which domain you chose", ct);
        return Cloudflare.ParseZoneName(result);
    }

    /// <summary>Every record at exactly this name, of any type.</summary>
    public async Task<IReadOnlyList<CloudflareRecord>> RecordsAsync(string zone, string host, CancellationToken ct)
    {
        var (_, _, result, _) = await SendAsync(HttpMethod.Get, $"/zones/{zone}/dns_records?name={Uri.EscapeDataString(host)}&per_page=100", null, "Cloudflare didn't list the domain's DNS records", ct);
        return [.. Cloudflare.ParseRecords(result).Where(r => string.Equals(r.Name, host, StringComparison.OrdinalIgnoreCase))];
    }

    public async Task<CloudflareRecord> CreateRecordAsync(string zone, string host, string target, CancellationToken ct)
    {
        const string failed = "Cloudflare didn't make the web address";
        var (_, _, result, _) = await SendAsync(HttpMethod.Post, $"/zones/{zone}/dns_records",
            new { type = "CNAME", proxied = true, name = host, content = target, comment = "Made by OpenBook" }, failed, ct);
        return Cloudflare.ParseRecord(result) ?? throw new InvalidOperationException(failed + ": its answer couldn't be read.");
    }

    public Task DeleteRecordAsync(string zone, string record, CancellationToken ct) =>
        SendAsync(HttpMethod.Delete, $"/zones/{zone}/dns_records/{record}", null, "Cloudflare didn't remove the web address", ct);

    /// <summary>The tunnel, or null when the account has none with that id (any more).</summary>
    public async Task<CloudflareTunnel?> TunnelAsync(string account, string tunnel, CancellationToken ct)
    {
        var (_, _, result, _) = await SendAsync(HttpMethod.Get, $"/accounts/{account}/cfd_tunnel/{tunnel}", null, "Cloudflare didn't say how the connection is", ct, missingIsFine: true);
        return Cloudflare.ParseTunnel(result) is { Deleted: false } found ? found : null;
    }

    public async Task<CloudflareTunnel> CreateTunnelAsync(string account, string name, CancellationToken ct)
    {
        const string failed = "Cloudflare didn't make the connection (tunnel)";
        var (_, _, result, _) = await SendAsync(HttpMethod.Post, $"/accounts/{account}/cfd_tunnel", new { name, config_src = "cloudflare" }, failed, ct);
        return Cloudflare.ParseTunnel(result) ?? throw new InvalidOperationException(failed + ": its answer couldn't be read.");
    }

    public async Task<string> TunnelKeyAsync(string account, string tunnel, CancellationToken ct)
    {
        const string failed = "Cloudflare didn't give the connection's key";
        var (_, _, result, _) = await SendAsync(HttpMethod.Get, $"/accounts/{account}/cfd_tunnel/{tunnel}/token", null, failed, ct);
        return Cloudflare.ParseKey(result is { ValueKind: JsonValueKind.String } key ? key.GetString() : null)
            ?? throw new InvalidOperationException(failed + ": its answer couldn't be read.");
    }

    /// <summary>Each address goes to its own local port; anything else that arrives is "not found".</summary>
    public Task SetAddressesAsync(string account, string tunnel, IEnumerable<(string Host, int Port)> addresses, CancellationToken ct) =>
        SendAsync(HttpMethod.Put, $"/accounts/{account}/cfd_tunnel/{tunnel}/configurations", new
        {
            config = new
            {
                ingress = addresses.Select(a => (object)new { hostname = a.Host, service = $"http://{OutsideSettings.Loopback}:{a.Port}" })
                    .Append(new { service = "http_status:404" }).ToArray(),
            },
        }, "Cloudflare didn't take the connection's settings", ct);

    /// <summary>Removes the tunnel; false while Cloudflare still counts the connector as connected. Already gone is fine.</summary>
    public async Task<bool> DeleteTunnelAsync(string account, string tunnel, CancellationToken ct)
    {
        if (await TunnelAsync(account, tunnel, ct) is null)
            return true;
        try
        {
            await SendAsync(HttpMethod.Delete, $"/accounts/{account}/cfd_tunnel/{tunnel}", null, "Cloudflare didn't remove the connection", ct);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private async Task<(bool Success, string? Error, JsonElement? Result, int Pages)> SendAsync(
        HttpMethod method, string path, object? body, string failed, CancellationToken ct, bool missingIsFine = false)
    {
        using var request = new HttpRequestMessage(method, Api + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
            request.Content = JsonContent.Create(body);
        try
        {
            using var response = await http.SendAsync(request, ct);
            if (missingIsFine && response.StatusCode == System.Net.HttpStatusCode.NotFound)
                return (true, null, null, 1);
            var answer = Cloudflare.ParseAnswer(await response.Content.ReadAsStringAsync(ct));
            if (response.IsSuccessStatusCode && answer.Success)
                return answer;
            throw new InvalidOperationException($"{failed}. It said: {answer.Error ?? "nothing more"} ({(int)response.StatusCode}).");
        }
        catch (HttpRequestException ex)
        {
            throw new InvalidOperationException($"{failed}: it couldn't be reached ({ex.Message}). Check this computer's internet connection and try again.", ex);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new InvalidOperationException($"{failed}: it took too long to answer. Try again.");
        }
    }
}
