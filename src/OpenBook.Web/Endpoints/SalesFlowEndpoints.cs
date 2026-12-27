using System.Globalization;
using OpenBook.Application.Import;
using OpenBook.Application.Ledger;
using OpenBook.Application.Sales;
using OpenBook.Application;
using OpenBook.Domain.Common;
using OpenBook.Domain.Sales;
using OpenBook.Web.Security;

namespace OpenBook.Web.Endpoints;

/// <summary>Form posts from the sales order, estimate (progress invoicing), retainer and billable expense pages (antiforgery-checked, form-bound).</summary>
public static class SalesFlowEndpoints
{
    public static IEndpointRouteBuilder MapSalesFlowEndpoints(this IEndpointRouteBuilder app)
    {
        // Fields: mode (rest/percent/lines), percent, qty:{lineNumber}, date.
        // A shipment from the order: the usual choices, or (mode "ready") what's in stock for it now, the rest left as a
        // backorder; with how it went, its tracking number and the shipping charged (shipVia, tracking, shipping).
        // From a pick (L25 I5) also picked (its id) and seen (its scans when the form was opened); the pick is finished with it.
        app.MapPost("/sales/orders/{id:guid}/invoice", async (Guid id, IFormCollection form, SalesOrderService orders, OpenBook.Application.Inventory.StockReservations stock,
            OpenBook.Application.Inventory.ScanPickService picks,
            ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = Password(form);
            Guid? pick = Guid.TryParse(form["picked"], out var pickId) ? pickId : null;
            return await ToInvoice($"/sales/orders/{id}", async () =>
            {
                var command = form["mode"] == "ready" && !Typed(form)
                    ? new InvoiceFromSourceCommand(Date(form["date"]) ?? Today(),
                        (await stock.ShippingAsync(id, ct)).FirstOrDefault(o => o.Order.Id == id)?.ReadyLines is { Count: > 0 } ready ? ready
                            : throw new DomainException("salesorder.nothing_in_stock", "Nothing this order still needs is in stock for it yet."))
                    : InvoiceCommand(form);
                command = command with
                {
                    ShipVia = form["shipVia"], TrackingNumber = form["tracking"], ShippingCharge = FormNumbers.Amount(form["shipping"]),
                };
                return pick is { } picked
                    ? await picks.InvoiceAsync(picked, id, int.TryParse(form["seen"], NumberStyles.None, CultureInfo.InvariantCulture, out var seen) ? seen : -1, command, ct)
                    : await orders.InvoiceAsync(id, command, ct);
            }, pick is { } from ? $"picked={from}&" : "");
        }).RequireAuthorization();

        // Shipping details recorded on an invoice after it's made. Fields: shipVia, tracking.
        app.MapPost("/sales/invoices/{id:guid}/shipping", async (Guid id, IFormCollection form, InvoiceService invoices, CancellationToken ct) =>
        {
            try
            {
                await invoices.SetShippingAsync(id, form["shipVia"], form["tracking"], ct);
                return Results.Redirect($"/sales/invoices/{id}#shipping");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"/sales/invoices/{id}?shippingError={Uri.EscapeDataString(ex.Message)}#shipping");
            }
        }).RequireAuthorization();

        app.MapPost("/sales/estimates/{id:guid}/invoice", async (Guid id, IFormCollection form, EstimateService estimates, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = Password(form);
            return await ToInvoice($"/sales/estimates/{id}", () => estimates.ProgressInvoiceAsync(id,
                InvoiceCommand(form) with { RetainagePercent = FormNumbers.Number(form["retainage"]) }, ct));
        }).RequireAuthorization();

        // Retainage held on the estimate's progress invoices, billed now (C338). Field: date.
        app.MapPost("/sales/estimates/{id:guid}/retainage", async (Guid id, IFormCollection form, EstimateService estimates, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = Password(form);
            return await ToInvoice($"/sales/estimates/{id}", () => estimates.BillRetainageAsync(id,
                DateOnly.TryParse(form["date"], CultureInfo.InvariantCulture, out var date) ? date : OpenBook.Application.CompanyTime.Today, ct));
        }).RequireAuthorization();

