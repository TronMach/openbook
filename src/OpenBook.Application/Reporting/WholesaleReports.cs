using OpenBook.Application.Accounts;
using OpenBook.Application.Companies;
using OpenBook.Application.Inventory;
using OpenBook.Application.Purchases;
using OpenBook.Application.Sales;
using OpenBook.Domain.Common;
using OpenBook.Domain.Inventory;
using OpenBook.Domain.Ledger;
using OpenBook.Domain.Sales;

namespace OpenBook.Application.Reporting;

/// <summary>
/// What drop-shipped sales lines cost (L17 W6). They never pass through stock, so their cost comes from the vendor's bill:
/// what was billed for the item on the drop-ship purchase orders of the line's sales order (whenever billed), else the average of the item's
/// drop-ship bill lines up to the report's end, else the item's purchase cost.
/// </summary>
internal sealed class DropShipCosts
{
    private readonly Dictionary<(Guid Order, Guid Item), (decimal Quantity, decimal Amount)> _byOrder = [];
    private readonly Dictionary<Guid, (decimal Quantity, decimal Amount)> _byItem = [];

    public static async Task<DropShipCosts> LoadAsync(IPurchasesStore purchases, DateOnly to, CancellationToken ct)
    {
        var costs = new DropShipCosts();
        var orders = (await purchases.ListPurchaseOrdersAsync(null, ct)).Where(o => o.SalesOrderId is not null).ToDictionary(o => o.Id, o => o.SalesOrderId!.Value);
        // The order's own bills count whenever they're dated (that's the pairing); the average only those by the report's end.
        foreach (var bill in (await purchases.ListBillsAsync(null, ct)).Where(b => b.Status == DocumentStatus.Posted))
        {
            Guid? salesOrder = bill.PurchaseOrderId is { } po && orders.TryGetValue(po, out var so) ? so : null;
            foreach (var line in bill.Lines.Where(l => l.DropShip && l.ItemId is not null && l.Quantity is > 0m))
            {
                var item = line.ItemId!.Value;
                if (bill.Date <= to)
                {
                    var (q, a) = costs._byItem.GetValueOrDefault(item);
                    costs._byItem[item] = (q + line.Quantity!.Value, a + line.Amount);
                }

                if (salesOrder is { } order)
                {
                    var (oq, oa) = costs._byOrder.GetValueOrDefault((order, item));
                    costs._byOrder[(order, item)] = (oq + line.Quantity!.Value, oa + line.Amount);
                }
            }
        }

        return costs;
    }

    /// <summary>The cost of a drop-shipped line's base quantity; zero for any other line.</summary>
    public decimal Cost(SalesLine line, Guid? salesOrderId, IReadOnlyDictionary<Guid, Item> items)
    {
        if (!line.DropShip || line.ItemId is not { } itemId)
            return 0m;
        var unit = salesOrderId is { } order && _byOrder.TryGetValue((order, itemId), out var paired) && paired.Quantity > 0m ? paired.Amount / paired.Quantity
            : _byItem.TryGetValue(itemId, out var all) && all.Quantity > 0m ? all.Amount / all.Quantity
            : items.GetValueOrDefault(itemId)?.PurchaseCost ?? 0m;
        return decimal.Round(line.BaseQuantity * unit, 2, MidpointRounding.AwayFromZero);
    }
}

