using System.Globalization;
using OpenBook.Application.Companies;
using OpenBook.Application.Inventory;
using OpenBook.Application.Ledger;
using OpenBook.Domain.Common;
using OpenBook.Domain.Inventory;
using OpenBook.Web.Security;

namespace OpenBook.Web.Endpoints;

/// <summary>
/// Receiving by scanning (L25 I2). Adding to a delivery is in the inventory area; finishing one is under <c>/purchases</c>,
/// whose orders it receives and makes. <c>entry</c> in a form is the scan's own id: the same form sent twice counts once.
/// </summary>
public static class ScanEndpoints
{
    public static IEndpointRouteBuilder MapScanEndpoints(this IEndpointRouteBuilder app)
    {
        // Fields: order, document (a packing slip) or vendor, and warehouse with a vendor.
        app.MapPost("/inventory/receive/start", async (IFormCollection form, ScanReceivingService scans, CancellationToken ct) =>
        {
            try
            {
                var session = await scans.StartAsync(new StartReceivingCommand(Id(form["order"]), Id(form["document"]), Id(form["vendor"]), Id(form["warehouse"])), ct);
                return Results.Redirect($"/inventory/receive/{session.Id}");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"/inventory/receive?error={Uri.EscapeDataString(ex.Message)}");
            }
        }).RequireAuthorization();

        // Fields: entry, code; item and unit once the product is chosen from several with the code; lot once it's asked for, or withoutLot.
        app.MapPost("/inventory/receive/{id:guid}/scan", async (Guid id, IFormCollection form, ScanReceivingService scans, CancellationToken ct) =>
        {
            var entry = Id(form["entry"]) ?? Guid.CreateVersion7();
            var code = form["code"].ToString().Trim();
            return await Back(id, async () =>
            {
                var several = await scans.AddAsync(id, Scanned(form, entry, code), ct);
                return several.Count > 0 ? $"several={Uri.EscapeDataString(code)}" : $"last={entry}";
            });
        }).RequireAuthorization();

        // Fields: entry, item, unit, was (the count the person saw) and quantity (what it should be).
        app.MapPost("/inventory/receive/{id:guid}/count", async (Guid id, IFormCollection form, ScanReceivingService scans, CancellationToken ct) =>
        {
            var entry = Id(form["entry"]) ?? Guid.CreateVersion7();
            return await Back(id, async () =>
            {
                if (Id(form["item"]) is not { } item || FormNumbers.Number(form["was"]) is not { } was || FormNumbers.Number(form["quantity"]) is not { } quantity)
                    throw new DomainException("scan.quantity_invalid", "Enter how many there are, or 0 for none.");
                await scans.ChangeCountAsync(id, entry, item, form["unit"].ToString() is { Length: > 0 } unit ? unit : null, was, quantity, form["lot"], ct);
                return $"last={entry}";
            });
        }).RequireAuthorization();

        app.MapPost("/inventory/receive/{id:guid}/unknown/remove", async (Guid id, IFormCollection form, ScanReceivingService scans, CancellationToken ct) =>
            await Back(id, async () =>
            {
                await scans.RemoveUnknownAsync(id, Id(form["entry"]) ?? Guid.CreateVersion7(), form["code"].ToString(), ct);
                return "";
            })).RequireAuthorization();

        app.MapPost("/inventory/receive/{id:guid}/ready", async (Guid id, IFormCollection _, ScanReceivingService scans, CancellationToken ct) =>
            await Back(id, async () => { await scans.MarkReadyAsync(id, ct); return ""; })).RequireAuthorization();

        app.MapPost("/inventory/receive/{id:guid}/go-on", async (Guid id, IFormCollection _, ScanReceivingService scans, CancellationToken ct) =>
            await Back(id, async () => { await scans.GoOnAsync(id, ct); return ""; })).RequireAuthorization();

        app.MapPost("/inventory/receive/{id:guid}/drop", async (Guid id, IFormCollection _, ScanReceivingService scans, CancellationToken ct) =>
            await Back(id, async () => { await scans.DropAsync(id, ct); return ""; })).RequireAuthorization();

