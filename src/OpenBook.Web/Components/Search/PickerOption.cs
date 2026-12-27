using System.Globalization;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Purchases;
using OpenBook.Domain.Sales;

namespace OpenBook.Web.Components.Search;

/// <summary>One choice in a <see cref="SearchSelect"/>.</summary>
/// <param name="Detail">Shown muted after the label and searched too (a description, an open balance...).</param>
/// <param name="Group">A heading the choice is listed under (an account class).</param>
/// <param name="Keywords">Searched but not shown (an account number, a company name).</param>
/// <param name="Price">Shown at the right and not searched (an item's price for the document's customer).</param>
public sealed record PickerOption(Guid Id, string Label, string? Detail = null, string? Group = null, string? Keywords = null, string? Price = null)
{
    /// <summary>What a scanner may read off it, with the unit each is for (L25): an exact one comes first and picks its unit.</summary>
    public IReadOnlyList<ItemCode> Codes { get; init; } = [];

    /// <summary>The code typed or scanned in full, or null.</summary>
    internal ItemCode? CodeFor(string typed) =>
        Codes.FirstOrDefault(c => string.Equals(c.Code, typed, StringComparison.OrdinalIgnoreCase)) ?? Codes.FirstOrDefault(c => Barcodes.Same(c.Code, typed));

    internal string Haystack { get; } = string.Join(' ', new[] { Label, Detail, Keywords }.Where(s => !string.IsNullOrEmpty(s)));
}

/// <summary>What a <see cref="SearchSelect"/> can add without leaving the form.</summary>
public enum QuickAddKind
{
    Customer,
    Vendor,
    Item,

    /// <summary>An expense account, from a bill's Category box (first-look review, 2026-12-21).</summary>
    Category,
}

/// <summary>A record <see cref="QuickAdd"/> made.</summary>
public sealed record QuickAdded(Guid Id, string Label, object Record)
{
    public QuickAdded(Customer customer)
        : this(customer?.Id ?? Guid.Empty, customer?.DisplayName ?? string.Empty, customer!)
    {
    }

    public QuickAdded(Vendor vendor)
        : this(vendor?.Id ?? Guid.Empty, vendor?.DisplayName ?? string.Empty, vendor!)
    {
    }

    public QuickAdded(Item item)
        : this(item?.Id ?? Guid.Empty, item?.Name ?? string.Empty, item!)
    {
    }

    public QuickAdded(Account account)
        : this(account?.Id ?? Guid.Empty, account?.Name ?? string.Empty, account!)
    {
    }
}

/// <summary>Search-as-you-type matching and the option lists the forms use.</summary>
public static class PickerOptions
{
    public const int MaxShown = 50;

    /// <summary>
    /// Options containing every word typed (anywhere in the label, detail or keywords, ignoring case and accents), best
    /// first: labels starting with what was typed, then labels with a word starting with it, then the rest, each in the
    /// original order. Everything (up to <paramref name="max"/>) when nothing is typed.
    /// </summary>
    public static IReadOnlyList<PickerOption> Filter(IReadOnlyList<PickerOption> options, string? query, int max = MaxShown)
    {
        ArgumentNullException.ThrowIfNull(options);
        var typed = (query ?? string.Empty).Trim();
        if (typed.Length == 0)
            return options.Take(max).ToList();

        var compare = CultureInfo.InvariantCulture.CompareInfo;
        const CompareOptions loose = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
        var words = typed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return options
            .Select((option, index) => (option, index))
            .Where(x => words.All(w => compare.IndexOf(x.option.Haystack, w, loose) >= 0))
            .OrderBy(x => x.option.Codes.Count > 0 && x.option.CodeFor(typed) is not null ? -1
                : compare.IsPrefix(x.option.Label, typed, loose) ? 0
                : x.option.Label.Split([' ', ':', '-', '(', '/'], StringSplitOptions.RemoveEmptyEntries).Any(part => compare.IsPrefix(part, words[0], loose)) ? 1
                : 2)
            .ThenBy(x => x.index)
            .Take(max)
            .Select(x => x.option)
            .ToList();
    }

    /// <summary>Sub-customers show the parent they belong to as the detail.</summary>
    public static IReadOnlyList<PickerOption> Customers(IEnumerable<Customer> customers)
    {
        var list = customers.ToList();
        var names = CustomerTree.FullNames(list);
        return list.Select(c =>
        {
            var parent = c.ParentId is { } p && names.TryGetValue(p, out var n) ? n : null;
            return new PickerOption(c.Id, c.DisplayName, parent, Keywords: string.Join(' ', new[] { c.CompanyName, c.Email, parent }.OfType<string>()));
        }).ToList();
    }

    public static IReadOnlyList<PickerOption> Vendors(IEnumerable<Vendor> vendors) =>
        vendors.Select(v => new PickerOption(v.Id, v.DisplayName, Keywords: string.Join(' ', new[] { v.CompanyName, v.Email, v.AccountNumber }.OfType<string>()))).ToList();

    public static IReadOnlyList<PickerOption> Items(IEnumerable<Item> items) => Items(items, null);

    /// <summary>
    /// Items with the price each would start at on the line (<paramref name="price"/> null for none shown). Scanning a unit's
    /// barcode (a case) finds the item too, and <c>SearchSelect.UnitScanned</c> puts the line in that unit.
    /// </summary>
    public static IReadOnlyList<PickerOption> Items(IEnumerable<Item> items, Func<Item, decimal?>? price) =>
        items.Select(i => new PickerOption(i.Id, i.Name, i.Description is { } d && d != i.Name ? d : null,
            Keywords: CodeWords(i),
            Price: price?.Invoke(i) is { } p ? Labels.Price(p) : null) { Codes = i.Codes }).ToList();

    /// <summary>
    /// An item's codes to search in, null for none. A retail code is given its 14 digits, which hold the 12 and 13 digit
    /// ways of writing it, so a scan finds it however it was entered (<see cref="Barcodes"/>).
    /// </summary>
    public static string? CodeWords(Item item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.Codes is { Count: > 0 } codes ? string.Join(' ', codes.Select(c => Barcodes.IsRetail(c.Code) ? Barcodes.Key(c.Code) : c.Code)) : null;
    }

    /// <summary>
    /// Accounts grouped by class, named as the chart shows them (with numbers when the company uses them). The account's
    /// description is searched too, so "fert" finds Supplies when its description says fertiliser (first-look review).
    /// </summary>
    public static IReadOnlyList<PickerOption> Accounts(IEnumerable<Account> accounts, ChartOfAccounts chart, bool useNumbers)
    {
        ArgumentNullException.ThrowIfNull(chart);
        return accounts.Select(a => new PickerOption(a.Id, Labels.AccountName(chart, a.Id, useNumbers), Group: Labels.For(a.Type.ClassOf()),
            Keywords: string.Join(' ', new[] { a.Number, a.Type.Describe(), a.Description }.OfType<string>()))).ToList();
    }
}
