using System.Globalization;
using OpenBook.Domain.Common;
using OpenBook.Domain.Sales;

namespace OpenBook.Domain.Pricing;

/// <summary>How a calculated price is tidied. Applied only when a level, break or rule changed the price.</summary>
public enum PriceRounding
{
    None,
    Cent,
    FiveCents,
    TenCents,
    Dollar,

    /// <summary>To the nearest price ending in .99 (12.40 → 11.99, 12.60 → 12.99).</summary>
    NinetyNine,
}

public enum PriceLevelKind
{
    /// <summary>Every item's price moved by one percentage (negative for a discount).</summary>
    FixedPercent,

    /// <summary>A set price for listed items; others keep their own price.</summary>
    PerItem,
}

/// <summary>How a per item price list changes an item's price (L20 E8).</summary>
public enum PriceLevelLineKind
{
    /// <summary>Charge exactly <see cref="PriceLevelItem.Value"/>.</summary>
    Price,

    /// <summary>Take this percentage off the price before the list (negative to add).</summary>
    PercentOff,

    /// <summary>Take this amount off the unit price before the list (negative to add).</summary>
    AmountOff,

    /// <summary>Keep the price before the list: a line that only changes custom field values (L20 E9).</summary>
    Unchanged,
}

/// <summary>One item on a per item price list, as given to <see cref="PriceLevel.SetLines"/>.</summary>
/// <param name="Fields">The item custom field values this list gives (field id → stored value; L20 E9), checked by the
/// service. Null: none for <see cref="PriceLevel.SetLines"/>, the line's own kept for <see cref="PriceLevel.PutLines"/>.</param>
public sealed record PriceLevelLine(Guid ItemId, PriceLevelLineKind Kind, decimal Value, IReadOnlyDictionary<Guid, string>? Fields = null)
{
    public static PriceLevelLine SetPrice(Guid itemId, decimal price) => new(itemId, PriceLevelLineKind.Price, price);
}

public sealed class PriceLevelItem
{
    private PriceLevelItem() { }

    internal PriceLevelItem(Guid itemId, PriceLevelLineKind kind, decimal value, IReadOnlyDictionary<Guid, string>? fields) =>
        (ItemId, Kind, Value, Fields) = (itemId, kind, value, fields is { Count: > 0 } ? new Dictionary<Guid, string>(fields) : Empty);

    private static readonly IReadOnlyDictionary<Guid, string> Empty = new Dictionary<Guid, string>();

    public Guid ItemId { get; private set; }

    public PriceLevelLineKind Kind { get; private set; }

    /// <summary>The price, or the percent or amount taken off, by <see cref="Kind"/>.</summary>
    public decimal Value { get; private set; }

    /// <summary>The set price, or null when the line takes something off the price before it.</summary>
    public decimal? Price => Kind == PriceLevelLineKind.Price ? Value : null;

    /// <summary>Item custom field values for customers on this list (field id → stored value; L20 E9): labels only.</summary>
    public IReadOnlyDictionary<Guid, string> Fields { get; private set; } = Empty;

    /// <summary>The item's price on this list, from the price before it (the item's own, or the base list's).</summary>
    public decimal PriceFrom(decimal before) => Math.Max(0m, Kind switch
    {
        PriceLevelLineKind.PercentOff => before * (100m - Value) / 100m,
        PriceLevelLineKind.AmountOff => before - Value,
        PriceLevelLineKind.Unchanged => before,
        _ => Value,
    });

    public PriceLevelLine ToLine() => new(ItemId, Kind, Value, Fields);
}

/// <summary>
/// The text a price list line is written as in spreadsheets and CSV files: "12.50" (a price), "10% off", "2.50 off";
/// "-10%" also reads as 10% off and "+5%" as 5% more.
/// </summary>
public static class PriceLevelLines
{
    public static string Format(PriceLevelLineKind kind, decimal value) => kind switch
    {
        PriceLevelLineKind.PercentOff => string.Create(CultureInfo.InvariantCulture, $"{value:0.####}% off"),
        PriceLevelLineKind.AmountOff => string.Create(CultureInfo.InvariantCulture, $"{value:0.00##} off"),
        PriceLevelLineKind.Unchanged => string.Empty,
        _ => string.Create(CultureInfo.InvariantCulture, $"{value:0.00##}"),
    };

