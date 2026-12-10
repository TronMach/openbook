using OpenBook.Application.SalesTax;
using OpenBook.Domain.Sales;
using OpenBook.Domain.SalesTax;
using OpenBook.Web.Components.Lines;

namespace OpenBook.Web.Components.Sales;

/// <summary>A line as it's being edited. Rounding matches the domain, so the total shown is what posts.</summary>
public sealed class SalesLineModel : ILineFieldValues
{
    public SalesLineKind Kind { get; set; } = SalesLineKind.Item;
    public Guid? ItemId { get; set; }
    public string? Description { get; set; }
    public decimal? Quantity { get; set; }

    /// <summary>The price; for a discount line, the percentage or amount off.</summary>
    public decimal? Rate { get; set; }

    /// <summary>Whether sales tax applies; null takes the item's setting.</summary>
    public bool? Taxable { get; set; }

    /// <summary>The rate is the automatic price (level, breaks, rules); the server recalculates it on save. Typing a rate turns it off.</summary>
    public bool AutoPrice { get; set; }

    public Guid? ClassId { get; set; }

    /// <summary>The item's own price and what changed it, as last quoted; for display.</summary>
    public decimal? ListRate { get; set; }

    public string? PriceSource { get; set; }

    /// <summary>The item's unit the quantity and price are in ("case"); null for its base unit (L17 W3).</summary>
    public string? Unit { get; set; }

    /// <summary>Shipped by the vendor straight to the customer (L17 W4): takes no stock.</summary>
    public bool DropShip { get; set; }

    /// <summary>A credit memo line whose goods don't come back into stock (L17 W5).</summary>
    public bool WriteOff { get; set; }

    /// <summary>Lot or serial numbers, for lot- and serial-tracked items; blank takes the oldest on a sale.</summary>
    public string? Lots { get; set; }

    /// <summary>When correcting a saved document: the number of the line this one continues (null for a new line).</summary>
    public int? OriginalLine { get; set; }

    /// <inheritdoc />
    public Dictionary<Guid, string>? Fields { get; set; }

    public bool IsDiscount => Kind is SalesLineKind.DiscountPercent or SalesLineKind.DiscountAmount;

    /// <summary>Each item line's item and quantity in base units, for the stock warning (StockWarning); drop-ship lines take no stock.</summary>
    public static IEnumerable<(Guid ItemId, decimal Quantity)> Stock(IEnumerable<SalesLineModel> lines, IReadOnlyList<Item> items) =>
        Ordered(lines.Where(l => !l.DropShip), items);

    /// <summary>Each item line's item and quantity in base units, drop-ship lines too: what's ordered (OrderQuantityWarning).</summary>
    public static IEnumerable<(Guid ItemId, decimal Quantity)> Ordered(IEnumerable<SalesLineModel> lines, IReadOnlyList<Item> items) =>
        lines.Where(l => l.Kind == SalesLineKind.Item && l.ItemId is not null && l.Quantity is not null)
            .Select(l => (l.ItemId!.Value, l.Quantity!.Value * UnitFactor(l, items)));

