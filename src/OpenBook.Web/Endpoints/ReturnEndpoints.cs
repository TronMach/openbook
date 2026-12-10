using System.Globalization;
using OpenBook.Application;
using OpenBook.Application.Ledger;
using OpenBook.Application.Purchases;
using OpenBook.Application.Sales;
using OpenBook.Domain.Common;
using OpenBook.Domain.Purchases;
using OpenBook.Domain.Sales;
using OpenBook.Web.Security;

namespace OpenBook.Web.Endpoints;

/// <summary>Form posts from the return pages (L17 W5): customers' return authorizations and goods going back to vendors.</summary>
public static class ReturnEndpoints
{
    /// <summary>Blank rows a return made on its own offers each time.</summary>
    public const int BlankRows = 5;

    public static IEndpointRouteBuilder MapReturnEndpoints(this IEndpointRouteBuilder app)
    {
        // A new or changed return. Fields: id (to change one), customerId, invoiceId, date, number, reference, reason, fee,
        // warehouseId, memo; from an invoice qty:{invoice line}, else rows with item{n}, qty{n}, price{n} (blank: their
        // price), unit{n}, dropShip{n}.
        app.MapPost("/sales/returns/save", async (IFormCollection form, ReturnService returns, InvoiceService invoices, CancellationToken ct) =>
        {
            var id = Id(form["id"]);
            var page = id is { } existing ? $"/sales/returns/{existing}/edit" : "/sales/returns/new";
            try
            {
                var invoiceId = Id(form["invoiceId"]);
                List<SalesLineDraft> lines;
                Guid customerId;
                if (invoiceId is { } fromInvoice)
                {
                    var invoice = await invoices.GetAsync(fromInvoice, ct) ?? throw new EntityNotFoundException("invoice", fromInvoice);
                    customerId = invoice.CustomerId;
                    var quantities = Numbered(form, "qty:").ToDictionary(x => x.Line, x => x.Value);
                    lines = invoice.Lines.Where(l => l.Kind == SalesLineKind.Item && l.ItemId is not null && quantities.GetValueOrDefault(l.LineNumber) != 0m)
                        .OrderBy(l => l.LineNumber)
                        .Select(l => l.ToDraft() with { Quantity = quantities[l.LineNumber], Lots = null })
                        .ToList();
                }
                else
                {
                    customerId = Id(form["customerId"]) ?? throw new DomainException("return.customer_required", "Choose the customer.");
                    lines = Rows(form).Select(r =>
                    {
                        var price = FormNumbers.Number(form[$"price{r}"]);
                        return new SalesLineDraft(Id(form[$"item{r}"]), null, FormNumbers.Number(form[$"qty{r}"]) ?? 0m, price ?? 0m, AutoPrice: price is null,
                            Unit: form[$"unit{r}"].ToString() is { Length: > 0 } unit ? unit : null, DropShip: form[$"dropShip{r}"] == "true");
                    }).Where(d => d.ItemId is not null).ToList();
                }

                var command = new SaveReturnCommand(customerId, Date(form["date"]) ?? CompanyTime.Today, lines, form["reason"].ToString(), invoiceId,
                    Text(form["number"]), Text(form["reference"]), Text(form["memo"]), FormNumbers.Number(form["fee"]) ?? 0m,
                    WarehouseId: Id(form["warehouseId"]));
                var saved = id is { } change ? await returns.UpdateAsync(change, command, ct) : await returns.CreateAsync(command, ct);
                return Results.Redirect($"/sales/returns/{saved.Id}");
            }
            catch (DomainException ex)
            {
                var from = Id(form["invoiceId"]) is { } i ? $"&invoice={i}" : Id(form["customerId"]) is { } c ? $"&customer={c}" : "";
                return Results.Redirect($"{page}?error={Uri.EscapeDataString(ex.Message)}{(id is null ? from : "")}");
            }
        }).RequireAuthorization();

        // Goods came back. Fields: date, number, back:{line}, off:{line}, lots:{line}, ClosingPassword.
        app.MapPost("/sales/returns/{id:guid}/receive", async (Guid id, IFormCollection form, ReturnService returns, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = Password(form);
            try
            {
                var back = Numbered(form, "back:").ToDictionary(x => x.Line, x => x.Value);
                var off = Numbered(form, "off:").ToDictionary(x => x.Line, x => x.Value);
                var lines = back.Keys.Union(off.Keys).Order()
                    .Select(n => new ReceivedLine(n, back.GetValueOrDefault(n), off.GetValueOrDefault(n), Text(form[$"lots:{n}"])))
                    .ToList();
                var credit = await returns.ReceiveAsync(id, new ReceiveReturnCommand(Date(form["date"]) ?? CompanyTime.Today, lines, Text(form["number"])), ct);
                return Results.Redirect($"/sales/credit-memos/{credit.Id}");
            }
            catch (DomainException ex)
            {
                var password = ClosedPeriod.NeedsPassword(ex) ? "&password=true" : "";
                return Results.Redirect($"/sales/returns/{id}?error={Uri.EscapeDataString(ex.Message)}{password}#receive");
            }
        }).RequireAuthorization();

        app.MapPost("/sales/returns/{id:guid}/close", async (IFormCollection _, Guid id, ReturnService returns, CancellationToken ct) =>
            await Back($"/sales/returns/{id}", async () =>
            {
                await returns.CloseAsync(id, ct);
                return "done=closed";
            })).RequireAuthorization();

        // A new or changed vendor return. Fields: id, vendorId, billId, date, number, reference, reason, fee, warehouseId,
        // memo; from a bill qty:{bill line}, else rows with item{n}, qty{n}, cost{n} (blank: the item's purchase cost), unit{n}, dropShip{n}.
        app.MapPost("/purchases/returns/save", async (IFormCollection form, VendorReturnService returns, BillService bills, ItemService items, CancellationToken ct) =>
        {
            var id = Id(form["id"]);
            var page = id is { } existing ? $"/purchases/returns/{existing}/edit" : "/purchases/returns/new";
            try
            {
                var billId = Id(form["billId"]);
                List<VendorReturnLineDraft> lines;
                Guid vendorId;
                if (billId is { } fromBill)
                {
                    var bill = await bills.GetAsync(fromBill, ct) ?? throw new EntityNotFoundException("bill", fromBill);
                    vendorId = bill.VendorId;
                    var quantities = Numbered(form, "qty:").ToDictionary(x => x.Line, x => x.Value);
                    lines = bill.Lines.Where(l => l.ItemId is not null && l.QuantityInUnit is > 0m && quantities.GetValueOrDefault(l.LineNumber) != 0m)
                        .OrderBy(l => l.LineNumber)
                        .Select(l => new VendorReturnLineDraft(l.ItemId!.Value, quantities[l.LineNumber], CostOf(l), l.Description, l.UnitName,
                            l.UnitName is null ? null : l.UnitFactor, l.DropShip))
                        .ToList();
                }
                else
                {
                    vendorId = Id(form["vendorId"]) ?? throw new DomainException("return.vendor_required", "Choose the vendor.");
                    lines = [];
                    foreach (var r in Rows(form))
                    {
                        if (Id(form[$"item{r}"]) is not { } itemId)
                            continue;
                        var cost = FormNumbers.Number(form[$"cost{r}"]) ?? (await items.GetAsync(itemId, ct))?.PurchaseCost ?? 0m;
                        lines.Add(new VendorReturnLineDraft(itemId, FormNumbers.Number(form[$"qty{r}"]) ?? 0m, cost,
                            Unit: form[$"unit{r}"].ToString() is { Length: > 0 } unit ? unit : null, DropShip: form[$"dropShip{r}"] == "true"));
                    }
                }

                var command = new SaveVendorReturnCommand(vendorId, Date(form["date"]) ?? CompanyTime.Today, lines, form["reason"].ToString(), billId,
                    Text(form["number"]), Text(form["reference"]), Text(form["memo"]), FormNumbers.Number(form["fee"]) ?? 0m, Id(form["warehouseId"]));
                var saved = id is { } change ? await returns.UpdateAsync(change, command, ct) : await returns.CreateAsync(command, ct);
                return Results.Redirect($"/purchases/returns/{saved.Id}");
            }
            catch (DomainException ex)
            {
                var from = Id(form["billId"]) is { } b ? $"&bill={b}" : Id(form["vendorId"]) is { } v ? $"&vendor={v}" : "";
                return Results.Redirect($"{page}?error={Uri.EscapeDataString(ex.Message)}{(id is null ? from : "")}");
            }
        }).RequireAuthorization();

        // Goods went back. Fields: date, reference, qty:{line}, ClosingPassword.
        app.MapPost("/purchases/returns/{id:guid}/ship", async (Guid id, IFormCollection form, VendorReturnService returns, ClosedPeriodOverride closing, CancellationToken ct) =>
        {
            closing.Password = Password(form);
            try
            {
                var lines = Numbered(form, "qty:").Select(x => new ShippedLine(x.Line, x.Value)).ToList();
                var credit = await returns.ShipAsync(id, new ShipVendorReturnCommand(Date(form["date"]) ?? CompanyTime.Today, lines, Text(form["reference"])), ct);
                return Results.Redirect($"/purchases/vendor-credits/{credit.Id}");
            }
            catch (DomainException ex)
            {
                var password = ClosedPeriod.NeedsPassword(ex) ? "&password=true" : "";
                return Results.Redirect($"/purchases/returns/{id}?error={Uri.EscapeDataString(ex.Message)}{password}#ship");
            }
        }).RequireAuthorization();

        app.MapPost("/purchases/returns/{id:guid}/close", async (IFormCollection _, Guid id, VendorReturnService returns, CancellationToken ct) =>
            await Back($"/purchases/returns/{id}", async () =>
            {
                await returns.CloseAsync(id, ct);
                return "done=closed";
            })).RequireAuthorization();

        return app;
    }

