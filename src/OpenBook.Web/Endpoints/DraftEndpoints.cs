using OpenBook.Application.Drafts;
using OpenBook.Domain.Common;
using OpenBook.Web.Security;

namespace OpenBook.Web.Endpoints;

/// <summary>Saved drafts (L20 E6): discarding, bringing back, giving one away and clearing the discarded ones (antiforgery-checked, form-bound).</summary>
public static class DraftEndpoints
{
    public static IEndpointRouteBuilder MapDraftEndpoints(this IEndpointRouteBuilder app)
    {
        // Fields: id, back. Your own draft, or anyone's for an admin.
        app.MapPost("/drafts/discard", (HttpContext http, IFormCollection form, DraftService drafts, CancellationToken ct) =>
            RunAsync(http, form, (id, seesAll) => drafts.DiscardAsync(id, seesAll, ct))).RequireAuthorization();

        app.MapPost("/drafts/restore", (HttpContext http, IFormCollection form, DraftService drafts, CancellationToken ct) =>
            RunAsync(http, form, (id, seesAll) => drafts.BringBackAsync(id, seesAll, ct))).RequireAuthorization();

        // Fields: id, to (a username), back. Admins only (AccessRules).
        app.MapPost("/drafts/give", (HttpContext http, IFormCollection form, DraftService drafts, CancellationToken ct) =>
            RunAsync(http, form, (id, seesAll) => drafts.GiveAsync(id, form["to"].ToString(), seesAll, ct))).RequireAuthorization();

        // Fields: everyone ("true" on Everyone's drafts), back. Admins only (AccessRules): discarded drafts go for good.
        app.MapPost("/drafts/clear-discarded", async (HttpContext http, IFormCollection form, DraftService drafts, CancellationToken ct) =>
        {
            var back = AccessRules.LocalPath(form["back"]) is { } path && path.StartsWith('/') ? path : "/drafts";
            try
            {
                await drafts.ClearDiscardedAsync(http.User.CanReach("/drafts/everyone"), form["everyone"] == "true", ct);
                return Results.Redirect(back);
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"{back}{(back.Contains('?') ? '&' : '?')}error={Uri.EscapeDataString(ex.Message)}");
            }
        }).RequireAuthorization();

        return app;
    }

    private static async Task<IResult> RunAsync(HttpContext http, IFormCollection form, Func<Guid, bool, Task> work)
    {
        var back = AccessRules.LocalPath(form["back"]) is { } path && path.StartsWith('/') ? path : "/drafts";
        if (!Guid.TryParse(form["id"], out var id))
            return Results.BadRequest();
        try
        {
            await work(id, http.User.CanReach("/drafts/everyone"));
            return Results.Redirect(back);
        }
        catch (DomainException ex)
        {
            return Results.Redirect($"{back}{(back.Contains('?') ? '&' : '?')}error={Uri.EscapeDataString(ex.Message)}");
        }
    }
}
