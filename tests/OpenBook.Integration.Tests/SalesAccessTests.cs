using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application;
using OpenBook.Application.Companies;
using OpenBook.Application.Pricing;
using OpenBook.Application.Projects;
using OpenBook.Application.Sales;
using OpenBook.Domain.Common;
using OpenBook.Domain.Companies;
using OpenBook.Domain.Pricing;
using OpenBook.Domain.Projects;
using OpenBook.Domain.Sales;

namespace OpenBook.Integration.Tests;

/// <summary>L22: salespeople limited to their own customers (<c>docs/dev/sales-access-plan.md</c>).</summary>
public sealed class SalesAccessTests : IAsyncLifetime
{
    private readonly LedgerDatabase _db = new();

    public Task InitializeAsync() => _db.InitializeAsync();

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> Run<T>(Func<IServiceProvider, Task<T>> work) => _db.InScope(work);

    private static Dictionary<string, UserRole> Sales() => new() { ["sales"] = UserRole.Standard };

    /// <summary>A permission set limited to its people's own customers, given to a new user.</summary>
    private async Task<(PermissionSet Set, User User)> Salesperson(string username, CustomerScope scope = CustomerScope.Own)
    {
        var set = await Run(sp => sp.GetRequiredService<PermissionSetService>().CreateAsync($"Sales {username}", null, Sales(), scope));
        var user = await Run(sp => sp.GetRequiredService<UserService>().CreateAsync(username, "a long enough password", UserRole.ViewOnly));
        user = await Run(sp => sp.GetRequiredService<UserService>().AssignPermissionSetAsync(user.Id, set.Id));
        return (set, user);
    }

    private Task<Worker> Rep(string name, string? username) =>
        Run(sp => sp.GetRequiredService<WorkerService>().CreateAsync(new WorkerDetails(name, Username: username)));

    private Task<Customer> Customer(string name, Guid? parentId = null) =>
        Run(sp => sp.GetRequiredService<CustomerService>().CreateAsync(new CustomerDetails(name, ParentId: parentId)));

    private Task<Customer> Responsible(Customer customer, Worker? worker) =>
        Run(sp => sp.GetRequiredService<ProjectService>().SetResponsibleAsync(customer.Id, worker?.Id));

    private Task<CustomerReach> Reach(string username) =>
        Run(sp => ActivatorUtilities.CreateInstance<CustomerAccess>(sp, new SignedIn(username)).CurrentAsync());

    private async Task<IReadOnlySet<Guid>> Reachable(string username)
    {
        var reach = await Reach(username);
        return reach.Filter(await _db.InDb(db => db.Customers.ToListAsync()));
    }

    [Fact]
    public async Task A_sets_customer_scope_is_kept_audited_and_signs_its_people_out_when_it_changes()
    {
        var (set, pat) = await Salesperson("pat", CustomerScope.All);
        Assert.Equal(CustomerScope.All, set.CustomerScope);

        // Changing only the name keeps the scope (null), and nobody is signed out.
        await Run(sp => sp.GetRequiredService<PermissionSetService>().UpdateAsync(set.Id, "Sales team", null, Sales()));
        var same = await _db.InDb(db => db.Users.SingleAsync(u => u.Id == pat.Id));
        Assert.Equal(pat.SecurityStamp, same.SecurityStamp);
        Assert.Equal(CustomerScope.All, (await _db.InDb(db => db.PermissionSets.SingleAsync(s => s.Id == set.Id))).CustomerScope);

        await Run(sp => sp.GetRequiredService<PermissionSetService>().UpdateAsync(set.Id, "Sales team", null, Sales(), CustomerScope.Own));
        var after = await _db.InDb(db => db.Users.SingleAsync(u => u.Id == pat.Id));
        Assert.NotEqual(pat.SecurityStamp, after.SecurityStamp);
        Assert.Equal(CustomerScope.Own, (await _db.InDb(db => db.PermissionSets.SingleAsync(s => s.Id == set.Id))).CustomerScope);

        var last = await _db.InDb(db => db.AuditRecords.Where(r => r.EntityType == PermissionSetService.EntityType && r.EntityId == set.Id)
            .OrderByDescending(r => r.Id).FirstAsync());
        Assert.Contains("\"CustomerScope\":\"Own\"", last.After, StringComparison.Ordinal);
        Assert.Contains("\"CustomerScope\":\"All\"", last.Before, StringComparison.Ordinal);

        Assert.Equal("permission_set.customer_scope_invalid", (await Assert.ThrowsAsync<DomainException>(() =>
            Run(sp => sp.GetRequiredService<PermissionSetService>().CreateAsync("Odd", null, Sales(), (CustomerScope)7)))).Code);
    }

