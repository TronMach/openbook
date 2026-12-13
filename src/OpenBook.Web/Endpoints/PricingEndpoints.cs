using System.Globalization;
using OpenBook.Application.Pricing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Pricing;

namespace OpenBook.Web.Endpoints;

/// <summary>
/// Form posts from the pricing pages that are grids (a level's item prices, an item's quantity breaks), file uploads
/// or company settings. Each binds the whole form, so the antiforgery token is validated automatically.
/// </summary>
public static class PricingEndpoints
{
    public static IEndpointRouteBuilder MapPricingEndpoints(this IEndpointRouteBuilder app)
    {
        // Fields: p:{itemId} for each item; blank means the item keeps its own price.
        app.MapPost("/pricing/levels/{id:guid}/prices", async (Guid id, IFormCollection form, PricingService service, CancellationToken ct) =>
        {
            var prices = new List<(Guid, decimal)>();
            var shown = new List<Guid>();
            foreach (var (field, values) in form)
            {
                var text = values.ToString().Trim();
                if (!field.StartsWith("p:", StringComparison.Ordinal) || !Guid.TryParse(field[2..], out var itemId))
                    continue;
                shown.Add(itemId);
                if (text.Length == 0)
                    continue;
                if (!TryParse(text, out var price))
                    return Back($"/pricing/levels/{id}", $"'{text}' isn't a price.");
                prices.Add((itemId, price));
            }

            return await Run($"/pricing/levels/{id}", () => service.SetLevelPricesAsync(id, prices, shown, ct));
        }).RequireAuthorization();

        app.MapPost("/pricing/levels/{id:guid}/import", async (Guid id, IFormCollection form, PricingService service, CancellationToken ct) =>
        {
            var csv = form["csv"].ToString();
            if (form.Files.GetFile("file") is { Length: > 0 } file)
            {
                csv = await OpenBook.Application.Import.TextFiles.ReadAsync(file.OpenReadStream(), ct);
            }

            var result = await service.ImportLevelPricesAsync(id, csv, ct);
            return result.Errors.Count > 0
                ? Back($"/pricing/levels/{id}", string.Join(" ", result.Errors.Take(5)))
                : Results.Redirect($"/pricing/levels/{id}?imported={result.Imported}");
        }).RequireAuthorization();

        // "Add several" (L20 E8). Fields: item (each ticked item), kind (a PriceLevelLineKind), amount.
        app.MapPost("/pricing/levels/{id:guid}/add", async (Guid id, IFormCollection form, PricingService service, CancellationToken ct) =>
        {
            var items = form["item"].Select(v => Guid.TryParse(v, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).Distinct().ToList();
            if (items.Count == 0)
                return Back($"/pricing/levels/{id}", "Tick the items to add.");
            var kind = Enum.TryParse<PriceLevelLineKind>(form["kind"], out var k) && Enum.IsDefined(k) ? k : PriceLevelLineKind.Price;
            var text = form["amount"].ToString().Trim();
            if (text.Length == 0 || !TryParse(text.TrimEnd('%'), out var amount))
                return Back($"/pricing/levels/{id}", "Enter the price, or the percent or amount off, for the ticked items.");
            try
            {
                await service.PutLevelLinesAsync(id, items.Select(i => new PriceLevelLine(i, kind, amount)).ToList(), ct);
                return Results.Redirect($"/pricing/levels/{id}?added={items.Count}");
            }
            catch (DomainException ex)
            {
                return Back($"/pricing/levels/{id}", ex.Message);
            }
        }).RequireAuthorization();

        // "Customers on this list" (L20 E8). Fields: add (customers to put on it), remove (customers to take off).
        app.MapPost("/pricing/levels/{id:guid}/customers", async (Guid id, IFormCollection form, OpenBook.Application.Sales.CustomerService customers, CancellationToken ct) =>
        {
            static List<Guid> Ids(Microsoft.Extensions.Primitives.StringValues values) =>
                values.Select(v => Guid.TryParse(v, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).Distinct().ToList();
            try
            {
                var changed = await customers.SetPriceLevelAsync(id, Ids(form["add"]), Ids(form["remove"]), ct);
                return Results.Redirect($"/pricing/levels/{id}?customers={changed}");
            }
            catch (DomainException ex)
            {
                return Back($"/pricing/levels/{id}", ex.Message);
            }
        }).RequireAuthorization();

        // Fields: from{n}, kind{n}, value{n}; rows with no quantity are dropped.
        app.MapPost("/pricing/items/{id:guid}/breaks", async (Guid id, IFormCollection form, PricingService service, CancellationToken ct) =>
        {
            var breaks = new List<(decimal, QuantityBreakKind, decimal)>();
            for (var n = 0; n < 50; n++)
            {
                var from = form[$"from{n}"].ToString().Trim();
                var value = form[$"value{n}"].ToString().Trim();
                if (from.Length == 0 && value.Length == 0)
                    continue;
                if (!TryParse(from, out var quantity) || !TryParse(value, out var amount))
                    return Back($"/items/{id}", "Enter a starting quantity and a value for each quantity break.");
                var kind = Enum.TryParse<QuantityBreakKind>(form[$"kind{n}"], out var k) ? k : QuantityBreakKind.PercentOff;
                breaks.Add((quantity, kind, amount));
            }

            return await Run($"/items/{id}", () => service.SetQuantityBreaksAsync(id, breaks, ct));
        }).RequireAuthorization();

        // "Prices by level" on the item's page. Fields: l:{levelId} for each per item level shown: a price, "10% off" or
        // "2.50 off" as the level's own grid and spreadsheet take them; blank means the item keeps the price before it.
        app.MapPost("/pricing/items/{id:guid}/levels", async (Guid id, IFormCollection form, PricingService service, CancellationToken ct) =>
        {
            var lines = new Dictionary<Guid, (PriceLevelLineKind, decimal)?>();
            foreach (var (field, values) in form)
            {
                if (!field.StartsWith("l:", StringComparison.Ordinal) || !Guid.TryParse(field[2..], out var levelId))
                    continue;
                var text = values.ToString().Trim();
                if (text.Length == 0)
                    lines[levelId] = null;
                else if (PriceLevelLines.Parse(text) is { } line)
                    lines[levelId] = line;
                else
                    return LevelsBack(id, $"'{text}' isn't a price. Type a price such as 12.50, or \"10% off\" or \"2.50 off\".");
            }

            try
            {
                await service.SetItemLevelLinesAsync(id, lines, ct);
                return Results.Redirect($"/items/{id}?levels=saved#levels");
            }
            catch (DomainException ex)
            {
                return LevelsBack(id, ex.Message);
            }
        }).RequireAuthorization();

        app.MapPost("/pricing/rounding", async (IFormCollection form, PricingService service, CancellationToken ct) =>
        {
            if (!Enum.TryParse<PriceRounding>(form["rounding"], out var rounding))
                return Back("/pricing", "Choose how prices are rounded.");
            return await Run("/pricing", () => service.SetRoundingAsync(rounding, ct));
        }).RequireAuthorization();

        return app;
    }

    private static bool TryParse(string text, out decimal value) =>
        decimal.TryParse(text.Replace("$", "", StringComparison.Ordinal).Replace(",", "", StringComparison.Ordinal),
            NumberStyles.Number, CultureInfo.InvariantCulture, out value);

    private static async Task<IResult> Run(string back, Func<Task> action)
    {
        try
        {
            await action();
            return Results.Redirect($"{back}?saved=1");
        }
        catch (DomainException ex)
        {
            return Back(back, ex.Message);
        }
    }

    private static IResult LevelsBack(Guid itemId, string error) => Results.Redirect($"/items/{itemId}?levelError={Uri.EscapeDataString(error)}#levels");

    private static IResult Back(string path, string error) => Results.Redirect($"{path}?error={Uri.EscapeDataString(error)}");
}
