using OpenBook.Application.Sales;
using OpenBook.Domain.Common;
using OpenBook.Web.Security;

namespace OpenBook.Web.Endpoints;

/// <summary>
/// Form posts from the sales territory pages and the customer page's territory card (L22 S7). Each binds the whole form,
/// so the antiforgery check runs; who may post is <c>AccessRules</c> (<c>/sales/territories</c>: accountant in sales).
/// </summary>
public static class TerritoryEndpoints
{
    public static IEndpointRouteBuilder MapTerritoryEndpoints(this IEndpointRouteBuilder app)
    {
        // Fields: name.
        app.MapPost("/sales/territories", async (IFormCollection form, TerritoryService territories, CancellationToken ct) =>
        {
            try
            {
                var territory = await territories.CreateAsync(form["name"].ToString(), ct);
                return Results.Redirect($"/sales/territories/{territory.Id}?saved=1");
            }
            catch (DomainException ex)
            {
                return Back("/sales/territories", ex.Message, "#add");
            }
        }).RequireAuthorization();

        // Fields: name, active ("true" when ticked).
        app.MapPost("/sales/territories/{id:guid}", async (Guid id, IFormCollection form, TerritoryService territories, CancellationToken ct) =>
        {
            try
            {
                await territories.UpdateAsync(id, form["name"].ToString(), form["active"] == "true", ct);
                return Results.Redirect($"/sales/territories/{id}?saved=1");
            }
            catch (DomainException ex)
            {
                return Back($"/sales/territories/{id}", ex.Message);
            }
        }).RequireAuthorization();

        // "Customers in this territory". Fields: add (customers to put in it), remove (customers to take out).
        app.MapPost("/sales/territories/{id:guid}/customers", async (Guid id, IFormCollection form, TerritoryService territories, CancellationToken ct) =>
        {
            try
            {
                var changed = await territories.SetCustomersAsync(id, Ids(form["add"]), Ids(form["remove"]), ct);
                return Results.Redirect($"/sales/territories/{id}?customers={changed}#customers");
            }
            catch (DomainException ex)
            {
                return Back($"/sales/territories/{id}", ex.Message, "#customers");
            }
        }).RequireAuthorization();

        // The customer page's card. Fields: customerId, territoryId (blank for none, or the parent's), back.
        app.MapPost("/sales/territories/customer", async (IFormCollection form, TerritoryService territories, CancellationToken ct) =>
        {
            var customerId = Guid.TryParse(form["customerId"], out var c) ? c : Guid.Empty;
            var back = AccessRules.LocalPath(form["back"]) ?? $"/customers/{customerId}";
            try
            {
                await territories.SetCustomerTerritoryAsync(customerId, Guid.TryParse(form["territoryId"], out var t) ? t : null, ct);
                return Results.Redirect($"{back}#territory");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"{back}{(back.Contains('?', StringComparison.Ordinal) ? '&' : '?')}territoryError={Uri.EscapeDataString(ex.Message)}#territory");
            }
        }).RequireAuthorization();

        return app;
    }

    internal static List<Guid> Ids(Microsoft.Extensions.Primitives.StringValues values) =>
        values.Select(v => Guid.TryParse(v, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).Distinct().ToList();

    private static IResult Back(string path, string error, string fragment = "") =>
        Results.Redirect($"{path}{(path.Contains('?', StringComparison.Ordinal) ? '&' : '?')}error={Uri.EscapeDataString(error)}{fragment}");
}
