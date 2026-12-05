using System.Text.Json;
using OpenBook.Application.Projects;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Projects;
using OpenBook.Domain.Sales;

namespace OpenBook.Application.Sales;

/// <param name="Customers">Customers in it by their own choice (not those that only inherit it), among those the person reaches.</param>
/// <param name="People">The people covering it, by name.</param>
public sealed record TerritoryOverview(Territory Territory, int Customers, IReadOnlyList<Worker> People);

/// <summary>
/// Sales territories (L22 S7): the list, the customers in each and the people covering each. Someone limited to their own
/// customers reaches those of the territories their linked person covers (<see cref="CustomerReach"/>), so handing out
/// territories and putting customers in them is for someone who reaches every customer
/// (<c>territory.locked</c>). Every change is audited: the territory's own (<c>territory</c>), a customer's territory
/// on the customer, and the territories a person covers on the person (<c>worker</c>).
/// </summary>
public sealed class TerritoryService(ISalesStore store, IProjectStore projects, IClock clock, ICurrentUser user, CustomerAccess access)
{
    public const string EntityType = "territory";

    public async Task<IReadOnlyList<Territory>> ListAsync(bool includeInactive = false, CancellationToken ct = default) =>
        (await store.ListTerritoriesAsync(ct)).Where(t => includeInactive || t.IsActive)
            .OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    public Task<Territory?> GetAsync(Guid id, CancellationToken ct = default) => store.GetTerritoryAsync(id, ct);

    /// <summary>Every territory with its customers (those the person reaches) and the people covering it.</summary>
    public async Task<IReadOnlyList<TerritoryOverview>> OverviewAsync(bool includeInactive = true, CancellationToken ct = default)
    {
        var customers = (await store.ListCustomersAsync(ct)).Where(c => c.TerritoryId is not null).ToLookup(c => c.TerritoryId!.Value);
        var workers = (await projects.ListWorkersAsync(ct)).ToDictionary(w => w.Id);
        var covers = (await store.ListTerritoryCoversAsync(null, ct)).ToLookup(c => c.TerritoryId);
        return (await ListAsync(includeInactive, ct))
            .Select(t => new TerritoryOverview(t, customers[t.Id].Count(),
                covers[t.Id].Select(c => workers.GetValueOrDefault(c.WorkerId)).OfType<Worker>().OrderBy(w => w.Name, StringComparer.CurrentCultureIgnoreCase).ToList()))
            .ToList();
    }

    public async Task<Territory> CreateAsync(string name, CancellationToken ct = default)
    {
        var territory = Territory.Create(name);
        await EnsureUniqueAsync(territory.Name, null, ct);
        store.Add(territory);
        store.Add(Audit(AuditAction.Created, territory, null));
        await store.SaveChangesAsync(ct);
        return territory;
    }

    /// <summary>Renames it and switches it on or off; one that customers name is kept on (<c>territory.has_customers</c>).</summary>
    public async Task<Territory> UpdateAsync(Guid id, string name, bool active, CancellationToken ct = default)
    {
        var territory = await store.GetTerritoryAsync(id, ct) ?? throw new EntityNotFoundException(EntityType, id);
        var normalized = Territory.NormalizeName(name);
        await EnsureUniqueAsync(normalized, id, ct);
        if (!active && territory.IsActive && (await store.ListAllCustomersAsync(ct)).Count(c => c.TerritoryId == id) is var count and > 0)
            throw new DomainException("territory.has_customers",
                $"{count} {(count == 1 ? "customer is" : "customers are")} in {territory.Name}. Move {(count == 1 ? "it" : "them")} to another territory or to none first.");
        var before = Snapshot(territory);
        territory.Rename(normalized);
        if (active)
            territory.Reactivate();
        else
            territory.Deactivate();
        if (before == Snapshot(territory))
            return territory;
        store.Add(Audit(AuditAction.Updated, territory, before));
        await store.SaveChangesAsync(ct);
        return territory;
    }

    /// <summary>The customer's own territory and the one it ends up in (its own, else the nearest up the tree).</summary>
    public async Task<(Guid? Own, Guid? Effective)> TerritoryOfAsync(Guid customerId, CancellationToken ct = default)
    {
        var byId = (await store.ListCustomersAsync(ct)).ToDictionary(c => c.Id);
        return byId.TryGetValue(customerId, out var customer) ? (customer.TerritoryId, CustomerTree.Territory(customerId, byId)) : (null, null);
    }

    /// <summary>Puts the customer in a territory, or in none (null), audited <c>Updated</c> on the customer.</summary>
    public async Task<Customer> SetCustomerTerritoryAsync(Guid customerId, Guid? territoryId, CancellationToken ct = default)
    {
        await EnsureReachesEveryoneAsync(ct);
        var customer = await store.GetCustomerAsync(customerId, ct) ?? throw new EntityNotFoundException("customer", customerId);
        territoryId = territoryId == Guid.Empty ? null : territoryId;
        var names = await NamesAsync(ct);
        if (territoryId is { } id && id != customer.TerritoryId)
            await ActiveAsync(id, ct);
        if (Move(customer, territoryId, names))
            await store.SaveChangesAsync(ct);
        return customer;
    }

