using System.Globalization;
using System.Text;
using Microsoft.Net.Http.Headers;
using OpenBook.Application.Import;
using OpenBook.Application.Ledger;
using OpenBook.Application.Purchases;
using OpenBook.Application;
using OpenBook.Domain.Common;
using OpenBook.Domain.Purchases;
using OpenBook.Web.Security;

namespace OpenBook.Web.Endpoints;

/// <summary>Form posts from the purchase order, approval and ACH pages (antiforgery-checked, form-bound).</summary>
public static class PurchasingEndpoints
{
    public static IEndpointRouteBuilder MapPurchasingEndpoints(this IEndpointRouteBuilder app)
    {
        MapVendorDeposits(app);
        // Fields: pick (item ids ticked), vendor:{itemId}, qty:{itemId}, cost:{itemId}, date, expectedDate, warehouseId.
        app.MapPost("/purchases/reorder", async (IFormCollection form, Application.Inventory.ReorderService reorder, CancellationToken ct) =>
            await Back("/purchases/reorder", async () =>
            {
                var lines = new List<Application.Inventory.ReorderLine>();
                foreach (var pick in form["pick"])
                {
                    if (!Guid.TryParse(pick, out var itemId))
                        continue;
                    var vendorId = Id(form[$"vendor:{itemId}"]) ?? throw new DomainException("reorder.vendor_required", "Choose a vendor for every ticked item.");
                    var quantity = Number(form[$"qty:{itemId}"]) ?? throw new DomainException("reorder.quantity_required", "Give a quantity for every ticked item.");
                    lines.Add(new Application.Inventory.ReorderLine(itemId, vendorId, quantity, Number(form[$"cost:{itemId}"])));
                }

                var made = await reorder.CreateOrdersAsync(lines, Date(form["date"]) ?? Today(), Date(form["expectedDate"]), Id(form["warehouseId"]), ct);
                // The page links each order it made.
                return "made=" + string.Join(",", made.Select(o => o.Id));
            })).RequireAuthorization();

        // L17 W4: purchase orders for a sales order's drop-ship lines. Fields: date, vendorId (for items without a preferred vendor).
        app.MapPost("/purchases/orders/drop-ship/{salesOrderId:guid}", async (Guid salesOrderId, IFormCollection form, DropShipService dropShip, CancellationToken ct) =>
            await Back($"/sales/orders/{salesOrderId}", async () =>
            {
                var made = await dropShip.CreateOrdersAsync(salesOrderId, new DropShipOrderCommand(Date(form["date"]) ?? Today(), Id(form["vendorId"])), ct);
                return $"dropShipped={made.Count}#drop-ship";
            })).RequireAuthorization();

        // L17 W4: a customer's item numbers. Fields: rows, then item{n}, number{n}, description{n} (blank number and description remove one).
        app.MapPost("/customers/{id:guid}/items", async (Guid id, IFormCollection form, Application.Sales.CustomerItemService customerItems, CancellationToken ct) =>
        {
            try
            {
                var rows = int.TryParse(form["rows"], out var n) ? Math.Clamp(n, 0, Domain.Sales.CustomerItem.MaxPerCustomer + 10) : 0;
                var drafts = Enumerable.Range(0, rows)
                    .Select(i => (Item: Id(form[$"item{i}"]), Number: form[$"number{i}"].ToString(), Description: form[$"description{i}"].ToString()))
                    .Where(r => r.Item is not null)
                    .Select(r => new Domain.Sales.CustomerItemDraft(r.Item!.Value, r.Number, r.Description))
                    .ToList();
                await customerItems.SetAsync(id, drafts, ct: ct);
                return Results.Redirect($"/customers/{id}?itemsSaved=true#item-numbers");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"/customers/{id}?itemsError={Uri.EscapeDataString(ex.Message)}#item-numbers");
            }
        }).RequireAuthorization();

