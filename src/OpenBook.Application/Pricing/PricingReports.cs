using OpenBook.Application.Companies;
using OpenBook.Application.Reporting;
using OpenBook.Application.Sales;
using OpenBook.Domain.Common;
using OpenBook.Domain.Pricing;
using OpenBook.Domain.Sales;

namespace OpenBook.Application.Pricing;

/// <summary>The price list (what a customer or level pays for each item) and what levels, breaks and rules gave away.</summary>
public sealed class PricingReports(PricingService pricing, ISalesStore sales, ICompanyStore companies, CustomerItemService customerItems)
{
    /// <summary>
    /// Each active item's list price and the price for one unit on <paramref name="asOf"/>: for the customer (their level
    /// and the rules that apply to them), else for the level, else list prices with the rules for every customer.
    /// <paramref name="onlyDiffering"/> leaves out items at their list price (L20 E8). For a list based on another (L20 E10)
    /// a From column names the list each price comes from, and <paramref name="compareWithBase"/> measures the change
    /// against the base's price instead of the list price.
    /// </summary>
    public async Task<ReportTable> PriceListAsync(
        Guid? customerId, Guid? levelId, DateOnly asOf, bool onlyDiffering = false, bool compareWithBase = false, CancellationToken ct = default)
    {
        var company = await companies.GetRequiredCompanyAsync(ct);
        Customer? customer = null;
        PricingContext context;
        string scope;
        if (customerId is { } cid)
        {
            customer = await sales.GetCustomerAsync(cid, ct) ?? throw new EntityNotFoundException("customer", cid);
            context = await pricing.ContextAsync(customer, ct);
            scope = context.Level is { } l ? $"{customer.DisplayName} · price level {l.Name}" : $"{customer.DisplayName} · list prices";
        }
        else if (levelId is { } lid)
        {
            var level = await pricing.GetLevelAsync(lid, ct) ?? throw new EntityNotFoundException(PricingService.LevelEntity, lid);
            var all = await pricing.ContextAsync((Customer?)null, ct);
            context = all with { Level = level };
            scope = $"Price level {level.Name}{(level.IsActive ? "" : " (inactive)")}";
        }
        else
        {
            context = await pricing.ContextAsync((Customer?)null, ct);
            scope = "List prices, with rules for all customers";
        }

        // L20 E9: item fields a price list may change get a column when the customer's or level's list gives any.
        var listFields = await pricing.ListFieldsAsync(ct);
        var listed = context.AllListFields();
        listFields = listFields.Where(f => listed.Values.Any(v => v.ContainsKey(f.Id))).ToList();
        var chain = context.Chain;
        var based = chain.Count > 1;
        compareWithBase &= based;
        var basePricing = based ? context with { Level = chain[1], Rules = [] } : null;
        var items = (await sales.ListItemsAsync(ct)).Where(i => i.IsActive).OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

        // L17 W4: what the customer calls each item, and each item's units, pack and minimum, in columns only when some item has them.
        var theirs = await customerItems.ForCustomerAsync(customer?.Id, ct);
        var theirNumbers = items.Any(i => theirs.GetValueOrDefault(i.Id)?.Number is not null);
        var theirDescriptions = items.Any(i => theirs.GetValueOrDefault(i.Id)?.Description is not null);
        var units = items.Any(i => i.Unit is not null || i.Units.Count > 0);
        var packs = items.Any(i => i.PackSize is not null);
        var minimums = items.Any(i => i.MinimumOrder is not null);
        var c = System.Globalization.CultureInfo.CurrentCulture;

        var rows = new List<ReportTableRow>();
        foreach (var item in items)
        {
            var quote = context.Quote(item, asOf, 1m);
            var from = compareWithBase ? basePricing!.Quote(item, asOf, 1m).Price : quote.ListPrice;
            if (onlyDiffering && quote.Price == from && context.ListFields(item.Id).Count == 0)
                continue;
            rows.Add(Row(new ReportCell(item.Name, new ReportLink("item", item.Id)), item.Unit, quote, from,
                item.QuantityBreaks.Count == 0 ? null : string.Join(", ", item.QuantityBreaks.Select(b => b.Describe())), theirs.GetValueOrDefault(item.Id), depth: 0));
            // Each other unit at its price: one of it counts its base units towards quantity breaks.
            foreach (var unit in item.Units)
            {
                var unitQuote = context.Quote(item, asOf, unit.Factor).InUnit(item, unit.Name);
                var unitFrom = compareWithBase ? basePricing!.Quote(item, asOf, unit.Factor).InUnit(item, unit.Name).Price : unitQuote.ListPrice;
                rows.Add(Row($"{unit.Name} of {unit.Factor.ToString("#,##0.####", c)}", unit.Name, unitQuote, unitFrom, null, null, depth: 1));
            }

            ReportTableRow Row(ReportCell name, string? unitName, PriceQuote q, decimal from, string? breaks, CustomerItem? customerItem, int depth)
            {
                var cells = new List<ReportCell?> { name };
                if (theirNumbers)
                    cells.Add(customerItem?.Number);
                if (theirDescriptions)
                    cells.Add(customerItem?.Description);
                if (units)
                    cells.Add(unitName);
                cells.Add(q.ListPrice);
                if (compareWithBase)
                    cells.Add(from);
                cells.Add(q.Price);
                cells.Add(new ReportCell(from == 0m || q.Price == from ? null : decimal.Round((q.Price - from) / from * 100m, 1)));
                cells.Add(breaks);
                if (packs)
                    cells.Add(depth == 0 && item.PackUnit is { } pack && item.PackSize is { } size
                        ? $"{pack} of {size.ToString("#,##0.####", c)}{(item.SellsInWholePacks ? ", whole only" : "")}" : null);
                if (minimums)
                    cells.Add(depth == 0 && item.MinimumOrder is { } minimum ? new ReportCell(minimum) : null);
                cells.Add(q.Source);
                if (based)
                    cells.Add(Source(chain, item));
                cells.AddRange(listFields.Select(f => depth == 0 && context.ListFields(item.Id).GetValueOrDefault(f.Id) is { } v ? (ReportCell?)f.Display(v) : null));
                return new ReportTableRow(cells, depth);
            }
        }

        var columns = new List<ReportColumn> { new("Product or service") };
        if (theirNumbers)
            columns.Add(new("Your item no."));
        if (theirDescriptions)
            columns.Add(new("Your description"));
        if (units)
            columns.Add(new("Unit"));
        columns.Add(new("List price", ColumnFormat.Money));
        if (compareWithBase)
            columns.Add(new($"{chain[1].Name} price", ColumnFormat.Money));
        columns.AddRange([new("Price", ColumnFormat.Money), new(compareWithBase ? $"Change from {chain[1].Name}" : "Change", ColumnFormat.Percent), new("Quantity breaks")]);
        if (packs)
            columns.Add(new("Case pack"));
        if (minimums)
            columns.Add(new("Minimum order", ColumnFormat.Number));
        columns.Add(new("Priced by"));
        if (based)
            columns.Add(new("From"));
        columns.AddRange(listFields.Select(f => new ReportColumn(f.Name)));

        return new ReportTable(
            "Price list",
            [company.Name, $"{scope}{(based ? $" \u00b7 based on {chain[1].Name}" : "")} \u00b7 {asOf:MMM d, yyyy}{(onlyDiffering ? " \u00b7 only prices that differ" : "")}"],
            columns,
            rows,
            Note: "Prices for one of each unit. Quantity breaks and quantity-based rules lower them on larger orders; manual prices on documents always win."
                + (packs || minimums ? " Case packs and minimum orders are in base units." : ""));
    }

    /// <summary>The list in the chain whose line or percentage gives the item its price, or "List price".</summary>
    private static string Source(IReadOnlyList<PriceLevel> chain, Item item) =>
        chain.FirstOrDefault(l => l.Kind == PriceLevelKind.FixedPercent ? l.Percent != 0m : l.LineFor(item.Id) is { Kind: not PriceLevelLineKind.Unchanged })?.Name
        ?? "List price";

    /// <summary>
    /// Posted invoices and sales receipts dated in the period: list amount (quantity × list price), what was charged,
    /// and the difference, by what set the price. Summary by pricing source, or each line.
    /// </summary>
    public async Task<ReportTable> DiscountsGivenAsync(DateOnly from, DateOnly to, bool detail, CancellationToken ct = default)
    {
        var company = await companies.GetRequiredCompanyAsync(ct);
        var customers = (await sales.ListCustomersAsync(ct)).ToDictionary(c => c.Id);
        var invoices = (await sales.ListInvoicesAsync(null, ct)).Where(i => i.Status == DocumentStatus.Posted && i.Date >= from && i.Date <= to)
            .SelectMany(i => i.Lines.Select(l => (Kind: "invoice", i.Id, Label: $"Invoice {i.Number}", i.Date, CustomerId: (Guid?)i.CustomerId, Line: l)));
        var receipts = (await sales.ListReceiptsAsync(ct)).Where(r => r.Status == DocumentStatus.Posted && r.Date >= from && r.Date <= to)
            .SelectMany(r => r.Lines.Select(l => (Kind: "sales_receipt", r.Id, Label: $"Sales receipt {r.Number}", r.Date, r.CustomerId, Line: l)));
        var lines = invoices.Concat(receipts)
            .Where(x => x.Line.DiscountedFromList)
            .OrderBy(x => x.Date).ThenBy(x => x.Label, StringComparer.Ordinal)
            .ToList();

        var rows = new List<ReportTableRow>();
        foreach (var group in lines.GroupBy(x => x.Line.PriceSource!).OrderBy(g => g.Key == SalesLine.ManualPrice).ThenByDescending(g => g.Sum(x => x.Line.Saved)))
        {
            var list = group.Sum(x => x.Line.Amount + x.Line.Saved);
            var charged = group.Sum(x => x.Line.Amount);
            if (detail)
            {
                rows.Add(new ReportTableRow([group.Key, .. Enumerable.Repeat(ReportCell.Empty, 5)], 0, ReportRowStyle.Section));
                rows.AddRange(group.Select(x => new ReportTableRow(
                [
                    new ReportCell(x.Label, new ReportLink(x.Kind, x.Id)),
                    new ReportCell(x.Date),
                    x.CustomerId is { } c && customers.TryGetValue(c, out var customer) ? customer.DisplayName : "Cash sale",
                    new ReportCell(x.Line.Quantity),
                    x.Line.Amount + x.Line.Saved,
                    x.Line.Saved,
                ], 1)));
                rows.Add(new ReportTableRow([$"Total {group.Key}", null, null, group.Sum(x => x.Line.Quantity), list, list - charged], 0, ReportRowStyle.Subtotal));
            }
            else
            {
                rows.Add(new ReportTableRow([group.Key, new ReportCell(group.Count()), group.Sum(x => x.Line.Quantity), list, charged, list - charged]));
            }
        }

        var totalList = lines.Sum(x => x.Line.Amount + x.Line.Saved);
        var totalSaved = lines.Sum(x => x.Line.Saved);
        rows.Add(detail
            ? new ReportTableRow(["Total", null, null, lines.Sum(x => x.Line.Quantity), totalList, totalSaved], 0, ReportRowStyle.Total)
            : new ReportTableRow(["Total", new ReportCell(lines.Count), lines.Sum(x => x.Line.Quantity), totalList, totalList - totalSaved, totalSaved], 0, ReportRowStyle.Total));

        ReportColumn[] columns = detail
            ? [new("Pricing and document"), new("Date", ColumnFormat.Date), new("Customer"), new("Quantity", ColumnFormat.Number), new("At list price", ColumnFormat.Money), new("Discount", ColumnFormat.Money)]
            : [new("Priced by"), new("Lines", ColumnFormat.Number), new("Quantity", ColumnFormat.Number), new("At list price", ColumnFormat.Money), new("Charged", ColumnFormat.Money), new("Discount", ColumnFormat.Money)];
        return new ReportTable(
            "Discounts given by price level and rule",
            [company.Name, $"{Comparisons.Describe(from, to)} · posted invoices and sales receipts"],
            columns,
            rows,
            Note: "Discount = quantity × list price at the time of sale, less the line amount. Manual prices count too (negative when above list). Discount lines are separate and not included.");
    }
}
