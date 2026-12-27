using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using OpenBook.Application.Inventory;
using OpenBook.Application.Sales;
using OpenBook.Application;
using OpenBook.Domain.Common;
using OpenBook.Domain.Inventory;
using OpenBook.Domain.Sales;

namespace OpenBook.Api;

public sealed record WarehouseRequest(string Name, string? Address = null, bool Active = true);

public sealed record BinRequest(string Name);

public sealed record LotExpiryRequest(DateOnly? ExpiresOn);

public sealed record FinishPendingBuildRequest(DateOnly Date, string? Lots = null);

public sealed record LabelRequestItem(Guid ItemId, int Copies);

public sealed record LabelsRequest(IReadOnlyList<LabelRequestItem> Items, bool ShowPrice = true);

/// <param name="Value">Null, as is <paramref name="AverageCost"/>, for someone whose permission set hides cost (L22 S5).</param>
public sealed record StockLevelResponse(Guid ItemId, string Name, decimal Quantity, decimal? Value, decimal? AverageCost, decimal? ReorderPoint, bool NeedsReorder)
{
    public static StockLevelResponse From(StockLevel s, System.Security.Claims.ClaimsPrincipal user) => OpenBook.Application.Companies.AuthClaims.HidesCost(user)
        ? new(s.Item.Id, s.Item.Name, s.Quantity, null, null, s.Item.ReorderPoint, s.NeedsReorder)
        : new(s.Item.Id, s.Item.Name, s.Quantity, s.Value, s.AverageCost, s.Item.ReorderPoint, s.NeedsReorder);
}

public sealed record InventoryAdjustmentResponse(
    Guid Id, DateOnly Date, string? Reference, Guid AdjustmentAccountId, string? Memo, DocumentStatus Status, Guid JournalEntryId,
    decimal ValueChange, IReadOnlyList<InventoryAdjustmentLine> Lines)
{
    public static InventoryAdjustmentResponse From(InventoryAdjustment a) =>
        new(a.Id, a.Date, a.Reference, a.AdjustmentAccountId, a.Memo, a.Status, a.JournalEntryId, a.ValueChange, a.Lines);
}

public sealed record VoidInventoryAdjustmentRequest(string Reason);

/// <param name="Now">What the phone's clock says as it sends them.</param>
public sealed record OfflineScansRequest(Guid? DeviceId, DateTimeOffset Now, IReadOnlyList<OfflineScan>? Scans);

