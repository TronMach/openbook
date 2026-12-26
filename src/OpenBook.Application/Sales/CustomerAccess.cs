using OpenBook.Application.Companies;
using OpenBook.Application.Projects;
using OpenBook.Domain.Companies;
using OpenBook.Domain.Sales;

namespace OpenBook.Application.Sales;

/// <summary>
/// Keeps the customers, and the sales records made out to them, that the person can't reach out of every query of the
/// scope (the database's query filter). Not limited until <see cref="Limit"/> is called.
/// </summary>
public interface ICustomerFilter
{
    bool CustomersLimited { get; }

    void Limit(IEnumerable<Guid> reachable);

    /// <summary>A customer just made by the person: theirs at once, without waiting for the next request.</summary>
    void Admit(Guid customerId);

    /// <summary>
    /// False for a customer, or a sales record made out to one (by its audit entity type: "invoice", "payment" …), that's
    /// out of reach or doesn't exist; true for every other kind of record, and for everything when not limited.
    /// </summary>
    Task<bool> InReachAsync(string entityType, Guid id, CancellationToken ct = default);
}

/// <summary>
/// Which customers the person asking may reach. Everyone reaches every customer, except someone whose permission set
/// is limited to their own customers (<see cref="CustomerScope.Own"/>): they reach the customers whose responsible
/// person, their own or the nearest up the tree (<see cref="CustomerTree.Responsible"/>), is the worker linked to them
/// by <see cref="Domain.Projects.Worker.Username"/>, and the customers whose territory, their own or the nearest up the
/// tree (<see cref="CustomerTree.Territory"/>), that worker covers (L22 S7).
/// </summary>
/// <param name="WorkerId">The linked worker, when the scope is limited; null there means no customers at all.</param>
/// <param name="Territories">The active territories the linked worker covers; null or empty for none.</param>
public sealed record CustomerReach(bool All, Guid? WorkerId, IReadOnlySet<Guid>? Territories = null)
{
    public static readonly CustomerReach Everyone = new(true, null);

    /// <summary>Whether a customer is reachable; <paramref name="byId"/> holds every customer, for the tree.</summary>
    public bool Allows(Guid customerId, IReadOnlyDictionary<Guid, Customer> byId)
    {
        ArgumentNullException.ThrowIfNull(byId);
        if (All)
            return true;
        if (WorkerId is not { } worker)
            return false;
        // A sub-customer billed with its parent goes with the parent: the bill, its tax exemption and its statement are the parent's.
        var billTo = CustomerTree.BillTo(customerId, byId);
        return CustomerTree.Responsible(billTo, byId) == worker
            || (Territories is { Count: > 0 } covered && CustomerTree.Territory(billTo, byId) is { } territory && covered.Contains(territory));
    }

    /// <summary>The reachable customers' ids out of all of them.</summary>
    public IReadOnlySet<Guid> Filter(IReadOnlyCollection<Customer> customers)
    {
        ArgumentNullException.ThrowIfNull(customers);
        var byId = customers.ToDictionary(c => c.Id);
        return customers.Where(c => Allows(c.Id, byId)).Select(c => c.Id).ToHashSet();
    }
}

/// <summary>
/// Works out <see cref="CustomerReach"/> for the current person, once per scope (a request, or one action on a circuit
/// through <c>Operations.RunAsync</c>), from the database rather than the cookie, so a customer handed to another
/// salesperson moves at once. Jobs and people OpenBook doesn't know (the system actor) reach everyone.
/// </summary>
public sealed class CustomerAccess(ICompanyStore companies, IProjectStore projects, ISalesStore sales, ICustomerFilter filter, ICurrentUser user)
{
    private CustomerReach? _reach;
    private bool _applied;

    /// <summary>
    /// Works out the person's reach and, when it's limited, applies it to every query of this scope. The web host calls
    /// it once a request is signed in and at the start of each interactive action; jobs and tests that don't, reach everyone.
    /// </summary>
    public async Task<CustomerReach> ApplyAsync(CancellationToken ct = default)
    {
        var reach = await CurrentAsync(ct);
        if (!reach.All && !_applied)
        {
            filter.Limit(reach.WorkerId is null ? [] : reach.Filter(await sales.ListAllCustomersAsync(ct)));
            _applied = true;
        }

        return reach;
    }

    public async Task<CustomerReach> CurrentAsync(CancellationToken ct = default)
    {
        if (_reach is not null)
            return _reach;
        _reach = await WorkOutAsync(ct);
        return _reach;
    }

    /// <summary>A customer the person just added: within reach for the rest of this scope too.</summary>
    public void Admit(Guid customerId) => filter.Admit(customerId);

    /// <summary>Whether the person's permission set hides what items cost (L22 S5); false for the built-in roles and jobs.</summary>
    public async Task<bool> HideCostAsync(CancellationToken ct = default) => (await SetAsync(ct))?.HideCost == true || _ownPayOnly;

    /// <summary>Whether the person's permission set hides items' own (list) prices (L22 S4); false for the built-in roles and jobs.</summary>
    public async Task<bool> HideListPriceAsync(CancellationToken ct = default) => (await SetAsync(ct))?.HideListPrice == true || _ownPayOnly;

    /// <summary>How far below the customer's price the person may go without approval (L22 S6); null for no limit, the built-in roles and jobs.</summary>
    public async Task<decimal?> MaxDiscountPercentAsync(CancellationToken ct = default) => (await SetAsync(ct))?.MaxDiscountPercent;

    private PermissionSet? _set;
    private bool _setRead;

    /// <summary>Someone who sees only their own pay reaches no customer, cost or price; their row has no permission set to say so.</summary>
    private bool _ownPayOnly;

    private async Task<PermissionSet?> SetAsync(CancellationToken ct)
    {
        if (!_setRead)
        {
            var person = await companies.FindUserAsync(User.NormalizeUsername(user.Actor), ct);
            _ownPayOnly = person?.OwnPayOnly == true;
            _set = person is { PermissionSetId: { } setId } ? await companies.GetPermissionSetAsync(setId, ct) : null;
            _setRead = true;
        }

        return _set;
    }

    private async Task<CustomerReach> WorkOutAsync(CancellationToken ct)
    {
        var set = await SetAsync(ct);
        if (_ownPayOnly)
            return new CustomerReach(false, null);
        if (set is not { CustomerScope: CustomerScope.Own })
            return CustomerReach.Everyone;
        var worker = (await projects.ListWorkersAsync(ct))
            .FirstOrDefault(w => w.IsActive && string.Equals(w.Username, user.Actor, StringComparison.OrdinalIgnoreCase));
        if (worker is null)
            return new CustomerReach(false, null);
        // The territories they cover (L22 S7), read afresh each scope, so a change moves access at once. Switched off ones count as none.
        var active = (await sales.ListTerritoriesAsync(ct)).Where(t => t.IsActive).Select(t => t.Id).ToHashSet();
        var covered = (await sales.ListTerritoryCoversAsync(worker.Id, ct)).Select(c => c.TerritoryId).Where(active.Contains).ToHashSet();
        return new CustomerReach(false, worker.Id, covered);
    }
}
