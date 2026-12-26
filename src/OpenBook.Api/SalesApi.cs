using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using OpenBook.Application.Sales;
using OpenBook.Application;
using OpenBook.Domain.Common;
using OpenBook.Domain.Pricing;
using OpenBook.Domain.Sales;

namespace OpenBook.Api;

/// <param name="FeeAccountId">Null: "Bank Service Charges".</param>
public sealed record PortalLinkRequest(Guid CustomerId);

public sealed record PaymentReturnRequest(DateOnly Date, string Reason, decimal? Fee = null, Guid? FeeAccountId = null);

public sealed record CustomerResponse(
    Guid Id,
    string DisplayName,
    string? CompanyName,
    string? Email,
    string? Phone,
    string? BillingAddress,
    string? ShippingAddress,
    int PaymentTermsDays,
    string? Notes,
    bool IsActive,
    decimal? Balance = null,
    decimal EarlyPaymentDiscountPercent = 0m,
    int EarlyPaymentDiscountDays = 0,
    string? Terms = null,
    Guid? TaxCodeId = null,
    string? ExemptionCertificate = null,
    ExemptionReason? ExemptionReason = null,
    DateOnly? ExemptionExpiresOn = null,
    Guid? PriceLevelId = null,
    Guid? ParentId = null,
    bool BillWithParent = false,
    bool NoReminders = false,
    bool NoLateFees = false,
    DateOnly? ExemptionStartsOn = null,
    string? ExemptionRegions = null,
    decimal? CreditLimit = null,
    bool CreditHold = false,
    Guid? TerritoryId = null)
{
    /// <param name="c">Its <c>TerritoryId</c> is its own sales territory (L22 S7), changed through <c>/api/sales/territories/customers/{id}</c>.</param>
    public static CustomerResponse From(Customer c, decimal? balance = null) =>
        new(c.Id, c.DisplayName, c.CompanyName, c.Email, c.Phone, c.BillingAddress, c.ShippingAddress, c.PaymentTermsDays, c.Notes, c.IsActive, balance,
            c.EarlyPaymentDiscountPercent, c.EarlyPaymentDiscountDays, c.Terms.Label, c.TaxCodeId, c.ExemptionCertificate, c.ExemptionReason, c.ExemptionExpiresOn, c.PriceLevelId,
            c.ParentId, c.BillWithParent, c.NoReminders, c.NoLateFees, c.ExemptionStartsOn, c.ExemptionRegions, c.CreditLimit, c.CreditHold, c.TerritoryId);
}