    /// <summary>
    /// "Customers in this territory": puts <paramref name="add"/> in it (from wherever they were) and takes
    /// <paramref name="remove"/> (those in it) out to none, each audited on the customer, in one save. Returns how many changed.
    /// </summary>
    public async Task<int> SetCustomersAsync(Guid territoryId, IReadOnlyCollection<Guid> add, IReadOnlyCollection<Guid> remove, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(add);
        ArgumentNullException.ThrowIfNull(remove);
        await EnsureReachesEveryoneAsync(ct);
        var territory = await store.GetTerritoryAsync(territoryId, ct) ?? throw new EntityNotFoundException(EntityType, territoryId);
        if (add.Count > 0 && !territory.IsActive)
            throw new DomainException("territory.inactive", $"{territory.Name} is switched off.");
        var names = await NamesAsync(ct);
        var changed = 0;
        foreach (var (id, target) in add.Distinct().Select(id => (id, (Guid?)territoryId)).Concat(remove.Distinct().Except(add).Select(id => (id, (Guid?)null))))
        {
            var customer = await store.GetCustomerAsync(id, ct) ?? throw new EntityNotFoundException("customer", id);
            if (target is null && customer.TerritoryId != territoryId)
                continue;
            if (Move(customer, target, names))
                changed++;
        }

        if (changed > 0)
            await store.SaveChangesAsync(ct);
        return changed;
    }

    /// <summary>The territories each person covers, by person.</summary>
    public async Task<IReadOnlyDictionary<Guid, IReadOnlySet<Guid>>> CoversAsync(CancellationToken ct = default) =>
        (await store.ListTerritoryCoversAsync(null, ct)).GroupBy(c => c.WorkerId)
            .ToDictionary(g => g.Key, g => (IReadOnlySet<Guid>)g.Select(c => c.TerritoryId).ToHashSet());

    /// <summary>The territories a person covers.</summary>
    public async Task<IReadOnlySet<Guid>> CoveredByAsync(Guid workerId, CancellationToken ct = default) =>
        (await store.ListTerritoryCoversAsync(workerId, ct)).Select(c => c.TerritoryId).ToHashSet();

    /// <summary>
    /// The territories a person covers, replaced by <paramref name="territoryIds"/>; audited <c>Updated</c> on the person
    /// with the territories' names. A switched-off territory can be kept but not newly given.
    /// </summary>
    public async Task<IReadOnlySet<Guid>> SetCoveredAsync(Guid workerId, IReadOnlyCollection<Guid> territoryIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(territoryIds);
        var worker = await projects.GetWorkerAsync(workerId, ct) ?? throw new EntityNotFoundException(WorkerService.EntityType, workerId);
        var current = await store.ListTerritoryCoversAsync(workerId, ct);
        var wanted = territoryIds.Where(id => id != Guid.Empty).ToHashSet();
        var had = current.Select(c => c.TerritoryId).ToHashSet();
        if (wanted.SetEquals(had))
            return had;
        await EnsureReachesEveryoneAsync(ct);
        var territories = (await store.ListTerritoriesAsync(ct)).ToDictionary(t => t.Id);
        foreach (var id in wanted.Except(had))
        {
            var territory = territories.GetValueOrDefault(id) ?? throw new EntityNotFoundException(EntityType, id);
            if (!territory.IsActive)
                throw new DomainException("territory.inactive", $"{territory.Name} is switched off.");
        }

        foreach (var cover in current.Where(c => !wanted.Contains(c.TerritoryId)))
            store.Remove(cover);
        foreach (var id in wanted.Except(had))
            store.Add(new TerritoryCover(workerId, id));
        string Names(IEnumerable<Guid> ids) => JsonSerializer.Serialize(new
        {
            Territories = ids.Select(i => territories[i].Name).Order(StringComparer.CurrentCultureIgnoreCase).ToList(),
        });
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, WorkerService.EntityType, worker.Id, Names(had), Names(wanted)));
        await store.SaveChangesAsync(ct);
        return wanted;
    }

    /// <summary>Changes the customer's territory, with its audit record; false when it was there already.</summary>
    private bool Move(Customer customer, Guid? territoryId, IReadOnlyDictionary<Guid, string> names)
    {
        var before = customer.TerritoryId;
        if (before == territoryId)
            return false;
        customer.SetTerritory(territoryId);
        string? Name(Guid? id) => id is { } t ? names.GetValueOrDefault(t) : null;
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, "customer", customer.Id,
            JsonSerializer.Serialize(new { TerritoryId = before, Territory = Name(before) }),
            JsonSerializer.Serialize(new { customer.TerritoryId, Territory = Name(customer.TerritoryId) })));
        return true;
    }

    private async Task<IReadOnlyDictionary<Guid, string>> NamesAsync(CancellationToken ct) =>
        (await store.ListTerritoriesAsync(ct)).ToDictionary(t => t.Id, t => t.Name);

    private async Task ActiveAsync(Guid id, CancellationToken ct)
    {
        var territory = await store.GetTerritoryAsync(id, ct) ?? throw new EntityNotFoundException(EntityType, id);
        if (!territory.IsActive)
            throw new DomainException("territory.inactive", $"{territory.Name} is switched off.");
    }

    /// <summary>Territories decide who reaches which customers, so someone limited to their own doesn't hand them out.</summary>
    private async Task EnsureReachesEveryoneAsync(CancellationToken ct)
    {
        if (!(await access.CurrentAsync(ct)).All)
            throw new DomainException("territory.locked", "Territories are handed out by someone who can reach every customer.");
    }

    private async Task EnsureUniqueAsync(string name, Guid? except, CancellationToken ct)
    {
        if ((await store.ListTerritoriesAsync(ct)).Any(t => t.Id != except && string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new DomainException("territory.name_taken", $"There's already a territory named '{name}'.");
    }

    private AuditRecord Audit(AuditAction action, Territory t, string? before) =>
        AuditRecord.Create(clock.UtcNow, user.Actor, action, EntityType, t.Id, before, Snapshot(t));

    private static string Snapshot(Territory t) => JsonSerializer.Serialize(new { t.Name, t.IsActive });
}
