using OpenBook.Application.SalesTax;
using OpenBook.Domain.Common;

namespace OpenBook.Web.Endpoints;

/// <summary>Sales tax by address: a state's rate files brought in, and tax codes made from them.</summary>
public static class TaxAreaEndpoints
{
    private const string Page = "/sales-tax/by-address";

    public static IEndpointRouteBuilder MapTaxAreaEndpoints(this IEndpointRouteBuilder app)
    {
        // Fields: rates, boundaries (files: CSV, or the zip they come in).
        app.MapPost("/sales-tax/by-address/files", async (IFormCollection form, TaxAreaService areas, CancellationToken ct) => await Back(async () =>
        {
            if (form.Files["rates"] is not { Length: > 0 } rates || form.Files["boundaries"] is not { Length: > 0 } boundaries)
                throw new DomainException("tax_areas.files_required", "Choose the state's rate file and its boundary file.");
            if (rates.Length > TaxAreaService.MaxFileBytes || boundaries.Length > TaxAreaService.MaxFileBytes)
                throw new DomainException("tax_areas.too_big", "Each file can be up to 200 MB. Send the zip as it was downloaded.");
            using var rateFile = rates.OpenReadStream();
            using var boundaryFile = boundaries.OpenReadStream();
            var result = await areas.ImportAsync(rateFile, rates.FileName, boundaryFile, boundaries.FileName, ct);
            var query = $"state={result.State}&zips={result.Zips}&ranges={result.Plus4Ranges}";
            if (result.Changed.Count > 0)
                query += $"&changed={Uri.EscapeDataString(Some(result.Changed))}";
            if (result.Gone.Count > 0)
                query += $"&gone={Uri.EscapeDataString(Some(result.Gone))}";
            return query;
        })).RequireAuthorization().WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(TaxAreaService.MaxFileBytes * 2 + 1024 * 1024));

        // Field: state.
        app.MapPost("/sales-tax/by-address/remove", async (IFormCollection form, TaxAreaService areas, CancellationToken ct) => await Back(async () =>
        {
            await areas.RemoveAsync(form["state"].ToString(), ct);
            return "removed=true";
        })).RequireAuthorization();

        // Fields: zip, city (optional, for the code's name).
        app.MapPost("/sales-tax/by-address/code", async (IFormCollection form, TaxAreaService areas, CancellationToken ct) => await Back(async () =>
        {
            var match = await areas.FindZipAsync(form["zip"].ToString(), ct) ?? throw new DomainException("tax_areas.zip_unknown", "None of the states' files here have that ZIP code.");
            var code = await areas.CodeForAsync(match, form["city"].ToString(), ct);
            return $"code={Uri.EscapeDataString(code.Name)}";
        })).RequireAuthorization();

        // Field: customer (one per customer ticked).
        app.MapPost("/sales-tax/by-address/customers", async (IFormCollection form, TaxAreaService areas, CancellationToken ct) => await Back(async () =>
        {
            var ids = form["customer"].Select(v => Guid.TryParse(v, out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty).ToList();
            return $"updated={await areas.ApplyAsync(ids, ct)}";
        })).RequireAuthorization();

        return app;
    }

    /// <summary>The first few, since they go in the address.</summary>
    private static string Some(IReadOnlyList<string> items) => string.Join("; ", items.Take(8)) + (items.Count > 8 ? $"; and {items.Count - 8} more" : "");

    private static async Task<IResult> Back(Func<Task<string>> work)
    {
        try
        {
            return Results.Redirect($"{Page}?{await work()}");
        }
        catch (DomainException ex)
        {
            return Results.Redirect($"{Page}?error={Uri.EscapeDataString(ex.Message)}");
        }
    }
}