public sealed record ItemResponse(
    Guid Id, string Name, ItemType Type, string? Description, decimal? Rate, Guid IncomeAccountId, bool IsActive, bool Taxable = true,
    Guid? InventoryAssetAccountId = null, Guid? CostAccountId = null, decimal? ReorderPoint = null, decimal? PurchaseCost = 0m,
    IReadOnlyList<QuantityBreakDto>? QuantityBreaks = null, InventoryCostMethod CostMethod = InventoryCostMethod.Fifo, IReadOnlyList<ItemComponent>? Components = null,
    OpenBook.Domain.Inventory.ItemTracking Tracking = OpenBook.Domain.Inventory.ItemTracking.None, string? Barcode = null, bool AutoBuild = false,
    ShortStock SellShort = ShortStock.Company, Guid? PreferredVendorId = null, decimal? ReorderQuantity = null, int? LeadTimeDays = null)
{
    /// <summary>
    /// The item as the API shows it: without its purchase cost for someone whose permission set hides cost (L22 S5), and
    /// without its own price for one that hides list prices (L22 S4).
    /// </summary>
    public static ItemResponse From(Item i, System.Security.Claims.ClaimsPrincipal user)
    {
        var response = From(i);
        if (OpenBook.Application.Companies.AuthClaims.HidesCost(user))
            response = response with { PurchaseCost = null };
        if (OpenBook.Application.Companies.AuthClaims.HidesListPrice(user))
            response = response with { Rate = null, QuantityBreaks = null, Units = [.. response.Units.Select(u => u with { Price = null })] };
        return response;
    }

    public static ItemResponse From(Item i) => new(
        i.Id, i.Name, i.Type, i.Description, i.Rate, i.IncomeAccountId, i.IsActive, i.Taxable, i.InventoryAssetAccountId, i.CostAccountId, i.ReorderPoint, i.PurchaseCost,
        i.QuantityBreaks.Select(b => new QuantityBreakDto(b.FromQuantity, b.Kind, b.Value)).ToList(), i.CostMethod, i.Components.ToList(), i.Tracking, i.Barcode, i.AutoBuild, i.SellShort)
    {
        PreferredVendorId = i.PreferredVendorId, ReorderQuantity = i.ReorderQuantity, LeadTimeDays = i.LeadTimeDays,
        Unit = i.Unit, PackUnit = i.PackUnit, PackSize = i.PackSize, VariantOfId = i.VariantOfId, VariantOptions = i.VariantOptions, Units = i.Units, OtherBarcodes = i.OtherBarcodes,
        MinimumOrder = i.MinimumOrder, SellsInWholePacks = i.SellsInWholePacks,
    };

    /// <summary>L17 W4: the least ordered at once, in base units; null for none.</summary>
    public decimal? MinimumOrder { get; init; }

    /// <summary>L17 W4: sold only in whole packs (the pack is the case pack).</summary>
    public bool SellsInWholePacks { get; init; }

    public string? Unit { get; init; }
    public string? PackUnit { get; init; }
    public decimal? PackSize { get; init; }

    /// <summary>Other units it's sold or bought in (L17 W3): name, base units in one, own price (null: base price × that), barcode.</summary>
    public IReadOnlyList<ItemUnit> Units { get; init; } = [];

    /// <summary>Other codes a scan finds it by (L25), each with the unit it's printed on (null: a single one).</summary>
    public IReadOnlyList<ItemBarcode> OtherBarcodes { get; init; } = [];
    public Guid? VariantOfId { get; init; }
    public string? VariantOptions { get; init; }
}

/// <summary>One of a customer's item numbers (L17 W4).</summary>
public sealed record CustomerItemResponse(Guid ItemId, string ItemName, string? Number, string? Description)
{
    public static CustomerItemResponse From(CustomerItemRow r) => new(r.Item.Id, r.Item.Name, r.Number, r.Description);
}

/// <param name="ReplaceAll">Removes the customer's numbers for items not in <paramref name="Items"/>.</param>
public sealed record CustomerItemsRequest(IReadOnlyList<CustomerItemDraft>? Items, bool ReplaceAll = false);

/// <param name="Rate">For a tax line, the percentage charged.</param>
public sealed record SalesLineResponse(
    int LineNumber, Guid? ItemId, string? Description, decimal Quantity, decimal Rate, decimal Amount, SalesLineKind Kind, bool Taxable = false, Guid? TaxRateId = null,
    decimal? ListRate = null, string? PriceSource = null, Guid? ClassId = null, string? Unit = null, decimal UnitFactor = 1m, bool DropShip = false, bool WriteOff = false)
{
    public static SalesLineResponse From(SalesLine l) =>
        new(l.LineNumber, l.ItemId, l.Description, l.Quantity, l.Rate, l.Amount, l.Kind, l.Taxable, l.TaxRateId, l.ListRate, l.PriceSource, l.ClassId, l.UnitName, l.UnitFactor, l.DropShip, l.WriteOff);
}

