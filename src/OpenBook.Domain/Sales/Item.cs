using OpenBook.Domain.Accounts;
using OpenBook.Domain.Common;
using OpenBook.Domain.Pricing;

namespace OpenBook.Domain.Sales;

/// <summary>
/// Whether sales may take more of a tracked item than is on hand (the count goes below zero until stock comes in):
/// as the company's setting says, always, or never. Items with lot or serial numbers never do.
/// </summary>
public enum ShortStock
{
    Company,
    Allow,
    Never,
}

/// <summary>What you sell.</summary>
public enum ItemType
{
    Service,
    NonInventory,

    /// <summary>Stock you buy and resell: quantity on hand and FIFO cost are tracked (see Domain.Inventory).</summary>
    Inventory,

    /// <summary>A kit: several items sold together as one line at one price; its inventory components leave stock.</summary>
    Bundle,

    /// <summary>Stock you make from inventory components (a bill of materials) with assembly builds; tracked like inventory.</summary>
    Assembly,
}

/// <summary>How a tracked item's cost of goods sold is worked out.</summary>
public enum InventoryCostMethod
{
    /// <summary>First in, first out: sales use the oldest layers' costs.</summary>
    Fifo,

    /// <summary>Weighted average: sales use the average cost of everything on hand on the sale date.</summary>
    Average,
}

/// <summary>One line of a bundle or an assembly's bill of materials: how much of another item goes into one unit.</summary>
public sealed record ItemComponent(Guid ComponentItemId, decimal Quantity);

/// <summary>
/// Another unit an item is sold or bought in (L17 W3): a "case" of <paramref name="Factor"/> base units ("each"), with
/// its own price (null: the item's price × the factor) and barcode. Stock and cost are always kept in base units.
/// </summary>
public sealed record ItemUnit(string Name, decimal Factor, decimal? Price = null, string? Barcode = null);

/// <summary>A product or service with a default description, price and the income account its sales post to.</summary>
public sealed class Item
{
    public const int MaxComponents = 50;
    public const int MaxUnits = 10;
    private readonly List<QuantityBreak> _quantityBreaks = [];
    private readonly List<ItemComponent> _components = [];
    private readonly List<ItemUnit> _units = [];
    private readonly List<ItemBarcode> _otherBarcodes = [];

    private Item() => Name = string.Empty;

    public Guid Id { get; private set; }
    public string Name { get; private set; }
    public ItemType Type { get; private set; }

    /// <summary>Default description on sales lines.</summary>
    public string? Description { get; private set; }

    /// <summary>Default unit price, up to 4 decimal places.</summary>
    public decimal Rate { get; private set; }

    public Guid IncomeAccountId { get; private set; }

    /// <summary>Whether sales tax applies by default; each sales line can override it.</summary>
    public bool Taxable { get; private set; }

    public bool IsActive { get; private set; }

    /// <summary>Inventory items: the asset account that holds the stock's cost.</summary>
    public Guid? InventoryAssetAccountId { get; private set; }

    /// <summary>Inventory items: the cost of goods sold account charged with the FIFO cost of each sale.</summary>
    public Guid? CostAccountId { get; private set; }

    /// <summary>Inventory items: reorder when the quantity on hand falls to this or below.</summary>
    public decimal? ReorderPoint { get; private set; }

    /// <summary>Default unit cost for purchases and quantity adjustments, up to 4 decimal places.</summary>
    public decimal PurchaseCost { get; private set; }

    /// <summary>Tracked items (inventory products and assemblies): how sales are costed. Locked once stock has moved.</summary>
    public InventoryCostMethod CostMethod { get; private set; }

    /// <summary>Tracked items: whether units carry lot or serial numbers. Locked once stock has moved.</summary>
    public Inventory.ItemTracking Tracking { get; private set; }

    /// <summary>
    /// Assemblies without lot or serial tracking: a sale short of finished units builds the shortfall from components
    /// in the same entry, so pre-packed kits can be assembled to order.
    /// </summary>
    public bool AutoBuild { get; private set; }

    /// <summary>Tracked items: whether sales may take more than is on hand (<see cref="CanSellShort"/>).</summary>
    public ShortStock SellShort { get; private set; }

    /// <summary>
    /// Whether a sale (or a build) may take more of this item than is on hand: the extra units are costed at an estimate
    /// until stock comes in, which then fills the shortfall and corrects the cost. Never for lot or serial items.
    /// </summary>
    public bool CanSellShort(bool companyAllows) =>
        IsInventory && Tracking == Inventory.ItemTracking.None && (SellShort == ShortStock.Allow || SellShort == ShortStock.Company && companyAllows);