        // Fields: qty:{lineNumber}, lots:{lineNumber}, date, note. Lots left blank are entered on the bill.
        app.MapPost("/purchases/orders/{id:guid}/receive", async (Guid id, IFormCollection form, PurchaseOrderService orders, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = form["ClosingPassword"].ToString() is { Length: > 0 } p ? p : null;
            return await Back($"/purchases/orders/{id}", async () =>
            {
                var lines = Numbered(form, "qty:").Select(x => new ReceiveLine(x.Line, x.Value, form[$"lots:{x.Line}"].ToString() is { Length: > 0 } lots ? lots : null)).ToList();
                await orders.ReceiveAsync(id, new ReceiveGoodsCommand(Date(form["date"]) ?? Today(), lines, form["note"], LotsWithBill: true), ct);
                return "done=received";
            });
        }).RequireAuthorization();

        app.MapPost("/purchases/vendor-credits/{id:guid}/applications/{billId:guid}/remove", async (Guid id, Guid billId, IFormCollection form, VendorCreditService credits, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = form["ClosingPassword"].ToString() is { Length: > 0 } p ? p : null;
            try
            {
                await credits.UnapplyAsync(id, billId, ct);
                return Results.Redirect($"/purchases/vendor-credits/{id}");
            }
            catch (DomainException ex)
            {
                var password = ClosedPeriod.NeedsPassword(ex) ? "&password=true" : "";
                return Results.Redirect($"/purchases/vendor-credits/{id}?error={Uri.EscapeDataString(ex.Message)}{password}");
            }
        }).RequireAuthorization();

        app.MapPost("/purchases/orders/{id:guid}/receipts/{number:int}/void", async (IFormCollection form, Guid id, int number, PurchaseOrderService orders, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = form["ClosingPassword"].ToString() is { Length: > 0 } p ? p : null;
            return await Back($"/purchases/orders/{id}", async () =>
            {
                await orders.VoidReceiptAsync(id, number, ct);
                return "done=received";
            });
        }).RequireAuthorization();

        // Fields: qty:{lineNumber} (item lines), cost:{lineNumber} (unit cost, or a category line's amount), reference, date.
        app.MapPost("/purchases/orders/{id:guid}/bill", async (Guid id, IFormCollection form, PurchaseOrderService orders, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = form["ClosingPassword"].ToString() is { Length: > 0 } p ? p : null;
            try
            {
                var quantities = Numbered(form, "qty:").ToDictionary(x => x.Line, x => x.Value);
                // An item line's quantity left blank means it isn't on this bill.
                var lines = Numbered(form, "cost:")
                    .Where(x => !form.ContainsKey($"qty:{x.Line}") || quantities.ContainsKey(x.Line))
                    .Select(x => new BillOrderLine(x.Line, quantities.TryGetValue(x.Line, out var q) ? q : 1m, x.Value, form[$"lots:{x.Line}"].ToString() is { Length: > 0 } lots ? lots : null))
                    .Where(l => l.Quantity != 0m && (quantities.ContainsKey(l.LineNumber) || l.UnitCost != 0m))
                    .ToList();
                var bill = await orders.CreateBillAsync(id, new BillFromOrderCommand(Date(form["date"]) ?? Today(), form["reference"], lines), ct);
                return Results.Redirect($"/purchases/bills/{bill.Id}");
            }
            catch (DomainException ex)
            {
                var password = ClosedPeriod.NeedsPassword(ex) ? "&password=true" : "";
                return Results.Redirect($"/purchases/orders/{id}?error={Uri.EscapeDataString(ex.Message)}{password}#bill");
            }
        }).RequireAuthorization();

        // Ledger lines and stock rows name a delivery by its stock id; the page is its order's.
        app.MapGet("/purchases/deliveries/{id:guid}", async (Guid id, IPurchasesStore store, CancellationToken ct) =>
            await store.FindOrderOfDeliveryAsync(id, ct) is { } order ? Results.Redirect($"/purchases/orders/{order}") : Results.NotFound()).RequireAuthorization();

        app.MapGet("/purchases/orders/{id:guid}/pdf", async (Guid id, Guid? design, PurchaseOrderForms forms, CancellationToken ct) =>
            Results.File((await forms.RenderAsync(id, design, ct)).Pdf, "application/pdf")).RequireAuthorization();