    /// <summary>Null when the text isn't a price or an adjustment.</summary>
    public static (PriceLevelLineKind Kind, decimal Value)? Parse(string? text)
    {
        var t = (text ?? string.Empty).Trim().Replace("$", "", StringComparison.Ordinal).Replace(",", "", StringComparison.Ordinal);
        var off = t.EndsWith("off", StringComparison.OrdinalIgnoreCase);
        if (off)
            t = t[..^3].TrimEnd();
        var percent = t.EndsWith('%');
        if (percent)
            t = t[..^1].TrimEnd();
        if (t.Length == 0 || !decimal.TryParse(t, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number))
            return null;
        if (percent)
            return (PriceLevelLineKind.PercentOff, off ? number : -number);
        return off ? (PriceLevelLineKind.AmountOff, number) : (PriceLevelLineKind.Price, number);
    }
}

/// <summary>
/// A customer's pricing baseline, such as "Wholesale" or "Gold": assigned on the customer and applied to every
/// automatically priced line before quantity breaks and price rules. Deactivated, never deleted.
/// </summary>
public sealed class PriceLevel
{
    private readonly List<PriceLevelItem> _items = [];

    private PriceLevel() => Name = string.Empty;

    public Guid Id { get; private set; }

    /// <summary>Unique, ignoring case.</summary>
    public string Name { get; private set; }

    public PriceLevelKind Kind { get; private set; }

    /// <summary>Fixed percent levels: the change, e.g. -10 for 10% off, 5 for 5% more.</summary>
    public decimal Percent { get; private set; }

    /// <summary>
    /// Per item levels (L20 E10): the list this one builds on. Items it doesn't list take the base's price (and its base's,
    /// see <see cref="PriceLevels.Chain"/>), and its percent and amount lines are taken off that price. Null: the list price.
    /// </summary>
    public Guid? BasedOnId { get; private set; }

    public bool IsActive { get; private set; }

    public IReadOnlyList<PriceLevelItem> Items => _items;

    public static PriceLevel Create(string name, PriceLevelKind kind, decimal percent = 0m, Guid? basedOnId = null)
    {
        var level = new PriceLevel { Id = Guid.CreateVersion7(), IsActive = true };
        level.Update(name, kind, percent, basedOnId);
        return level;
    }

    /// <param name="basedOnId">Per item levels only; the service checks the chain (<see cref="PriceLevels.CheckBase"/>).</param>
    public void Update(string name, PriceLevelKind kind, decimal percent, Guid? basedOnId = null)
    {
        basedOnId = basedOnId == Guid.Empty ? null : basedOnId;
        if (basedOnId is not null && kind != PriceLevelKind.PerItem)
            throw new DomainException("pricing.base_per_item_only", "Only a per item price list can be based on another list.");
        if (basedOnId is not null && basedOnId == Id)
            throw new DomainException("pricing.base_loop", "A price list can't be based on itself.");
        BasedOnId = basedOnId;
        Name = Text.Optional(name, 100, "pricing.level_name_too_long", "Price level name")
            ?? throw new DomainException("pricing.level_name_required", "A price level needs a name.");
        Kind = Enum.IsDefined(kind) ? kind : throw new DomainException("pricing.level_kind_invalid", $"Unknown price level kind {kind}.");
        Percent = kind == PriceLevelKind.FixedPercent ? Prices.ValidPercent(percent) : 0m;
        if (kind == PriceLevelKind.FixedPercent)
            _items.Clear();
    }

    /// <summary>Per item levels: replaces every item price with a set price.</summary>
    public void SetItemPrices(IEnumerable<(Guid ItemId, decimal Price)> prices)
    {
        ArgumentNullException.ThrowIfNull(prices);
        SetLines(prices.Select(p => PriceLevelLine.SetPrice(p.ItemId, p.Price)));
    }

