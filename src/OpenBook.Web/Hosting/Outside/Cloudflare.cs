using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OpenBook.Web.Hosting.Outside;

/// <summary>A domain in the person's Cloudflare account that customers' links can use.</summary>
public sealed record CloudflareDomain(string Account, string AccountName, string Zone, string Name);

/// <summary>A DNS record at Cloudflare: what kind, and what it points to.</summary>
public sealed record CloudflareRecord(string Id, string Type, string Name, string Content);

/// <summary>A tunnel: <paramref name="Status"/> is Cloudflare's word (<c>healthy</c> once the connector is connected).</summary>
public sealed record CloudflareTunnel(string Id, string? Status, bool Deleted, string? Key);

/// <summary>
/// What OpenBook made at Cloudflare, kept in <c>outside.json</c> so a later run finds it again and only ever changes or
/// removes its own. None of it is secret: the tunnel's key is in the connector's own file (<see cref="ConnectorService"/>).
/// </summary>
/// <param name="Host">The address for customers' links, to the public port; null when customers don't come this way.</param>
/// <param name="Record">Its DNS record; null when making it didn't get that far.</param>
/// <param name="StaffHost">The address for OpenBook's own people, to the outside port; null when they don't come this way.</param>
/// <param name="StaffRecord">Its DNS record, the same way.</param>
/// <param name="ByConnector">
/// Made with Cloudflare's own sign-in for its connector (<see cref="Cloudflared"/>) rather than OpenBook's registration: the
/// tunnel's credentials and rules are in the connector's files, and a record made is <see cref="Cloudflare.Routed"/>, since
/// the connector doesn't say its id.
/// </param>
public sealed record CloudflareLink(string Account, string Zone, string Domain, string Tunnel, string? Host = null, string? Record = null, string? StaffHost = null, string? StaffRecord = null,
    bool ByConnector = false)
{
    /// <summary>Every part is what it should be; the file could have been edited, and these go into Cloudflare's addresses.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsValid => Cloudflare.IsId(Account) && Cloudflare.IsId(Zone) && Cloudflare.IsTunnelId(Tunnel) && Cloudflare.IsHost(Domain)
        && IsOwn(Host, Record) && IsOwn(StaffHost, StaffRecord) && (Host is null || Host != StaffHost);

    /// <summary>Where the DNS records point: this tunnel and nothing else.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Target => Cloudflare.TargetOf(Tunnel);

    /// <summary>The finished addresses.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? CustomersAddress => Record is null ? null : $"https://{Host}";

    [System.Text.Json.Serialization.JsonIgnore]
    public string? StaffAddress => StaffRecord is null ? null : $"https://{StaffHost}";

    /// <summary>A run stopped before everything it meant to make was there.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Unfinished => (Host is null && StaffHost is null) || (Host is not null && Record is null) || (StaffHost is not null && StaffRecord is null);

    private bool IsOwn(string? host, string? record) =>
        host is null ? record is null : Cloudflare.IsHost(host) && host.EndsWith("." + Domain, StringComparison.Ordinal)
            && (record is null || Cloudflare.IsId(record) || (ByConnector && record == Cloudflare.Routed));
}

/// <summary>Reading Cloudflare's answers (L24). Anything missing or odd counts as not there.</summary>
public static partial class Cloudflare
{
    public const string Dashboard = "https://dash.cloudflare.com/";
    public const string SignUpPage = "https://dash.cloudflare.com/sign-up";

    /// <summary>The name in front of the domain, unless the person chooses another.</summary>
    public const string DefaultName = "pay";

    /// <summary>The same for OpenBook's own people.</summary>
    public const string DefaultStaffName = "books";

    /// <summary>The record of an address the connector made (<see cref="CloudflareLink.ByConnector"/>), whose id it doesn't say.</summary>
    public const string Routed = "connector";

    public static bool IsId([NotNullWhen(true)] string? value) => value is not null && Id().IsMatch(value);

    public static bool IsTunnelId([NotNullWhen(true)] string? value) => Guid.TryParseExact(value, "D", out _);

    /// <summary>One part of a web name, such as <c>pay</c>: lower case letters, digits and hyphens.</summary>
    public static bool IsLabel([NotNullWhen(true)] string? value) => value is not null && Label().IsMatch(value);

    public static bool IsHost([NotNullWhen(true)] string? value) =>
        value is { Length: <= 253 } && value.Split('.') is { Length: >= 2 } parts && parts.All(IsLabel);