/// <summary>
/// The wholesale edition's reports (L17 W6): gross margin by customer and by sales rep, stock turnover and days on hand,
/// and the fill rate of sales orders. Margin by item is Profit by product (<see cref="ActivityReports"/>).
/// </summary>
public sealed class WholesaleReports(
    ICompanyStore companies,
    ISalesStore sales,
    IPurchasesStore purchases,
    IInventoryStore inventoryStore,
    AccountService accounts,
    CustomerService customers,
    Projects.IProjectStore projects)
{
    private sealed record Document(Guid CustomerId, Guid? SalesRepId, decimal Sales, decimal Cost);

    /// <summary>Each invoice, sales receipt and credit memo dated in the period: its sales before tax and what it cost.</summary>
    private async Task<IReadOnlyList<Document>> DocumentsAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        var holding = await SalesTax.SalesFigures.HoldingAccountsAsync(accounts, ct);
        var items = (await sales.ListItemsAsync(ct)).ToDictionary(i => i.Id);
        var dropShip = await DropShipCosts.LoadAsync(purchases, to, ct);
        // What the stock that left (or came back) for each document cost.
        var stock = (await inventoryStore.ListMovementsAsync(null, ct))
            .Where(m => m.SourceType is InventorySources.Invoice or InventorySources.SalesReceipt or InventorySources.CreditMemo)
            .GroupBy(m => (m.SourceType, m.SourceId)).ToDictionary(g => g.Key, g => -g.Sum(m => m.Cost));

        Document Of(string source, Guid id, Guid? customerId, Guid? rep, IReadOnlyList<SalesLine> lines, Guid? salesOrderId, decimal sign) =>
            new(customerId ?? Guid.Empty, rep,
                sign * lines.Where(l => l.Kind != SalesLineKind.Tax && SalesTax.SalesFigures.Counts(l, holding)).Sum(l => l.Amount),
                stock.GetValueOrDefault((source, id)) + sign * lines.Sum(l => dropShip.Cost(l, salesOrderId, items)));

        var documents = new List<Document>();
        documents.AddRange((await sales.ListInvoicesDatedAsync(from, to, ct)).Where(i => i.Status == DocumentStatus.Posted)
            .Select(i => Of(InventorySources.Invoice, i.Id, i.CustomerId, i.SalesRepId, i.Lines, i.SalesOrderId, 1m)));
        documents.AddRange((await sales.ListReceiptsDatedAsync(from, to, ct)).Where(r => r.Status == DocumentStatus.Posted)
            .Select(r => Of(InventorySources.SalesReceipt, r.Id, r.CustomerId, r.SalesRepId, r.Lines, null, 1m)));
        documents.AddRange((await sales.ListCreditMemosDatedAsync(from, to, ct)).Where(c => c.Status == DocumentStatus.Posted)
            .Select(c => Of(InventorySources.CreditMemo, c.Id, c.CustomerId, c.SalesRepId, c.Lines, null, -1m)));
        return documents;
    }

    private static readonly ReportColumn[] MarginColumns =
        [new("Documents", ColumnFormat.Number), new("Sales", ColumnFormat.Money), new("Cost", ColumnFormat.Money), new("Gross profit", ColumnFormat.Money), new("Margin", ColumnFormat.Percent)];

    private const string MarginNote =
        "Invoices, sales receipts and credit memos dated in the period: sales before tax, after discounts on the whole document, and the cost of the stock that left or came back for them. "
        + "Drop-shipped lines cost what the vendor billed for them on the order's purchase orders, so the sale and its cost are paired even when the bill falls in another period. "
        + "Goods returned and written off keep the cost of their sale. Channel orders are in Profit by product.";

    /// <summary>Gross margin by the customer on each document.</summary>
    public async Task<ReportTable> MarginByCustomerAsync(DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        var company = await companies.GetRequiredCompanyAsync(ct);
        var names = await customers.FullNamesAsync(ct);
        var groups = (await DocumentsAsync(from, to, ct)).GroupBy(d => d.CustomerId)
            .Select(g => (Cell: g.Key == Guid.Empty ? new ReportCell("No customer") : new ReportCell(names.GetValueOrDefault(g.Key) ?? "Customer", new ReportLink("customer", g.Key)),
                Sort: g.Key == Guid.Empty ? "￿" : names.GetValueOrDefault(g.Key) ?? "", Documents: g.ToList()))
            .OrderBy(g => g.Sort, StringComparer.CurrentCultureIgnoreCase);
        return MarginTable(company.Name, "Margin by customer", "Customer", from, to, groups.Select(g => (g.Cell, g.Documents)));
    }

    /// <summary>Gross margin by each document's sales rep.</summary>
    public async Task<ReportTable> MarginByRepAsync(DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        var company = await companies.GetRequiredCompanyAsync(ct);
        var reps = (await projects.ListWorkersAsync(ct)).ToDictionary(w => w.Id, w => w.Name);
        var groups = (await DocumentsAsync(from, to, ct)).GroupBy(d => d.SalesRepId)
            .Select(g => (Name: g.Key is { } id ? reps.GetValueOrDefault(id) ?? "Sales rep" : "No sales rep", None: g.Key is null, Documents: g.ToList()))
            .OrderBy(g => g.None).ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase);
        return MarginTable(company.Name, "Margin by sales rep", "Sales rep", from, to, groups.Select(g => (new ReportCell(g.Name), g.Documents)));
    }

    private static ReportTable MarginTable(string company, string title, string heading, DateOnly from, DateOnly to, IEnumerable<(ReportCell Name, List<Document> Documents)> groups)
    {
        var rows = new List<ReportTableRow>();
        var (count, sold, cost) = (0, 0m, 0m);
        foreach (var (name, documents) in groups)
        {
            var (s, c) = (documents.Sum(d => d.Sales), documents.Sum(d => d.Cost));
            rows.Add(new ReportTableRow([name, new ReportCell(documents.Count), s, c, s - c, new ReportCell(Share(s - c, s))]));
            (count, sold, cost) = (count + documents.Count, sold + s, cost + c);
        }

        rows.Add(new ReportTableRow(["Total", new ReportCell(count), sold, cost, sold - cost, new ReportCell(Share(sold - cost, sold))], 0, ReportRowStyle.Total));
        return new ReportTable(title, [company, $"{Comparisons.Describe(from, to)} · Accrual basis"], [new(heading), .. MarginColumns], rows, ReportBasis.Accrual, MarginNote);
    }

    /// <summary>
    /// Each inventory item's stock turnover in the period: the cost of what was sold (less what came back) over the stock's
    /// average value (on the day before the period, at each month's end within it and on its last day), and the days its
    /// stock lasts at that rate.
    /// </summary>
    public async Task<ReportTable> StockTurnoverAsync(DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        var company = await companies.GetRequiredCompanyAsync(ct);
        string[] sold = [InventorySources.Invoice, InventorySources.SalesReceipt, InventorySources.CreditMemo, InventorySources.ChannelOrders, InventorySources.ChannelReturn];
        var all = (await inventoryStore.ListMovementsAsync(null, ct)).Where(m => m.Date <= to).ToLookup(m => m.ItemId);
        var days = to.DayNumber - from.DayNumber + 1;
        // Where the stock's value is taken: the day before the period, each month's end within it, and its last day.
        var points = new List<DateOnly> { from.AddDays(-1) };
        for (var month = new DateOnly(from.Year, from.Month, 1).AddMonths(1).AddDays(-1); month < to; month = new DateOnly(month.Year, month.Month, 1).AddMonths(2).AddDays(-1))
            points.Add(month);
        points.Add(to);

        var rows = new List<ReportTableRow>();
        var (totalCost, totalAverage) = (0m, 0m);
        foreach (var item in (await sales.ListItemsAsync(ct)).Where(i => i.IsInventory).OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var movements = all[item.Id].ToList();
            var inPeriod = movements.Where(m => m.Date >= from && sold.Contains(m.SourceType)).ToList();
            var (units, cost) = (-inPeriod.Sum(m => m.Quantity), -inPeriod.Sum(m => m.Cost));
            var average = decimal.Round(points.Average(p => movements.Where(m => m.Date <= p).Sum(m => m.Cost)), 2, MidpointRounding.AwayFromZero);
            var onHandAtEnd = movements.Sum(m => m.Quantity);
            if (units == 0m && cost == 0m && average == 0m && onHandAtEnd == 0m)
                continue;
            var (turnover, onHand) = Turnover(cost, average, days);
            rows.Add(new ReportTableRow([new ReportCell(item.Name, new ReportLink("item", item.Id)), new ReportCell(units), cost, new ReportCell(onHandAtEnd),
                average, new ReportCell(turnover), new ReportCell(onHand)]));
            (totalCost, totalAverage) = (totalCost + cost, totalAverage + average);
        }

        var (allTurnover, allDays) = Turnover(totalCost, totalAverage, days);
        rows.Add(new ReportTableRow(["Total", ReportCell.Empty, totalCost, ReportCell.Empty, totalAverage, new ReportCell(allTurnover), new ReportCell(allDays)], 0, ReportRowStyle.Total));
        return new ReportTable(
            "Stock turnover",
            [company.Name, $"{Comparisons.Describe(from, to)} · {days} days"],
            [new("Product"), new("Units sold", ColumnFormat.Number), new("Cost", ColumnFormat.Money), new("On hand", ColumnFormat.Number), new("Average stock value", ColumnFormat.Money),
             new("Turnover", ColumnFormat.Number), new("Days on hand", ColumnFormat.Number)],
            rows,
            ReportBasis.Accrual,
            "Cost is what the stock sold in the period cost, less what came back (invoices, sales receipts, credit memos and channel orders). Average stock value is the average of the stock's value on the day before the period, at each month's end within it and on its last day. "
            + "Turnover is cost over average value: how many times the stock was sold through. Days on hand is the period's days over turnover: how long the stock lasts at that rate. Blank where nothing sold.");
    }

    private static (decimal? Turnover, decimal? Days) Turnover(decimal cost, decimal average, int days)
    {
        if (cost <= 0m || average <= 0m)
            return (null, null);
        var turnover = cost / average;
        return (decimal.Round(turnover, 2, MidpointRounding.AwayFromZero), decimal.Round(days / turnover, 0, MidpointRounding.AwayFromZero));
    }

    /// <summary>
    /// How completely sales orders dated in the period shipped, by customer: units on each order's first shipment against
    /// what was ordered, and orders shipped complete the first time. Products only: services have nothing to ship.
    /// </summary>
    public async Task<ReportTable> FillRateAsync(DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        var company = await companies.GetRequiredCompanyAsync(ct);
        var items = (await sales.ListItemsAsync(ct)).ToDictionary(i => i.Id);
        var names = await customers.FullNamesAsync(ct);
        var orders = (await sales.ListSalesOrdersAsync(null, ct)).Where(o => o.Date >= from && o.Date <= to && o.Status != SalesOrderStatus.Cancelled).ToList();
        var ids = orders.Select(o => o.Id).ToHashSet();
        var shipments = (await sales.ListInvoicesAsync(null, ct))
            .Where(i => i.Status == DocumentStatus.Posted && i.SalesOrderId is { } so && ids.Contains(so))
            .GroupBy(i => i.SalesOrderId!.Value)
            .ToDictionary(g => g.Key, g => g.OrderBy(i => i.Date).ThenBy(i => i.CreatedAt).ToList());

        var byCustomer = new Dictionary<Guid, (int Orders, decimal Ordered, decimal First, decimal Shipped, int Complete)>();
        foreach (var order in orders)
        {
            var products = order.Lines.Where(l => l.Kind == SalesLineKind.Item && l.ItemId is { } id && items.TryGetValue(id, out var item) && (item.IsInventory || item.IsBundle))
                .ToDictionary(l => l.LineNumber);
            if (products.Count == 0)
                continue;
            var made = shipments.GetValueOrDefault(order.Id) ?? [];
            decimal Units(IEnumerable<Invoice> invoices) =>
                invoices.SelectMany(i => i.SourceLines).Where(s => products.ContainsKey(s.LineNumber)).Sum(s => s.Quantity * products[s.LineNumber].UnitFactor);
            var ordered = products.Values.Sum(l => l.BaseQuantity);
            var first = Units(made.Take(1));
            var (o, q, f, s, c) = byCustomer.GetValueOrDefault(order.CustomerId);
            byCustomer[order.CustomerId] = (o + 1, q + ordered, f + first, s + Units(made), c + (made.Count > 0 && first >= ordered ? 1 : 0));
        }

        var rows = byCustomer.OrderBy(kv => names.GetValueOrDefault(kv.Key) ?? "", StringComparer.CurrentCultureIgnoreCase)
            .Select(kv => Row(new ReportCell(names.GetValueOrDefault(kv.Key) ?? "Customer", new ReportLink("customer", kv.Key)), kv.Value, ReportRowStyle.Normal))
            .ToList();
        var total = byCustomer.Values.Aggregate((Orders: 0, Ordered: 0m, First: 0m, Shipped: 0m, Complete: 0),
            (a, v) => (a.Orders + v.Orders, a.Ordered + v.Ordered, a.First + v.First, a.Shipped + v.Shipped, a.Complete + v.Complete));
        rows.Add(Row("Total", total, ReportRowStyle.Total));
        return new ReportTable(
            "Fill rate",
            [company.Name, Comparisons.Describe(from, to)],
            [new("Customer"), new("Orders", ColumnFormat.Number), new("Units ordered", ColumnFormat.Number), new("On first shipment", ColumnFormat.Number),
             new("Shipped so far", ColumnFormat.Number), new("Unit fill rate", ColumnFormat.Percent), new("Complete first time", ColumnFormat.Number), new("Order fill rate", ColumnFormat.Percent)],
            rows,
            ReportBasis.Accrual,
            "Sales orders dated in the period, not cancelled, counting their products in base units (services have nothing to ship; drop-shipped lines count). A shipment is an invoice made from the order. "
            + "Unit fill rate is the units on each order's first shipment over the units ordered; order fill rate is the share of orders shipped complete the first time. For how long what's left has waited, see Backorders.");

        static ReportTableRow Row(ReportCell name, (int Orders, decimal Ordered, decimal First, decimal Shipped, int Complete) v, ReportRowStyle style) =>
            new([name, new ReportCell(v.Orders), new ReportCell(v.Ordered), new ReportCell(v.First), new ReportCell(v.Shipped),
                new ReportCell(Share(v.First, v.Ordered)), new ReportCell(v.Complete), new ReportCell(v.Orders == 0 ? null : decimal.Round(v.Complete * 100m / v.Orders, 1, MidpointRounding.AwayFromZero))], 0, style);
    }

    private static decimal? Share(decimal amount, decimal total) => total == 0m ? null : decimal.Round(amount / total * 100m, 1, MidpointRounding.AwayFromZero);
}
