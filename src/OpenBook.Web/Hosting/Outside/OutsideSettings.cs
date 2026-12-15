using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenBook.Web.Security;

namespace OpenBook.Web.Hosting.Outside;

/// <summary>
/// What reaching OpenBook from outside needs of <c>settings.json</c>, whichever way it's reached (Tailscale, Cloudflare):
/// the public port, and this computer's loopback address as a proxy to believe.
/// </summary>
public sealed class OutsideSettings(Installation installation)
{
    public const int DefaultPublicPort = 8081;

    /// <summary>For <see cref="OutsidePort"/>, added only when OpenBook's own people come in through Cloudflare.</summary>
    public const int DefaultOutsidePort = 8082;

    /// <summary>The proxy OpenBook believes: Tailscale or Cloudflare's connector, on this computer.</summary>
    public const string Loopback = "127.0.0.1";

    /// <summary>The public port for a new settings file: 8081, or the next one nothing listens on that isn't the ordinary port.</summary>
    public static int FreePublicPort(int ordinaryPort) => FreePort(DefaultPublicPort, ordinaryPort);

    private static int FreePort(int from, params ReadOnlySpan<int> notThese)
    {
        var taken = System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Select(l => l.Port).ToHashSet();
        taken.UnionWith(notThese.ToArray());
        return Enumerable.Range(from, 100).FirstOrDefault(p => !taken.Contains(p), from + 100);
    }

    /// <summary>
    /// Adds the public port and loopback as a trusted proxy to the settings file when they're missing; anything already
    /// there is kept. Returns whether it changed, and the ports.
    /// </summary>
    /// <param name="outside">The outside port too, for OpenBook's own people through a tunnel.</param>
    public (bool Changed, int Port, int PublicPort, int? OutsidePort) Ensure(bool outside = false)
    {
        var file = installation.SettingsFile ?? throw new InvalidOperationException("This is for OpenBook Server for Windows.");
        var settings = Read();
        var port = WindowsServerHost.Port(settings);
        var publicPort = PublicPortOf(settings);
        var trusted = LoopbackTrusted(settings);
        var outsidePort = OutsidePortOf(settings);
        if (publicPort is { } existing && trusted && (!outside || outsidePort is not null))
            return (false, port, existing, outsidePort);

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
        if (outside && outsidePort is null)
            openBook["OutsidePort"] = outsidePort = FreePort(DefaultOutsidePort, port, chosen);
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
        return (true, port, chosen, outsidePort);
    }

    public const string OwnEndpoints = "OpenBook's settings file gives Kestrel endpoints of its own (Kestrel:Endpoints), so this helper can't tell where OpenBook listens. Set up access from outside by hand with the remote access guide (docs/admin/remote-access.md).";

    public IConfiguration Read()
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

    public static int? PublicPortOf(IConfiguration settings)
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

    public static int? OutsidePortOf(IConfiguration settings)
    {
        try
        {
            return OutsidePort.Read(settings);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    public static bool LoopbackTrusted(IConfiguration settings)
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

    public static bool HasOwnEndpoints(IConfiguration settings) => settings.GetSection("Kestrel:Endpoints").GetChildren().Any();
}