    public static string TargetOf(string tunnel) => tunnel + ".cfargotunnel.com";

    /// <summary>
    /// Cloudflare's envelope: whether it did what was asked, what it said when it didn't, and <c>result</c> (a copy, so the
    /// document can go). <paramref name="json"/> may be a web page or nothing at all.
    /// </summary>
    public static (bool Success, string? Error, JsonElement? Result, int Pages) ParseAnswer(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return (false, null, null, 1);
            var success = root.TryGetProperty("success", out var ok) && ok.ValueKind == JsonValueKind.True;
            string? error = null;
            if (root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array)
            {
                error = string.Join("; ", errors.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object).Select(e => Text(e, "message")).OfType<string>());
                error = error.Length == 0 ? null : error.Length > 300 ? error[..300] + "…" : error;
            }

            var pages = root.TryGetProperty("result_info", out var info) && info.ValueKind == JsonValueKind.Object
                && info.TryGetProperty("total_pages", out var total) && total.ValueKind == JsonValueKind.Number && total.TryGetInt32(out var n) ? n : 1;
            return (success, error, root.TryGetProperty("result", out var result) && result.ValueKind != JsonValueKind.Null ? result.Clone() : null, pages);
        }
        catch (JsonException)
        {
            return (false, null, null, 1);
        }
    }

    /// <summary>Only domains Cloudflare answers for already: one still waiting for its nameservers wouldn't work.</summary>
    public static IReadOnlyList<CloudflareDomain> ParseDomains(JsonElement? result) =>
        [.. Items(result).Select(z => Text(z, "status") == "active" && IsId(Text(z, "id")) && IsHost(Text(z, "name"))
                && z.TryGetProperty("account", out var account) && account.ValueKind == JsonValueKind.Object && IsId(Text(account, "id"))
            ? new CloudflareDomain(Text(account, "id")!, Text(account, "name") ?? "", Text(z, "id")!, Text(z, "name")!)
            : null).OfType<CloudflareDomain>()];

    /// <summary>A domain's own name, from <c>/zones/{id}</c>.</summary>
    public static string? ParseZoneName(JsonElement? result) =>
        result is { ValueKind: JsonValueKind.Object } zone && Text(zone, "name") is { } name && IsHost(name) ? name : null;

    public static IReadOnlyList<CloudflareRecord> ParseRecords(JsonElement? result) => [.. Items(result).Select(r => ParseRecord(r)).OfType<CloudflareRecord>()];

    public static CloudflareRecord? ParseRecord(JsonElement? result) =>
        result is { ValueKind: JsonValueKind.Object } r && IsId(Text(r, "id"))
            ? new CloudflareRecord(Text(r, "id")!, Text(r, "type") ?? "", Text(r, "name") ?? "", Text(r, "content") ?? "")
            : null;

    public static CloudflareTunnel? ParseTunnel(JsonElement? result) =>
        result is { ValueKind: JsonValueKind.Object } t && IsTunnelId(Text(t, "id"))
            ? new CloudflareTunnel(Text(t, "id")!, Text(t, "status"), Text(t, "deleted_at") is not null, ParseKey(Text(t, "token")))
            : null;

    /// <summary>A tunnel's key is base64; anything else isn't written to the connector's file.</summary>
    public static string? ParseKey(string? value) => value is { Length: > 20 and < 4096 } && Key().IsMatch(value) ? value : null;

    /// <summary>The access token from the sign-in's answer, or why there's none.</summary>
    public static (string? Token, string? Error) ParseGrant(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return (null, null);
            var token = Text(root, "access_token");
            // It goes into a header.
            return token is { Length: > 0 and < 8192 } && token.All(c => c is > ' ' and < (char)127)
                ? (token, null)
                : (null, Text(root, "error_description") ?? Text(root, "error"));
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }

    /// <summary>What <c>/reach</c> answers: which copy of OpenBook, and by which port.</summary>
    public static (string? OpenBook, string? Port) ParseReach(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object ? (Text(document.RootElement, "openBook"), Text(document.RootElement, "port")) : (null, null);
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }

    private static IEnumerable<JsonElement> Items(JsonElement? result) =>
        result is { ValueKind: JsonValueKind.Array } list ? list.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object) : [];

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    [GeneratedRegex(@"\A[0-9a-f]{32}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Id();

    [GeneratedRegex(@"\A[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\z", RegexOptions.CultureInvariant)]
    private static partial Regex Label();

    [GeneratedRegex(@"\A[A-Za-z0-9+/_=-]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex Key();
}
