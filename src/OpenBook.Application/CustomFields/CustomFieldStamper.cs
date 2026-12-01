using OpenBook.Domain.CustomFields;

namespace OpenBook.Application.CustomFields;

/// <summary>
/// Copies custom field values onto a document as it's made, so the document keeps them however the customer, vendor or
/// items change later. Only adds to the store: the document's own save writes them (stores share one unit of work).
/// </summary>
public sealed class CustomFieldStamper(ICustomFieldStore store, Pricing.PricingService pricing)
{
    /// <summary>
    /// The customer's price list values for each item (L20 E9), for sales documents with a customer; none otherwise.
    /// </summary>
    private async Task<Func<Guid, IReadOnlyDictionary<Guid, string>?>> ListValuesAsync(string entityType, Guid? partyId, CancellationToken ct)
    {
        var (_, document) = CustomFieldService.EntityTypes[entityType];
        if (partyId is not { } customerId || (document & CustomField.SalesDocuments) == 0)
            return _ => null;
        var context = await pricing.ContextAsync(customerId, ct);
        return itemId => context.ListFields(itemId) is { Count: > 0 } values ? values : null;
    }

    /// <summary>
    /// After a document was corrected and its <paramref name="count"/> lines became lines 1, 2, … in order: each old
    /// line's values follow it to its new number (<paramref name="fromLines"/>: the old number each new line continues,
    /// null for a new line; null throughout takes the lines as continuing the old ones in order); values of lines that
    /// are gone are removed. With <paramref name="lines"/> (each new line's item and the values typed for it, L20 E4),
    /// a typed value replaces the line's (empty removes it), and a new line takes its item's values for fields not typed.
    /// </summary>
    /// <param name="partyId">The document's customer, whose price list values (L20 E9) come before the item's on new lines.</param>
    public async Task MoveLinesAsync(
        string entityType, Guid documentId, int count, IReadOnlyList<int?>? fromLines, CancellationToken ct,
        IReadOnlyList<(Guid? ItemId, IReadOnlyDictionary<Guid, string>? Typed)>? lines = null, Guid? partyId = null)
    {
        var moves = new Dictionary<int, int>();
        for (var i = 0; i < count; i++)
        {
            if ((fromLines is null ? i + 1 : fromLines[i]) is { } old && old > 0)
                moves.TryAdd(old, i + 1);
        }

        var current = (await store.ListValuesAsync([documentId], ct)).Where(v => v.LineNumber > 0).ToList();
        // What each line will carry: moved values first, then what was typed (and new lines' item values).
        var planned = new Dictionary<(int Line, Guid Field), string>();
        foreach (var value in current)
        {
            if (moves.TryGetValue(value.LineNumber, out var to))
                planned[(to, value.FieldId)] = value.Value;
        }

        if (lines is not null && lines.Any(l => l.ItemId is not null))
        {
            var itemFields = await ItemFieldsAsync(entityType, ct);
            var itemValues = itemFields.Count == 0 ? []
                : await store.ListValuesAsync(lines.Select(l => l.ItemId).OfType<Guid>().ToHashSet(), ct);
            var listValues = itemFields.Count == 0 ? (_ => null) : await ListValuesAsync(entityType, partyId, ct);
            for (var i = 0; i < Math.Min(count, lines.Count); i++)
            {
                if (lines[i].ItemId is not { } itemId)
                    continue;
                var continues = (fromLines is null ? i + 1 : fromLines[i]) is > 0;
                foreach (var field in itemFields)
                {
                    var value = LineValue(field, lines[i].Typed, listValues(itemId), itemValues, itemId, useItem: !continues, out var given);
                    if (!given && continues)
                        continue;
                    if (value is null)
                        planned.Remove((i + 1, field.Id));
                    else
                        planned[(i + 1, field.Id)] = value;
                }
            }
        }

        foreach (var value in current)
        {
            if (planned.TryGetValue((value.LineNumber, value.FieldId), out var kept) && kept == value.Value)
            {
                planned.Remove((value.LineNumber, value.FieldId));
                continue;
            }

            store.Remove(value);
        }

        foreach (var ((line, fieldId), value) in planned)
            store.Add(CustomFieldValue.Create(fieldId, entityType, documentId, line, value));
    }