    /// <summary>Per item levels: replaces every line. Items not given go back to their own price.</summary>
    public void SetLines(IEnumerable<PriceLevelLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (Kind != PriceLevelKind.PerItem)
            throw new DomainException("pricing.level_not_per_item", "Only per item price levels list item prices.");
        var list = lines.ToList();
        if (list.GroupBy(p => p.ItemId).Any(g => g.Count() > 1))
            throw new DomainException("pricing.level_duplicate_item", "An item appears twice in the price level.");
        foreach (var line in list)
            Check(line);
        _items.Clear();
        _items.AddRange(list.Select(l => new PriceLevelItem(l.ItemId, l.Kind, l.Value, l.Fields)));
    }

    /// <summary>Per item levels: adds these lines, replacing any for the same items; the rest stay.</summary>
    public void PutLines(IEnumerable<PriceLevelLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var given = lines.Select(l => l.Fields is null && LineFor(l.ItemId) is { } had ? l with { Fields = had.Fields } : l).ToList();
        var ids = given.Select(l => l.ItemId).ToHashSet();
        SetLines([.. _items.Where(i => !ids.Contains(i.ItemId)).Select(i => i.ToLine()), .. given]);
    }

    /// <summary>Per item levels: takes these items off the list, so they go back to their own price.</summary>
    public void RemoveItems(IEnumerable<Guid> itemIds)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        var ids = itemIds.ToHashSet();
        _items.RemoveAll(i => ids.Contains(i.ItemId));
    }

    public PriceLevelItem? LineFor(Guid itemId) => _items.FirstOrDefault(i => i.ItemId == itemId);

    private static void Check(PriceLevelLine line)
    {
        if (line.ItemId == Guid.Empty)
            throw new DomainException("pricing.level_item_required", "Choose an item for each line of the price level.");
        switch (line.Kind)
        {
            case PriceLevelLineKind.Price:
                Prices.ValidPrice(line.Value);
                break;
            case PriceLevelLineKind.PercentOff:
                if (line.Value is > 100m or < -1000m || decimal.Round(line.Value, SalesLine.Precision) != line.Value)
                    throw new DomainException("pricing.percent_off_invalid", "A percentage off runs from 100 (free) down to -1000 (ten times more), with up to 4 decimal places.");
                break;
            case PriceLevelLineKind.AmountOff:
                if (Math.Abs(line.Value) > Money.MaxAmount || decimal.Round(line.Value, SalesLine.Precision) != line.Value)
                    throw new DomainException("pricing.amount_precision", "Amounts can have at most 4 decimal places.");
                break;
            case PriceLevelLineKind.Unchanged:
                if (line.Fields is not { Count: > 0 })
                    throw new DomainException("pricing.level_line_empty", "A line that keeps the price needs a field value; otherwise remove it.");
                break;
            default:
                throw new DomainException("pricing.level_line_kind_invalid", $"Unknown price level line {line.Kind}.");
        }
    }

    public void Deactivate() => IsActive = false;

    public void Reactivate() => IsActive = true;
}

/// <summary>Price lists based on other lists (L20 E10): the chain a customer's list reaches, and the checks on it.</summary>
public static class PriceLevels
{
    /// <summary>The most lists in one chain: a customer's list, its base and the base's base.</summary>
    public const int MaxChain = 3;

    /// <summary>The list and the lists it's based on, in order (the list first); stops at a missing list or a repeat.</summary>
    public static IReadOnlyList<PriceLevel> Chain(PriceLevel level, IEnumerable<PriceLevel> all)
    {
        ArgumentNullException.ThrowIfNull(level);
        ArgumentNullException.ThrowIfNull(all);
        var byId = all.GroupBy(l => l.Id).ToDictionary(g => g.Key, g => g.First());
        var chain = new List<PriceLevel> { level };
        while (chain[^1].BasedOnId is { } next && byId.TryGetValue(next, out var basis) && chain.All(l => l.Id != basis.Id) && chain.Count < MaxChain)
            chain.Add(basis);
        return chain;
    }

    /// <summary>The item field values a chain gives an item (E9 values follow E10's order): each field from the first list that has it.</summary>
    public static IReadOnlyDictionary<Guid, string> Fields(IReadOnlyList<PriceLevel> chain, Guid itemId)
    {
        ArgumentNullException.ThrowIfNull(chain);
        var values = new Dictionary<Guid, string>();
        foreach (var level in chain.Where(l => l.Kind == PriceLevelKind.PerItem))
        {
            foreach (var (fieldId, value) in level.LineFor(itemId)?.Fields ?? new Dictionary<Guid, string>())
                values.TryAdd(fieldId, value);
        }

        return values;
    }

