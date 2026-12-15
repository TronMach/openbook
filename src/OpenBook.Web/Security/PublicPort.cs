using System.Globalization;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.StaticAssets;
using OpenBook.Web.Hosting;

namespace OpenBook.Web.Security;

/// <summary>
/// <c>OpenBook:PublicPort</c> (2026-11-29): a second port that answers only what people and services outside the business
/// open: the customer portal, payment and document links, donation pages, the payment providers' webhooks and the static
/// files those pages use. Everything else there, sign-in included, is "not found", and nobody is signed in on it. A tunnel
/// or proxy for customers points at this port, while the people doing the books reach the ordinary port over a private
/// network, so the sign-in page needn't face the internet at all (<c>docs/admin/remote-access.md</c>). Plain HTTP: the
/// tunnel or proxy in front of it gives customers HTTPS. Not offered by Desktop, which listens on this computer only.
/// </summary>
public static class PublicPort
{
    public const string Key = "OpenBook:PublicPort";

    /// <summary>Answers the connection check on both ports, saying which one it came in on.</summary>
    public const string ReachPath = "/reach";

    // Pages and endpoints under these are for customers, donors and payment services. A new one goes here and in the
    // rate limits' link paths (RateLimits).
    private static readonly string[] PublicPrefixes = ["/portal", "/pay", "/view", "/give"];

    private static readonly string[] Webhooks = ["/hooks/stripe", "/hooks/paypal", "/hooks/square"];

    /// <summary>The port, or null when there's none.</summary>
    /// <exception cref="InvalidOperationException">The setting isn't a port number: OpenBook doesn't start on one it can't read.</exception>
    public static int? Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var text = configuration[Key]?.Trim();
        if (string.IsNullOrEmpty(text))
            return null;
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
            throw new InvalidOperationException($"{Key} is \"{text}\", which isn't a port number: give a number from 1 to 65535, such as 8081.");
        return port;
    }

    /// <summary>
    /// Listens on the public port (and <see cref="OutsidePort"/>'s) as well as the addresses OpenBook would listen on anyway (<c>ASPNETCORE_URLS</c>,
    /// <c>ASPNETCORE_HTTP_PORTS</c>, or .NET's default), on the same host as the first of them: every address in a
    /// container, only this computer when OpenBook listens on localhost behind a proxy or tunnel beside it. With <c>Kestrel:Endpoints</c> in the settings, those are the
    /// addresses, and one of them has to use the public port: nothing is added. Desktop and Server for Windows listen
    /// in code instead (<see cref="WindowsServerHost.Listen"/>).
    /// </summary>
    /// <exception cref="InvalidOperationException">The public port is one OpenBook already listens on for everything.</exception>
    public static void Listen(WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var (open, outside) = (Read(builder.Configuration), OutsidePort.Read(builder.Configuration));
        if ((open is null && outside is null) || builder.Configuration.GetSection("Kestrel:Endpoints").GetChildren().Any())
            return;
        if (open == outside)
            throw new InvalidOperationException(OutsidePort.SamePort(outside!.Value));
        var urls = open is { } port ? Urls(builder.Configuration, port) : null;
        builder.WebHost.UseUrls(outside is { } own ? Urls(builder.Configuration, own, urls, OutsidePort.SamePort(own)) : urls!);
    }

    /// <summary>The addresses to listen on with the port added, to <paramref name="already"/> when that's worked out.</summary>
    internal static string Urls(IConfiguration configuration, int port, string? already = null, string? same = null)
    {
        var urls = already ?? configuration[WebHostDefaults.ServerUrlsKey];
        var addresses = !string.IsNullOrWhiteSpace(urls)
            ? urls.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList()
            : [.. Ports(configuration["http_ports"], "http"), .. Ports(configuration["https_ports"], "https")];
        if (addresses.Count == 0)
            addresses.Add("http://localhost:5000");
        if (addresses.Any(a => BindingAddress.Parse(a).Port == port))
            throw new InvalidOperationException(same ?? SamePort(port));
        addresses.Add($"http://{BindingAddress.Parse(addresses[0]).Host}:{port.ToString(CultureInfo.InvariantCulture)}");
        return string.Join(';', addresses);
    }

    internal static string SamePort(int port) =>
        $"{Key} is {port}, which OpenBook already listens on for everything. Give the public port a number of its own, such as {(port == 8081 ? 8082 : 8081)}.";

    // ASPNETCORE_HTTP_PORTS and ASPNETCORE_HTTPS_PORTS, as the host reads them: every address, those ports.
    private static IEnumerable<string> Ports(string? ports, string scheme) =>
        (ports ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(p => $"{scheme}://*:{p}");

    /// <summary>Whether a request came in on the public port.</summary>
    public static bool IsPublic(HttpContext http, int? port) =>
        port is { } p && http.Connection.LocalPort == p;

    /// <summary>
    /// What the public port answers: the customers' pages and endpoints, the providers' webhooks, the connection check,
    /// and files served from the site's static assets (styles, scripts, icons), which are the same for everyone.
    /// </summary>
    public static bool Allows(PathString path, string method, Endpoint? endpoint) =>
        PublicPrefixes.Any(p => path.StartsWithSegments(p, StringComparison.OrdinalIgnoreCase))
        || (HttpMethods.IsPost(method) && Webhooks.Any(h => path.Equals(h, StringComparison.OrdinalIgnoreCase)))
        || path.Equals(ReachPath, StringComparison.OrdinalIgnoreCase)
        || endpoint?.Metadata.GetMetadata<StaticAssetDescriptor>() is not null;

    /// <summary>
    /// The ports Kestrel listens on; empty under a test server, which listens on none. For the connection check, which
    /// says whether the public port is really open.
    /// </summary>
    public static IReadOnlyList<int> BoundPorts(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var addresses = services.GetService<IServer>()?.Features.Get<IServerAddressesFeature>()?.Addresses ?? [];
        return [.. addresses.Select(a => BindingAddress.Parse(a)).Where(a => !a.IsUnixPipe).Select(a => a.Port).Distinct()];
    }

    /// <summary>
    /// The public port's gate, early in the pipeline: anything it doesn't answer is a bare 404, not the app's own
    /// not-found page with its menus and sign-in link.
    /// </summary>
    internal sealed class Gate(RequestDelegate next, IConfiguration configuration, Installation installation)
    {
        private readonly int? _port = installation.IsDesktop ? null : Read(configuration);

        public Task InvokeAsync(HttpContext http)
        {
            if (!IsPublic(http, _port))
                return next(http);
            http.Items[Marker] = true;
            if (Allows(http.Request.Path, http.Request.Method, http.GetEndpoint()))
                return next(http);

            http.Response.StatusCode = StatusCodes.Status404NotFound;
            http.Response.ContentType = "text/plain; charset=utf-8";
            if (http.Features.Get<IStatusCodePagesFeature>() is { } pages)
                pages.Enabled = false;
            return http.Response.WriteAsync("Not found.");
        }
    }

    private const string Marker = "openbook:public-port";

    /// <summary>Whether the gate saw this request come in on the public port (for the middleware after it).</summary>
    public static bool CameInOnPublicPort(this HttpContext http) =>
        http?.Items.ContainsKey(Marker) == true;
}