    /// <summary>How many base units one of the line's unit is: 1 when the line sells in the item's own unit.</summary>
    public static decimal UnitFactor(SalesLineModel line, IReadOnlyList<Item> items)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(items);
        return items.FirstOrDefault(i => i.Id == line.ItemId)?.Units.FirstOrDefault(u => u.Name == line.Unit)?.Factor ?? 1m;
    }

    public bool IsBlank => !IsDiscount && ItemId is null && string.IsNullOrWhiteSpace(Description) && ItemAmount == 0m;

    private decimal ItemAmount => decimal.Round((Quantity ?? 0m) * (Rate ?? 0m), 2, MidpointRounding.AwayFromZero);

    /// <summary>Each line's amount: discounts take their share of the item lines above them, as the domain does.</summary>
    public static IReadOnlyList<decimal> Amounts(IReadOnlyList<SalesLineModel> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var amounts = new List<decimal>(lines.Count);
        var subtotal = 0m;
        foreach (var line in lines)
        {
            var amount = line.Kind switch
            {
                SalesLineKind.DiscountPercent => -decimal.Round(subtotal * (line.Rate ?? 0m) / 100m, 2, MidpointRounding.AwayFromZero),
                SalesLineKind.DiscountAmount => -(line.Rate ?? 0m),
                _ => line.ItemAmount,
            };
            if (!line.IsDiscount && line.ItemId is not null)
                subtotal += amount;
            amounts.Add(amount);
        }

        return amounts;
    }

    /// <summary>The total before tax.</summary>
    public static decimal Total(IReadOnlyList<SalesLineModel> lines) => Amounts(lines).Sum();

    /// <summary>
    /// Whether the lines can be saved as a sale: they come to more than nothing, or have a negative item line, which may be
    /// a gift card paying for all of it (the save checks that).
    /// </summary>
    /// <param name="also">What the document has besides these lines.</param>
    public static bool MakesSale(IReadOnlyList<SalesLineModel> lines, decimal also = 0m) =>
        Total(lines) + also > 0m || lines.Any(l => !l.IsDiscount && l.ItemId is not null && l.ItemAmount < 0m);

    /// <summary>Whether a line is taxed: its own setting, else its item's.</summary>
    public bool IsTaxable(IReadOnlyList<Item> items) =>
        !IsDiscount && ItemId is { } id && (Taxable ?? items.FirstOrDefault(i => i.Id == id)?.Taxable ?? false);

    /// <summary>Each rate's tax on the lines, worked out as the domain will.</summary>
    public static IReadOnlyList<(string Label, decimal Amount)> Tax(
        IReadOnlyList<SalesLineModel> lines, IReadOnlyList<Item> items, TaxCodeChoice? code, bool exempt) =>
        Tax(lines, items, code, _ => exempt);

    /// <summary>The rates the customer holding an exemption is exempt from (none without one).</summary>
    public static Func<TaxComponent, bool> ExemptFrom(Customer? holder) => c => holder is not null && holder.ExemptFrom(c);

    /// <summary>The same, with an exemption that covers only some rates (a certificate for some states, C326).</summary>
    /// <param name="typed">The total tax as typed (C328); one the save would refuse shows the worked-out tax instead.</param>
    public static IReadOnlyList<(string Label, decimal Amount)> Tax(
        IReadOnlyList<SalesLineModel> lines, IReadOnlyList<Item> items, TaxCodeChoice? code, Func<TaxComponent, bool> exempt, decimal? typed = null)
    {
        if (code is null)
            return [];
        var amounts = Amounts(lines);
        var taxable = TaxCalculator.TaxableAmount(lines.Select((l, i) => (
            l.IsDiscount ? l.Kind : l.ItemId is null ? SalesLineKind.Note : SalesLineKind.Item, amounts[i], l.IsTaxable(items))));
        IReadOnlyList<decimal> shares;
        try
        {
            shares = TaxCalculator.Split(taxable, code.Components, exempt, typed);
        }
        catch (OpenBook.Domain.Common.DomainException) when (typed is not null)
        {
            shares = TaxCalculator.Split(taxable, code.Components, exempt);
        }

        return code.Components.Select((c, i) => (TaxCalculator.Describe(c.Name, c.Percent), shares[i])).ToList();
    }

    public static List<SalesLineDraft> Drafts(IEnumerable<SalesLineModel> lines) => lines
        .Where(l => !l.IsBlank)
        .Select(l => new SalesLineDraft(l.ItemId, l.Description, l.IsDiscount ? 1m : l.Quantity ?? 0m, l.Rate ?? 0m,
            l.IsDiscount ? l.Kind : SalesLineKind.Item, l.IsDiscount || l.ItemId is null ? null : l.Taxable,
            AutoPrice: l.AutoPrice && !l.IsDiscount && l.ItemId is not null, PriceSource: l.AutoPrice ? null : l.PriceSource, ClassId: l.ClassId,
            Lots: l.IsDiscount || l.ItemId is null || l.DropShip || l.WriteOff ? null : l.Lots, Unit: l.IsDiscount || l.ItemId is null ? null : l.Unit,
            DropShip: l.DropShip && !l.IsDiscount && l.ItemId is not null, WriteOff: l.WriteOff && !l.DropShip && !l.IsDiscount && l.ItemId is not null,
            Fields: l.IsDiscount || l.ItemId is null ? null : l.Fields))
        .ToList();

    /// <summary>
    /// A saved document's lines for a new one ("Copy"): at the same prices, without tax lines (worked out again),
    /// lines that billed particular costs, time or mileage (those are billed once), or stock lots (picked again).
    /// </summary>
    public static List<SalesLineModel> CopiesOf(IEnumerable<SalesLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var copies = SalesLine.Drafts(lines)
            .Where(d => d.PriceSource is not (OpenBook.Application.Sales.BillableExpenseService.PriceSource
                or OpenBook.Application.Projects.ProjectBilling.TimePriceSource or OpenBook.Application.Projects.ProjectBilling.MileagePriceSource))
            .Select(d => From(d with { Lots = null }))
            .ToList();
        return copies.Count == 0 ? [new()] : copies;
    }

    /// <summary>The page's items with one changed in the item panel (L20 E5) in place of the old.</summary>
    public static List<Item> WithChanged(IEnumerable<Item> items, Item changed)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(changed);
        return items.Select(i => i.Id == changed.Id ? changed : i).ToList();
    }

    /// <summary>A line for one of the item, as picking it in the editor makes (automatic price); for forms opened with ?item=.</summary>
    public static SalesLineModel ForItem(Item item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return new SalesLineModel
        {
            ItemId = item.Id, Description = item.Description ?? item.Name, Rate = item.Rate, Quantity = 1m, Taxable = item.Taxable,
            AutoPrice = true, ListRate = item.Rate,
        };
    }

    public static SalesLineModel From(SalesLineDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return new SalesLineModel
        {
            Kind = draft.Kind == SalesLineKind.Note ? SalesLineKind.Item : draft.Kind,
            ItemId = draft.ItemId,
            Description = draft.Description,
            Quantity = draft.IsDiscount ? null : draft.Quantity,
            Rate = draft.Rate,
            Taxable = draft.Taxable,
            PriceSource = draft.PriceSource,
            ClassId = draft.ClassId,
            Lots = draft.Lots,
            Fields = draft.Fields is null ? null : new(draft.Fields),
            Unit = draft.Unit,
            DropShip = draft.DropShip,
            WriteOff = draft.WriteOff,
        };
    }
}
