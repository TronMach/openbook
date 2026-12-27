using OpenBook.Domain.Sales;
using OpenBook.Web.Components.Search;

namespace OpenBook.Web.Components;

/// <summary>
/// The filter of Products and services (type and search), shared with the batch change so "Tick all N that match"
/// ticks exactly the rows the list matched.
/// </summary>
public static class ItemListFilter
{
    public static IReadOnlyList<Item> Apply(IEnumerable<Item> items, ItemType? type, string? query) =>
        items.Where(i => (type is null || i.Type == type) && ListPaging.Matches(query, i.Name, PickerOptions.CodeWords(i), i.Description, i.Category)).ToList();

    /// <summary>A type's name from a form or address; blank or unknown is every type.</summary>
    public static ItemType? TypeOf(string? text) =>
        Enum.TryParse<ItemType>(text, ignoreCase: true, out var type) && Enum.IsDefined(type) ? type : null;
}
