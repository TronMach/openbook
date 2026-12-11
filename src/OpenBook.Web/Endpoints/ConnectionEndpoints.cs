using OpenBook.Application.Forms;
using OpenBook.Web.Hosting;
using OpenBook.Web.Security;

namespace OpenBook.Web.Endpoints;

/// <summary>The connection check on Settings → System and the <c>/reach</c> it opens (<see cref="ConnectionCheck"/>).</summary>
public static class ConnectionEndpoints
{
    public static IEndpointRouteBuilder MapConnectionEndpoints(this IEndpointRouteBuilder app)
    {
        // Anyone may ask; it says only which copy of OpenBook answered and on which port.
        app.MapGet(PublicPort.ReachPath, (HttpContext http, ConnectionCheck check, IConfiguration configuration, Installation install) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Json(check.AnswerFor(http, install.IsDesktop ? null : PublicPort.Read(configuration)));
        }).AllowAnonymous();

        app.MapPost("/settings/system/connection-check", async (IFormCollection _, ConnectionCheck check, EmailService email, CancellationToken ct) =>
        {
            await check.RunAsync(await email.LinkBaseAsync(ct), ct);
            return Results.Redirect("/settings/system#connection");
        }).RequireAuthorization();
        return app;
    }
}