internal static class InventoryApi
{
    public static void MapInventoryApi(this RouteGroupBuilder api)
    {
        var inventory = api.MapGroup("/inventory");
        MapOfflineScanning(inventory);

        inventory.MapGet("/stock", async (DateOnly? asOf, InventoryService s, System.Security.Claims.ClaimsPrincipal user, CancellationToken ct) =>
            (await s.StockAsync(asOf, ct)).Select(l => StockLevelResponse.From(l, user)));

        inventory.MapGet("/items/{id:guid}/movements", async (Guid id, InventoryService s, CancellationToken ct) => await s.MovementsAsync(id, ct));

        inventory.MapGet("/items/{id:guid}/layers", async (Guid id, DateOnly? asOf, InventoryService s, CancellationToken ct) => await s.LayersAsync(id, asOf, ct));

        inventory.MapGet("/adjustments", async (InventoryAdjustmentService s, CancellationToken ct) =>
            (await s.ListAsync(ct)).Select(InventoryAdjustmentResponse.From));

        inventory.MapGet("/adjustments/{id:guid}", async (Guid id, InventoryAdjustmentService s, CancellationToken ct) =>
            await s.GetAsync(id, ct) is { } a ? Results.Ok(InventoryAdjustmentResponse.From(a)) : Results.NotFound());

        inventory.MapPost("/adjustments", async (CreateInventoryAdjustmentCommand c, InventoryAdjustmentService s, CancellationToken ct) =>
        {
            var adjustment = await s.CreateAsync(c, ct);
            return Results.Created($"/api/inventory/adjustments/{adjustment.Id}", InventoryAdjustmentResponse.From(adjustment));
        });

        // A physical count: one adjustment for the differences, or 204 when everything matched.
        inventory.MapPost("/count", async (InventoryCountCommand c, InventoryAdjustmentService s, CancellationToken ct) =>
            await s.CountAsync(c, ct) is { } adjustment
                ? Results.Created($"/api/inventory/adjustments/{adjustment.Id}", InventoryAdjustmentResponse.From(adjustment))
                : Results.NoContent());
        // Every item as one CSV (details, pricing, stock on hand in a warehouse, custom fields), and the same file back:
        // the body is the CSV; dryRun=true previews; changed quantities become one adjustment dated `date`.
        inventory.MapGet("/items/file", async (Guid? warehouseId, ItemFileService s, CancellationToken ct) =>
            Results.File(ItemFiles.Bytes(await s.ExportAsync(warehouseId, ct)), "text/csv", "items.csv"));
        // addField (repeatable) makes an item custom field for a column nothing takes (accountants, as in Settings); addVendors
        // makes the preferred vendors that aren't in OpenBook yet.
        inventory.MapPost("/items/file", async (HttpRequest request, bool? dryRun, DateOnly? date, Guid? warehouseId, Guid? adjustmentAccountId,
            // Said outright: on a POST, a bare list would be read from a JSON body, and the CSV refused.
            [Microsoft.AspNetCore.Mvc.FromQuery] string[]? addField, bool? addVendors, ItemFileService s, System.Security.Claims.ClaimsPrincipal user, CancellationToken ct) =>
        {
            if (request.ContentLength > ItemFiles.MaxBytes)
                throw new DomainException("import.too_large", "Files can be at most 5 MB. Split it into smaller files.");
            if (addField is { Length: > 0 } && !ItemFiles.MayAddFields(user))
                throw new DomainException("import.fields_not_allowed", "Making custom fields needs accountant access to imports and data.");
            if (addVendors == true && !ItemFiles.MayAddVendors(user))
                throw new DomainException("import.vendors_not_allowed", "Adding vendors needs access to enter purchases.");
            var csv = await OpenBook.Application.Import.TextFiles.ReadAsync(request.Body, ct);
            var options = new ItemFileOptions(date ?? CompanyTime.Today, warehouseId, adjustmentAccountId)
            {
                NewFields = addField ?? [],
                AddMissingVendors = addVendors == true,
            };
            return dryRun == true ? await s.PreviewAsync(csv, options, ct: ct) : await s.ImportAsync(csv, options, ct);
        }).Accepts<string>("text/csv");

        inventory.MapPost("/adjustments/{id:guid}/void", async (Guid id, VoidInventoryAdjustmentRequest r, InventoryAdjustmentService s, CancellationToken ct) =>
            InventoryAdjustmentResponse.From(await s.VoidAsync(id, r.Reason, ct)));

        inventory.MapPost("/items/{id:guid}/variants", async (Guid id, IReadOnlyList<VariantOption> options, ItemService s, System.Security.Claims.ClaimsPrincipal user, CancellationToken ct) =>
            (await s.CreateVariantsAsync(id, options ?? [], ct)).Select(i => ItemResponse.From(i, user)).ToList());

        inventory.MapPut("/items/{id:guid}/components", async (Guid id, IReadOnlyList<ItemComponent> components, ItemService s, System.Security.Claims.ClaimsPrincipal user, CancellationToken ct) =>
            ItemResponse.From(await s.SetComponentsAsync(id, (components ?? []).Select(c => (c.ComponentItemId, c.Quantity)).ToList(), ct), user));

        inventory.MapGet("/builds", async (AssemblyBuildService s, CancellationToken ct) => await s.ListAsync(ct));
        inventory.MapGet("/builds/preview", async (Guid itemId, decimal quantity, DateOnly date, Guid? warehouseId, AssemblyBuildService s, CancellationToken ct) =>
        {
            var p = await s.PreviewAsync(itemId, quantity, date, warehouseId, ct);
            return new { p.Quantity, p.MaxBuildable, Requirements = p.Requirements.Select(r => new { ItemId = r.Component.Id, r.Component.Name, r.PerUnit, r.Needed, r.OnHand, r.IsShort }) };
        });
        inventory.MapGet("/builds/{id:guid}", async (Guid id, AssemblyBuildService s, CancellationToken ct) =>
            await s.GetAsync(id, ct) is { } b ? Results.Ok(b) : Results.NotFound());
        inventory.MapPost("/builds", async (BuildAssemblyCommand c, AssemblyBuildService s, CancellationToken ct) =>
        {
            var build = await s.CreateAsync(c, ct);
            return Results.Created($"/api/inventory/builds/{build.Id}", build);
        });
        inventory.MapGet("/builds/pending", async (AssemblyBuildService s, CancellationToken ct) =>
            (await s.ListPendingAsync(CompanyTime.Today, ct)).Select(p => new
            {
                p.Pending,
                AssemblyName = p.Assembly.Name,
                Ready = p.Preview is { } preview && !preview.Requirements.Any(r => r.Stops),
            }));
        inventory.MapPost("/builds/pending", async (BuildAssemblyCommand c, AssemblyBuildService s, CancellationToken ct) => await s.SavePendingAsync(c, ct));
        inventory.MapPost("/builds/partial", async (BuildAssemblyCommand c, AssemblyBuildService s, CancellationToken ct) =>
        {
            var (build, pending) = await s.BuildWhatYouCanAsync(c, ct);
            return new { Build = build, Pending = pending };
        });
        inventory.MapPost("/builds/pending/{id:guid}/build", async (Guid id, FinishPendingBuildRequest r, AssemblyBuildService s, CancellationToken ct) =>
            await s.FinishPendingAsync(id, r.Date, r.Lots, ct));
        inventory.MapPost("/builds/pending/{id:guid}/cancel", async (Guid id, AssemblyBuildService s, CancellationToken ct) => await s.CancelPendingAsync(id, ct));
        inventory.MapPost("/builds/{id:guid}/void", async (Guid id, VoidInventoryAdjustmentRequest r, AssemblyBuildService s, CancellationToken ct) =>
            await s.VoidAsync(id, r.Reason, ct));

        inventory.MapGet("/warehouses", async (WarehouseService s, CancellationToken ct) => await s.ListAsync(includeInactive: true, ct: ct));
        inventory.MapPost("/warehouses", async (WarehouseRequest r, WarehouseService s, CancellationToken ct) =>
        {
            var warehouse = await s.CreateAsync(r.Name, r.Address, ct);
            return Results.Created($"/api/inventory/warehouses/{warehouse.Id}", warehouse);
        });
        inventory.MapPut("/warehouses/{id:guid}", async (Guid id, WarehouseRequest r, WarehouseService s, CancellationToken ct) =>
            await s.UpdateAsync(id, r.Name, r.Address, r.Active, ct));
        inventory.MapGet("/bins", async (Guid? warehouseId, WarehouseService s, CancellationToken ct) => await s.BinsAsync(warehouseId, includeInactive: true, ct));
        inventory.MapPost("/warehouses/{id:guid}/bins", async (Guid id, BinRequest r, WarehouseService s, CancellationToken ct) => await s.AddBinAsync(id, r.Name, ct));
        inventory.MapPut("/bins/{id:guid}/active", async (Guid id, SetActiveRequest r, WarehouseService s, CancellationToken ct) => await s.SetBinActiveAsync(id, r.Active, ct));

        inventory.MapGet("/stock/places", async (Guid? itemId, DateOnly? asOf, InventoryService s, CancellationToken ct) =>
            (await s.StockByPlaceAsync(itemId, asOf, ct)).Select(x => new { ItemId = x.Item.Id, x.Item.Name, x.Place.WarehouseId, x.Place.BinId, x.Lot, x.Quantity, x.Value, x.Received }));
        inventory.MapGet("/lots/{lot}", async (string lot, InventoryService s, CancellationToken ct) => await s.LotHistoryAsync(lot, ct));
        inventory.MapGet("/items/barcode/{code}", async (string code, ItemService s, System.Security.Claims.ClaimsPrincipal user, CancellationToken ct) =>
            await s.FindByBarcodeAsync(code, ct) is { } item ? Results.Ok(ItemResponse.From(item, user)) : Results.NotFound());
        // What a scan is (L25): the unit the code is printed on too. In the query, since a code may hold a slash. Several when
        // items share a retail code written differently; an empty list when no item has it.
        inventory.MapGet("/scan", async (string code, ItemService s, System.Security.Claims.ClaimsPrincipal user, CancellationToken ct) =>
            (await s.FindCodeAsync(code, ct)).Select(m => new { m.Code, m.Unit, m.Factor, Item = ItemResponse.From(m.Item, user) }));

        inventory.MapPut("/items/{id:guid}/lots/{lot}/expiry", async (Guid id, string lot, LotExpiryRequest r, InventoryService s, CancellationToken ct) =>
            await s.SetLotExpiryAsync(id, lot, r.ExpiresOn, ct));
        inventory.MapGet("/lots/expiring", async (int? days, InventoryService s, CancellationToken ct) =>
            (await s.ExpiringAsync(CompanyTime.Today.AddDays(days ?? 30), ct)).Select(l => new { ItemId = l.Item.Id, l.Item.Name, l.Lot, l.ExpiresOn, l.Quantity }));
        inventory.MapPost("/labels", async (LabelsRequest r, LabelService s, CancellationToken ct) =>
            Results.File(await s.RenderAsync((r.Items ?? []).Select(i => (i.ItemId, i.Copies)).ToList(), r.ShowPrice, ct), "application/pdf", "Labels.pdf"));

        inventory.MapGet("/transfers", async (StockTransferService s, CancellationToken ct) => await s.ListAsync(ct));
        inventory.MapGet("/transfers/{id:guid}", async (Guid id, StockTransferService s, CancellationToken ct) =>
            await s.GetAsync(id, ct) is { } t ? Results.Ok(t) : Results.NotFound());
        inventory.MapPost("/transfers", async (CreateStockTransferCommand c, StockTransferService s, CancellationToken ct) =>
        {
            var transfer = await s.CreateAsync(c, ct);
            return Results.Created($"/api/inventory/transfers/{transfer.Id}", transfer);
        });
        inventory.MapPost("/transfers/{id:guid}/void", async (Guid id, VoidInventoryAdjustmentRequest r, StockTransferService s, CancellationToken ct) =>
            await s.VoidAsync(id, r.Reason, ct));

        inventory.MapGet("/landed-costs", async (LandedCostService s, CancellationToken ct) => await s.ListAsync(ct));
        inventory.MapGet("/landed-costs/candidates", async (LandedCostService s, CancellationToken ct) =>
            (await s.CandidatesAsync(ct)).Select(c => new { BillId = c.Bill.Id, c.Bill.Date, c.Bill.Reference, c.VendorName, c.StockQuantity, c.StockValue, c.ItemIds }));
        inventory.MapGet("/landed-costs/{id:guid}", async (Guid id, LandedCostService s, CancellationToken ct) =>
            await s.GetAsync(id, ct) is { } l ? Results.Ok(l) : Results.NotFound());
        inventory.MapPost("/landed-costs", async (CreateLandedCostCommand c, LandedCostService s, CancellationToken ct) =>
        {
            var landed = await s.CreateAsync(c, ct);
            return Results.Created($"/api/inventory/landed-costs/{landed.Id}", landed);
        });
        inventory.MapPost("/landed-costs/{id:guid}/void", async (Guid id, VoidInventoryAdjustmentRequest r, LandedCostService s, CancellationToken ct) =>
            await s.VoidAsync(id, r.Reason, ct));
    }

