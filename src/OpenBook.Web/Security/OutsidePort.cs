using System.Globalization;
using Microsoft.AspNetCore.Diagnostics;

namespace OpenBook.Web.Security;

/// <summary>
/// <c>OpenBook:OutsidePort</c> (L24 C5, 2026-12-15): the door for OpenBook's own people coming from the internet, through
/// a tunnel with nothing but a browser. It serves the whole app, sign-in page included, so it's stricter than the ordinary
/// port, and by the port a request comes in on, which nobody outside can change:
/// <list type="bullet">
/// <item>an approved device is always needed, whatever the device rule says (<see cref="WebSecurity"/>): a password alone
/// only gets someone as far as adding a passkey that waits for an admin;</item>
/// <item>an API key works only with an address list (<see cref="ApiKeyAuthenticationHandler"/>);</item>
/// <item>wrong passwords count apart, so guessing from the internet never shuts anyone out in the office
/// (<c>AuthService</c>);</item>
/// <item>first-time setup, the health probe and the API's description aren't there.</item>
/// </list>
/// The ordinary port is never the one to publish. Not offered by Desktop.
/// </summary>
public static class OutsidePort
{
    public const string Key = "OpenBook:OutsidePort";

    /// <summary>
    /// The web name the outside port is published at, for a tunnel made by hand (several separated by commas). The one the
    /// Cloudflare helper made (<c>outside.json</c>) counts without it.
    /// </summary>
    public const string WebNameKey = "OpenBook:OutsideWebName";

    private static readonly string[] Closed = ["/setup", "/healthz", "/api/openapi"];

    /// <summary>The port, or null when there's none.</summary>
    /// <exception cref="InvalidOperationException">The setting isn't a port number: OpenBook doesn't start on one it can't read.</exception>
    public static int? Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var text = configuration[Key]?.Trim();
        if (string.IsNullOrEmpty(text))
            return null;
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
            throw new InvalidOperationException($"{Key} is \"{text}\", which isn't a port number: give a number from 1 to 65535, such as 8082.");
        return port;
    }

    internal static string SamePort(int port) =>
        $"{Key} is {port}, which OpenBook already listens on. Give it a number of its own, such as {(port == 8082 ? 8083 : 8082)}.";

    /// <summary>Whether this request came in on the outside port (<see cref="Gate"/> saw it).</summary>
    public static bool CameFromOutside(this HttpContext http) => http?.Items.ContainsKey(Marker) == true;

    private const string Marker = "openbook:outside-port";

    /// <summary>
    /// Whether <paramref name="site"/> is a web name the outside port is published at (<see cref="WebNameKey"/>, or the
    /// address the Cloudflare helper made for OpenBook's own people). A passkey's site comes from the Host header, which
    /// whoever sends the request chooses, so on the ordinary port a passkey for one of these names can't be taken as made
    /// on a device in the office (<see cref="PasskeyEndpoints"/>). Never true on Desktop, which has no outside port.
    /// </summary>
    public static bool IsWebName(HttpContext http, string site)
    {
        ArgumentNullException.ThrowIfNull(http);
        var services = http.RequestServices;
        var installation = services.GetRequiredService<Hosting.Installation>();
        if (installation.IsDesktop || string.IsNullOrWhiteSpace(site))
            return false;
        var names = (services.GetRequiredService<IConfiguration>()[WebNameKey] ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        if (Hosting.Outside.OutsideState.Read(installation)?.Cloudflare is { } link)
            names.AddRange(new[] { link.StaffHost, link.Host }.OfType<string>());
        return names.Any(n => string.Equals(Name(n), Name(site), StringComparison.OrdinalIgnoreCase));

        // "https://books.example.com/" or "books.example.com." as typed: the host alone.
        static string Name(string name) =>
            (Uri.TryCreate(name, UriKind.Absolute, out var uri) && uri.Host.Length > 0 ? uri.Host : name).Trim().TrimEnd('.');
    }

    /// <summary>Marks what comes in on the port for the middleware after it, and answers "not found" for what isn't there.</summary>
    internal sealed class Gate(RequestDelegate next, IConfiguration configuration, Hosting.Installation installation)
    {
        private readonly int? _port = installation.IsDesktop ? null : Read(configuration);

        public Task InvokeAsync(HttpContext http)
        {
            if (_port is not { } port || http.Connection.LocalPort != port)
                return next(http);
            http.Items[Marker] = true;
            // Nothing here is for search engines.
            http.Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
            if (!Closed.Any(p => http.Request.Path.StartsWithSegments(p, StringComparison.OrdinalIgnoreCase)))
                return next(http);

            http.Response.StatusCode = StatusCodes.Status404NotFound;
            http.Response.ContentType = "text/plain; charset=utf-8";
            if (http.Features.Get<IStatusCodePagesFeature>() is { } pages)
                pages.Enabled = false;
            return http.Response.WriteAsync("Not found.");
        }
    }
}
