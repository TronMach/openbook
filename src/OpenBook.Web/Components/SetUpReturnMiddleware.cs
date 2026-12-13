using Microsoft.AspNetCore.Http.Features;

namespace OpenBook.Web.Components;

/// <summary>
/// Keeps the way back from a setting opened with an area page's Set up group. The link carries
/// <c>?setupFrom=/sales</c>; from then on, while the person stays on that setting's pages (its saves redirect to
/// themselves, losing the query), <see cref="Key"/> in <c>HttpContext.Items</c> names the area page and the layout
/// shows "Back to Sales". Opening any other page forgets it. The cookie holds two paths of this site and nothing else,
/// and both are checked again when read: the area must be one of <see cref="SetUpAreas.Pages"/>.
/// </summary>
internal sealed class SetUpReturnMiddleware(RequestDelegate next)
{
    public const string Key = "OpenBook.SetUpFrom";
    private const string Cookie = "OpenBook.SetUpFrom";
    private const int Longest = 200;

    public Task InvokeAsync(HttpContext http)
    {
        var request = http.Request;
        var path = request.Path.Value ?? "/";
        if (HttpMethods.IsGet(request.Method) && IsPage(request, path))
        {
            if (SetUpAreas.Find(request.Query[SetUpAreas.Query]) is { } area && !SetUpAreas.Under(path, area) && path.Length <= Longest)
            {
                http.Items[Key] = area;
                http.Response.Cookies.Append(Cookie, Uri.EscapeDataString($"{path}\n{area}"), Options(request));
            }
            else if (request.Cookies.TryGetValue(Cookie, out var kept))
            {
                if (Read(kept) is var (setting, from) && SetUpAreas.Under(path, setting))
                    http.Items[Key] = from;
                else
                    http.Response.Cookies.Delete(Cookie, Options(request));
            }
        }

        return next(http);
    }

    private static (string Setting, string From)? Read(string? kept)
    {
        if (kept is null || kept.Length > Longest * 4)
            return null;
        var parts = Uri.UnescapeDataString(kept).Split('\n');
        return parts.Length == 2 && parts[0].StartsWith('/') && parts[0].Length > 1 && SetUpAreas.Find(parts[1]) is { } from ? (parts[0], from) : null;
    }

    /// <summary>A page someone opens, not a file, an API call or a circuit: only those keep or forget the way back.</summary>
    private static bool IsPage(HttpRequest request, string path) =>
        !request.Path.StartsWithSegments("/api") && !request.Path.StartsWithSegments("/_blazor") && !request.Path.StartsWithSegments("/_framework")
        && !Path.HasExtension(path) && request.Headers.Accept.ToString().Contains("text/html", StringComparison.OrdinalIgnoreCase);

    private static CookieOptions Options(HttpRequest request) => new()
    {
        HttpOnly = true, SameSite = SameSiteMode.Lax, Secure = request.IsHttps, IsEssential = true, Path = "/",
    };
}
