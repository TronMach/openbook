using Microsoft.AspNetCore.HttpOverrides;
using OpenBook.Domain.Common;
using OpenBook.Domain.Companies;

namespace OpenBook.Web.Security;

/// <summary>
/// <c>OpenBook:TrustedProxies</c> (2026-11-29): the proxies whose <c>X-Forwarded-For</c> and <c>X-Forwarded-Proto</c>
/// OpenBook believes, as addresses or networks separated by <c>,</c> <c>;</c> or spaces ("127.0.0.1", "172.18.0.0/16"
/// for a Docker network). With it, forwarded headers are on, from those proxies only. Without it, they're off, or (with
/// <c>ASPNETCORE_FORWARDEDHEADERS_ENABLED=true</c>) believed from anyone who can reach the port, which is only safe while
/// nothing but the proxy can. The client address decides the trusted devices rule, API keys' address lists and the rate
/// limits, so a faked one would get round all three.
/// </summary>
public static class TrustedProxies
{
    public const string Key = "OpenBook:TrustedProxies";

    /// <summary>The configured proxies; empty when none are.</summary>
    /// <exception cref="InvalidOperationException">The setting can't be read: OpenBook doesn't start on a list it can't trust.</exception>
    public static IReadOnlyList<System.Net.IPNetwork> Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        try
        {
            return NetworkList.Parse(configuration[Key], allowLoopback: true);
        }
        catch (DomainException ex)
        {
            throw new InvalidOperationException($"{Key}: {ex.Message}", ex);
        }
    }

    /// <summary>ASP.NET Core's own switch, which believes forwarded headers from anyone.</summary>
    public static bool ForwardedHeadersEnabled(IConfiguration configuration) =>
        bool.TryParse(configuration?["FORWARDEDHEADERS_ENABLED"], out var on) && on;

    /// <summary>How forwarded headers are treated, for the settings page.</summary>
    public static ForwardedTrust Trust(IConfiguration configuration) =>
        Read(configuration).Count > 0 ? ForwardedTrust.ListedProxies
        : ForwardedHeadersEnabled(configuration) ? ForwardedTrust.Anyone
        : ForwardedTrust.Off;

    public static IServiceCollection AddOpenBookTrustedProxies(this IServiceCollection services, IConfiguration configuration)
    {
        var proxies = Read(configuration);
        if (proxies.Count == 0)
            return services;
        // Runs after the host's own setup for ASPNETCORE_FORWARDEDHEADERS_ENABLED, which empties both lists.
        services.Configure<ForwardedHeadersOptions>(o =>
        {
            o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            o.KnownProxies.Clear();
            o.KnownIPNetworks.Clear();
            foreach (var proxy in proxies)
                o.KnownIPNetworks.Add(proxy);
        });
        return services;
    }

    /// <summary>First in the pipeline when the proxies are listed and the host hasn't added forwarded headers itself.</summary>
    public static WebApplication UseOpenBookTrustedProxies(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (Read(app.Configuration).Count > 0 && !ForwardedHeadersEnabled(app.Configuration))
            app.UseForwardedHeaders();
        return app;
    }
}

public enum ForwardedTrust
{
    /// <summary>The client's own address is used; a proxy in front hides every visitor behind its address.</summary>
    Off,

    /// <summary>Forwarded headers are believed from anyone who can reach the port.</summary>
    Anyone,

    /// <summary>Forwarded headers are believed from the listed proxies only.</summary>
    ListedProxies,
}