    /// <summary>
    /// Checks <paramref name="level"/> being based on <paramref name="basedOnId"/>: the base exists and is active, isn't the
    /// list itself or one built on it, and no chain through the list grows past <see cref="MaxChain"/> lists.
    /// </summary>
    public static void CheckBase(PriceLevel level, Guid? basedOnId, IReadOnlyCollection<PriceLevel> all)
    {
        ArgumentNullException.ThrowIfNull(level);
        ArgumentNullException.ThrowIfNull(all);
        if (basedOnId is not { } baseId || baseId == Guid.Empty)
            return;
        if (baseId == level.Id)
            throw new DomainException("pricing.base_loop", "A price list can't be based on itself.");
        var byId = all.Where(l => l.Id != level.Id).GroupBy(l => l.Id).ToDictionary(g => g.Key, g => g.First());
        if (!byId.TryGetValue(baseId, out var basis))
            throw new EntityNotFoundException("price_level", baseId);
        if (!basis.IsActive)
            throw new DomainException("pricing.base_inactive", $"Price list '{basis.Name}' is inactive.");

        // Down from the base: a loop back to this list, and how many lists lie below.
        var below = 0;
        var seen = new HashSet<Guid>();
        for (var at = basis; ;)
        {
            if (!seen.Add(at.Id))
                break;
            below++;
            if (at.BasedOnId is not { } next)
                break;
            if (next == level.Id)
                throw new DomainException("pricing.base_loop", $"'{basis.Name}' is already based on '{level.Name}', so '{level.Name}' can't be based on it.");
            if (!byId.TryGetValue(next, out var deeper))
                break;
            at = deeper;
        }

        // Up from this list: the longest run of lists built on it.
        int Above(Guid id, int depth) => depth > MaxChain ? depth
            : byId.Values.Where(l => l.BasedOnId == id).Select(l => Above(l.Id, depth + 1)).DefaultIfEmpty(depth).Max();
        if (Above(level.Id, 0) + 1 + below > MaxChain)
            throw new DomainException("pricing.base_too_deep", $"A price list can build on at most {MaxChain - 1} others in a row (a list, its base and the base's base).");
    }
}

public enum PriceAdjustment
{
    /// <summary>Change by a percentage of the price so far (negative for a discount).</summary>
    Percent,

    /// <summary>Change by an amount per unit (negative for a discount).</summary>
    Amount,

    /// <summary>Charge exactly this unit price.</summary>
    SetPrice,
}

public enum RuleCustomers
{
    All,
    Customers,
    PriceLevels,
}

public enum RuleTargetKind
{
    Item,
    Customer,
    PriceLevel,
}

public sealed class PriceRuleTarget
{
    private PriceRuleTarget() { }

    internal PriceRuleTarget(RuleTargetKind kind, Guid targetId) => (Kind, TargetId) = (kind, targetId);

    public RuleTargetKind Kind { get; private set; }
    public Guid TargetId { get; private set; }
}

/// <param name="Items">Empty for every item.</param>
/// <param name="Targets">The customers or price levels, when <paramref name="Customers"/> isn't All.</param>
public sealed record PriceRuleDetails(
    string Name,
    PriceAdjustment Adjustment,
    decimal Value,
    IReadOnlyCollection<Guid> Items,
    RuleCustomers Customers = RuleCustomers.All,
    IReadOnlyCollection<Guid>? Targets = null,
    DateOnly? StartsOn = null,
    DateOnly? EndsOn = null,
    decimal? MinQuantity = null,
    decimal? MaxQuantity = null,
    int Priority = 100,
    bool IsExclusive = false,
    PriceRounding? Rounding = null);

/// <summary>
/// A promotion or exception: when its conditions hold (items, customers or price levels, quantity range, dates),
/// it adjusts the price after the customer's level and quantity break. Non-exclusive rules apply one after another
/// in priority order (lowest number first); if any exclusive rule matches, only exclusive rules count and the one
/// giving the lowest price wins. Deactivated, never deleted.
/// </summary>
public sealed class PriceRule
{
    private readonly List<PriceRuleTarget> _targets = [];