public sealed record InvoiceResponse(
    Guid Id,
    string Number,
    Guid CustomerId,
    DateOnly Date,
    DateOnly DueDate,
    string? Memo,
    decimal Total,
    decimal AmountPaid,
    decimal Balance,
    DocumentStatus Status,
    Guid JournalEntryId,
    IReadOnlyList<SalesLineResponse> Lines,
    DateOnly? EarlyPaymentDiscountDate,
    decimal EarlyPaymentDiscountPercent,
    Guid? EstimateId,
    Guid? RecurringInvoiceId,
    DateTimeOffset? LastEmailedAt,
    Guid? TaxCodeId = null,
    string? TaxExemption = null,
    decimal Subtotal = 0m,
    decimal TaxTotal = 0m,
    Guid? LocationId = null,
    Guid? SalesRepId = null,
    string? ShipVia = null,
    string? TrackingNumber = null)
{
    public static InvoiceResponse From(Invoice i) => new(
        i.Id, i.Number, i.CustomerId, i.Date, i.DueDate, i.Memo, i.Total, i.AmountPaid, i.Balance, i.Status, i.JournalEntryId,
        i.Lines.Select(SalesLineResponse.From).ToList(), i.EarlyPaymentDiscountDate, i.EarlyPaymentDiscountPercent, i.EstimateId,
        i.RecurringInvoiceId, i.LastEmailedAt, i.TaxCodeId, i.TaxExemption, i.Subtotal, i.TaxTotal, i.LocationId, i.SalesRepId, i.ShipVia, i.TrackingNumber);
}

/// <summary>How an invoice's goods went; either may be blank.</summary>
public sealed record InvoiceShippingRequest(string? ShipVia, string? TrackingNumber);

/// <summary>An open sales order line: what's left to deliver, what stock covers now and what's backordered.</summary>
public sealed record ShipLineResponse(int LineNumber, Guid ItemId, string? Description, decimal Left, decimal CanShip, decimal Backordered);

/// <summary>An open sales order and how far stock lets it ship now (Ready, Part or Waiting), oldest order first.</summary>
public sealed record OrderShippingResponse(Guid SalesOrderId, string Number, Guid CustomerId, DateOnly Date, string Status, IReadOnlyList<ShipLineResponse> Lines)
{
    public static OrderShippingResponse From(OpenBook.Application.Inventory.OrderShipping o) => new(
        o.Order.Id, o.Order.Number, o.Order.CustomerId, o.Order.Date, o.Status.ToString(),
        [.. o.Lines.Select(l => new ShipLineResponse(l.Line.LineNumber, l.Line.ItemId!.Value, l.Line.Description, l.Left, l.CanShip, l.Backordered))]);
}

public sealed record PaymentResponse(
    Guid Id,
    Guid CustomerId,
    DateOnly Date,
    decimal Amount,
    Guid DepositAccountId,
    string? Reference,
    string? Memo,
    DocumentStatus Status,
    Guid JournalEntryId,
    IReadOnlyList<PaymentApplicationResponse> Applications,
    decimal Unapplied,
    decimal AmountRefunded,
    Guid? DepositId,
    PaymentMethod? Method = null,
    DateOnly? ReturnedOn = null)
{
    public static PaymentResponse From(CustomerPayment p) => new(
        p.Id, p.CustomerId, p.Date, p.Amount, p.DepositAccountId, p.Reference, p.Memo, p.Status, p.JournalEntryId,
        p.Applications.Select(a => new PaymentApplicationResponse(a.InvoiceId, a.Amount, a.Discount, a.AppliedOn)).ToList(),
        p.Unapplied, p.AmountRefunded, p.DepositId, p.Method, p.ReturnedOn);
}

public sealed record PaymentApplicationResponse(Guid InvoiceId, decimal Amount, decimal Discount, DateOnly AppliedOn);