    /// <summary>What a scanner reads off the product (UPC, EAN, or your own code); unique among items.</summary>
    public string? Barcode { get; private set; }

    /// <summary>A product line or group ("Mugs", "Consulting") for reports by category; null for none.</summary>
    public string? Category { get; private set; }

    /// <summary>One unit's shipping weight, in whatever unit the business uses throughout (C077); null when not given.</summary>
    public decimal? Weight { get; private set; }

    /// <summary>One unit's volume (cubic feet or meters, used throughout), for landed costs by volume; null when not given.</summary>
    public decimal? Volume { get; private set; }

    /// <summary>What one of it is ("each", "kg", "hour"), shown beside quantities (C329); null for none.</summary>
    public string? Unit { get; private set; }

    /// <summary>
    /// The pack it's bought in ("carton"), with <see cref="PackSize"/> units to a pack: reorder suggestions come in whole
    /// packs and purchase forms say how many packs a quantity is (C329). Null for none.
    /// </summary>
    public string? PackUnit { get; private set; }

    public decimal? PackSize { get; private set; }

    /// <summary>
    /// Sold only in whole packs (L17 W4): the pack is the case pack, and a sale of some other quantity is warned about
    /// (<see cref="OrderQuantities"/>). Needs a pack.
    /// </summary>
    public bool SellsInWholePacks { get; private set; }

    /// <summary>The least a customer orders at once, in base units (L17 W4); warned about, never refused. Null for none.</summary>
    public decimal? MinimumOrder { get; private set; }

    /// <summary>
    /// The item progress invoices hold retainage back with (C338): known by this, not its name, so it can be renamed. It
    /// stays a service on its account, where the money held waits.
    /// </summary>
    public bool IsRetainage { get; private set; }

    /// <summary>The style this item is a variant of ("T-shirt" for "T-shirt - M / Red"), C329; null when it isn't one.</summary>
    public Guid? VariantOfId { get; private set; }

    /// <summary>A variant's options as made ("Size: M, Colour: Red").</summary>
    public string? VariantOptions { get; private set; }

    public const int MaxUnitLength = 20;
    public const int MaxVariantOptionsLength = 200;

    /// <summary>Makes this item a variant of <paramref name="style"/> with these options.</summary>
    public void MakeVariantOf(Item style, string options)
    {
        ArgumentNullException.ThrowIfNull(style);
        if (style.Id == Id || style.VariantOfId is not null)
            throw new DomainException("item.variant_of_variant", $"{style.Name} is a variant itself, so it can't have variants.");
        VariantOfId = style.Id;
        VariantOptions = Text.Optional(options, MaxVariantOptionsLength, "item.variant_options_too_long", "Variant options");
    }

    /// <summary>A quantity in whole packs ("2 cartons"), when it's a whole number of them; null otherwise or without a pack.</summary>
    public string? InPacks(decimal quantity)
    {
        if (PackUnit is not { } pack || PackSize is not { } size || quantity <= 0m || quantity % size != 0m)
            return null;
        var packs = quantity / size;
        return $"{packs.ToString("0.####", System.Globalization.CultureInfo.CurrentCulture)} {(packs == 1m ? pack : Plural(pack))} of {size.ToString("0.####", System.Globalization.CultureInfo.CurrentCulture)}";
    }

    /// <summary>A quantity to buy rounded up to whole packs; as it is without a pack.</summary>
    public decimal UpToPacks(decimal quantity) =>
        PackSize is { } size && quantity > 0m ? Math.Ceiling(quantity / size) * size : quantity;

    internal static string Plural(string unit) =>
        unit.EndsWith('s') || unit.EndsWith('x') || unit.EndsWith("ch", StringComparison.Ordinal) ? unit + "es"
        : unit.EndsWith('y') && unit.Length > 1 && !"aeiou".Contains(unit[^2], StringComparison.Ordinal) ? unit[..^1] + "ies"
        : unit + "s";

    /// <summary>A positive measure to four decimals; 0 clears it.</summary>
    private static decimal? Measure(decimal value, string what) => value == 0m ? null
        : value > 0m && value <= 1_000_000_000m && decimal.Round(value, 4) == value ? value
        : throw new DomainException("item.measure", $"The {what} is a number above zero, to four decimals.");