        // Prices past a salesperson's discount limit (L22 S6). Fields: decision (approve/send-back), note, version (the record's when the page
        // opened: refused if it changed), back (the page to return to).
        app.MapPost("/sales/approvals/{kind}/{id:guid}", async (string kind, Guid id, IFormCollection form, PriceApprovalService approvals, CancellationToken ct) =>
            await Back(AccessRules.LocalPath(form["back"].ToString()) ?? "/sales/approvals", async () =>
            {
                var approve = form["decision"] == "approve";
                int? opened = int.TryParse(form["version"], NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : null;
                if (!approve && form["decision"] != "send-back")
                    throw new DomainException("approval.decision_required", "Press Approve or Send back.");
                switch (kind)
                {
                    case "estimates" when approve: await approvals.ApproveEstimateAsync(id, form["note"], opened, ct); break;
                    case "estimates": await approvals.SendBackEstimateAsync(id, form["note"], opened, ct); break;
                    case "orders" when approve: await approvals.ApproveSalesOrderAsync(id, form["note"], opened, ct); break;
                    case "orders": await approvals.SendBackSalesOrderAsync(id, form["note"], opened, ct); break;
                    default: throw new EntityNotFoundException(kind, id);
                }

                return approve ? "done=approved" : "done=sent-back";
            })).RequireAuthorization();

        app.MapPost("/sales/orders/{id:guid}/cancel", async (IFormCollection _, Guid id, SalesOrderService orders, CancellationToken ct) =>
            await Back($"/sales/orders/{id}", async () =>
            {
                await orders.CancelAsync(id, ct);
                return "done=cancelled";
            })).RequireAuthorization();

        app.MapPost("/sales/retainers", async (IFormCollection form, RetainerService retainers, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = Password(form);
            try
            {
                var retainer = await retainers.ReceiveAsync(new ReceiveRetainerCommand(
                    Id(form["customerId"]) ?? throw new DomainException("retainer.customer_required", "Choose the customer."),
                    Date(form["date"]) ?? Today(),
                    Id(form["accountId"]) ?? throw new DomainException("retainer.deposit_account", "Choose the bank account it went into."),
                    Amount(form["amount"]) ?? throw new DomainException("retainer.amount_not_positive", "Enter an amount above zero."),
                    form["reference"], form["memo"],
                    Enum.TryParse<OpenBook.Domain.Sales.PaymentMethod>(form["method"], out var method) ? method : null), ct);
                return Results.Redirect($"/sales/retainers/{retainer.Id}");
            }
            catch (DomainException ex)
            {
                var password = ClosedPeriod.NeedsPassword(ex) ? "&password=true" : "";
                return Results.Redirect($"/sales/retainers/new?error={Uri.EscapeDataString(ex.Message)}{password}");
            }
        }).RequireAuthorization();

        app.MapPost("/sales/retainers/{id:guid}/apply", async (Guid id, IFormCollection form, RetainerService retainers, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = Password(form);
            // From the invoice's own panel, back to the invoice.
            var page = AccessRules.LocalPath(form["back"].ToString()) is { } back && back.StartsWith("/sales/invoices/", StringComparison.Ordinal) ? back : $"/sales/retainers/{id}";
            return await Back(page, async () =>
            {
                var invoiceId = Id(form["invoiceId"]) ?? throw new DomainException("retainer.invoice_required", "Choose the invoice.");
                await retainers.ApplyAsync(id, new ApplyRetainerCommand(invoiceId, Date(form["date"]) ?? Today(), Amount(form["amount"])), ct);
                return "done=applied";
            });
        }).RequireAuthorization();

        app.MapPost("/sales/retainers/{id:guid}/refund", async (Guid id, IFormCollection form, RetainerService retainers, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = Password(form);
            return await Back($"/sales/retainers/{id}", async () =>
            {
                await retainers.RefundAsync(id, new RefundRetainerCommand(
                    Date(form["date"]) ?? Today(),
                    Id(form["accountId"]) ?? throw new DomainException("retainer.refund_account", "Choose the account to pay from."),
                    Amount(form["amount"]) ?? 0m, form["reference"]), ct);
                return "done=refunded";
            });
        }).RequireAuthorization();

        app.MapPost("/sales/retainers/{id:guid}/applications/{applicationId:guid}/void", async (Guid id, Guid applicationId, IFormCollection form, RetainerService retainers, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = Password(form);
            return await Back($"/sales/retainers/{id}", async () =>
            {
                await retainers.VoidApplicationAsync(id, applicationId, Reason(form), ct);
                return "done=voided";
            });
        }).RequireAuthorization();

        app.MapPost("/sales/retainers/{id:guid}/refunds/{refundId:guid}/void", async (Guid id, Guid refundId, IFormCollection form, RetainerService retainers, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = Password(form);
            return await Back($"/sales/retainers/{id}", async () =>
            {
                await retainers.VoidRefundAsync(id, refundId, Reason(form), ct);
                return "done=voided";
            });
        }).RequireAuthorization();

        app.MapPost("/sales/retainers/{id:guid}/void", async (Guid id, IFormCollection form, RetainerService retainers, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = Password(form);
            return await Back($"/sales/retainers/{id}", async () =>
            {
                await retainers.VoidAsync(id, Reason(form), ct);
                return "done=voided";
            });
        }).RequireAuthorization();

        // Fields: kind, documentId, lineNumber, customerId, markup, back (the bill or expense page).
        app.MapPost("/sales/billable", async (IFormCollection form, BillableExpenseService billables, CancellationToken ct) =>
        {
            var back = BackTo(form);
            try
            {
                if (!Enum.TryParse<BillableSource>(form["kind"], out var kind) || Id(form["documentId"]) is not { } documentId
                    || !int.TryParse(form["lineNumber"], NumberStyles.None, CultureInfo.InvariantCulture, out var lineNumber))
                    throw new DomainException("billable.line_invalid", "That line can't be billed.");
                var customerId = Id(form["customerId"]) ?? throw new DomainException("billable.customer_required", "Choose the customer to bill.");
                await billables.MarkAsync(new MarkBillableCommand(kind, documentId, lineNumber, customerId, FormNumbers.Number(form["markup"]),
                    Billable: form["billable"] == "true"), ct);
                return Results.Redirect($"{back}#billable");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"{back}?billableError={Uri.EscapeDataString(ex.Message)}#billable");
            }
        }).RequireAuthorization();

