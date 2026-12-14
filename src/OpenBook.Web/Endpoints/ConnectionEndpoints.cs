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

        app.MapPost("/settings/system/connection-check", async (IFormCollection form, ConnectionCheck check, EmailService email, CancellationToken ct) =>
        {
            await check.RunAsync(await email.LinkBaseAsync(ct), ct);
            // Reach from outside has the button too, and goes back there.
            return Results.Redirect(form["back"] == "outside" ? "/settings/system/outside#check" : "/settings/system#connection");
        }).RequireAuthorization();

        // Reach from outside (L23): the customers' address the setup helper published, put into customers' links. The
        // address comes from the helper's file on the server, not from the form.
        app.MapPost("/settings/system/outside/link-address", async (IFormCollection _, Installation install, EmailService email, CancellationToken ct) =>
        {
            if (Hosting.Outside.OutsideState.Read(install)?.Customers is not { } customers)
                return Results.Redirect("/settings/system/outside?linked=none#links");
            await email.SetLinkAddressAsync(customers, ct);
            return Results.Redirect("/settings/system/outside?linked=1#links");
        }).RequireAuthorization();
        return app;
    }
}