        // Fields: date, seen, lots:{item} for what goes by lot or serial number, and for goods the order doesn't cover keep:{item} (yes or no) and cost:{item}.
        app.MapPost("/purchases/scanned/{id:guid}/finish", async (Guid id, IFormCollection form, HttpContext http, ScanReceivingService scans, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = form["ClosingPassword"].ToString() is { Length: > 0 } p ? p : null;
            try
            {
                var date = DateOnly.TryParseExact(form["date"], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d
                    : throw new DomainException("scan.date_required", "Enter the date the goods arrived.");
                // What something costs is only for people who may see costs to say.
                var hidden = AuthClaims.HidesCost(http.User);
                var extras = form.Keys.Where(k => k.StartsWith("keep:", StringComparison.Ordinal) || k.StartsWith("cost:", StringComparison.Ordinal))
                    .Select(k => Id(k[5..])).OfType<Guid>().Distinct()
                    .Select(item => new ExtraChoice(item, form[$"keep:{item}"].ToString() switch { "yes" => true, "no" => false, _ => null }, hidden ? null : FormNumbers.Number(form[$"cost:{item}"])))
                    .ToList();
                var lots = form.Keys.Where(k => k.StartsWith("lots:", StringComparison.Ordinal)).Select(k => (Item: Id(k[5..]), Lots: form[k].ToString()))
                    .Where(l => l.Item is not null).ToDictionary(l => l.Item!.Value, l => (string?)l.Lots);
                await scans.FinishAsync(id, new FinishReceivingCommand(date, int.TryParse(form["seen"], NumberStyles.None, CultureInfo.InvariantCulture, out var seen) ? seen : -1, extras, lots), ct);
                return Results.Redirect($"/purchases/scanned/{id}");
            }
            catch (DomainException ex)
            {
                var password = ClosedPeriod.NeedsPassword(ex) ? "&password=true" : "";
                return Results.Redirect($"/purchases/scanned/{id}?error={Uri.EscapeDataString(ex.Message)}{password}");
            }
        }).RequireAuthorization();

        MapStock(app);
        MapPicking(app);
        return app;
    }

    /// <summary>Counting, moving and taking out by scanning (L25 I4), all in the inventory area.</summary>
    private static void MapStock(IEndpointRouteBuilder app)
    {
        // The page for any session, whatever it's for (the audit log's links).
        app.MapGet("/inventory/scan-sessions/{id:guid}", async (Guid id, ScanSessions sessions, CancellationToken ct) =>
            Results.Redirect(await sessions.GetAsync(id, ct) is not { } session ? $"{Receiving}/{id}"
                : session.Purpose == ScanPurpose.Pick ? $"{Picking}/{id}" : ScanStockService.Handles(session.Purpose) ? $"{Stock}/{id}" : $"{Receiving}/{id}")).RequireAuthorization();

        // Fields: purpose (count, move or takeout), from (a warehouse or bin) and category.
        app.MapPost("/inventory/scanning/start", async (IFormCollection form, ScanStockService scans, CancellationToken ct) =>
        {
            try
            {
                var purpose = form["purpose"].ToString() switch { "count" => ScanPurpose.Count, "move" => ScanPurpose.Move, "takeout" => ScanPurpose.TakeOut, _ => ScanPurpose.Receive };
                var session = await scans.StartAsync(new StartStockScanCommand(purpose, Id(form["from"]), Category: form["category"]), ct);
                return Results.Redirect($"/inventory/scanning/{session.Id}");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"/inventory/scanning?error={Uri.EscapeDataString(ex.Message)}");
            }
        }).RequireAuthorization();

        // Fields: entry, code (a product's or a place's); item and unit once the product is chosen from several with the code.
        app.MapPost("/inventory/scanning/{id:guid}/scan", async (Guid id, IFormCollection form, ScanStockService scans, CancellationToken ct) =>
        {
            var entry = Id(form["entry"]) ?? Guid.CreateVersion7();
            var code = form["code"].ToString().Trim();
            return await Back(id, async () =>
            {
                var answer = await scans.AddAsync(id, Scanned(form, entry, code), ct);
                return answer.Several.Count > 0 ? $"several={Uri.EscapeDataString(code)}" : answer.Place is not null ? "place=true" : $"last={entry}";
            }, Stock);
        }).RequireAuthorization();