    /// <summary>
    /// Record-level values, first found wins: the source document's (an invoice made from a sales order or estimate,
    /// a bill from a purchase order) for fields this document takes; the customer's or vendor's fields marked for this
    /// document (into the document field of the same name when there is one); document fields' defaults. Then each
    /// line's item fields marked for this document. With <paramref name="replaceLines"/> (a document edited), line
    /// values are copied again and record-level values already there are kept.
    /// </summary>
    /// <param name="lines">Each line's number and item.</param>
    /// <param name="typed">Values typed for each line on entry (L20 E4), by position: <c>typed[n - 1]</c> for line n (see
    /// <see cref="LineValue"/>).</param>
    public async Task StampAsync(
        string entityType, Guid documentId, Guid? partyId, IEnumerable<(int LineNumber, Guid? ItemId)> lines,
        CancellationToken ct, Guid? sourceId = null, bool replaceLines = false, IReadOnlyList<IReadOnlyDictionary<Guid, string>?>? typed = null)
    {
        var (_, document) = CustomFieldService.EntityTypes[entityType];
        var fields = (await store.ListFieldsAsync(ct)).Where(f => f.IsActive).ToList();
        if (fields.Count == 0)
            return;

        var itemLines = lines.Where(l => l.ItemId is not null).ToList();
        var ids = new HashSet<Guid> { documentId };
        if (partyId is { } party)
            ids.Add(party);
        if (sourceId is { } source)
            ids.Add(source);
        ids.UnionWith(itemLines.Select(l => l.ItemId!.Value));
        var values = await store.ListValuesAsync(ids, ct);

        var existing = values.Where(v => v.EntityId == documentId).ToList();
        if (replaceLines)
        {
            foreach (var old in existing.Where(v => v.LineNumber > 0))
                store.Remove(old);
        }

        var header = existing.Where(v => v.LineNumber == 0).ToDictionary(v => v.FieldId, v => v.Value);
        var added = new Dictionary<Guid, string>();
        void Set(Guid fieldId, string value)
        {
            if (!header.ContainsKey(fieldId) && added.TryAdd(fieldId, value))
                store.Add(CustomFieldValue.Create(fieldId, entityType, documentId, 0, value));
        }

        var documentFields = fields.Where(f => f.Target == CustomFieldTarget.Document && f.Documents.HasFlag(document)).ToList();
        var partyTarget = (document & CustomField.PurchaseDocuments) != 0 ? CustomFieldTarget.Vendor : CustomFieldTarget.Customer;
        var copied = fields.Where(f => f.Target == partyTarget && f.Documents.HasFlag(document)).ToList();

        if (sourceId is { } from)
        {
            var takes = documentFields.Concat(copied).Select(f => f.Id).ToHashSet();
            foreach (var value in values.Where(v => v.EntityId == from && v.LineNumber == 0 && takes.Contains(v.FieldId)))
                Set(value.FieldId, value.Value);
        }

        if (partyId is { } partyValuesFrom)
        {
            foreach (var field in copied)
            {
                if (values.FirstOrDefault(v => v.EntityId == partyValuesFrom && v.FieldId == field.Id && v.LineNumber == 0) is not { } value)
                    continue;
                var into = documentFields.FirstOrDefault(d => string.Equals(d.Name, field.Name, StringComparison.OrdinalIgnoreCase));
                Set(into?.Id ?? field.Id, into is null ? value.Value : Convert(into, value.Value));
            }
        }

        foreach (var field in documentFields.Where(f => f.DefaultValue is not null))
            Set(field.Id, field.DefaultValue!);

        var itemFields = fields.Where(f => f.Target == CustomFieldTarget.Item && f.Documents.HasFlag(document)).ToList();
        if (itemFields.Count == 0)
            return;
        var listValues = await ListValuesAsync(entityType, partyId, ct);
        foreach (var (lineNumber, itemId) in itemLines)
        {
            if (!replaceLines && existing.Any(v => v.LineNumber == lineNumber))
                continue;
            var own = typed is not null && lineNumber >= 1 && lineNumber <= typed.Count ? typed[lineNumber - 1] : null;
            foreach (var field in itemFields)
            {
                if (LineValue(field, own, listValues(itemId!.Value), values, itemId!.Value, useItem: true, out _) is { } value)
                    store.Add(CustomFieldValue.Create(field.Id, entityType, documentId, lineNumber, value));
            }
        }
    }

    /// <summary>
    /// One item field's value for a document line, first found wins: the value typed for the line (empty for none,
    /// checked by <see cref="CustomField.Normalize"/>); then, with <paramref name="useItem"/>, the customer's price list
    /// value for the item (L20 E9, <paramref name="list"/>) and the item's own.
    /// </summary>
    /// <param name="given">Whether the line had a value typed for the field.</param>
    private static string? LineValue(
        CustomField field, IReadOnlyDictionary<Guid, string>? typed, IReadOnlyDictionary<Guid, string>? list, IReadOnlyList<CustomFieldValue> values,
        Guid itemId, bool useItem, out bool given)
    {
        given = typed is not null && typed.TryGetValue(field.Id, out _);
        if (given)
            return field.Normalize(typed![field.Id]);
        if (!useItem)
            return null;
        if (list is not null && list.TryGetValue(field.Id, out var listed))
            return listed;
        return values.FirstOrDefault(v => v.EntityId == itemId && v.FieldId == field.Id && v.LineNumber == 0)?.Value;
    }

    /// <summary>The active item fields marked for this kind of document.</summary>
    private async Task<List<CustomField>> ItemFieldsAsync(string entityType, CancellationToken ct)
    {
        var (_, document) = CustomFieldService.EntityTypes[entityType];
        return (await store.ListFieldsAsync(ct)).Where(f => f.IsActive && f.Target == CustomFieldTarget.Item && f.Documents.HasFlag(document)).ToList();
    }

    /// <summary>A customer's or vendor's value in the form of the document field it fills; kept as it is when that field would refuse it.</summary>
    private static string Convert(CustomField into, string value)
    {
        try
        {
            return into.Normalize(value) ?? value;
        }
        catch (Domain.Common.DomainException)
        {
            return value;
        }
    }
}
