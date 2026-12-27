namespace OpenBook.Web.Security;

/// <summary>
/// Headers every response gets unless it set its own (attachments send a sandboxing policy): no MIME sniffing, no
/// framing by other sites (clickjacking), no paths or tokens (customer portal links) in the Referer sent to other
/// sites, no copies kept by proxies in between, no window shared with pages of other sites, and no camera, microphone or location for anything but
/// OpenBook's own pages (the camera is for capturing receipts). Not a full content security policy: the pages use
/// inline script (theme, Blazor's import map, a few handlers); what it does say keeps an injected <c>&lt;base&gt;</c> from
/// sending the page's scripts and links elsewhere and plug-ins from running.
/// </summary>
internal sealed class SecurityHeadersMiddleware(RequestDelegate next)
{
    /// <summary>The content security policy of pages and answers that don't send their own.</summary>
    public const string ContentSecurityPolicy = "frame-ancestors 'self'; base-uri 'self'; object-src 'none'";

    public const string PermissionsPolicy = "camera=(self), microphone=(), geolocation=(), usb=(), serial=(), hid=(), bluetooth=(), midi=()";

    /// <summary>
    /// Pages and downloads with what people are paid, Social Security and tax ids or bank account numbers, and copies of
    /// everything: a browser keeps no copy of these on the computer, not even one it would ask about again.
    /// </summary>
    private static readonly string[] NeverKept =
        ["/payroll", "/api/payroll", "/purchases/ach", "/api/purchases/ach", "/accountant/1099", "/api/reports/1099-filing", "/api/reports/1099-copies",
            "/export", "/api/export", "/backup", "/api/backup"];

    public Task InvokeAsync(HttpContext context)
    {
        var neverKept = NeverKept.Any(p => context.Request.Path.StartsWithSegments(p, StringComparison.OrdinalIgnoreCase));
        context.Response.OnStarting(() =>
        {
            var headers = context.Response.Headers;
            headers.TryAdd("X-Content-Type-Options", "nosniff");
            headers.TryAdd("Referrer-Policy", "same-origin");
            headers.TryAdd("X-Frame-Options", "SAMEORIGIN");
            headers.TryAdd("Content-Security-Policy", ContentSecurityPolicy);
            headers.TryAdd("Cross-Origin-Opener-Policy", "same-origin");
            headers.TryAdd("Permissions-Policy", PermissionsPolicy);
            // Static files say how long they keep; everything else is somebody's. Without this a proxy that keeps copies by
            // file name (Cloudflare: .csv, .pdf, .jpg…) could hand one person's download to the next (2026-12-15).
            if (neverKept)
                headers.CacheControl = "no-store";
            else if (headers.CacheControl.Count == 0)
                headers.CacheControl = "private, no-cache";
            return Task.CompletedTask;
        });
        return next(context);
    }
}