    private PriceRule() => Name = string.Empty;

    public Guid Id { get; private set; }
    public string Name { get; private set; }
    public int Priority { get; private set; }
    public bool IsActive { get; private set; }
    public bool IsExclusive { get; private set; }
    public DateOnly? StartsOn { get; private set; }
    public DateOnly? EndsOn { get; private set; }
    public RuleCustomers Customers { get; private set; }
    public decimal? MinQuantity { get; private set; }
    public decimal? MaxQuantity { get; private set; }
    public PriceAdjustment Adjustment { get; private set; }
    public decimal Value { get; private set; }

    /// <summary>Overrides the company's rounding for prices this rule sets last; null uses the company's.</summary>
    public PriceRounding? Rounding { get; private set; }

    public IReadOnlyList<PriceRuleTarget> Targets => _targets;

    public bool AllItems => !_targets.Any(t => t.Kind == RuleTargetKind.Item);

    public static PriceRule Create(PriceRuleDetails details)
    {
        var rule = new PriceRule { Id = Guid.CreateVersion7(), IsActive = true };
        rule.Update(details);
        return rule;
    }

    public void Update(PriceRuleDetails details)
    {
        ArgumentNullException.ThrowIfNull(details);
        Name = Text.Optional(details.Name, 100, "pricing.rule_name_too_long", "Price rule name")
            ?? throw new DomainException("pricing.rule_name_required", "A price rule needs a name.");
        Adjustment = Enum.IsDefined(details.Adjustment) ? details.Adjustment : throw new DomainException("pricing.adjustment_invalid", "Unknown adjustment.");
        Value = details.Adjustment switch
        {
            PriceAdjustment.Percent => Prices.ValidPercent(details.Value),
            PriceAdjustment.SetPrice => Prices.ValidPrice(details.Value),
            _ => decimal.Round(details.Value, SalesLine.Precision) == details.Value ? details.Value
                : throw new DomainException("pricing.amount_precision", "Amounts can have at most 4 decimal places."),
        };
        Customers = Enum.IsDefined(details.Customers) ? details.Customers : throw new DomainException("pricing.customers_invalid", "Unknown customer scope.");
        if (details.StartsOn is { } start && details.EndsOn is { } end && end < start)
            throw new DomainException("pricing.dates_invalid", "The rule ends before it starts.");
        if (details.MinQuantity is < 0m || details.MaxQuantity is < 0m || details.MinQuantity > details.MaxQuantity)
            throw new DomainException("pricing.quantity_range_invalid", "Choose a minimum quantity no larger than the maximum, both zero or more.");
        if (details.Priority is < 0 or > 10_000)
            throw new DomainException("pricing.priority_invalid", "Priority is a number from 0 to 10,000; lower applies first.");
        if (details.Rounding is { } r && !Enum.IsDefined(r))
            throw new DomainException("pricing.rounding_invalid", "Unknown rounding.");

        var targets = details.Customers == RuleCustomers.All ? [] : (details.Targets ?? []).Distinct().ToList();
        if (details.Customers != RuleCustomers.All && targets.Count == 0)
            throw new DomainException("pricing.rule_targets_required", details.Customers == RuleCustomers.Customers ? "Choose the customers the rule is for." : "Choose the price levels the rule is for.");

        StartsOn = details.StartsOn;
        EndsOn = details.EndsOn;
        MinQuantity = details.MinQuantity;
        MaxQuantity = details.MaxQuantity;
        Priority = details.Priority;
        IsExclusive = details.IsExclusive;
        Rounding = details.Rounding;
        _targets.Clear();
        _targets.AddRange(details.Items.Distinct().Select(id => new PriceRuleTarget(RuleTargetKind.Item, id)));
        var kind = details.Customers == RuleCustomers.Customers ? RuleTargetKind.Customer : RuleTargetKind.PriceLevel;
        _targets.AddRange(targets.Select(id => new PriceRuleTarget(kind, id)));
    }

    public IReadOnlyList<Guid> TargetIds(RuleTargetKind kind) => _targets.Where(t => t.Kind == kind).Select(t => t.TargetId).ToList();