    /// <summary>Who you usually buy it from: reordering groups items into one purchase order per preferred vendor.</summary>
    public Guid? PreferredVendorId { get; private set; }

    /// <summary>
    /// Inventory products: how many to order once stock (with what's on order) falls to the reorder point; null orders
    /// enough to bring it back above the reorder point.
    /// </summary>
    public decimal? ReorderQuantity { get; private set; }

    /// <summary>Days from ordering to having it in stock; with what it sells, reordering starts early enough not to run out.</summary>
    public int? LeadTimeDays { get; private set; }

    /// <summary>Whether stock on hand and its cost are tracked: inventory products and assemblies.</summary>
    public bool IsInventory => IsTracked(Type);

    public bool IsBundle => Type == ItemType.Bundle;
    public bool IsAssembly => Type == ItemType.Assembly;

    /// <summary>Bundles and assemblies: what goes into one unit. Empty for other items.</summary>
    public IReadOnlyList<ItemComponent> Components => _components;

    public static bool IsTracked(ItemType type) => type is ItemType.Inventory or ItemType.Assembly;

    public static bool HasComponents(ItemType type) => type is ItemType.Bundle or ItemType.Assembly;

    /// <summary>The item's details as they are, to change a few and save them back.</summary>
    public ItemDetails Details() => new(
        Name, Type, IncomeAccountId, Rate, Description, Taxable, InventoryAssetAccountId, CostAccountId, ReorderPoint, PurchaseCost,
        CostMethod, Tracking, Barcode, AutoBuild, SellShort, PreferredVendorId, ReorderQuantity, LeadTimeDays, Category, Weight, Volume,
        Unit ?? "", PackUnit ?? "", PackSize, Units, MinimumOrder, SellsInWholePacks, OtherBarcodes);

    /// <summary>Replaces the components. The service checks what they are (no bundles in bundles, assemblies take tracked items, no cycles).</summary>
    public void SetComponents(IEnumerable<(Guid ItemId, decimal Quantity)> components)
    {
        ArgumentNullException.ThrowIfNull(components);
        var list = components.ToList();
        if (!HasComponents(Type))
        {
            if (list.Count > 0)
                throw new DomainException("item.components_not_allowed", "Only bundles and assemblies have components.");
            _components.Clear();
            return;
        }

        if (list.Count > MaxComponents)
            throw new DomainException("item.components_too_many", $"Use at most {MaxComponents} components.");
        foreach (var (itemId, quantity) in list)
        {
            if (itemId == Id)
                throw new DomainException("item.component_self", $"{Name} can't be one of its own components.");
            if (quantity <= 0m || decimal.Round(quantity, SalesLine.Precision) != quantity)
                throw new DomainException("item.component_quantity_invalid", "Component quantities must be more than zero, with up to 4 decimal places.");
        }

        if (list.Select(c => c.ItemId).Distinct().Count() != list.Count)
            throw new DomainException("item.component_duplicate", "List each component once.");
        _components.Clear();
        _components.AddRange(list.Select(c => new ItemComponent(c.ItemId, c.Quantity)));
    }

    /// <summary>Units besides the base one (<see cref="Unit"/>), smallest first (L17 W3).</summary>
    public IReadOnlyList<ItemUnit> Units => [.. _units.OrderBy(u => u.Factor).ThenBy(u => u.Name, StringComparer.OrdinalIgnoreCase)];

