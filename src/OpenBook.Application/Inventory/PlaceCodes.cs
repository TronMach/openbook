using OpenBook.Domain.Inventory;

namespace OpenBook.Application.Inventory;

/// <summary>A warehouse, or a bin in one: what a place label is on.</summary>
/// <param name="Id">The bin's id, or the warehouse's when it's the warehouse itself.</param>
public sealed record NamedPlace(Guid Id, StockPlace Place, string Name)
{
    public string Code => PlaceCodes.For(Id);
}

/// <summary>
/// The codes printed on bins and warehouses (L25 I4). They start with a prefix of our own, which no product's barcode may
/// have, so a place is never mistaken for a product. The rest is the end of the place's id: it survives a renamed bin, and
/// is short enough to print readably on an address label, which a whole id isn't.
/// </summary>
public static class PlaceCodes
{
    public const string Prefix = Domain.Sales.Item.PlaceCodePrefix;

    public static string For(Guid id) => Prefix + id.ToString("N")[16..].ToUpperInvariant();

    public static bool Is(string? code) => code?.Trim().StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) == true;
}
