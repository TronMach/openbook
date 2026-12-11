using System.Text.Json;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Sales;

namespace OpenBook.Application.Sales;

/// <summary>One of a customer's item numbers, with the item.</summary>
public sealed record CustomerItemRow(Item Item, string? Number, string? Description);

/// <summary>
/// What customers call your items (L17 W4): their item numbers and descriptions, set on the customer's page. Their
/// description starts the item's lines on their documents (<see cref="SalesLineBuilder"/>, the line editor) and their
/// number prints on them (<c>FormService</c>). A sub-customer uses its own, else those of the customer it's billed with.
/// </summary>
public sealed class CustomerItemService(ISalesStore store, IClock clock, ICurrentUser user)
{
    private const string EntityType = "customer";

    /// <summary>The customer's own numbers, by item name.</summary>
    public async Task<IReadOnlyList<CustomerItemRow>> ListAsync(Guid customerId, CancellationToken ct = default)
    {
        _ = await store.GetCustomerAsync(customerId, ct) ?? throw new EntityNotFoundException(EntityType, customerId);
        var rows = await store.ListCustomerItemsAsync(customerId, ct);
        var items = await store.GetItemsAsync([.. rows.Select(r => r.ItemId).Distinct()], ct);
        return [.. rows.Where(r => items.ContainsKey(r.ItemId))
            .Select(r => new CustomerItemRow(items[r.ItemId], r.Number, r.Description))
            .OrderBy(r => r.Item.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>
    /// What the customer calls each item, by item id: its own records, then those of the customers it's billed with
    /// (parent, grandparent…) for the items it has none for. Empty for no customer.
    /// </summary>
    public async Task<IReadOnlyDictionary<Guid, CustomerItem>> ForCustomerAsync(Guid? customerId, CancellationToken ct = default)
    {
        var found = new Dictionary<Guid, CustomerItem>();
        if (customerId is not { } id)
            return found;
        Dictionary<Guid, Customer>? customers = null;
        for (var hops = 0; hops < 10; hops++)
        {
            foreach (var row in await store.ListCustomerItemsAsync(id, ct))
                found.TryAdd(row.ItemId, row);
            customers ??= (await store.ListCustomersAsync(ct)).ToDictionary(c => c.Id);
            if (!customers.TryGetValue(id, out var customer) || !customer.BillWithParent || customer.ParentId is not { } parent)
                break;
            id = parent;
        }

        return found;
    }

    /// <summary>
    /// Sets the customer's numbers for the items given: a row with a number or description adds or changes the item's,
    /// a blank row removes it. Items left out stay as they are unless <paramref name="replaceAll"/>, which removes them.
    /// Audited as a change to the customer.
    /// </summary>
    public async Task<IReadOnlyList<CustomerItemRow>> SetAsync(Guid customerId, IReadOnlyList<CustomerItemDraft> drafts, bool replaceAll = false, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(drafts);
        _ = await store.GetCustomerAsync(customerId, ct) ?? throw new EntityNotFoundException(EntityType, customerId);
        if (drafts.GroupBy(d => d.ItemId).Any(g => g.Count() > 1))
            throw new DomainException("customer_item.twice", "List each item once.");
        var items = await store.GetItemsAsync([.. drafts.Select(d => d.ItemId).Distinct()], ct);
        if (drafts.FirstOrDefault(d => !items.ContainsKey(d.ItemId)) is { } unknown)
            throw new EntityNotFoundException("item", unknown.ItemId);

        var existing = (await store.ListCustomerItemsAsync(customerId, ct)).ToDictionary(r => r.ItemId);
        var before = Snapshot(existing.Values);
        var given = drafts.ToDictionary(d => d.ItemId);
        foreach (var draft in drafts)
        {
            var blank = string.IsNullOrWhiteSpace(draft.Number) && string.IsNullOrWhiteSpace(draft.Description);
            if (existing.TryGetValue(draft.ItemId, out var row))
            {
                if (blank)
                {
                    store.Remove(row);
                    existing.Remove(draft.ItemId);
                }
                else
                    row.Update(draft.Number, draft.Description);
            }
            else if (!blank)
            {
                existing[draft.ItemId] = CustomerItem.Create(customerId, draft.ItemId, draft.Number, draft.Description);
                store.Add(existing[draft.ItemId]);
            }
        }

        if (replaceAll)
            foreach (var left in existing.Values.Where(r => !given.ContainsKey(r.ItemId)).ToList())
            {
                store.Remove(left);
                existing.Remove(left.ItemId);
            }

        if (existing.Count > CustomerItem.MaxPerCustomer)
            throw new DomainException("customer_item.too_many", $"A customer can have at most {CustomerItem.MaxPerCustomer:N0} item numbers.");
        var after = Snapshot(existing.Values);
        if (after != before)
        {
            store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, EntityType, customerId, before, after));
            await store.SaveChangesAsync(ct);
        }

        return await ListAsync(customerId, ct);
    }

    private static string Snapshot(IEnumerable<CustomerItem> rows) => JsonSerializer.Serialize(new
    {
        ItemNumbers = rows.OrderBy(r => r.ItemId).Select(r => new { r.ItemId, r.Number, r.Description }),
    });
}
