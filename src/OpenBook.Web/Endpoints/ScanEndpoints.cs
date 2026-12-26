using System.Globalization;
using OpenBook.Application.Companies;
using OpenBook.Application.Inventory;
using OpenBook.Application.Ledger;
using OpenBook.Domain.Common;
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

        // Fields: entry, code; item and unit once the product is chosen from several with the code.
        app.MapPost("/inventory/receive/{id:guid}/scan", async (Guid id, IFormCollection form, ScanReceivingService scans, CancellationToken ct) =>
        {
            var entry = Id(form["entry"]) ?? Guid.CreateVersion7();
            var code = form["code"].ToString().Trim();
            return await Back(id, async () =>
            {
                var several = await scans.AddAsync(id, new AddScanCommand(entry, code, 1m, Id(form["item"]), form["unit"].ToString() is { Length: > 0 } unit ? unit : null), ct);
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
                await scans.ChangeCountAsync(id, entry, item, form["unit"].ToString() is { Length: > 0 } unit ? unit : null, was, quantity, ct);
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

        // Fields: date, seen, and for goods the order doesn't cover keep:{item} (yes or no) and cost:{item}.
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
                await scans.FinishAsync(id, new FinishReceivingCommand(date, int.TryParse(form["seen"], NumberStyles.None, CultureInfo.InvariantCulture, out var seen) ? seen : -1, extras), ct);
                return Results.Redirect($"/purchases/scanned/{id}");
            }
            catch (DomainException ex)
            {
                var password = ClosedPeriod.NeedsPassword(ex) ? "&password=true" : "";
                return Results.Redirect($"/purchases/scanned/{id}?error={Uri.EscapeDataString(ex.Message)}{password}");
            }
        }).RequireAuthorization();

        return app;
    }

    private static async Task<IResult> Back(Guid id, Func<Task<string>> change)
    {
        try
        {
            return Results.Redirect($"/inventory/receive/{id}?{await change()}".TrimEnd('?'));
        }
        catch (DomainException ex)
        {
            return Results.Redirect($"/inventory/receive/{id}?error={Uri.EscapeDataString(ex.Message)}");
        }
    }

    private static Guid? Id(string? value) => Guid.TryParse(value, out var id) && id != Guid.Empty ? id : null;
}