public sealed record SalesReceiptResponse(
    Guid Id,
    string Number,
    Guid? CustomerId,
    DateOnly Date,
    Guid DepositAccountId,
    string? Reference,
    string? Memo,
    decimal Total,
    DocumentStatus Status,
    Guid JournalEntryId,
    IReadOnlyList<SalesLineResponse> Lines,
    Guid? DepositId,
    Guid? TaxCodeId = null,
    string? TaxExemption = null,
    decimal Subtotal = 0m,
    decimal TaxTotal = 0m,
    Guid? LocationId = null,
    PaymentMethod? Method = null,
    Guid? SalesRepId = null)
{
    public static SalesReceiptResponse From(SalesReceipt r) => new(
        r.Id, r.Number, r.CustomerId, r.Date, r.DepositAccountId, r.Reference, r.Memo, r.Total, r.Status, r.JournalEntryId,
        r.Lines.Select(SalesLineResponse.From).ToList(), r.DepositId, r.TaxCodeId, r.TaxExemption, r.Subtotal, r.TaxTotal, r.LocationId, r.Method, r.SalesRepId);
}

public sealed record SetActiveRequest(bool Active);

/// <summary>One change to many items (<c>POST /api/items/batch</c>). Starting stock isn't taken here: it's an inventory adjustment (<c>POST /api/inventory/adjustments</c>).</summary>
/// <param name="Versions">Each item's version (its ETag's number) when you read it; an item changed since is refused with 400 <c>save.stale</c>.</param>
public sealed record ItemBatchRequest(IReadOnlyList<Guid> ItemIds, OpenBook.Application.Inventory.ItemBatchChange Change, IReadOnlyDictionary<Guid, int>? Versions = null);