    /// <summary>
    /// Scanning without a connection (L25 I6). A phone is a capture device (<see cref="CaptureApi"/>), registered here so
    /// that inventory access is enough; one whose access was removed gets 410, its signal to clear what it holds.
    /// </summary>
    private static void MapOfflineScanning(RouteGroupBuilder inventory)
    {
        inventory.MapPost("/scan/devices", async (RegisterDeviceRequest r, System.Security.Claims.ClaimsPrincipal user, OpenBook.Application.Capture.CaptureService devices, CancellationToken ct) =>
        {
            var device = await devices.RegisterDeviceAsync(CaptureApi.UserId(user), r.Name ?? "This device", OpenBook.Application.Companies.AuthService.SessionIdOf(user), ct);
            return Results.Created($"/api/capture/devices/{device.Id}", CaptureDeviceResponse.From(device));
        });

        inventory.MapGet("/scan/lists", async (Guid? device, System.Security.Claims.ClaimsPrincipal user, OpenBook.Application.Capture.CaptureService devices, ScanOfflineService s, CancellationToken ct) =>
        {
            try
            {
                if (device is { } id)
                    await devices.CheckDeviceAsync(CaptureApi.UserId(user), id, OpenBook.Application.Companies.AuthService.SessionIdOf(user), ct);
                return Results.Ok((await s.ListsAsync(ct)) with { Me = user.Identity?.Name });
            }
            catch (DomainException ex) when (ex.Code is "capture.device_revoked" or "capture.device_other_user")
            {
                return CaptureApi.DeviceRefused(ex);
            }
        });

        inventory.MapPost("/scan/entries", async (OfflineScansRequest r, System.Security.Claims.ClaimsPrincipal user, OpenBook.Application.Capture.CaptureService devices, ScanOfflineService s, CancellationToken ct) =>
        {
            try
            {
                if (r.DeviceId is { } id)
                    await devices.CheckDeviceAsync(CaptureApi.UserId(user), id, OpenBook.Application.Companies.AuthService.SessionIdOf(user), ct);
                return Results.Ok(await s.AddAsync(r.Scans ?? [], r.Now, ct));
            }
            catch (DomainException ex) when (ex.Code is "capture.device_revoked" or "capture.device_other_user")
            {
                return CaptureApi.DeviceRefused(ex);
            }
        });
    }
}
