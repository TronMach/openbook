using System.Security.Claims;
using Microsoft.Net.Http.Headers;
using OpenBook.Application.Payroll;
using OpenBook.Domain.Common;

namespace OpenBook.Web.Endpoints;

/// <summary>An employee's own pay stubs and W-2s (2026-12-26), and turning that on. Whose they are comes from who is signed in, never from the address.</summary>
public static class OwnPayEndpoints
{
    public static IEndpointRouteBuilder MapOwnPayEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/my-pay/stubs/{id:guid}", (Guid id, HttpContext http, OwnPayService mine, CancellationToken ct) => Pdf(http, async user =>
        {
            var stub = await mine.StubAsync(user, id, ct);
            return (stub.FileName, stub.Pdf);
        })).RequireAuthorization();

        app.MapGet("/my-pay/w2/{year:int}", (int year, HttpContext http, OwnPayService mine, CancellationToken ct) =>
            Pdf(http, user => mine.W2Async(user, year, ct))).RequireAuthorization();

        // Field: on. An admin's choice: it opens pay to people's own sign-ins.
        app.MapPost("/settings/employee-pay", async (IFormCollection form, OwnPayService mine, CancellationToken ct) =>
        {
            try
            {
                await mine.SetOnAsync(form["on"] == "true", ct);
                return Results.Redirect("/payroll/settings?saved=1#own-pay");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"/payroll/settings?error={Uri.EscapeDataString(ex.Message)}#own-pay");
            }
        }).RequireAuthorization();

        // Field: show.
        app.MapPost("/payroll/years/{year:int}/show-w2s", async (int year, IFormCollection form, OwnPayService mine, CancellationToken ct) =>
        {
            try
            {
                await mine.ShowW2sAsync(year, form["show"] == "true", ct);
                return Results.Redirect($"/payroll/years/{year}?saved=1#copies");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"/payroll/years/{year}?error={Uri.EscapeDataString(ex.Message)}#copies");
            }
        }).RequireAuthorization();

        return app;
    }

    private static async Task<IResult> Pdf(HttpContext http, Func<Guid, Task<(string FileName, byte[] Content)>> make)
    {
        if (!Guid.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out var user))
            return Results.NotFound();
        try
        {
            var (name, content) = await make(user);
            http.Response.Headers.CacheControl = "no-store";
            http.Response.Headers.ContentDisposition = new ContentDispositionHeaderValue("inline") { FileNameStar = name }.ToString();
            return Results.File(content, "application/pdf");
        }
        catch (EntityNotFoundException)
        {
            return Results.NotFound();
        }
        catch (DomainException ex)
        {
            return Results.Redirect($"/my-pay?error={Uri.EscapeDataString(ex.Message)}");
        }
    }
}