    /// <summary>
    /// Replaces the item's other units: each named (unique, not the base unit's name), with more or fewer base units
    /// than one (to four decimals, up to a million), an optional price and an optional barcode (not the item's own).
    /// Units only change how lines are entered and printed: stock and cost stay in base units.
    /// </summary>
    public void SetUnits(IEnumerable<ItemUnit> units)
    {
        ArgumentNullException.ThrowIfNull(units);
        var list = new List<ItemUnit>();
        foreach (var unit in units)
        {
            var name = Text.Optional(unit.Name, MaxUnitLength, "item.unit_too_long", "Unit")
                ?? throw new DomainException("item.unit_name_required", "Give each unit a name, such as \"case\".");
            if (string.Equals(name, Unit, StringComparison.OrdinalIgnoreCase) || list.Any(u => string.Equals(u.Name, name, StringComparison.OrdinalIgnoreCase)))
                throw new DomainException("item.unit_duplicate", $"{Name} already has a unit called \"{name}\".");
            if (unit.Factor <= 0m || unit.Factor == 1m || unit.Factor > 1_000_000m || decimal.Round(unit.Factor, SalesLine.Precision) != unit.Factor)
                throw new DomainException("item.unit_factor", $"Say how many {Unit ?? "base units"} a {name} holds: more or less than one, to four decimals.");
            var price = unit.Price is { } p ? (p < 0m ? throw new DomainException("item.unit_price", $"The price of a {name} can't be below zero.") : SalesLine.ValidRate(p)) : (decimal?)null;
            var barcode = NormalizeBarcode(unit.Barcode);
            if (barcode is not null && (string.Equals(barcode, Barcode, StringComparison.OrdinalIgnoreCase) || list.Any(u => string.Equals(u.Barcode, barcode, StringComparison.OrdinalIgnoreCase))))
                throw new DomainException("item.barcode_taken", $"The barcode {barcode} is already used by {Name}.");
            list.Add(new ItemUnit(name, unit.Factor, price, barcode));
        }

        if (list.Count > MaxUnits)
            throw new DomainException("item.too_many_units", $"An item can have at most {MaxUnits} other units.");
        _units.Clear();
        _units.AddRange(list);
    }