    /// <summary>Whether the rule applies to this sale.</summary>
    public bool Matches(Guid itemId, Guid? customerId, Guid? priceLevelId, DateOnly date, decimal quantity) =>
        Matches(itemId, customerId, priceLevelId is { } id ? [id] : [], date, quantity);

    /// <summary>
    /// Whether the rule applies to this sale, for a customer on <paramref name="priceLevelIds"/>: their list and the lists
    /// it's based on (L20 E10), so a rule aimed at a level also reaches lists based on it.
    /// </summary>
    public bool Matches(Guid itemId, Guid? customerId, IReadOnlyCollection<Guid> priceLevelIds, DateOnly date, decimal quantity) =>
        IsActive
        && (StartsOn is null || date >= StartsOn)
        && (EndsOn is null || date <= EndsOn)
        && (MinQuantity is null || quantity >= MinQuantity)
        && (MaxQuantity is null || quantity <= MaxQuantity)
        && (AllItems || _targets.Any(t => t.Kind == RuleTargetKind.Item && t.TargetId == itemId))
        && Customers switch
        {
            RuleCustomers.Customers => customerId is { } c && _targets.Any(t => t.Kind == RuleTargetKind.Customer && t.TargetId == c),
            RuleCustomers.PriceLevels => _targets.Any(t => t.Kind == RuleTargetKind.PriceLevel && priceLevelIds.Contains(t.TargetId)),
            _ => true,
        };

    public decimal Apply(decimal price) => Math.Max(0m, Adjustment switch
    {
        PriceAdjustment.Percent => price * (100m + Value) / 100m,
        PriceAdjustment.Amount => price + Value,
        _ => Value,
    });

    public string Describe() => Adjustment switch
    {
        PriceAdjustment.Percent => $"{Name} ({Prices.Signed(Value)}%)",
        PriceAdjustment.Amount => $"{Name} ({Prices.Signed(Value)})",
        _ => $"{Name} (price {Value:0.00##})",
    };

    public void Deactivate() => IsActive = false;

    public void Reactivate() => IsActive = true;
}

public enum QuantityBreakKind
{
    PercentOff,
    Price,
}

/// <summary>From <see cref="FromQuantity"/> units of the item on one document: a percentage off, or a unit price.</summary>
public sealed class QuantityBreak
{
    private QuantityBreak() { }

    internal QuantityBreak(decimal fromQuantity, QuantityBreakKind kind, decimal value) => (FromQuantity, Kind, Value) = (fromQuantity, kind, value);

    public decimal FromQuantity { get; private set; }
    public QuantityBreakKind Kind { get; private set; }
    public decimal Value { get; private set; }

    public string Describe() => Kind == QuantityBreakKind.PercentOff ? $"{FromQuantity:0.####}+ (-{Value:0.####}%)" : $"{FromQuantity:0.####}+ ({Value:0.00##} each)";
}

/// <param name="Steps">What changed the price, in order; empty when it's the item's own price.</param>
public sealed record PriceQuote(decimal ListPrice, decimal Price, IReadOnlyList<string> Steps)
{
    /// <summary>"Wholesale (-10%) + Spring sale (-5%)", or null for the list price.</summary>
    public string? Source => Steps.Count == 0 ? null : Common.TextCleaning.Cut(string.Join(" + ", Steps), MaxSourceLength);

    /// <summary>What a sales line holds of it: only a label, so it's cut rather than refusing the document.</summary>
    private const int MaxSourceLength = 200;

    /// <summary>
    /// The quote for one of <paramref name="unit"/> (L17 W3): its list price (its own, else the item's × its factor),
    /// moved by the same share as the item's (levels, breaks and rules); unchanged for the base unit.
    /// </summary>
    public PriceQuote InUnit(Sales.Item item, string? unit)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.UnitFor(unit).Name is not { } name)
            return this;
        var list = item.PriceIn(name);
        var price = ListPrice > 0m ? decimal.Round(list * Price / ListPrice, Sales.SalesLine.Precision, MidpointRounding.AwayFromZero) : list;
        return this with { ListPrice = list, Price = price };
    }
}

public static class Prices
{
    public const int MaxBreaks = 20;

