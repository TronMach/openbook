using OpenBook.Web.Components.GoToAnything;

namespace OpenBook.Web.Endpoints;

/// <summary>
/// The Go to anything box's matches as it's typed in (<c>goto.js</c>): what <see cref="GoToFinder"/> finds for the
/// signed-in person, only what they can open. Without script the box is the <c>/go</c> page, which shows the same.
/// </summary>
public static class GoToEndpoints
{
    public static IEndpointRouteBuilder MapGoToEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/go/find", async (string? q, HttpContext http, GoToFinder finder) =>
        {
            var found = await finder.FindAsync(http.User, q, ct: http.RequestAborted);
            // Each answer is the person's own and changes with the books: never kept by a browser or a proxy.
            http.Response.Headers.CacheControl = "no-store";
            return Results.Json(new
            {
                query = found.Query,
                places = found.Places.Select(p => new { href = p.Href, label = p.Label, where = p.Where }),
                records = found.Records.Select(r => new { href = r.Href, label = r.Label, where = r.Where }),
                more = found.MoreRecords,
                nothingMatched = found.NothingMatched,
            });
        }).RequireAuthorization();
        return app;
    }
}