        // Fields: entry, item, was (the count the person saw) and quantity (what it should be), in single ones.
        app.MapPost("/inventory/scanning/{id:guid}/count", async (Guid id, IFormCollection form, ScanStockService scans, CancellationToken ct) =>
        {
            var entry = Id(form["entry"]) ?? Guid.CreateVersion7();
            return await Back(id, async () =>
            {
                if (Id(form["item"]) is not { } item || FormNumbers.Number(form["was"]) is not { } was || FormNumbers.Number(form["quantity"]) is not { } quantity)
                    throw new DomainException("scan.quantity_invalid", "Enter how many there are, or 0 for none.");
                await scans.ChangeCountAsync(id, entry, item, was, quantity, form["lot"], ct);
                return $"last={entry}";
            }, Stock);
        }).RequireAuthorization();

        app.MapPost("/inventory/scanning/{id:guid}/unknown/remove", async (Guid id, IFormCollection form, ScanStockService scans, CancellationToken ct) =>
            await Back(id, async () =>
            {
                await scans.RemoveUnknownAsync(id, Id(form["entry"]) ?? Guid.CreateVersion7(), form["code"].ToString(), ct);
                return "";
            }, Stock)).RequireAuthorization();

        // Fields: from and to (a warehouse or bin; blank leaves it as it is).
        app.MapPost("/inventory/scanning/{id:guid}/places", async (Guid id, IFormCollection form, ScanStockService scans, CancellationToken ct) =>
            await Back(id, async () => { await scans.SetPlacesAsync(id, Id(form["from"]), Id(form["to"]), ct); return ""; }, Stock)).RequireAuthorization();

        app.MapPost("/inventory/scanning/{id:guid}/drop", async (Guid id, IFormCollection _, ScanStockService scans, CancellationToken ct) =>
            await Back(id, async () => { await scans.DropAsync(id, ct); return ""; }, Stock)).RequireAuthorization();

        // Fields: date, seen, accountId, reason, and for a count none (repeated, "item:held:lot") for products to set to zero.
        app.MapPost("/inventory/scanning/{id:guid}/finish", async (Guid id, IFormCollection form, ScanStockService scans, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = form["ClosingPassword"].ToString() is { Length: > 0 } p ? p : null;
            try
            {
                var date = DateOnly.TryParseExact(form["date"], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d
                    : throw new DomainException("scan.date_required", "Enter the date.");
                var none = new List<NoneLeft>();
                foreach (var value in form["none"])
                {
                    if (value?.Split(':', 3) is [var item, var held, .. var lot] && Id(item) is { } itemId && decimal.TryParse(held, NumberStyles.Number, CultureInfo.InvariantCulture, out var quantity))
                        none.Add(new NoneLeft(itemId, quantity, lot is [{ Length: > 0 } number] ? number : null));
                }

                await scans.FinishAsync(id, new FinishStockScanCommand(date, int.TryParse(form["seen"], NumberStyles.None, CultureInfo.InvariantCulture, out var seen) ? seen : -1,
                    Id(form["accountId"]), form["reason"], none), ct);
                return Results.Redirect($"/inventory/scanning/{id}");
            }
            catch (DomainException ex)
            {
                var password = ClosedPeriod.NeedsPassword(ex) ? "&password=true" : "";
                return Results.Redirect($"/inventory/scanning/{id}/check?error={Uri.EscapeDataString(ex.Message)}{password}");
            }
        }).RequireAuthorization();

        // A sheet with a label for every warehouse and bin in use, or one warehouse's.
        app.MapGet("/inventory/warehouses/labels", async (Guid? warehouseId, HttpContext http, ScanStockService scans, LabelService labels, WarehouseService warehouses, CancellationToken ct) =>
        {
            var key = warehouseId is { } w ? await warehouses.CheckAsync(w, ct) : null;
            var places = (await scans.PlacesAsync(ct)).Where(p => warehouseId is null || p.Place.WarehouseId == key).ToList();
            http.Response.Headers.ContentDisposition = new Microsoft.Net.Http.Headers.ContentDispositionHeaderValue("inline") { FileNameStar = "Place labels.pdf" }.ToString();
            return Results.File(labels.RenderPlaces(places), "application/pdf");
        }).RequireAuthorization();
    }