    /// <summary>What one of a bill line's units cost.</summary>
    public static decimal CostOf(Domain.Purchases.BillLine line) =>
        line.QuantityInUnit is { } q && q != 0m ? decimal.Round(line.Amount / q, Domain.Sales.SalesLine.Precision, MidpointRounding.AwayFromZero) : 0m;

    private static IEnumerable<int> Rows(IFormCollection form) =>
        Enumerable.Range(0, int.TryParse(form["rows"], out var n) ? Math.Clamp(n, 0, 500) : 0);

    private static async Task<IResult> Back(string page, Func<Task<string>> change)
    {
        try
        {
            return Results.Redirect($"{page}?{await change()}");
        }
        catch (DomainException ex)
        {
            return Results.Redirect($"{page}?error={Uri.EscapeDataString(ex.Message)}");
        }
    }

    /// <summary>Fields named prefix + line number with a number in them.</summary>
    private static IEnumerable<(int Line, decimal Value)> Numbered(IFormCollection form, string prefix)
    {
        foreach (var (field, value) in form)
        {
            if (!field.StartsWith(prefix, StringComparison.Ordinal) || !int.TryParse(field[prefix.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out var line))
                continue;
            if (FormNumbers.Number(value.ToString()) is { } number)
                yield return (line, number);
        }
    }

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? Password(IFormCollection form) => form["ClosingPassword"].ToString() is { Length: > 0 } p ? p : null;

    private static Guid? Id(string? value) => Guid.TryParse(value, out var id) && id != Guid.Empty ? id : null;

    private static DateOnly? Date(string? value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
}