        app.MapPost("/purchases/orders/{id:guid}/cancel", async (IFormCollection _, Guid id, PurchaseOrderService orders, CancellationToken ct) =>
            await Back($"/purchases/orders/{id}", async () =>
            {
                await orders.CancelAsync(id, ct);
                return "done=cancelled";
            })).RequireAuthorization();

        // Fields: decision (approve/reject), note.
        app.MapPost("/purchases/approvals/{billId:guid}", async (Guid billId, IFormCollection form, BillApprovalService approvals, CancellationToken ct) =>
            await Back("/purchases/approvals", async () =>
            {
                if (form["decision"] == "reject")
                {
                    await approvals.RejectAsync(billId, form["note"], ct);
                    return "done=rejected";
                }

                if (form["decision"] != "approve")
                    throw new DomainException("approval.decision_required", "Press Approve or Reject.");
                await approvals.ApproveAsync(billId, form["note"], ct);
                return "done=approved";
            })).RequireAuthorization();

        app.MapPost("/purchases/approvals/settings", async (IFormCollection form, OpenBook.Application.IRecordVersions versions, BillApprovalService approvals, CancellationToken ct) =>
            await Back("/purchases/approvals/settings", async () =>
            {
                await Components.SettingsVersions.EnsureUnchangedAsync<PurchasingSettings>(versions, form, ct);
                await approvals.SaveSettingsAsync(new PurchasingSettingsCommand(
                    Amount(form["threshold"]), Amount(form["tolerance"]) ?? 0m, form["requireReceipt"] == "true", form["allowSelfApproval"] == "true", form["receiveIntoStock"] == "true", form["net1099Refunds"] == "true"), ct);
                return "done=saved";
            })).RequireAuthorization();

        app.MapPost("/purchases/ach/settings", async (IFormCollection form, AchService ach, CancellationToken ct) =>
        {
            var accountId = Id(form["accountId"]) ?? Guid.Empty;
            return await Back($"/purchases/ach?accountId={accountId}&", async () =>
            {
                await ach.SaveSettingsAsync(accountId, new AchSettingsCommand(form["destinationRouting"].ToString(), form["destinationName"].ToString(),
                    form["originId"].ToString(), form["originName"].ToString(), form["companyId"].ToString(), form["companyName"].ToString(), form["entryDescription"]), ct);
                return "done=saved";
            });
        }).RequireAuthorization();

        // Fields: accountId, payment (one per ticked row), effectiveDate. Makes the file and goes to its download.
        app.MapPost("/purchases/ach/file", async (IFormCollection form, AchService ach, CancellationToken ct) =>
        {
            var accountId = Id(form["accountId"]) ?? Guid.Empty;
            try
            {
                var ids = form["payment"].Select(v => Guid.TryParse(v, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).ToList();
                var batch = await ach.CreateFileAsync(accountId, Date(form["effectiveDate"]) ?? Today().AddDays(1), ids, ct);
                return Results.Redirect($"/purchases/ach/files/{batch.Id}");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"/purchases/ach?accountId={accountId}&error={Uri.EscapeDataString(ex.Message)}");
            }
        }).RequireAuthorization();

