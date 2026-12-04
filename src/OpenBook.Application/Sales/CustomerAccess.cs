using OpenBook.Application.Companies;
using OpenBook.Application.Projects;
using OpenBook.Domain.Companies;
using OpenBook.Domain.Sales;

namespace OpenBook.Application.Sales;

/// <summary>
/// Which customers the person asking may reach. Everyone reaches every customer, except someone whose permission set
/// is limited to their own customers (<see cref="CustomerScope.Own"/>): they reach the customers whose responsible
/// person, their own or the nearest up the tree (<see cref="CustomerTree.Responsible"/>), is the worker linked to them
/// by <see cref="Domain.Projects.Worker.Username"/>.
/// </summary>
/// <param name="WorkerId">The linked worker, when the scope is limited; null there means no customers at all.</param>
public sealed record CustomerReach(bool All, Guid? WorkerId)
{
    public static readonly CustomerReach Everyone = new(true, null);

    /// <summary>Whether a customer is reachable; <paramref name="byId"/> holds every customer, for the tree.</summary>
    public bool Allows(Guid customerId, IReadOnlyDictionary<Guid, Customer> byId)
    {
        ArgumentNullException.ThrowIfNull(byId);
        return All || (WorkerId is { } worker && CustomerTree.Responsible(customerId, byId) == worker);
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
public sealed class CustomerAccess(ICompanyStore companies, IProjectStore projects, ICurrentUser user)
{
    private CustomerReach? _reach;

    public async Task<CustomerReach> CurrentAsync(CancellationToken ct = default)
    {
        if (_reach is not null)
            return _reach;
        _reach = await WorkOutAsync(ct);
        return _reach;
    }

    private async Task<CustomerReach> WorkOutAsync(CancellationToken ct)
    {
        if (await companies.FindUserAsync(User.NormalizeUsername(user.Actor), ct) is not { PermissionSetId: { } setId })
            return CustomerReach.Everyone;
        if (await companies.GetPermissionSetAsync(setId, ct) is not { CustomerScope: CustomerScope.Own })
            return CustomerReach.Everyone;
        var worker = (await projects.ListWorkersAsync(ct))
            .FirstOrDefault(w => w.IsActive && string.Equals(w.Username, user.Actor, StringComparison.OrdinalIgnoreCase));
        return new CustomerReach(false, worker?.Id);
    }
}
