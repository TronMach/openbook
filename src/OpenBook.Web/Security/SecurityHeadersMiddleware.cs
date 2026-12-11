namespace OpenBook.Web.Security;

/// <summary>
/// Headers every response gets unless it set its own (attachments send a sandboxing policy): no MIME sniffing, no
/// framing by other sites (clickjacking), no paths or tokens (customer portal links) in the Referer sent to other
/// sites, no window shared with pages of other sites, and no camera, microphone or location for anything but
/// OpenBook's own pages (the camera is for capturing receipts). Not a full content security policy: the pages use
/// inline script (theme, Blazor's import map, a few handlers); what it does say keeps an injected <c>&lt;base&gt;</c> from
/// sending the page's scripts and links elsewhere and plug-ins from running.
/// </summary>
internal sealed class SecurityHeadersMiddleware(RequestDelegate next)
{
    /// <summary>The content security policy of pages and answers that don't send their own.</summary>
    public const string ContentSecurityPolicy = "frame-ancestors 'self'; base-uri 'self'; object-src 'none'";

    public const string PermissionsPolicy = "camera=(self), microphone=(), geolocation=(), usb=(), serial=(), hid=(), bluetooth=(), midi=()";

    public Task InvokeAsync(HttpContext context)
    {
        context.Response.OnStarting(() =>
        {
            var headers = context.Response.Headers;
            headers.TryAdd("X-Content-Type-Options", "nosniff");
            headers.TryAdd("Referrer-Policy", "same-origin");
            headers.TryAdd("X-Frame-Options", "SAMEORIGIN");
            headers.TryAdd("Content-Security-Policy", ContentSecurityPolicy);
            headers.TryAdd("Cross-Origin-Opener-Policy", "same-origin");
            headers.TryAdd("Permissions-Policy", PermissionsPolicy);
            return Task.CompletedTask;
        });
        return next(context);
    }
}
