using System.Globalization;
using OpenBook.Domain.Common;

namespace OpenBook.Domain.Sales;

/// <summary>
/// What a customer calls one of your items (L17 W4): their item number and their description. Their description starts
/// the item's lines on their documents; their number prints beside it. One per customer and item.
/// </summary>
public sealed class CustomerItem
{
    public const int MaxNumberLength = 50;
    public const int MaxDescriptionLength = 1000;

    /// <summary>The most a customer can have, so a page or an upload stays a sensible size.</summary>
    public const int MaxPerCustomer = 5000;

    private CustomerItem() { }

    public Guid Id { get; private set; }
    public Guid CustomerId { get; private set; }
    public Guid ItemId { get; private set; }

    /// <summary>Their item number or part number; null when only the description is theirs.</summary>
    public string? Number { get; private set; }

    /// <summary>Their description, used in place of the item's on their documents; null to keep the item's.</summary>
    public string? Description { get; private set; }

    public static CustomerItem Create(Guid customerId, Guid itemId, string? number, string? description)
    {
        var made = new CustomerItem { Id = Guid.CreateVersion7(), CustomerId = customerId, ItemId = itemId };
        made.Update(number, description);
        return made;
    }

    /// <summary>Both blank is refused: remove the record instead.</summary>
    public void Update(string? number, string? description)
    {
        var cleanNumber = Text.Optional(number, MaxNumberLength, "customer_item.number_too_long", "Their item number");
        var cleanDescription = Text.Optional(description, MaxDescriptionLength, "customer_item.description_too_long", "Their description");
        if (cleanNumber is null && cleanDescription is null)
            throw new DomainException("customer_item.empty", "Give their item number, their description, or both.");
        Number = cleanNumber;
        Description = cleanDescription;
    }
}

/// <summary>One row of a customer's item numbers, as entered: blank number and description remove it.</summary>
public sealed record CustomerItemDraft(Guid ItemId, string? Number, string? Description);

/// <summary>An item a document asks for too little of, or in part packs (L17 W4).</summary>
/// <param name="Wanted">The item's total on the document, in base units.</param>
/// <param name="Minimum">Its minimum order when that's what's short of; else null.</param>
/// <param name="UpToPacks">The quantity rounded up to whole packs when it isn't whole packs; else null.</param>
public sealed record OrderQuantityProblem(Item Item, decimal Wanted, decimal? Minimum, decimal? UpToPacks)
{
    /// <summary>"Widget: 30 each, below the minimum order of 48." / "… isn't whole cartons of 24 (next is 48)."</summary>
    public string Describe()
    {
        var c = CultureInfo.CurrentCulture;
        string Q(decimal q) => q.ToString("#,##0.####", c) + (Item.Unit is { } u ? " " + u : "");
        var parts = new List<string>();
        if (Minimum is { } minimum)
            parts.Add($"below the minimum order of {Q(minimum)}");
        if (UpToPacks is { } packs)
            parts.Add($"not whole {Item.Plural(Item.PackUnit!)} of {Item.PackSize!.Value.ToString("#,##0.####", c)} (next is {Q(packs)})");
        return $"{Item.Name}: {Q(Wanted)}, {string.Join("; ", parts)}.";
    }
}

/// <summary>Minimum orders and case packs (L17 W4): what a document's lines ask for against them. Only ever warns.</summary>
public static class OrderQuantities
{
    /// <summary>
    /// The items <paramref name="lines"/> (item and base quantity, several lines of an item added together) want less of
    /// than their minimum order, or not in whole packs when they sell only in whole packs; by name. Unknown items and
    /// quantities of zero or less (returns, corrections) are left out.
    /// </summary>
    public static IReadOnlyList<OrderQuantityProblem> Problems(IEnumerable<(Guid ItemId, decimal Quantity)> lines, IReadOnlyDictionary<Guid, Item> items)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(items);
        var problems = new List<OrderQuantityProblem>();
        foreach (var (itemId, wanted) in lines.GroupBy(l => l.ItemId).Select(g => (g.Key, g.Sum(l => l.Quantity))))
        {
            if (wanted <= 0m || !items.TryGetValue(itemId, out var item))
                continue;
            var minimum = item.MinimumOrder is { } m && wanted < m ? m : (decimal?)null;
            // The next quantity that would do: whole packs, and the minimum too.
            var packs = item.SellsInWholePacks && item.PackSize is { } size && wanted % size != 0m ? item.UpToPacks(Math.Max(wanted, minimum ?? 0m)) : (decimal?)null;
            if (minimum is not null || packs is not null)
                problems.Add(new OrderQuantityProblem(item, wanted, minimum, packs));
        }

        return [.. problems.OrderBy(p => p.Item.Name, StringComparer.CurrentCultureIgnoreCase)];
    }
}
