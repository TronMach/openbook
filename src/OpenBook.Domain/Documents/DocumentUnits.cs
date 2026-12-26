using OpenBook.Domain.Common;
using OpenBook.Domain.Sales;

namespace OpenBook.Domain.Documents;

/// <summary>
/// What a unit printed on a vendor's paperwork ("CS", "EA") is of an item (L25 I3). An unknown one is never taken for single
/// ones: a case counted as one would put the stock and its cost wrong.
/// </summary>
public static class DocumentUnits
{
    // Each row is one unit: what to call it, then the ways vendors write it.
    private static readonly string[][] Names =
    [
        ["each", "ea", "pc", "pcs", "piece", "pieces", "unit", "units", "un", "single", "singles"],
        ["case", "cs", "cse", "ca", "cases"],
        ["box", "bx", "boxes"],
        ["pack", "pk", "pkg", "package", "packs", "packages"],
        ["carton", "ctn", "cartons"],
        ["dozen", "dz", "doz"],
        ["pallet", "plt", "pallets"],
        ["pair", "pr", "pairs"],
        ["bag", "bg", "bags"],
        ["bottle", "btl", "bottles"],
        ["roll", "rl", "rolls"],
        ["pound", "lb", "lbs", "pounds"],
        ["ounce", "oz", "ounces"],
        ["gallon", "gal", "gallons"],
        ["foot", "ft", "feet"],
    ];

    /// <summary>Units that hold several of a product.</summary>
    private static readonly HashSet<string> Holders = ["case", "box", "pack", "carton", "dozen", "pallet", "pair"];

    /// <summary>The unit in full ("CS" is a case); one not known here is given back as it's written.</summary>
    public static string NameOf(string printed)
    {
        ArgumentNullException.ThrowIfNull(printed);
        var text = printed.Trim().TrimEnd('.').ToLowerInvariant();
        return Names.FirstOrDefault(n => n.Contains(text, StringComparer.Ordinal))?[0] ?? printed.Trim();
    }

    /// <summary>Whether it counts single ones: nothing printed, or "each" however it's written.</summary>
    public static bool IsEach(string? printed) => string.IsNullOrWhiteSpace(printed) || NameOf(printed) == "each";

    /// <summary>
    /// The item's unit it is, with how many of the base unit: by its own name first, then by what it stands for. "Each" is
    /// the base unit, unless that is itself a case or the like. Null when the item has no such unit.
    /// </summary>
    public static (string? Name, decimal Factor)? Find(Item item, string? printed)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (string.IsNullOrWhiteSpace(printed))
            return (null, 1m);
        var text = printed.Trim();
        bool Named(string? name) => string.Equals(name, text, StringComparison.OrdinalIgnoreCase);
        var meant = NameOf(text);
        bool Meant(string? name) => name is not null && string.Equals(NameOf(name), meant, StringComparison.OrdinalIgnoreCase);
        if (Named(item.Unit))
            return (null, 1m);
        if ((item.Units.FirstOrDefault(u => Named(u.Name)) ?? item.Units.FirstOrDefault(u => Meant(u.Name))) is { } unit)
            return (unit.Name, unit.Factor);
        if (Meant(item.Unit) || (meant == "each" && !(item.Unit is { } own && Holders.Contains(NameOf(own)))))
            return (null, 1m);
        return null;
    }

    /// <summary><see cref="Find"/>, refusing a unit the item doesn't have.</summary>
    public static (string? Name, decimal Factor) Of(Item item, CapturedDocumentLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return Find(item, line.Unit) ?? throw new DomainException("document.unit_unknown",
            $"Line {line.LineNumber} is in \"{line.Unit}\", and {item.Name} has no unit called that. Add the unit on the product, or clear it on the line if the quantity counts single ones.");
    }
}