    internal static decimal ValidPercent(decimal percent) =>
        percent is < -100m or > 1000m || decimal.Round(percent, SalesLine.Precision) != percent
            ? throw new DomainException("pricing.percent_invalid", "Percentages run from -100 to 1000, with up to 4 decimal places.")
            : percent;

    internal static decimal ValidPrice(decimal price) =>
        price < 0m || decimal.Round(price, SalesLine.Precision) != price
            ? throw new DomainException("pricing.price_invalid", "Prices must be zero or more, with up to 4 decimal places.")
            : price > Money.MaxAmount ? throw new DomainException("money.too_large", "That price is too large. Check it for a typing mistake.")
            : price;

    internal static string Signed(decimal value) => value >= 0m ? $"+{value:0.####}" : $"{value:0.####}";

    /// <summary>Validated, sorted breaks for an item; <see cref="Item.SetQuantityBreaks"/> stores them.</summary>
    public static IReadOnlyList<QuantityBreak> Breaks(IEnumerable<(decimal FromQuantity, QuantityBreakKind Kind, decimal Value)> breaks)
    {
        ArgumentNullException.ThrowIfNull(breaks);
        var list = breaks.ToList();
        if (list.Count > MaxBreaks)
            throw new DomainException("pricing.too_many_breaks", $"An item can have at most {MaxBreaks} quantity breaks.");
        foreach (var (from, kind, value) in list)
        {
            if (from <= 0m || decimal.Round(from, SalesLine.Precision) != from)
                throw new DomainException("pricing.break_quantity_invalid", "Quantity breaks start at a quantity above zero.");
            if (kind == QuantityBreakKind.PercentOff && (value is <= 0m or > 100m || decimal.Round(value, SalesLine.Precision) != value))
                throw new DomainException("pricing.break_percent_invalid", "A quantity break takes 0 to 100 percent off.");
            if (kind == QuantityBreakKind.Price)
                ValidPrice(value);
        }

        if (list.GroupBy(b => b.FromQuantity).Any(g => g.Count() > 1))
            throw new DomainException("pricing.break_duplicate", "Two quantity breaks start at the same quantity.");
        return list.OrderBy(b => b.FromQuantity).Select(b => new QuantityBreak(b.FromQuantity, b.Kind, b.Value)).ToList();
    }

    /// <summary>
    /// What a price list line did, for the price note: "Wholesale", "Smith (-10%)", "Smith (-2.50)"; a base's line says
    /// which list it reached the customer through (<paramref name="via"/>, L20 E10): "Wholesale (via Smith Special)".
    /// </summary>
    public static string Describe(PriceLevel level, PriceLevelItem line, string? via = null)
    {
        ArgumentNullException.ThrowIfNull(level);
        ArgumentNullException.ThrowIfNull(line);
        return line.Kind switch
        {
            PriceLevelLineKind.PercentOff => Via($"{level.Name} ({Signed(-line.Value)}%", via),
            PriceLevelLineKind.AmountOff => Via($"{level.Name} ({Signed(-line.Value)}", via),
            _ => via is null ? level.Name : $"{level.Name} (via {via})",
        };
    }

    /// <summary>Closes an open "Name (change" as "Name (change)" or "Name (change, via Top)".</summary>
    private static string Via(string open, string? via) => via is null ? open + ")" : $"{open}, via {via})";

    public static decimal Round(decimal price, PriceRounding rounding) => rounding switch
    {
        PriceRounding.Cent => decimal.Round(price, 2, MidpointRounding.AwayFromZero),
        PriceRounding.FiveCents => decimal.Round(price * 20m, MidpointRounding.AwayFromZero) / 20m,
        PriceRounding.TenCents => decimal.Round(price, 1, MidpointRounding.AwayFromZero),
        PriceRounding.Dollar => decimal.Round(price, 0, MidpointRounding.AwayFromZero),
        PriceRounding.NinetyNine => price < 0.5m ? decimal.Round(price, 2, MidpointRounding.AwayFromZero) : decimal.Round(price + 0.01m, 0, MidpointRounding.AwayFromZero) - 0.01m,
        _ => decimal.Round(price, SalesLine.Precision, MidpointRounding.AwayFromZero),
    };