    /// <summary>
    /// Picking a sales order by scanning (L25 I5), in the inventory area; its invoice is made on the order's own page, with
    /// the pick's id in the form (<c>/sales/orders/{id}/invoice</c>).
    /// </summary>
    private static void MapPicking(IEndpointRouteBuilder app)
    {
        // Field: order.
        app.MapPost("/inventory/picking/start", async (IFormCollection form, ScanPickService picks, CancellationToken ct) =>
        {
            try
            {
                var order = Id(form["order"]) ?? throw new DomainException("scan.order_required", "Choose the sales order to pick.");
                return Results.Redirect($"{Picking}/{(await picks.StartAsync(order, ct)).Id}");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"{Picking}?error={Uri.EscapeDataString(ex.Message)}");
            }
        }).RequireAuthorization();

        // Fields: entry, code; item and unit once the product is chosen from several with the code.
        app.MapPost("/inventory/picking/{id:guid}/scan", async (Guid id, IFormCollection form, ScanPickService picks, CancellationToken ct) =>
        {
            var entry = Id(form["entry"]) ?? Guid.CreateVersion7();
            var code = form["code"].ToString().Trim();
            return await Back(id, async () =>
            {
                var several = await picks.AddAsync(id, Scanned(form, entry, code), ct);
                return several.Count > 0 ? $"several={Uri.EscapeDataString(code)}" : $"last={entry}";
            }, Picking);
        }).RequireAuthorization();

        // Fields: entry, item, was (the count the person saw) and quantity (what it should be), in single ones.
        app.MapPost("/inventory/picking/{id:guid}/count", async (Guid id, IFormCollection form, ScanPickService picks, CancellationToken ct) =>
        {
            var entry = Id(form["entry"]) ?? Guid.CreateVersion7();
            return await Back(id, async () =>
            {
                if (Id(form["item"]) is not { } item || FormNumbers.Number(form["was"]) is not { } was || FormNumbers.Number(form["quantity"]) is not { } quantity)
                    throw new DomainException("scan.quantity_invalid", "Enter how many there are, or 0 for none.");
                await picks.ChangeCountAsync(id, entry, item, was, quantity, form["lot"], ct);
                return $"last={entry}";
            }, Picking);
        }).RequireAuthorization();

        app.MapPost("/inventory/picking/{id:guid}/ready", async (Guid id, IFormCollection _, ScanPickService picks, CancellationToken ct) =>
            await Back(id, async () => { await picks.MarkReadyAsync(id, ct); return ""; }, Picking)).RequireAuthorization();

        app.MapPost("/inventory/picking/{id:guid}/go-on", async (Guid id, IFormCollection _, ScanPickService picks, CancellationToken ct) =>
            await Back(id, async () => { await picks.GoOnAsync(id, ct); return ""; }, Picking)).RequireAuthorization();

        app.MapPost("/inventory/picking/{id:guid}/drop", async (Guid id, IFormCollection _, ScanPickService picks, CancellationToken ct) =>
            await Back(id, async () => { await picks.DropAsync(id, ct); return ""; }, Picking)).RequireAuthorization();
    }

    private static AddScanCommand Scanned(IFormCollection form, Guid entry, string code) =>
        new(entry, code, 1m, Id(form["item"]), Text(form["unit"]), Text(form["lot"]), form["withoutLot"] == "true");

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private const string Picking = "/inventory/picking";
    private const string Receiving = "/inventory/receive";
    private const string Stock = "/inventory/scanning";

    private static async Task<IResult> Back(Guid id, Func<Task<string>> change, string pages = Receiving)
    {
        try
        {
            return Results.Redirect($"{pages}/{id}?{await change()}".TrimEnd('?'));
        }
        catch (ScanLotNeededException ex)
        {
            return Results.Redirect($"{pages}/{id}?lotfor={Uri.EscapeDataString(ex.Scanned)}&lotitem={ex.Match.Item.Id}&lotunit={Uri.EscapeDataString(ex.Match.Unit ?? "")}");
        }
        catch (DomainException ex)
        {
            return Results.Redirect($"{pages}/{id}?error={Uri.EscapeDataString(ex.Message)}");
        }
    }

    private static Guid? Id(string? value) => Guid.TryParse(value, out var id) && id != Guid.Empty ? id : null;
}