    [Fact]
    public async Task Someone_limited_to_their_own_customers_reaches_those_their_linked_person_looks_after()
    {
        await Salesperson("pat");
        await Salesperson("kim");
        await Salesperson("lee");
        var (_, everyone) = await Salesperson("sam", CustomerScope.All);
        var patRep = await Rep("Pat Jones", "PAT");   // usernames match ignoring case
        var kimRep = await Rep("Kim Lee", "kim");
        var acme = await Customer("Acme");
        var site = await Customer("Acme site", acme.Id);   // no own person: Acme's, up the tree
        var birch = await Customer("Birch");
        var cedar = await Customer("Cedar");               // nobody's
        await Responsible(acme, patRep);
        await Responsible(birch, kimRep);

        Assert.Equal(new HashSet<Guid> { acme.Id, site.Id }, await Reachable("pat"));
        Assert.Equal(new HashSet<Guid> { birch.Id }, await Reachable("kim"));

        // A sub-customer handed to someone else moves at once, without signing anyone out.
        await Responsible(site, kimRep);
        Assert.Equal(new HashSet<Guid> { acme.Id }, await Reachable("pat"));
        Assert.Equal(new HashSet<Guid> { site.Id, birch.Id }, await Reachable("kim"));

        // No linked person: no customers. A person switched off counts as none.
        Assert.Empty(await Reachable("lee"));
        await Run(sp => sp.GetRequiredService<WorkerService>().SetActiveAsync(kimRep.Id, false));
        Assert.Empty(await Reachable("kim"));

        // A set that reaches every customer, built-in roles and OpenBook's own jobs reach them all.
        Assert.True((await Reach(everyone.Username)).All);
        Assert.True((await Reach(LedgerDatabase.OwnerUsername)).All);
        Assert.True((await Reach("system")).All);
        Assert.Equal(4, (await Reachable(LedgerDatabase.OwnerUsername)).Count);
        _ = cedar;
    }

    [Fact]
    public async Task A_customer_added_by_someone_limited_to_their_own_is_theirs()
    {
        await Salesperson("pat");
        await Salesperson("lee");
        var patRep = await Rep("Pat Jones", "pat");

        var added = await Run(sp => CustomersAs(sp, "pat").CreateAsync(new CustomerDetails("Dune Farms")));
        Assert.Equal(patRep.Id, added.ResponsibleWorkerId);
        Assert.Contains(added.Id, await Reachable("pat"));

        // Without a linked person it would vanish from their sight, so it's refused.
        Assert.Equal("customer.no_sales_rep", (await Assert.ThrowsAsync<DomainException>(() =>
            Run(sp => CustomersAs(sp, "lee").CreateAsync(new CustomerDetails("Elm Cafe"))))).Code);

        // Everyone else adds customers as before, with nobody responsible.
        Assert.Null((await Customer("Fir Lodge")).ResponsibleWorkerId);
    }

    [Fact]
    public async Task Someone_limited_to_their_own_customers_keeps_the_price_list_the_office_chose()
    {
        await Salesperson("pat");
        await Rep("Pat Jones", "pat");
        var level = await Run(sp => sp.GetRequiredService<PricingService>().CreateLevelAsync(new PriceLevelDetails("Wholesale", PriceLevelKind.FixedPercent, -10m)));

        // What they add starts at list prices, whatever they asked for.
        var added = await Run(sp => CustomersAs(sp, "pat").CreateAsync(new CustomerDetails("Gale Goods", PriceLevelId: level.Id)));
        Assert.Null(added.PriceLevelId);

        // The office chooses the list; saving the customer again keeps it, and they can't hand out lists.
        await Run(sp => sp.GetRequiredService<CustomerService>().SetPriceLevelAsync(level.Id, [added.Id], []));
        var kept = await Run(sp => CustomersAs(sp, "pat").UpdateAsync(added.Id, new CustomerDetails("Gale Goods Ltd")));
        Assert.Equal("Gale Goods Ltd", kept.DisplayName);
        Assert.Equal(level.Id, kept.PriceLevelId);
        Assert.Equal("customer.price_level_locked", (await Assert.ThrowsAsync<DomainException>(() =>
            Run(sp => CustomersAs(sp, "pat").SetPriceLevelAsync(level.Id, [], [added.Id])))).Code);
    }

    private static CustomerService CustomersAs(IServiceProvider sp, string username)
    {
        var user = new SignedIn(username);
        return ActivatorUtilities.CreateInstance<CustomerService>(sp, user, ActivatorUtilities.CreateInstance<CustomerAccess>(sp, user));
    }

    private sealed class SignedIn(string username) : ICurrentUser
    {
        public string Actor => username;
    }
}