    /// <summary>
    /// The one place prices are worked out (sales forms preview it; documents record it). In order: the item's price;
    /// the customer's price level; the item's quantity break for <paramref name="quantity"/> (all of the item on the
    /// document); then price rules (see <see cref="PriceRule"/>); then rounding (the deciding rule's, else the company's),
    /// only if something changed the price. Never below zero.
    /// </summary>
    public static PriceQuote Quote(
        Item item, PriceLevel? level, IEnumerable<PriceRule> rules, Guid? customerId, DateOnly date, decimal quantity, PriceRounding companyRounding) =>
        Quote(item, level is null ? [] : [level], rules, customerId, date, quantity, companyRounding);

    /// <summary>
    /// As above, with the customer's list and the lists it's based on (L20 E10, <see cref="PriceLevels.Chain"/>), the
    /// customer's first: from the deepest base up, each list's line for the item works on the price so far (a set price
    /// replaces it, a percent or amount is taken off it), so the customer's own line wins and items it doesn't list take
    /// the base's price. Rules aimed at any list of the chain apply.
    /// </summary>
    public static PriceQuote Quote(
        Item item, IReadOnlyList<PriceLevel> chain, IEnumerable<PriceRule> rules, Guid? customerId, DateOnly date, decimal quantity, PriceRounding companyRounding)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(chain);
        ArgumentNullException.ThrowIfNull(rules);
        var steps = new List<string>();
        var price = item.Rate;

        // An inactive customer's list counts as none, with its bases.
        var levels = chain.Count > 0 && chain[0].IsActive ? chain.TakeWhile(l => l.IsActive).ToList() : [];
        for (var i = levels.Count - 1; i >= 0; i--)
        {
            var level = levels[i];
            var via = i > 0 ? levels[0].Name : null;
            if (level.Kind == PriceLevelKind.FixedPercent && level.Percent != 0m)
            {
                price = price * (100m + level.Percent) / 100m;
                steps.Add(Via($"{level.Name} ({Signed(level.Percent)}%", via));
            }
            else if (level.Kind == PriceLevelKind.PerItem && level.LineFor(item.Id) is { } line && line.PriceFrom(price) is var levelPrice && levelPrice != price)
            {
                // A set price doesn't build on what the bases did.
                if (line.Kind == PriceLevelLineKind.Price)
                    steps.Clear();
                price = levelPrice;
                steps.Add(Describe(level, line, via));
            }
        }

        var levelIds = levels.Select(l => l.Id).ToList();

        if (item.QuantityBreaks.Where(b => quantity >= b.FromQuantity).MaxBy(b => b.FromQuantity) is { } tier)
        {
            // A break never raises the price: a per-unit break price above the level price is ignored.
            var broken = tier.Kind == QuantityBreakKind.PercentOff ? price * (100m - tier.Value) / 100m : Math.Min(price, tier.Value);
            if (broken != price)
            {
                price = broken;
                steps.Add($"Quantity {tier.Describe()}");
            }
        }

        var matching = rules.Where(r => r.Matches(item.Id, customerId, levelIds, date, quantity)).ToList();
        PriceRule? deciding = null;
        var exclusive = matching.Where(r => r.IsExclusive).ToList();
        if (exclusive.Count > 0)
        {
            // What the customer would pay, so a rule's own rounding counts; ties go the same way every time.
            var before = price;
            deciding = exclusive.OrderBy(r => Round(Math.Max(0m, r.Apply(before)), r.Rounding ?? companyRounding))
                .ThenBy(r => r.Priority).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).First();
            price = deciding.Apply(price);
            steps.Add(deciding.Describe());
        }
        else
        {
            foreach (var rule in matching.OrderBy(r => r.Priority).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase))
            {
                price = rule.Apply(price);
                steps.Add(rule.Describe());
                deciding = rule;
            }
        }

        price = Math.Max(0m, price);
        var lowered = price < item.Rate;
        var rounded = steps.Count == 0 || price == item.Rate ? item.Rate : Round(price, deciding?.Rounding ?? companyRounding);

        // A discount never ends above the list price, whatever the rounding would make of it.
        price = lowered && rounded > item.Rate ? Round(price, PriceRounding.Cent) : rounded;
        return new PriceQuote(item.Rate, decimal.Round(price, SalesLine.Precision, MidpointRounding.AwayFromZero), steps);
    }
}