        app.MapPost("/purchases/ach/files/{id:guid}/withdraw", async (Guid id, IFormCollection form, AchService ach, CancellationToken ct) =>
        {
            var accountId = (await ach.GetBatchAsync(id, ct))?.AccountId;
            try
            {
                await ach.WithdrawFileAsync(id, form["reason"], ct);
                return Results.Redirect($"/purchases/ach?accountId={accountId}&done=withdrawn");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"/purchases/ach?accountId={accountId}&error={Uri.EscapeDataString(ex.Message)}");
            }
        }).RequireAuthorization();

        app.MapGet("/purchases/ach/files/{id:guid}", async (Guid id, HttpContext http, AchService ach, CancellationToken ct) =>
        {
            if (await ach.GetBatchAsync(id, ct) is not { } batch)
                return Results.NotFound();
            string text;
            try
            {
                text = ach.FileText(batch);
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"/purchases/ach?error={Uri.EscapeDataString(ex.Message)}");
            }

            var name = FormattableString.Invariant($"ach-{batch.CreatedAt.InCompanyTime():yyyyMMdd}-{batch.FileIdModifier}.txt");
            http.Response.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment") { FileNameStar = name }.ToString();
            return Results.Bytes(Encoding.ASCII.GetBytes(text), "text/plain");
        }).RequireAuthorization();

        // Fields: applies (a tick), from, note.
        app.MapPost("/purchases/backup-withholding/vendors/{vendorId:guid}", async (Guid vendorId, IFormCollection form, BackupWithholdingService withholding, CancellationToken ct) =>
        {
            try
            {
                DateOnly? from = null;
                if (form["applies"].Count > 0)
                {
                    from = DateOnly.TryParseExact(form["from"], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                        ? date
                        : throw new DomainException("vendor.withholding_date", "Enter the date backup withholding applies from.");
                }

                await withholding.SetAsync(vendorId, from, form["note"].ToString(), ct);
                return Results.Redirect($"/vendors/{vendorId}#backup-withholding");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"/vendors/{vendorId}?withholdingError={Uri.EscapeDataString(ex.Message)}#backup-withholding");
            }
        }).RequireAuthorization();

        // Fields: routing, accountNumber, kind, action (save/remove).
        app.MapPost("/purchases/ach/vendors/{vendorId:guid}", async (Guid vendorId, IFormCollection form, AchService ach, CancellationToken ct) =>
        {
            try
            {
                if (form["action"] == "remove")
                    await ach.RemoveVendorBankAccountAsync(vendorId, ct);
                else
                    await ach.SetVendorBankAccountAsync(vendorId, new VendorBankAccountCommand(form["routing"].ToString(), form["accountNumber"].ToString(),
                        Enum.TryParse<BankAccountKind>(form["kind"], out var kind) ? kind : BankAccountKind.Checking, form["personal"] == "true"), ct);
                return Results.Redirect($"/vendors/{vendorId}#bank");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"/vendors/{vendorId}?bankError={Uri.EscapeDataString(ex.Message)}#bank");
            }
        }).RequireAuthorization();

        return app;
    }

    /// <summary>Fields named prefix + line number with a number in them.</summary>
    private static IEnumerable<(int Line, decimal Value)> Numbered(IFormCollection form, string prefix)
    {
        foreach (var (field, value) in form)
        {
            if (!field.StartsWith(prefix, StringComparison.Ordinal) || !int.TryParse(field[prefix.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out var line))
                continue;
            var text = value.ToString().Trim();
            if (text.Length == 0)
                continue;
            yield return (line, StatementValues.TryParseAmount(text, out var amount) || FormNumbers.TryNumber(text, out amount)
                ? amount
                : throw new DomainException("purchaseorder.number_invalid", $"'{text}' isn't a number."));
        }
    }

    internal static void MapVendorDeposits(IEndpointRouteBuilder app)
    {
        app.MapPost("/purchases/vendor-deposits", async (IFormCollection form, VendorDepositService deposits, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = form["ClosingPassword"].ToString() is { Length: > 0 } p ? p : null;
            try
            {
                var deposit = await deposits.CreateAsync(new CreateVendorDepositCommand(
                    Id(form["vendorId"]) ?? throw new DomainException("vendordeposit.vendor_required", "Choose the vendor."),
                    Date(form["date"]) ?? CompanyTime.Today,
                    Amount(form["amount"]) ?? throw new DomainException("vendordeposit.amount", "Enter an amount above zero."),
                    Id(form["paidFromAccountId"]) ?? Guid.Empty,
                    Id(form["purchaseOrderId"]),
                    form["reference"],
                    form["memo"]), ct);
                return Results.Redirect($"/purchases/vendor-deposits/{deposit.Id}");
            }
            catch (DomainException ex)
            {
                var password = ClosedPeriod.NeedsPassword(ex) ? "&password=true" : "";
                return Results.Redirect($"/purchases/vendor-deposits?vendor={form["vendorId"]}&error={Uri.EscapeDataString(ex.Message)}{password}");
            }
        }).RequireAuthorization();

        app.MapPost("/purchases/vendor-deposits/{id:guid}/apply", async (Guid id, IFormCollection form, VendorDepositService deposits, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = form["ClosingPassword"].ToString() is { Length: > 0 } p ? p : null;
            return await Back($"/purchases/vendor-deposits/{id}", async () =>
            {
                var applications = new List<ApplyToBill>();
                foreach (var key in form.Keys.Where(k => k.StartsWith("bill:", StringComparison.Ordinal)))
                {
                    if (Guid.TryParse(key[5..], out var billId) && Amount(form[key]) is { } amount and > 0m)
                        applications.Add(new ApplyToBill(billId, amount));
                }

                await deposits.ApplyAsync(id, Date(form["date"]) ?? CompanyTime.Today, applications, ct);
                return "done=applied";
            });
        }).RequireAuthorization();

        app.MapPost("/purchases/vendor-deposits/{id:guid}/void", async (Guid id, IFormCollection form, VendorDepositService deposits, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = form["ClosingPassword"].ToString() is { Length: > 0 } p ? p : null;
            return await Back($"/purchases/vendor-deposits/{id}", async () =>
            {
                await deposits.VoidAsync(id, form["reason"].ToString() is { Length: > 0 } reason ? reason : throw new DomainException("void.reason_required", "Say why."), ct);
                return "done=voided";
            });
        }).RequireAuthorization();

        // Fields: date, amount, accountId (what it came into), reference.
        app.MapPost("/purchases/vendor-deposits/{id:guid}/refund", async (Guid id, IFormCollection form, VendorDepositService deposits, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = form["ClosingPassword"].ToString() is { Length: > 0 } p ? p : null;
            return await Back($"/purchases/vendor-deposits/{id}", async () =>
            {
                await deposits.RefundAsync(id, new RefundVendorDepositCommand(
                    Date(form["date"]) ?? CompanyTime.Today,
                    Amount(form["amount"]) ?? throw new DomainException("vendordeposit.amount", "Enter an amount above zero."),
                    Id(form["accountId"]) ?? throw new DomainException("vendordeposit.refund_account", "Choose the account the money came into."),
                    form["reference"]), ct);
                return "done=refunded";
            });
        }).RequireAuthorization();

        app.MapPost("/purchases/vendor-deposits/{id:guid}/refunds/{refundId:guid}/void", async (Guid id, Guid refundId, IFormCollection form, VendorDepositService deposits, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = form["ClosingPassword"].ToString() is { Length: > 0 } p ? p : null;
            return await Back($"/purchases/vendor-deposits/{id}", async () =>
            {
                await deposits.VoidRefundAsync(id, refundId, form["reason"].ToString() is { Length: > 0 } reason ? reason : throw new DomainException("void.reason_required", "Say why."), ct);
                return "done=voided";
            });
        }).RequireAuthorization();
    }

    /// <param name="page">The page, ending in "?" or "&amp;" when it has a query already.</param>
    private static async Task<IResult> Back(string page, Func<Task<string>> change)
    {
        var join = page.EndsWith('&') ? "" : "?";
        try
        {
            return Results.Redirect($"{page}{join}{await change()}");
        }
        catch (DomainException ex)
        {
            // The page then asks for the closing date password.
            var password = ClosedPeriod.NeedsPassword(ex) ? "&password=true" : "";
            return Results.Redirect($"{page}{join}error={Uri.EscapeDataString(ex.Message)}{password}");
        }
    }

    private static Guid? Id(string? value) => Guid.TryParse(value, out var id) && id != Guid.Empty ? id : null;

    private static DateOnly? Date(string? value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    private static decimal? Amount(string? value) => FormNumbers.Amount(value);

    private static decimal? Number(string? value)
    {
        var text = value?.Trim();
        return string.IsNullOrEmpty(text) ? null
            : FormNumbers.TryNumber(text, out var number) || StatementValues.TryParseAmount(text, out number) ? number
            : throw new DomainException("reorder.number_invalid", $"'{text}' isn't a number.");
    }

    private static DateOnly Today() => CompanyTime.Today;
}