    /// <summary>
    /// The unit a line is in: none (null, or the base unit's name) is the base unit, factor 1; else one of <see cref="Units"/>
    /// by name, ignoring case. Refused when the item has no such unit.
    /// </summary>
    public (string? Name, decimal Factor) UnitFor(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || string.Equals(name.Trim(), Unit, StringComparison.OrdinalIgnoreCase))
            return (null, 1m);
        return _units.FirstOrDefault(u => string.Equals(u.Name, name.Trim(), StringComparison.OrdinalIgnoreCase)) is { } unit
            ? (unit.Name, unit.Factor)
            : throw new DomainException("sales.unit_unknown", $"{Name} isn't sold or bought by the {name.Trim()}. Add the unit on the item first.");
    }

    /// <summary>The list price of one of the unit (its own price, else the item's price × its factor); the item's price for the base unit.</summary>
    public decimal PriceIn(string? unitName)
    {
        var (name, factor) = UnitFor(unitName);
        return name is null ? Rate
            : _units.First(u => u.Name == name).Price ?? decimal.Round(Rate * factor, SalesLine.Precision, MidpointRounding.AwayFromZero);
    }

    public const int MaxOtherBarcodes = 20;

    /// <summary>Codes besides <see cref="Barcode"/> and the units' own that a scan finds this item by (L25), in order.</summary>
    public IReadOnlyList<ItemBarcode> OtherBarcodes => [.. _otherBarcodes.OrderBy(b => b.Code, StringComparer.Ordinal)];

    /// <summary>Every code a scan finds this item by, with the unit each is for.</summary>
    public IReadOnlyList<ItemCode> Codes =>
    [
        .. Barcode is { } own ? new[] { new ItemCode(own, null) } : [],
        .. Units.Where(u => u.Barcode is not null).Select(u => new ItemCode(u.Barcode!, u.Name)),
        .. OtherBarcodes.Select(b => new ItemCode(b.Code, b.Unit)),
    ];

    /// <summary>This item's code matching what was scanned: the very same text first, else another way of writing it (<see cref="Barcodes"/>).</summary>
    public ItemCode? FindCode(string? scanned) =>
        string.IsNullOrWhiteSpace(scanned) ? null
        : Codes.FirstOrDefault(c => string.Equals(c.Code, scanned.Trim(), StringComparison.OrdinalIgnoreCase)) ?? Codes.FirstOrDefault(c => Barcodes.Same(c.Code, scanned));

    /// <summary>Whether one of these is a code of the item, as written (ignoring case). No list is built: it runs over every item.</summary>
    public bool HasAnyCode(IReadOnlyList<string> forms)
    {
        ArgumentNullException.ThrowIfNull(forms);
        foreach (var form in forms)
        {
            if (string.Equals(Barcode, form, StringComparison.OrdinalIgnoreCase)
                || _units.Exists(u => string.Equals(u.Barcode, form, StringComparison.OrdinalIgnoreCase))
                || _otherBarcodes.Exists(b => string.Equals(b.Code, form, StringComparison.OrdinalIgnoreCase)))
                return true;
        }

        return false;
    }

    /// <summary>Whether this is a code for a single one of the item: a case's code on someone's file would count one for twelve.</summary>
    public bool HasBaseCode(string? code) => FindCode(code) is { Unit: null };

    private void SetOtherBarcodes(IEnumerable<ItemBarcode> barcodes)
    {
        var list = new List<ItemBarcode>();
        foreach (var barcode in barcodes)
        {
            var code = NormalizeBarcode(barcode.Code) ?? throw new DomainException("item.barcode_required", "Enter each barcode, or leave its row out.");
            // The items spreadsheet writes them as "code; code = case".
            if (code.Contains(';', StringComparison.Ordinal) || code.Contains('=', StringComparison.Ordinal))
                throw new DomainException("item.barcode_invalid", "Another barcode can't have a semicolon or an equals sign in it.");
            // The unit in its own spelling, none for the base unit; one the item doesn't have is refused in CheckCodes.
            var unit = barcode.Unit?.Trim() is { Length: > 0 } name && !string.Equals(name, Unit, StringComparison.OrdinalIgnoreCase) ? name : null;
            list.Add(new ItemBarcode(code, _units.Find(u => string.Equals(u.Name, unit, StringComparison.OrdinalIgnoreCase))?.Name ?? unit));
        }

        if (list.Count > MaxOtherBarcodes)
            throw new DomainException("item.too_many_barcodes", $"An item can have at most {MaxOtherBarcodes} other barcodes.");
        // One that stays keeps its place in the table; only what changed is written.
        _otherBarcodes.RemoveAll(b => !list.Contains(b));
        _otherBarcodes.AddRange(list.Where(b => !_otherBarcodes.Contains(b)));
        if (list.Count != _otherBarcodes.Count)
            throw new DomainException("item.barcode_taken", $"A barcode is listed twice on {Name}.");
    }

    /// <summary>
    /// One code, one meaning: no code twice on the item, nor (for a code it didn't have <paramref name="before"/>) another
    /// way of writing one it has. Each other barcode's unit must still be the item's.
    /// </summary>
    private void CheckCodes(IReadOnlyList<ItemCode> before)
    {
        if (_otherBarcodes.FirstOrDefault(b => b.Unit is { } unit && _units.All(u => !string.Equals(u.Name, unit, StringComparison.OrdinalIgnoreCase))) is { } orphan)
            throw new DomainException("item.barcode_unit", $"The barcode {orphan.Code} is for a {orphan.Unit}, which isn't one of {Name}'s units. Add the unit, or change the barcode under Other barcodes first.");
        var codes = Codes;
        for (var i = 0; i < codes.Count; i++)
        {
            for (var j = i + 1; j < codes.Count; j++)
            {
                if (string.Equals(codes[i].Code, codes[j].Code, StringComparison.OrdinalIgnoreCase)
                    || (Barcodes.Same(codes[i].Code, codes[j].Code) && !(Had(codes[i]) && Had(codes[j]))))
                    throw new DomainException("item.barcode_taken", $"The barcode {codes[j].Code} is already used by {Name}.");
            }
        }

        bool Had(ItemCode code) => before.Any(b => string.Equals(b.Code, code.Code, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Merging duplicates: takes the codes of <paramref name="merged"/>, so what's printed on the shelf still finds the item
    /// kept. Its unit codes come along when this item has the same unit; the rest stay behind, with the item put away.
    /// </summary>
    public void TakeCodesOf(Item merged)
    {
        ArgumentNullException.ThrowIfNull(merged);
        foreach (var code in merged.Codes)
        {
            var unit = code.Unit is null ? null : _units.FirstOrDefault(u => string.Equals(u.Name, code.Unit, StringComparison.OrdinalIgnoreCase));
            if (code.Unit is not null && unit?.Factor != merged.UnitFor(code.Unit).Factor)
                continue;
            var listed = !code.Code.Contains(';', StringComparison.Ordinal) && !code.Code.Contains('=', StringComparison.Ordinal);
            if (code.Unit is null && Barcode is null)
                Barcode = code.Code;
            else if (listed && _otherBarcodes.Count < MaxOtherBarcodes)
                _otherBarcodes.Add(new ItemBarcode(code.Code, unit?.Name));
            else
                continue;
            merged.DropCode(code.Code);
        }
    }

    private void DropCode(string code)
    {
        if (Barcode == code)
            Barcode = null;
        _otherBarcodes.RemoveAll(b => b.Code == code);
        var units = _units.Select(u => u.Barcode == code ? u with { Barcode = null } : u).ToList();
        _units.Clear();
        _units.AddRange(units);
    }

    /// <summary>The unit whose barcode this is, or null.</summary>
    public ItemUnit? UnitByBarcode(string? barcode) =>
        string.IsNullOrWhiteSpace(barcode) ? null : _units.FirstOrDefault(u => string.Equals(u.Barcode, barcode.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Volume pricing on automatically priced lines, by the item's total quantity on the document; lowest first.</summary>
    public IReadOnlyList<QuantityBreak> QuantityBreaks => _quantityBreaks.OrderBy(b => b.FromQuantity).ToList();

    public void SetQuantityBreaks(IEnumerable<(decimal FromQuantity, QuantityBreakKind Kind, decimal Value)> breaks)
    {
        var validated = Prices.Breaks(breaks);
        _quantityBreaks.Clear();
        _quantityBreaks.AddRange(validated);
    }

    public static Item Create(ItemDetails details)
    {
        var item = new Item { Id = Guid.CreateVersion7(), IsActive = true };
        item.Update(details);
        return item;
    }

    public void Update(ItemDetails details)
    {
        ArgumentNullException.ThrowIfNull(details);
        EnsureRetainageKept(details);
        var codes = Codes;
        Name = NormalizeName(details.Name);
        Type = Enum.IsDefined(details.Type) ? details.Type : throw new DomainException("item.type_invalid", $"Unknown item type {details.Type}.");
        Description = Text.Optional(details.Description, 1000, "item.description_too_long", "Description");
        Rate = SalesLine.ValidRate(details.Rate);
        Barcode = NormalizeBarcode(details.Barcode);
        if (details.Category is not null)
            Category = Text.Optional(details.Category, 50, "item.category_too_long", "Category");
        if (details.Weight is { } weight)
            Weight = Measure(weight, "weight");
        if (details.Volume is { } volume)
            Volume = Measure(volume, "volume");
        if (details.Unit is not null)
            Unit = Text.Optional(details.Unit, MaxUnitLength, "item.unit_too_long", "Unit");
        if (details.Units is not null)
            SetUnits(details.Units);
        else if (_units.Any(u => string.Equals(u.Name, Unit, StringComparison.OrdinalIgnoreCase)))
            throw new DomainException("item.unit_duplicate", $"{Name} already has a unit called \"{Unit}\".");
        if (details.OtherBarcodes is not null)
            SetOtherBarcodes(details.OtherBarcodes);
        CheckCodes(codes);
        if (details.PackUnit is not null)
        {
            PackUnit = Text.Optional(details.PackUnit, MaxUnitLength, "item.unit_too_long", "Pack");
            PackSize = PackUnit is null ? null
                : details.PackSize is { } size && size > 1m && size <= 1_000_000m && decimal.Round(size, SalesLine.Precision) == size ? size
                : throw new DomainException("item.pack_size", $"Say how many units come in a {PackUnit}: more than one, to four decimals.");
        }
        if (details.MinimumOrder is { } minimum)
            MinimumOrder = minimum == 0m ? null
                : minimum > 0m && minimum <= SalesLine.MaxRateOrQuantity && decimal.Round(minimum, SalesLine.Precision) == minimum ? minimum
                : throw new DomainException("item.minimum_order", "The minimum order is a quantity above zero, to four decimals (0 for none).");
        if (details.SellsInWholePacks is { } whole)
            SellsInWholePacks = whole;
        if (SellsInWholePacks && PackSize is null)
            throw new DomainException("item.whole_packs_without_pack", $"Say what {Name} is packed in (the pack and how many to a pack) before selling it only in whole packs.");
        Taxable = details.Taxable;
        PreferredVendorId = details.PreferredVendorId is { } vendor && vendor != Guid.Empty ? vendor : null;
        IncomeAccountId = details.IncomeAccountId == Guid.Empty
            ? throw new DomainException("item.income_account_required", "Choose the income account this item's sales are counted in.")
            : details.IncomeAccountId;
        PurchaseCost = details.PurchaseCost is >= 0m && decimal.Round(details.PurchaseCost, SalesLine.Precision) == details.PurchaseCost
            ? details.PurchaseCost
            : throw new DomainException("item.cost_invalid", "The purchase cost must be zero or more, with up to 4 decimal places.");

        if (!HasComponents(Type))
            _components.Clear();
        if (!IsInventory)
        {
            (InventoryAssetAccountId, CostAccountId, ReorderPoint, ReorderQuantity, LeadTimeDays) = (null, null, null, null, null);
            CostMethod = InventoryCostMethod.Fifo;
            Tracking = Inventory.ItemTracking.None;
            AutoBuild = false;
            SellShort = ShortStock.Company;
            return;
        }

        Tracking = Enum.IsDefined(details.Tracking) ? details.Tracking : throw new DomainException("item.tracking_invalid", "Unknown lot or serial tracking.");
        AutoBuild = details.AutoBuild && Type == ItemType.Assembly
            ? Tracking == Inventory.ItemTracking.None
                ? true
                : throw new DomainException("item.auto_build_tracked", "Automatic builds need an assembly without lot or serial numbers: there'd be no numbers to give the units built.")
            : false;

        CostMethod = Enum.IsDefined(details.CostMethod) ? details.CostMethod : throw new DomainException("item.cost_method_invalid", "Unknown costing method.");
        SellShort = !Enum.IsDefined(details.SellShort)
            ? throw new DomainException("item.short_stock_invalid", "Unknown setting for selling more than is on hand.")
            : details.SellShort == ShortStock.Allow && Tracking != Inventory.ItemTracking.None
                ? throw new DomainException("item.short_stock_tracked", "Items with lot or serial numbers can't be sold beyond what's on hand: every unit sold needs its number.")
                : details.SellShort;

        InventoryAssetAccountId = details.InventoryAssetAccountId is { } asset && asset != Guid.Empty
            ? asset
            : throw new DomainException("item.asset_account_required", "Choose the inventory asset account for this item.");
        CostAccountId = details.CostAccountId is { } cost && cost != Guid.Empty
            ? cost
            : throw new DomainException("item.cost_account_required", "Choose the cost of goods sold account for this item.");
        ReorderPoint = details.ReorderPoint switch
        {
            null => null,
            < 0m => throw new DomainException("item.reorder_point_invalid", "The reorder point can't be negative."),
            { } r when decimal.Round(r, SalesLine.Precision) != r => throw new DomainException("item.reorder_point_invalid", "The reorder point can have up to 4 decimal places."),
            { } r => r,
        };
        ReorderQuantity = details.ReorderQuantity switch
        {
            null => null,
            <= 0m => throw new DomainException("item.reorder_quantity_invalid", "The quantity to reorder must be more than zero (leave it blank to order back up to the reorder point)."),
            { } q when decimal.Round(q, SalesLine.Precision) != q => throw new DomainException("item.reorder_quantity_invalid", "The quantity to reorder can have up to 4 decimal places."),
            { } q => q,
        };
        LeadTimeDays = details.LeadTimeDays switch
        {
            null => null,
            < 0 or > 365 => throw new DomainException("item.lead_time_invalid", "The lead time is from 0 to 365 days."),
            { } d => d,
        };
    }

    /// <summary>The item retainage is held with stays a service on its account.</summary>
    public void EnsureRetainageKept(ItemDetails details)
    {
        ArgumentNullException.ThrowIfNull(details);
        if (IsRetainage && (details.Type != Type || details.IncomeAccountId != IncomeAccountId))
            throw new DomainException("item.retainage_locked", $"{Name} holds retainage back on progress invoices, so its type and account can't change. Its name can.");
    }

    /// <summary>Only the name (a merged duplicate's "(merged)"); other details go through Update.</summary>
    public void Rename(string name) => Name = NormalizeName(name);

    /// <summary>Makes this the item retainage is held with. Only a service on an other current asset account.</summary>
    public void MarkRetainage(Account account)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (Type != ItemType.Service || account.Id != IncomeAccountId || account.Type != AccountType.OtherCurrentAsset)
            throw new DomainException("item.retainage_account", "Retainage is held with a service on an other current asset account.");
        IsRetainage = true;
    }

    public void Deactivate() => IsActive = false;

    public void Reactivate() => IsActive = true;

    /// <summary>
    /// Sales post to income accounts (income or other income). A service or non-stock item may instead post to an other
    /// current liability: money taken now for something given later, such as gift cards, which a negative line on a later
    /// sale redeems.
    /// </summary>
    public static void EnsureIncomeAccount(Account account, ItemType? type = null)
    {
        ArgumentNullException.ThrowIfNull(account);
        // Gift cards post to a liability; retainage held on progress invoices to an other current asset (C338).
        var otherAllowed = type is ItemType.Service or ItemType.NonInventory && account.Type is AccountType.OtherCurrentLiability or AccountType.OtherCurrentAsset;
        if (account.Type.ClassOf() != AccountClass.Income && !otherAllowed)
            throw new DomainException("item.income_account_type", type is ItemType.Service or ItemType.NonInventory
                ? $"'{account.Name}' isn't an income account (or an other current liability, for gift cards and the like, or an other current asset, for retainage)."
                : $"'{account.Name}' isn't an income account.");
        if (!account.IsActive)
            throw new DomainException("item.income_account_inactive", $"'{account.Name}' is inactive.");
    }

    /// <summary>Inventory is held in an asset account (other current asset, usually "Inventory Asset").</summary>
    public static void EnsureInventoryAssetAccount(Account account)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (account.Type != AccountType.OtherCurrentAsset)
            throw new DomainException("item.asset_account_type", $"'{account.Name}' isn't an other current asset account.");
        if (!account.IsActive)
            throw new DomainException("item.asset_account_inactive", $"'{account.Name}' is inactive.");
    }

    /// <summary>The cost of sales goes to a cost of goods sold (or expense) account.</summary>
    public static void EnsureCostAccount(Account account)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (account.Type.ClassOf() != AccountClass.Expense)
            throw new DomainException("item.cost_account_type", $"'{account.Name}' isn't a cost of goods sold or expense account.");
        if (!account.IsActive)
            throw new DomainException("item.cost_account_inactive", $"'{account.Name}' is inactive.");
    }

    /// <summary>What codes on bins and warehouses start with (L25 I4), so no product's may.</summary>
    public const string PlaceCodePrefix = "OBP:";

    /// <summary>Trimmed; printable characters only, up to 50, and not a place's code; null when blank.</summary>
    public static string? NormalizeBarcode(string? barcode)
    {
        var code = barcode?.Trim();
        if (string.IsNullOrEmpty(code))
            return null;
        if (code.Length > 50 || code.Any(c => c < ' ' || c > '~'))
            throw new DomainException("item.barcode_invalid", "A barcode is up to 50 plain characters (letters, digits and symbols).");
        if (code.StartsWith(PlaceCodePrefix, StringComparison.OrdinalIgnoreCase))
            throw new DomainException("item.barcode_place", $"Codes starting {PlaceCodePrefix} are for the labels of bins and warehouses. Give the product another barcode.");
        return code;
    }

    public static string NormalizeName(string? name) =>
        Text.Optional(name, 100, "item.name_too_long", "Item name")
        ?? throw new DomainException("item.name_required", "An item needs a name.");
}

/// <summary>What the item panel on a document changes (L20 E5); see <c>ItemService.QuickChangeAsync</c>.</summary>
public sealed record ItemQuickChange(string Name, string? Description, decimal Rate, bool Taxable, Guid IncomeAccountId, string? Category, bool Active);

/// <param name="InventoryAssetAccountId">Tracked items only, like <paramref name="CostAccountId"/>, <paramref name="ReorderPoint"/> and <paramref name="CostMethod"/>.</param>
public sealed record ItemDetails(
    string Name,
    ItemType Type,
    Guid IncomeAccountId,
    decimal Rate = 0m,
    string? Description = null,
    bool Taxable = true,
    Guid? InventoryAssetAccountId = null,
    Guid? CostAccountId = null,
    decimal? ReorderPoint = null,
    decimal PurchaseCost = 0m,
    InventoryCostMethod CostMethod = InventoryCostMethod.Fifo,
    Inventory.ItemTracking Tracking = Inventory.ItemTracking.None,
    string? Barcode = null,
    bool AutoBuild = false,
    ShortStock SellShort = ShortStock.Company,
    Guid? PreferredVendorId = null,
    decimal? ReorderQuantity = null,
    int? LeadTimeDays = null,
    string? Category = null,
    decimal? Weight = null,
    decimal? Volume = null,
    string? Unit = null,
    string? PackUnit = null,
    decimal? PackSize = null,
    // L17 W3: the item's other units; null leaves them as they are, an empty list removes them.
    IReadOnlyList<ItemUnit>? Units = null,
    // L17 W4: the least ordered at once, in base units (null leaves it, 0 clears it), and whether it sells only in whole packs (null leaves it).
    decimal? MinimumOrder = null,
    bool? SellsInWholePacks = null,
    // L25: other codes the item goes by; null leaves them as they are, an empty list removes them.
    IReadOnlyList<ItemBarcode>? OtherBarcodes = null);
