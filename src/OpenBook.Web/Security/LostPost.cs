using Microsoft.Net.Http.Headers;

namespace OpenBook.Web.Security;

/// <summary>
/// A form sent after the session had ended. Signing in again (which Desktop does by itself while someone is kept signed
/// in) used to open the address the form was sent to, often the list it leads to after a save, so it looked saved. Now it
/// leads back to the page the form was on with <c>?lost=1</c>: <c>MainLayout</c> says it wasn't saved, and
/// <c>typed.js</c> puts the typing back for the same person.
/// </summary>
public static class LostPost
{
    public const string Query = "lost";

    // What a page says about an earlier save would read as this one's.
    private static readonly HashSet<string> Outcomes = new(StringComparer.OrdinalIgnoreCase)
    {
        Query, "done", "saved", "added", "imported", "uploaded", "created", "changed", "voided", "submitted", "filed", "approved",
        "sent", "merged", "note", "skipped", "queued", "pending", "units", "restored", "password",
    };

    /// <summary>Where to go after signing in, for a request that sent a form; null for any other request.</summary>
    public static string? ReturnUrl(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        // Signing out needs no second go.
        if (!HttpMethods.IsPost(request.Method) || request.Path.StartsWithSegments("/logout", StringComparison.OrdinalIgnoreCase))
            return null;
        // Only this site's own pages (the Referrer-Policy sends the page's address to nobody else).
        var from = request.Host.HasValue && Uri.TryCreate(request.Headers[HeaderNames.Referer], UriKind.Absolute, out var page)
            && string.Equals(page.Authority, new Uri($"{request.Scheme}://{request.Host}").Authority, StringComparison.OrdinalIgnoreCase)
            && AccessRules.LocalPath(page.AbsolutePath) is { } path
                ? (Path: path, page.Query)
                : (Path: "/", Query: "");
        var kept = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(from.Query)
            .Where(q => !Outcomes.Contains(q.Key) && !q.Key.EndsWith("error", StringComparison.OrdinalIgnoreCase));
        return from.Path + QueryString.Create(kept).Add(Query, "1");
    }
}