internal static class SalesApi
{
    public static void MapSalesApi(this RouteGroupBuilder api)
    {
        api.MapGet("/customers", async (bool? includeInactive, CustomerService s, CancellationToken ct) =>
            (await s.ListAsync(CompanyTime.Today, includeInactive ?? false, ct)).Select(x => CustomerResponse.From(x.Customer, x.Balance)));
        // Customer portal links: the token is in the answer once, never again.
        api.MapGet("/sales/portal-links", async (Guid customerId, CustomerPortalService s, CancellationToken ct) =>
            (await s.ListAsync(customerId, ct)).Select(a => new { a.Id, a.CustomerId, a.Hint, a.CreatedAt, a.CreatedBy, a.LastUsedAt, a.RevokedAt }));
        api.MapPost("/sales/portal-links", async (PortalLinkRequest r, CustomerPortalService s, CancellationToken ct) =>
        {
            var (access, token) = await s.CreateAsync(r.CustomerId, ct);
            return Results.Created($"/api/sales/portal-links/{access.Id}", new { access.Id, access.CustomerId, Token = token, Path = $"/portal/{token}" });
        });
        api.MapDelete("/sales/portal-links/{id:guid}", async (Guid id, CustomerPortalService s, CancellationToken ct) =>
        {
            await s.RevokeAsync(id, ct);
            return Results.NoContent();
        });
        api.MapGet("/customers/{id:guid}", async (Guid id, CustomerService s, CancellationToken ct) =>
            await s.GetAsync(id, ct) is { } c ? Results.Ok(CustomerResponse.From(c)) : Results.NotFound());
        api.MapPost("/customers", async (CustomerDetails r, CustomerService s, CancellationToken ct) =>
        {
            var c = await s.CreateAsync(r, ct);
            return Results.Created($"/api/customers/{c.Id}", CustomerResponse.From(c));
        });
        // The fields added since the first release stay when they're left out (a certificate's states cleared would exempt
        // the customer everywhere); null clears them.
        api.MapPut("/customers/{id:guid}", async (Guid id, HttpRequest request, CustomerService s, CancellationToken ct) =>
        {
            var (r, sent) = await ApiKeep.ReadAsync<CustomerDetails>(request, ct);
            if (await s.GetAsync(id, ct) is { } c)
            {
                // Without a certificate there's nothing to keep of it.
                var certified = r.ExemptionCertificate is not null;
                r = r with
                {
                    CreditLimit = sent.Contains(nameof(r.CreditLimit)) ? r.CreditLimit : c.CreditLimit,
                    CreditHold = sent.Contains(nameof(r.CreditHold)) ? r.CreditHold : c.CreditHold,
                    ExemptionStartsOn = sent.Contains(nameof(r.ExemptionStartsOn)) || !certified ? r.ExemptionStartsOn : c.ExemptionStartsOn,
                    ExemptionRegions = sent.Contains(nameof(r.ExemptionRegions)) || !certified ? r.ExemptionRegions : c.ExemptionRegions,
                };
            }

            return CustomerResponse.From(await s.UpdateAsync(id, r, ct));
        }).Accepts<CustomerDetails>("application/json");
        api.MapPut("/customers/{id:guid}/active", async (Guid id, SetActiveRequest r, CustomerService s, CancellationToken ct) =>
            CustomerResponse.From(await s.SetActiveAsync(id, r.Active, ct)));
        // L17 W4: what the customer calls your items. PUT changes the items given (blank number and description remove one);
        // replaceAll removes the ones left out.
        api.MapGet("/customers/{id:guid}/items", async (Guid id, CustomerItemService s, CancellationToken ct) =>
            (await s.ListAsync(id, ct)).Select(CustomerItemResponse.From));
        api.MapPut("/customers/{id:guid}/items", async (Guid id, CustomerItemsRequest r, CustomerItemService s, CancellationToken ct) =>
            (await s.SetAsync(id, r.Items ?? [], r.ReplaceAll, ct)).Select(CustomerItemResponse.From));
        api.MapPost("/customers/import", async (HttpRequest request, bool? dryRun, CustomerImportService s, CancellationToken ct) =>
        {
            var csv = await Body(request, ct);
            return dryRun == true ? await s.PreviewAsync(csv, ct) : await s.ImportAsync(csv, ct);
        }).Accepts<string>("text/csv");

        api.MapGet("/items", async (bool? includeInactive, ItemService s, System.Security.Claims.ClaimsPrincipal user, CancellationToken ct) =>
            (await s.ListAsync(includeInactive ?? false, ct)).Select(i => ItemResponse.From(i, user)));
        api.MapGet("/items/{id:guid}", async (Guid id, ItemService s, System.Security.Claims.ClaimsPrincipal user, CancellationToken ct) =>
            await s.GetAsync(id, ct) is { } i ? Results.Ok(ItemResponse.From(i, user)) : Results.NotFound());
        api.MapPost("/items", async (ItemDetails r, ItemService s, System.Security.Claims.ClaimsPrincipal user, CancellationToken ct) =>
        {
            var i = await s.CreateAsync(r, ct);
            return Results.Created($"/api/items/{i.Id}", ItemResponse.From(i, user));
        });
        api.MapPut("/items/{id:guid}", async (Guid id, ItemDetails r, ItemService s, System.Security.Claims.ClaimsPrincipal user, CancellationToken ct) =>
            ItemResponse.From(await s.UpdateAsync(id, r, ct), user));
        api.MapPut("/items/{id:guid}/active", async (Guid id, SetActiveRequest r, ItemService s, System.Security.Claims.ClaimsPrincipal user, CancellationToken ct) =>
            ItemResponse.From(await s.SetActiveAsync(id, r.Active, ct), user));
        // dryRun: what would change, item by item, saving nothing. Items that can't take the change are skipped with the reason.
        api.MapPost("/items/batch", async (ItemBatchRequest r, bool? dryRun, OpenBook.Application.Inventory.ItemBatchService s, CancellationToken ct) =>
        {
            var command = new OpenBook.Application.Inventory.ItemBatchCommand(r.ItemIds ?? [], r.Change ?? new(), r.Versions);
            return dryRun == true ? await s.PreviewAsync(command, ct) : (await s.ApplyAsync(command, ct)).Plan;
        });
        api.MapPost("/items/import", async (HttpRequest request, bool? dryRun, Guid? defaultIncomeAccountId, ItemImportService s, CancellationToken ct) =>
        {
            var csv = await Body(request, ct);
            return dryRun == true ? await s.PreviewAsync(csv, defaultIncomeAccountId, ct) : await s.ImportAsync(csv, defaultIncomeAccountId, ct);
        }).Accepts<string>("text/csv");

        var sales = api.MapGroup("/sales");

        // ?skip=&take= pages through the newest (total in X-Total-Count); without them, everything.
        sales.MapGet("/invoices", async (Guid? customerId, int? skip, int? take, InvoiceService s, ISalesStore store, HttpResponse response, CancellationToken ct) =>
            !ApiPaging.Requested(skip, take) ? (await s.ListAsync(customerId, ct)).Select(InvoiceResponse.From)
            : customerId is not null ? ApiPaging.Page(response, await s.ListAsync(customerId, ct), skip, take, InvoiceResponse.From)
            : await ApiPaging.PageAsync(response, skip, take, (from, count) => store.ListRecentInvoicesAsync(from, count, ct), InvoiceResponse.From));
        // The same invoice for several customers, all or none; ?preview=true shows each without making any.
        sales.MapPost("/invoices/batch", async (BatchInvoiceCommand r, bool? preview, BatchInvoiceService s, CancellationToken ct) =>
            preview == true ? await s.PreviewAsync(r, ct) : await s.CreateAsync(r, ct));
        sales.MapGet("/invoices/next-number", async (InvoiceService s, CancellationToken ct) => new { Number = await s.SuggestNumberAsync(ct) });
        sales.MapGet("/invoices/{id:guid}", async (Guid id, InvoiceService s, CancellationToken ct) =>
            await s.GetAsync(id, ct) is { } i ? Results.Ok(InvoiceResponse.From(i)) : Results.NotFound());
        sales.MapPost("/invoices", async (CreateInvoiceCommand r, InvoiceService s, CancellationToken ct) =>
        {
            var i = await s.CreateAsync(r, ct);
            return Results.Created($"/api/sales/invoices/{i.Id}", InvoiceResponse.From(i));
        });
        // Correct a posted invoice in place: its entry reversed and a new one posted, same id and number.
        sales.MapPut("/invoices/{id:guid}/shipping", async (Guid id, InvoiceShippingRequest r, InvoiceService s, CancellationToken ct) =>
            InvoiceResponse.From(await s.SetShippingAsync(id, r.ShipVia, r.TrackingNumber, ct)));
        sales.MapPut("/invoices/{id:guid}", async (Guid id, ChangeInvoiceCommand r, InvoiceService s, CancellationToken ct) =>
            InvoiceResponse.From(await s.ChangeAsync(id, Kept(r, await s.GetAsync(id, ct)), ct)));
        sales.MapPost("/invoices/{id:guid}/void", async (Guid id, VoidRequest r, InvoiceService s, CancellationToken ct) =>
            InvoiceResponse.From(await s.VoidAsync(id, r.Reason, ct)));

        sales.MapGet("/payments", async (Guid? customerId, int? skip, int? take, PaymentService s, ISalesStore store, HttpResponse response, CancellationToken ct) =>
            !ApiPaging.Requested(skip, take) ? (await s.ListAsync(customerId, ct)).Select(PaymentResponse.From)
            : customerId is not null ? ApiPaging.Page(response, await s.ListAsync(customerId, ct), skip, take, PaymentResponse.From)
            : await ApiPaging.PageAsync(response, skip, take, (from, count) => store.ListRecentPaymentsAsync(from, count, ct), PaymentResponse.From));
        sales.MapGet("/payments/{id:guid}", async (Guid id, PaymentService s, CancellationToken ct) =>
            await s.GetAsync(id, ct) is { } p ? Results.Ok(PaymentResponse.From(p)) : Results.NotFound());
        sales.MapPost("/payments", async (ReceivePaymentCommand r, PaymentService s, CancellationToken ct) =>
        {
            var p = await s.ReceiveAsync(r, ct);
            return Results.Created($"/api/sales/payments/{p.Id}", PaymentResponse.From(p));
        });
        // Correct a posted payment in place: its entry reversed and a new one posted, the invoices settled again.
        sales.MapPut("/payments/{id:guid}", async (Guid id, ChangePaymentCommand r, PaymentService s, CancellationToken ct) =>
            PaymentResponse.From(await s.ChangeAsync(id, r, ct)));
        sales.MapPost("/payments/{id:guid}/void", async (Guid id, VoidRequest r, PaymentService s, CancellationToken ct) =>
            PaymentResponse.From(await s.VoidAsync(id, r.Reason, ct)));
        // A bounced check: the money leaves the bank on the day it came back and the invoices are owed again.
        sales.MapPost("/payments/{id:guid}/return", async (Guid id, PaymentReturnRequest r, PaymentService s, CancellationToken ct) =>
            PaymentResponse.From(await s.ReturnAsync(id, r.Date, r.Fee ?? 0m, r.FeeAccountId, r.Reason, ct)));
        sales.MapPost("/payments/{id:guid}/return/undo", async (Guid id, VoidRequest r, PaymentService s, CancellationToken ct) =>
            PaymentResponse.From(await s.UndoReturnAsync(id, r.Reason, ct)));

        sales.MapGet("/receipts", async (int? skip, int? take, SalesReceiptService s, ISalesStore store, HttpResponse response, CancellationToken ct) =>
            !ApiPaging.Requested(skip, take) ? (await s.ListAsync(ct)).Select(SalesReceiptResponse.From)
            : await ApiPaging.PageAsync(response, skip, take, (from, count) => store.ListRecentReceiptsAsync(from, count, ct), SalesReceiptResponse.From));
        sales.MapGet("/receipts/{id:guid}", async (Guid id, SalesReceiptService s, CancellationToken ct) =>
            await s.GetAsync(id, ct) is { } r ? Results.Ok(SalesReceiptResponse.From(r)) : Results.NotFound());
        sales.MapPost("/receipts", async (CreateSalesReceiptCommand r, SalesReceiptService s, CancellationToken ct) =>
        {
            var receipt = await s.CreateAsync(r, ct);
            return Results.Created($"/api/sales/receipts/{receipt.Id}", SalesReceiptResponse.From(receipt));
        });
        // Correct a posted sales receipt in place: its entry reversed and a new one posted.
        sales.MapPut("/receipts/{id:guid}", async (Guid id, ChangeSalesReceiptCommand r, SalesReceiptService s, CancellationToken ct) =>
            SalesReceiptResponse.From(await s.ChangeAsync(id, Kept(r, await s.GetAsync(id, ct)), ct)));
        sales.MapPost("/receipts/{id:guid}/void", async (Guid id, VoidRequest r, SalesReceiptService s, CancellationToken ct) =>
            SalesReceiptResponse.From(await s.VoidAsync(id, r.Reason, ct)));
    }

    private static async Task<string> Body(HttpRequest request, CancellationToken ct)
    {
        return await OpenBook.Application.Import.TextFiles.ReadAsync(request.Body, ct);
    }

    private static ChangeInvoiceCommand Kept(ChangeInvoiceCommand r, Invoice? e) => e is null ? r : r with { Memo = r.Memo ?? e.Memo, LocationId = ApiKeep.Id(r.LocationId, e.LocationId), WarehouseId = ApiKeep.Id(r.WarehouseId, e.WarehouseId) };


    private static ChangeSalesReceiptCommand Kept(ChangeSalesReceiptCommand r, SalesReceipt? e) => e is null ? r : r with { Memo = r.Memo ?? e.Memo, LocationId = ApiKeep.Id(r.LocationId, e.LocationId), WarehouseId = ApiKeep.Id(r.WarehouseId, e.WarehouseId) };
}
