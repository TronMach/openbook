using OpenBook.Application.CustomFields;
using OpenBook.Domain.CustomFields;
using OpenBook.Domain.Sales;

namespace OpenBook.Web.Components.Lines;

/// <summary>A line of an entry grid that carries item custom field values (L20 E4).</summary>
public interface ILineFieldValues
{
    Guid? ItemId { get; }

    /// <summary>
    /// The line's own values (stored form, field id → value, empty for none): filled from the item when it's picked in the
    /// grid, from the saved line on an edit page, and changed by typing. Null follows the item (a copy, a line opened with
    /// ?item=); the save then stamps the item's values.
    /// </summary>
    Dictionary<Guid, string>? Fields { get; set; }

    /// <summary>The saved line this one continues, when correcting a document: a field it doesn't carry stays empty.</summary>
    int? OriginalLine { get; }
}

/// <summary>What an entry grid shows and saves for a line's item fields; the stamper's order (the line, then the item) in the browser.</summary>
public static class LineFieldValues
{
    /// <summary>Fields shown as a column of their own.</summary>
    public static IReadOnlyList<CustomField> Columns(LineFieldChoices choices) =>
        choices.Fields.Where(f => f.Placement == CustomFieldPlacement.Column).ToList();

    /// <summary>Fields shown under the description.</summary>
    public static IReadOnlyList<CustomField> Under(LineFieldChoices choices) =>
        choices.Fields.Where(f => f.Placement != CustomFieldPlacement.Column).ToList();

    /// <summary>The value a line shows and will save: its own, else (on a new line) its item's.</summary>
    public static string? ValueOf(LineFieldChoices choices, CustomField field, ILineFieldValues line)
    {
        ArgumentNullException.ThrowIfNull(choices);
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(line);
        if (line.Fields is { } own && own.TryGetValue(field.Id, out var value))
            return value;
        if (line.OriginalLine is not null || line.ItemId is not { } itemId)
            return null;
        // L20 E9: the customer's price list value goes here, before the item's.
        return choices.ItemValues.GetValueOrDefault(itemId)?.GetValueOrDefault(field.Id);
    }

    /// <summary>Every field's value for a newly picked item (empty where it has none), so the line saves what it shows.</summary>
    public static Dictionary<Guid, string>? ForItem(LineFieldChoices choices, Guid? itemId)
    {
        ArgumentNullException.ThrowIfNull(choices);
        if (itemId is not { } id || choices.Fields.Count == 0)
            return null;
        var values = choices.ItemValues.GetValueOrDefault(id);
        return choices.Fields.ToDictionary(f => f.Id, f => values?.GetValueOrDefault(f.Id) ?? "");
    }

    /// <summary>Sets one value typed on a line, starting from what the line shows for the others.</summary>
    public static void Set(LineFieldChoices choices, ILineFieldValues line, Guid fieldId, string? value)
    {
        ArgumentNullException.ThrowIfNull(choices);
        ArgumentNullException.ThrowIfNull(line);
        line.Fields ??= choices.Fields.ToDictionary(f => f.Id, f => ValueOf(choices, f, line) ?? "");
        line.Fields[fieldId] = value?.Trim() ?? "";
    }

    /// <summary>A saved line's values for its edit page (empty when it carries none); null on a line without an item.</summary>
    public static Dictionary<Guid, string>? Saved(IReadOnlyDictionary<int, Dictionary<Guid, string>> saved, int lineNumber, Guid? itemId)
    {
        ArgumentNullException.ThrowIfNull(saved);
        return itemId is null ? null : saved.TryGetValue(lineNumber, out var values) ? new(values) : new();
    }

    /// <summary>The saved values of a document's lines, for its edit page.</summary>
    internal static Task<IReadOnlyDictionary<int, Dictionary<Guid, string>>> LoadAsync(Security.Operations ops, Guid documentId)
    {
        ArgumentNullException.ThrowIfNull(ops);
        return ops.RunAsync<OpenBook.Application.CustomFields.CustomFieldService, IReadOnlyDictionary<int, Dictionary<Guid, string>>>(s => s.LineValuesAsync(documentId));
    }

    /// <summary>A copy for a duplicated line or a draft.</summary>
    public static Dictionary<Guid, string>? Copy(Dictionary<Guid, string>? fields) => fields is null ? null : new(fields);
}

/// <summary>What the item panel saved (L20 E5): the item before and after, the custom field values that changed (stored form, null cleared) and whether to copy them onto the line.</summary>
public sealed record ItemPanelSaved(Item Before, Item After, IReadOnlyDictionary<Guid, string?> ChangedFields, bool AlsoLine);