        app.MapPost("/sales/billable/all", async (IFormCollection form, BillableExpenseService billables, CancellationToken ct) =>
        {
            var back = BackTo(form);
            try
            {
                if (!Enum.TryParse<BillableSource>(form["kind"], out var kind) || Id(form["documentId"]) is not { } documentId)
                    throw new DomainException("billable.line_invalid", "That document's lines can't be billed.");
                var customerId = Id(form["customerId"]) ?? throw new DomainException("billable.customer_required", "Choose the customer to bill.");
                await billables.MarkAllAsync(kind, documentId, customerId, FormNumbers.Number(form["markup"]), form["billable"] == "true", ct);
                return Results.Redirect($"{back}#billable");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"{back}?billableError={Uri.EscapeDataString(ex.Message)}#billable");
            }
        }).RequireAuthorization();

        app.MapPost("/sales/billable/{id:guid}/remove", async (Guid id, IFormCollection form, BillableExpenseService billables, CancellationToken ct) =>
        {
            var back = BackTo(form);
            try
            {
                await billables.RemoveAsync(id, ct);
                return Results.Redirect($"{back}#billable");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"{back}?billableError={Uri.EscapeDataString(ex.Message)}#billable");
            }
        }).RequireAuthorization();

        return app;
    }

    /// <summary>The invoice command from the partial invoice form: everything left, a percentage, or the quantities entered.</summary>
    // Whether any quantity to invoice was typed (qty:{line}).
    private static bool Typed(IFormCollection form) =>
        form.Any(f => f.Key.StartsWith("qty:", StringComparison.Ordinal) && f.Value.ToString().Trim().Length > 0);

    private static InvoiceFromSourceCommand InvoiceCommand(IFormCollection form)
    {
        var date = Date(form["date"]) ?? Today();
        // What was typed is the choice, whichever button is left on: "everything" is only the starting point.
        var mode = form["mode"].ToString();
        if (mode is "rest" or "" or "ready")
            mode = Typed(form) ? "lines"
                : form["percent"].ToString().Trim().Length > 0 ? "percent" : mode;
        switch (mode)
        {
            case "percent":
                return new InvoiceFromSourceCommand(date, Percent: FormNumbers.Number(form["percent"])
                    ?? throw new DomainException("invoice.percent_invalid", "Enter a percentage above 0 and up to 100."));
            case "lines":
                var lines = new List<InvoiceSourceLine>();
                foreach (var (field, value) in form)
                {
                    if (field.StartsWith("qty:", StringComparison.Ordinal) && int.TryParse(field[4..], NumberStyles.None, CultureInfo.InvariantCulture, out var line)
                        && value.ToString().Trim() is { Length: > 0 } text)
                        lines.Add(new InvoiceSourceLine(line, FormNumbers.TryNumber(text, out var quantity)
                            ? quantity
                            : throw new DomainException("invoice.quantity_invalid", $"'{text}' isn't a quantity.")));
                }

                return new InvoiceFromSourceCommand(date, lines, Lots: form.Where(f => f.Key.StartsWith("lots:", StringComparison.Ordinal) && f.Value.ToString().Trim().Length > 0)
                    .Select(f => (Line: int.TryParse(f.Key[5..], NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0, Lots: f.Value.ToString().Trim()))
                    .Where(l => l.Line > 0).ToDictionary(l => l.Line, l => l.Lots));
            default:
                return new InvoiceFromSourceCommand(date);
        }
    }

    private static async Task<IResult> ToInvoice(string page, Func<Task<Invoice>> create, string query = "")
    {
        try
        {
            return Results.Redirect($"/sales/invoices/{(await create()).Id}");
        }
        catch (DomainException ex)
        {
            var password = ClosedPeriod.NeedsPassword(ex) ? "&password=true" : "";
            return Results.Redirect($"{page}?{query}error={Uri.EscapeDataString(ex.Message)}{password}#invoice");
        }
    }

    private static async Task<IResult> Back(string page, Func<Task<string>> change)
    {
        try
        {
            return Results.Redirect($"{page}?{await change()}");
        }
        catch (DomainException ex)
        {
            var password = ClosedPeriod.NeedsPassword(ex) ? "&password=true" : "";
            return Results.Redirect($"{page}?error={Uri.EscapeDataString(ex.Message)}{password}");
        }
    }

    /// <summary>A local page to return to (a bill or expense page), never another site.</summary>
    private static string BackTo(IFormCollection form) =>
        form["back"].ToString() is { } back && (back.StartsWith("/purchases/bills/", StringComparison.Ordinal) || back.StartsWith("/banking/transactions/", StringComparison.Ordinal))
            ? back
            : "/sales/billable";

    private static string Reason(IFormCollection form) =>
        form["reason"].ToString().Trim() is { Length: > 0 } reason ? reason : throw new DomainException("void.reason_required", "Say why it's being voided.");

    private static string? Password(IFormCollection form) => form["ClosingPassword"].ToString() is { Length: > 0 } p ? p : null;

    private static Guid? Id(string? value) => Guid.TryParse(value, out var id) && id != Guid.Empty ? id : null;

    private static DateOnly? Date(string? value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    private static decimal? Amount(string? value) => FormNumbers.Amount(value);

    private static DateOnly Today() => CompanyTime.Today;
}
