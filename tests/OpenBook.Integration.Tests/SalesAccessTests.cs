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

    private Task<Territory> NewTerritory(string name) => Run(sp => sp.GetRequiredService<TerritoryService>().CreateAsync(name));

    private Task<Customer> InTerritory(Customer customer, Territory? territory) =>
        Run(sp => sp.GetRequiredService<TerritoryService>().SetCustomerTerritoryAsync(customer.Id, territory?.Id));

    private Task<IReadOnlySet<Guid>> Covers(Worker worker, params Territory[] territories) =>
        Run(sp => sp.GetRequiredService<TerritoryService>().SetCoveredAsync(worker.Id, territories.Select(t => t.Id).ToList()));

    [Fact]
    public async Task Someone_limited_to_their_own_customers_also_reaches_the_customers_of_the_territories_they_cover()
    {
        await Salesperson("pat");
        await Salesperson("kim");
        var patRep = await Rep("Pat Jones", "pat");
        var kimRep = await Rep("Kim Lee", "kim");
        var north = await NewTerritory("North");
        var south = await NewTerritory("South");
        var acme = await Customer("Acme");
        var acmeSite = await Customer("Acme site", acme.Id);   // no territory of its own: Acme's, up the tree
        var birch = await Customer("Birch");
        var cedar = await Customer("Cedar");
        var dune = await Customer("Dune");                      // no territory, nobody's
        await InTerritory(acme, north);
        await InTerritory(birch, north);
        await InTerritory(cedar, south);
        await Responsible(cedar, patRep);

        // Pat covers no territory: only the customer Pat looks after.
        Assert.Equal(new HashSet<Guid> { cedar.Id }, await Reachable("pat"));

        // Covering North adds its customers, and Acme's site through Acme, at once.
        await Covers(patRep, north);
        Assert.Equal(new HashSet<Guid> { acme.Id, acmeSite.Id, birch.Id, cedar.Id }, await Reachable("pat"));

        // Several people may cover one territory, and one person several.
        await Covers(kimRep, north, south);
        Assert.Equal(new HashSet<Guid> { acme.Id, acmeSite.Id, birch.Id, cedar.Id }, await Reachable("kim"));

        // A sub-customer with a territory of its own goes with that one, unless it's billed with its parent, which decides.
        var store = await Customer("Acme store", acme.Id);
        await InTerritory(store, south);
        Assert.DoesNotContain(store.Id, await Reachable("pat"));
        var billed = await Run(sp => sp.GetRequiredService<CustomerService>().UpdateAsync(store.Id, new CustomerDetails("Acme store", ParentId: acme.Id, BillWithParent: true)));
        Assert.Equal(south.Id, billed.TerritoryId);
        Assert.Contains(store.Id, await Reachable("pat"));

        // Without a linked person, territories reach nothing either; nor do they for someone switched off.
        await Run(sp => sp.GetRequiredService<WorkerService>().SetActiveAsync(kimRep.Id, false));
        Assert.Empty(await Reachable("kim"));
        Assert.DoesNotContain(dune.Id, await Reachable("pat"));
        Assert.Equal(6, (await Reachable(LedgerDatabase.OwnerUsername)).Count);
    }

    [Fact]
    public async Task Moving_a_customer_or_a_territory_moves_access_at_once_without_signing_anyone_out()
    {
        var (_, pat) = await Salesperson("pat");
        var patRep = await Rep("Pat Jones", "pat");
        var kimRep = await Rep("Kim Lee", "kim");
        var north = await NewTerritory("North");
        var south = await NewTerritory("South");
        var acme = await Customer("Acme");
        var birch = await Customer("Birch");
        await Covers(patRep, north);
        Assert.Empty(await Reachable("pat"));

        // Each change is seen by the next request (scope), as a manager makes it.
        await InTerritory(acme, north);
        Assert.Equal(new HashSet<Guid> { acme.Id }, await Reachable("pat"));
        await InTerritory(acme, south);
        Assert.Empty(await Reachable("pat"));
        await Run(sp => sp.GetRequiredService<TerritoryService>().SetCustomersAsync(south.Id, [birch.Id], [acme.Id]));
        Assert.Null((await _db.InDb(db => db.Customers.SingleAsync(c => c.Id == acme.Id))).TerritoryId);
        await Covers(patRep, south);
        Assert.Equal(new HashSet<Guid> { birch.Id }, await Reachable("pat"));
        await Responsible(acme, patRep);
        Assert.Equal(new HashSet<Guid> { acme.Id, birch.Id }, await Reachable("pat"));
        await Responsible(acme, kimRep);
        await Covers(patRep);
        Assert.Empty(await Reachable("pat"));

        // Through the request's own filter too: what a page or the API reads in a new scope.
        await Covers(patRep, south);
        var listed = await As("pat", async sp =>
        {
            await sp.GetRequiredService<CustomerAccess>().ApplyAsync();
            return (await sp.GetRequiredService<ISalesStore>().ListCustomersAsync(default)).Select(c => c.Id).ToList();
        });
        Assert.Equal([birch.Id], listed);

        // Nobody was signed out: the scope is worked out per request, not kept in the cookie.
        Assert.Equal(pat.SecurityStamp, (await _db.InDb(db => db.Users.SingleAsync(u => u.Id == pat.Id))).SecurityStamp);
    }

    [Fact]
    public async Task Territories_are_audited_kept_unique_and_handed_out_only_by_someone_who_reaches_everyone()
    {
        await Salesperson("pat");
        var patRep = await Rep("Pat Jones", "pat");
        var north = await NewTerritory("North");
        var acme = await Customer("Acme");
        await Covers(patRep, north);
        await InTerritory(acme, north);
        var territories = (IServiceProvider sp) => sp.GetRequiredService<TerritoryService>();

        Assert.Equal("territory.name_taken", (await Assert.ThrowsAsync<DomainException>(() => NewTerritory(" north "))).Code);
        Assert.Equal("territory.name_required", (await Assert.ThrowsAsync<DomainException>(() => NewTerritory(" "))).Code);

        // Switched off only once nobody's in it; a switched-off territory can't be newly given.
        Assert.Equal("territory.has_customers", (await Assert.ThrowsAsync<DomainException>(() =>
            Run(sp => territories(sp).UpdateAsync(north.Id, "North", active: false)))).Code);
        var east = await NewTerritory("East");
        await Run(sp => territories(sp).UpdateAsync(east.Id, "East coast", active: false));
        Assert.Equal("territory.inactive", (await Assert.ThrowsAsync<DomainException>(() => InTerritory(acme, east))).Code);
        Assert.Equal("territory.inactive", (await Assert.ThrowsAsync<DomainException>(() => Covers(patRep, north, east))).Code);

        // Someone limited to their own customers sees their territories but doesn't hand them out; saving the same is fine.
        Assert.Equal("territory.locked", (await Assert.ThrowsAsync<DomainException>(() =>
            As("pat", sp => territories(sp).SetCustomerTerritoryAsync(acme.Id, null)))).Code);
        Assert.Equal("territory.locked", (await Assert.ThrowsAsync<DomainException>(() =>
            As("pat", sp => territories(sp).SetCustomersAsync(north.Id, [], [acme.Id])))).Code);
        Assert.Equal("territory.locked", (await Assert.ThrowsAsync<DomainException>(() =>
            As("pat", sp => territories(sp).SetCoveredAsync(patRep.Id, [north.Id, east.Id])))).Code);
        Assert.Equal(new[] { north.Id }, await As("pat", sp => territories(sp).SetCoveredAsync(patRep.Id, [north.Id])));
        Assert.Equal(north.Id, (await _db.InDb(db => db.Customers.SingleAsync(c => c.Id == acme.Id))).TerritoryId);

        // Every change is audited: the territory's own, the customer's territory and what a person covers.
        var records = await _db.InDb(db => db.AuditRecords.AsNoTracking().ToListAsync());
        Assert.Contains(records, r => r.EntityType == TerritoryService.EntityType && r.EntityId == east.Id && r.After!.Contains("\"IsActive\":false", StringComparison.Ordinal)
            && r.After.Contains("East coast", StringComparison.Ordinal));
        Assert.Contains(records, r => r.EntityType == "customer" && r.EntityId == acme.Id && r.After!.Contains("\"Territory\":\"North\"", StringComparison.Ordinal));
        Assert.Contains(records, r => r.EntityType == WorkerService.EntityType && r.EntityId == patRep.Id && r.After!.Contains("\"Territories\":[\"North\"]", StringComparison.Ordinal)
            && r.Before!.Contains("\"Territories\":[]", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_merged_customer_hands_its_territory_to_the_one_kept_when_that_has_none()
    {
        var north = await NewTerritory("North");
        var south = await NewTerritory("South");
        var duplicate = await InTerritory(await Customer("Acme Inc"), north);
        var kept = await Customer("Acme");
        await Run(sp => sp.GetRequiredService<OpenBook.Application.Lists.MergeService>().MergeCustomersAsync(duplicate.Id, kept.Id));
        Assert.Equal(north.Id, (await _db.InDb(db => db.Customers.SingleAsync(c => c.Id == kept.Id))).TerritoryId);

        // One with a territory of its own keeps it.
        var other = await InTerritory(await Customer("Acme Ltd"), south);
        await Run(sp => sp.GetRequiredService<OpenBook.Application.Lists.MergeService>().MergeCustomersAsync(other.Id, kept.Id));
        Assert.Equal(north.Id, (await _db.InDb(db => db.Customers.SingleAsync(c => c.Id == kept.Id))).TerritoryId);
    }

    /// <summary>Runs <paramref name="work"/> in its own scope as <paramref name="username"/>, every service of it included.</summary>
    private async Task<T> As<T>(string username, Func<IServiceProvider, Task<T>> work)
    {
        TestUser.Acting.Value = username;
        try
        {
            return await Run(work);
        }
        finally
        {
            TestUser.Acting.Value = null;
        }
    }

    private Task<DateOnly> Today() => Run(sp => Task.FromResult(CompanyTime.TodayAt(sp.GetRequiredService<IClock>().UtcNow, CompanyTime.Zone)));

    /// <summary>A salesperson with a 10% discount limit, a customer of theirs, and a $100 item.</summary>
    private async Task<(PermissionSet Set, User User, Customer Customer, Item Item, DateOnly Today)> LimitedSalesperson()
    {
        var (set, user) = await Salesperson("pat", CustomerScope.All);
        set = await Run(sp => sp.GetRequiredService<PermissionSetService>().UpdateAsync(set.Id, set.Name, null, Sales(), discountLimit: new DiscountLimit(10m)));
        var income = await _db.CreateAccount("Sales", OpenBook.Domain.Accounts.AccountType.Income, "4000");
        var item = await Run(sp => sp.GetRequiredService<ItemService>().CreateAsync(new ItemDetails("Widget", ItemType.Service, income.Id, 100m)));
        return (set, user, await Customer("Acme"), item, await Today());
    }

    private static SaveEstimateCommand Quote(Customer customer, Item item, DateOnly date, decimal rate, params SalesLineDraft[] more) =>
        new(customer.Id, date, [new SalesLineDraft(item.Id, "Widgets", 2m, rate), .. more]);

    [Fact]
    public async Task A_sets_discount_limit_is_kept_audited_and_signs_its_people_out_when_it_changes()
    {
        var (set, pat) = await Salesperson("pat", CustomerScope.All);
        Assert.Null(set.MaxDiscountPercent);
        var sets = (IServiceProvider sp) => sp.GetRequiredService<PermissionSetService>();

        await Run(sp => sets(sp).UpdateAsync(set.Id, set.Name, null, Sales(), discountLimit: new DiscountLimit(12.5m)));
        var after = await _db.InDb(db => db.Users.SingleAsync(u => u.Id == pat.Id));
        Assert.NotEqual(pat.SecurityStamp, after.SecurityStamp);

        // Null keeps it; a limit with no percent takes it away.
        Assert.Equal(12.5m, (await Run(sp => sets(sp).UpdateAsync(set.Id, "Sales team", null, Sales()))).MaxDiscountPercent);
        var last = await _db.InDb(db => db.AuditRecords.Where(r => r.EntityType == PermissionSetService.EntityType && r.EntityId == set.Id)
            .OrderByDescending(r => r.Id).FirstAsync());
        Assert.Contains("\"MaxDiscountPercent\":12.5", last.After, StringComparison.Ordinal);
        Assert.Null((await Run(sp => sets(sp).UpdateAsync(set.Id, "Sales team", null, Sales(), discountLimit: new DiscountLimit(null)))).MaxDiscountPercent);

        foreach (var wrong in new[] { -1m, 100.5m, 10.123m })
            Assert.Equal("permission_set.discount_invalid", (await Assert.ThrowsAsync<DomainException>(() =>
                Run(sp => sets(sp).UpdateAsync(set.Id, "Sales team", null, Sales(), discountLimit: new DiscountLimit(wrong))))).Code);

        // What services go by is read from the database, so it counts at once.
        await Run(sp => sets(sp).UpdateAsync(set.Id, "Sales team", null, Sales(), discountLimit: new DiscountLimit(5m)));
        Assert.Equal(5m, await As("pat", sp => sp.GetRequiredService<DiscountLimits>().LimitAsync()));
        Assert.Null(await Run(sp => sp.GetRequiredService<DiscountLimits>().LimitAsync()));
    }

    [Fact]
    public async Task A_quote_past_the_limit_waits_for_approval_before_it_can_go_to_the_customer()
    {
        var (_, _, acme, item, today) = await LimitedSalesperson();

        // At 8% off it's within the limit; at 15% off it waits, saying why.
        var within = await As("pat", sp => sp.GetRequiredService<EstimateService>().CreateAsync(Quote(acme, item, today, 92m)));
        Assert.Equal(PriceApproval.NotRequired, within.Approval);
        var quote = await As("pat", sp => sp.GetRequiredService<EstimateService>().CreateAsync(Quote(acme, item, today, 85m)));
        Assert.Equal((PriceApproval.Pending, "pat"), (quote.Approval, quote.ApprovalAskedBy));
        Assert.Contains("Line 1 (Widgets): 2 at 85.00 is 15% below Acme's price of 100.00", quote.ApprovalReason, StringComparison.Ordinal);

        // Until it's approved it can't be printed, sent, queued, offered in the portal or invoiced.
        Assert.Equal("sales.not_approved", (await Assert.ThrowsAsync<DomainException>(() =>
            Run(sp => sp.GetRequiredService<OpenBook.Application.Forms.FormService>().RenderAsync(OpenBook.Application.Forms.FormKind.Estimate, quote.Id, null)))).Code);
        Assert.Equal("sales.not_approved", (await Assert.ThrowsAsync<DomainException>(() =>
            Run(sp => sp.GetRequiredService<OpenBook.Application.Forms.EmailService>().SendAsync(
                new OpenBook.Application.Forms.EmailSource(OpenBook.Domain.Email.EmailKind.Estimate, quote.Id), new OpenBook.Application.Forms.EmailDraft("a@example.com", "Quote", "Here"))))).Code);
        Assert.Equal("sales.not_approved", (await Assert.ThrowsAsync<DomainException>(() =>
            Run(sp => sp.GetRequiredService<OpenBook.Application.Forms.PrintService>().AddAsync(FormDocuments.Estimate, quote.Id)))).Code);
        Assert.Equal("sales.not_approved", (await Assert.ThrowsAsync<DomainException>(() =>
            Run(sp => sp.GetRequiredService<EstimateService>().ConvertToInvoiceAsync(quote.Id, today)))).Code);
        var token = (await Run(sp => sp.GetRequiredService<CustomerPortalService>().CreateAsync(acme.Id))).Token;
        var portal = await Run(sp => sp.GetRequiredService<CustomerPortalService>().ViewAsync(token));
        Assert.Equal([within.Id], portal!.Estimates.Select(e => e.Id));
        Assert.Null(await Run(sp => sp.GetRequiredService<CustomerPortalService>().EstimateForAsync(token, quote.Id)));
        Assert.Equal([quote.Id], (await Run(sp => sp.GetRequiredService<PriceApprovalService>().ListAsync())).Select(i => i.Id));

        // The salesperson can't approve their own discount; someone without a limit can.
        Assert.Equal("approval.limited", (await Assert.ThrowsAsync<DomainException>(() =>
            As("pat", sp => sp.GetRequiredService<PriceApprovalService>().ApproveEstimateAsync(quote.Id, null)))).Code);
        var approved = await Run(sp => sp.GetRequiredService<PriceApprovalService>().ApproveEstimateAsync(quote.Id, "Long-standing customer"));
        Assert.Equal((PriceApproval.Approved, LedgerDatabase.OwnerUsername), (approved.Approval, approved.ApprovalDecidedBy));
        Assert.Empty(await Run(sp => sp.GetRequiredService<PriceApprovalService>().ListAsync()));

        // The audit log has who asked, who approved and the prices.
        var decision = await _db.InDb(db => db.AuditRecords.Where(r => r.EntityType == "estimate" && r.EntityId == quote.Id).OrderByDescending(r => r.Id).FirstAsync());
        Assert.Equal(LedgerDatabase.OwnerUsername, decision.Actor);
        Assert.Contains("\"Approval\":\"Approved\"", decision.After, StringComparison.Ordinal);
        Assert.Contains("\"ApprovalAskedBy\":\"pat\"", decision.After, StringComparison.Ordinal);
        Assert.Contains("\"Rate\":85", decision.After, StringComparison.Ordinal);
        var asked = await _db.InDb(db => db.AuditRecords.SingleAsync(r => r.EntityType == "estimate" && r.EntityId == quote.Id && r.Action == OpenBook.Domain.Auditing.AuditAction.Created));
        Assert.Equal("pat", asked.Actor);

        // Saved again as it was, it stays approved; with a deeper cut it waits again.
        Assert.Equal(PriceApproval.Approved, (await As("pat", sp => sp.GetRequiredService<EstimateService>().UpdateAsync(quote.Id, Quote(acme, item, today, 85m) with { Memo = "Thanks" }))).Approval);
        Assert.Equal(PriceApproval.Pending, (await As("pat", sp => sp.GetRequiredService<EstimateService>().UpdateAsync(quote.Id, Quote(acme, item, today, 80m)))).Approval);
        await Run(sp => sp.GetRequiredService<PriceApprovalService>().ApproveEstimateAsync(quote.Id, null));

        // So does more of it at the approved price.
        var more = await As("pat", sp => sp.GetRequiredService<EstimateService>().UpdateAsync(quote.Id,
            new SaveEstimateCommand(acme.Id, today, [new SalesLineDraft(item.Id, "Widgets", 200m, 80m)])));
        Assert.Equal(PriceApproval.Pending, more.Approval);
        await As("pat", sp => sp.GetRequiredService<EstimateService>().UpdateAsync(quote.Id, Quote(acme, item, today, 80m)));
        await Run(sp => sp.GetRequiredService<PriceApprovalService>().ApproveEstimateAsync(quote.Id, null));

        var invoice = await As("pat", sp => sp.GetRequiredService<EstimateService>().ConvertToInvoiceAsync(quote.Id, today));
        Assert.Equal(160m, invoice.Subtotal);
    }

    [Fact]
    public async Task An_approval_is_refused_when_the_prices_changed_after_the_approver_opened_them()
    {
        var (_, _, acme, item, today) = await LimitedSalesperson();
        var quote = await As("pat", sp => sp.GetRequiredService<EstimateService>().CreateAsync(Quote(acme, item, today, 85m)));
        var opened = await Run(sp => sp.GetRequiredService<OpenBook.Application.IRecordVersions>().GetAsync<Estimate>(quote.Id));

        // While the manager reads 15% off, the salesperson saves 30% off: it's still waiting, but not what they read.
        Assert.Equal(PriceApproval.Pending, (await As("pat", sp => sp.GetRequiredService<EstimateService>().UpdateAsync(quote.Id, Quote(acme, item, today, 70m)))).Approval);
        Assert.Equal("approval.changed", (await Assert.ThrowsAsync<DomainException>(() =>
            Run(sp => sp.GetRequiredService<PriceApprovalService>().ApproveEstimateAsync(quote.Id, null, opened)))).Code);
        Assert.Equal("approval.changed", (await Assert.ThrowsAsync<DomainException>(() =>
            Run(sp => sp.GetRequiredService<PriceApprovalService>().SendBackEstimateAsync(quote.Id, "Too deep", opened)))).Code);
        Assert.Equal(PriceApproval.Pending, (await Run(sp => sp.GetRequiredService<EstimateService>().GetAsync(quote.Id)))!.Approval);

        // Opened again, it can be decided.
        var now = await Run(sp => sp.GetRequiredService<OpenBook.Application.IRecordVersions>().GetAsync<Estimate>(quote.Id));
        Assert.Equal(PriceApproval.Approved, (await Run(sp => sp.GetRequiredService<PriceApprovalService>().ApproveEstimateAsync(quote.Id, null, now))).Approval);

        // The same for a sales order.
        var order = await As("pat", sp => sp.GetRequiredService<SalesOrderService>().CreateAsync(new SaveSalesOrderCommand(acme.Id, today, [new SalesLineDraft(item.Id, "Widgets", 2m, 85m)])));
        Assert.Equal(PriceApproval.Pending, order.Approval);
        var orderOpened = await Run(sp => sp.GetRequiredService<OpenBook.Application.IRecordVersions>().GetAsync<SalesOrder>(order.Id));
        await As("pat", sp => sp.GetRequiredService<SalesOrderService>().UpdateAsync(order.Id, new SaveSalesOrderCommand(acme.Id, today, [new SalesLineDraft(item.Id, "Widgets", 2m, 70m)])));
        Assert.Equal("approval.changed", (await Assert.ThrowsAsync<DomainException>(() =>
            Run(sp => sp.GetRequiredService<PriceApprovalService>().ApproveSalesOrderAsync(order.Id, null, orderOpened)))).Code);
    }

    [Fact]
    public async Task A_quote_sent_back_needs_a_note_and_goes_back_to_the_salesperson()
    {
        var (set, _, acme, item, today) = await LimitedSalesperson();
        var quote = await As("pat", sp => sp.GetRequiredService<EstimateService>().CreateAsync(Quote(acme, item, today, 70m)));

        Assert.Equal("approval.reason_required", (await Assert.ThrowsAsync<DomainException>(() =>
            Run(sp => sp.GetRequiredService<PriceApprovalService>().SendBackEstimateAsync(quote.Id, " ")))).Code);
        var back = await Run(sp => sp.GetRequiredService<PriceApprovalService>().SendBackEstimateAsync(quote.Id, "No more than 10% off"));
        Assert.Equal((PriceApproval.SentBack, "No more than 10% off"), (back.Approval, back.ApprovalNote));
        Assert.False(back.CanGoOut);
        Assert.Equal([quote.Id], (await As("pat", sp => sp.GetRequiredService<PriceApprovalService>().SentBackToMeAsync())).Select(i => i.Id));
        Assert.Equal("approval.not_pending", (await Assert.ThrowsAsync<DomainException>(() =>
            Run(sp => sp.GetRequiredService<PriceApprovalService>().ApproveEstimateAsync(quote.Id, null)))).Code);

        // Still past the limit it's asked again; within it, it needs nothing.
        Assert.Equal(PriceApproval.Pending, (await As("pat", sp => sp.GetRequiredService<EstimateService>().UpdateAsync(quote.Id, Quote(acme, item, today, 88m)))).Approval);

        // Whoever saved the prices can't decide on them, even once they have no limit themselves.
        await Run(sp => sp.GetRequiredService<PermissionSetService>().UpdateAsync(set.Id, set.Name, null, Sales(), discountLimit: new DiscountLimit(null)));
        Assert.Equal("approval.own_document", (await Assert.ThrowsAsync<DomainException>(() =>
            As("pat", sp => sp.GetRequiredService<PriceApprovalService>().ApproveEstimateAsync(quote.Id, null)))).Code);
        await Run(sp => sp.GetRequiredService<PermissionSetService>().UpdateAsync(set.Id, set.Name, null, Sales(), discountLimit: new DiscountLimit(10m)));
        Assert.Equal(PriceApproval.NotRequired, (await As("pat", sp => sp.GetRequiredService<EstimateService>().UpdateAsync(quote.Id, Quote(acme, item, today, 95m)))).Approval);
    }

    [Fact]
    public async Task The_limit_counts_from_the_customers_own_price_with_the_documents_discount()
    {
        var (_, _, acme, item, today) = await LimitedSalesperson();
        var level = await Run(sp => sp.GetRequiredService<PricingService>().CreateLevelAsync(new PriceLevelDetails("Wholesale", PriceLevelKind.FixedPercent, -20m)));
        await Run(sp => sp.GetRequiredService<CustomerService>().SetPriceLevelAsync(level.Id, [acme.Id], []));

        // Their price list's 80.00 is their own price: 75.00 is 6.25% below it.
        Assert.Equal(PriceApproval.NotRequired, (await As("pat", sp => sp.GetRequiredService<EstimateService>().CreateAsync(Quote(acme, item, today, 75m)))).Approval);

        // 6.25% on the line and 5% on the document is 10.94%.
        var discount = new SalesLineDraft(null, "Spring", 0m, 5m, SalesLineKind.DiscountPercent);
        var both = await As("pat", sp => sp.GetRequiredService<EstimateService>().CreateAsync(Quote(acme, item, today, 75m, discount)));
        Assert.Equal(PriceApproval.Pending, both.Approval);
        Assert.Contains("10.94% with the discount lines", both.ApprovalReason, StringComparison.Ordinal);

        // A discount line alone past the limit, or a negative line on an income account, counts too.
        var big = new SalesLineDraft(null, "Deal", 0m, 30m, SalesLineKind.DiscountAmount);
        var off = await As("pat", sp => sp.GetRequiredService<EstimateService>().CreateAsync(Quote(acme, item, today, 80m, big)));
        Assert.Contains("The discount lines take 18.75% off", off.ApprovalReason, StringComparison.Ordinal);
        var credit = new SalesLineDraft(item.Id, "Goodwill", -1m, 30m);
        Assert.Equal(PriceApproval.Pending, (await As("pat", sp => sp.GetRequiredService<EstimateService>().CreateAsync(Quote(acme, item, today, 80m, credit)))).Approval);

        // The office has no limit.
        Assert.Equal(PriceApproval.NotRequired, (await Run(sp => sp.GetRequiredService<EstimateService>().CreateAsync(Quote(acme, item, today, 10m)))).Approval);
    }

    [Fact]
    public async Task The_limit_counts_a_line_in_another_unit_from_that_units_price()
    {
        var (_, _, acme, item, today) = await LimitedSalesperson();
        await Run(sp => sp.GetRequiredService<ItemService>().SetUnitsAsync(item.Id, [new ItemUnit("case", 12m)]));

        // A case is 1,200.00 at 100.00 each: 1,150.00 a case is within 10%, 15.00 a case isn't.
        Assert.Equal(PriceApproval.NotRequired, (await As("pat", sp => sp.GetRequiredService<EstimateService>().CreateAsync(
            new SaveEstimateCommand(acme.Id, today, [new SalesLineDraft(item.Id, "Widgets", 1m, 1150m, Unit: "case")])))).Approval);
        var cheap = await As("pat", sp => sp.GetRequiredService<EstimateService>().CreateAsync(
            new SaveEstimateCommand(acme.Id, today, [new SalesLineDraft(item.Id, "Widgets", 1m, 15m, Unit: "case")])));
        Assert.Equal(PriceApproval.Pending, cheap.Approval);
        Assert.Contains("price of 1,200.00", cheap.ApprovalReason, StringComparison.Ordinal);
        Assert.Equal("sales.discount_over_limit", (await Assert.ThrowsAsync<DomainException>(() => As("pat", sp => sp.GetRequiredService<InvoiceService>().CreateAsync(
            new CreateInvoiceCommand(acme.Id, today, [new SalesLineDraft(item.Id, "Widgets", 1m, 15m, Unit: "case")]))))).Code);
    }

    [Fact]
    public async Task Orders_wait_too_and_invoices_and_receipts_past_the_limit_are_refused()
    {
        var (_, _, acme, item, today) = await LimitedSalesperson();
        var order = await As("pat", sp => sp.GetRequiredService<SalesOrderService>().CreateAsync(
            new SaveSalesOrderCommand(acme.Id, today, [new SalesLineDraft(item.Id, "Widgets", 2m, 50m)])));
        Assert.Equal(PriceApproval.Pending, order.Approval);
        Assert.Equal("sales.not_approved", (await Assert.ThrowsAsync<DomainException>(() =>
            Run(sp => sp.GetRequiredService<SalesOrderService>().InvoiceAsync(order.Id, new InvoiceFromSourceCommand(today))))).Code);
        Assert.Equal([order.Id], (await Run(sp => sp.GetRequiredService<PriceApprovalService>().ListAsync())).Select(i => i.Id));
        await Run(sp => sp.GetRequiredService<PriceApprovalService>().ApproveSalesOrderAsync(order.Id, null));

        // Invoiced from the approved order it's at the order's prices.
        var fromOrder = await As("pat", sp => sp.GetRequiredService<SalesOrderService>().InvoiceAsync(order.Id, new InvoiceFromSourceCommand(today)));
        Assert.Equal(100m, fromOrder.Subtotal);

        // Made directly, an invoice or sales receipt past the limit is refused; within it, it posts as ever.
        var refused = await Assert.ThrowsAsync<DomainException>(() => As("pat", sp => sp.GetRequiredService<InvoiceService>().CreateAsync(
            new CreateInvoiceCommand(acme.Id, today, [new SalesLineDraft(item.Id, "Widgets", 1m, 60m)]))));
        Assert.Equal("sales.discount_over_limit", refused.Code);
        Assert.Contains("discount limit of 10%", refused.Message, StringComparison.Ordinal);
        var invoice = await As("pat", sp => sp.GetRequiredService<InvoiceService>().CreateAsync(
            new CreateInvoiceCommand(acme.Id, today, [new SalesLineDraft(item.Id, "Widgets", 1m, 95m)])));
        var bank = await _db.CreateAccount("Checking", OpenBook.Domain.Accounts.AccountType.Bank, "1000");
        Assert.Equal("sales.discount_over_limit", (await Assert.ThrowsAsync<DomainException>(() => As("pat", sp => sp.GetRequiredService<SalesReceiptService>().CreateAsync(
            new CreateSalesReceiptCommand(null, today, bank.Id, [new SalesLineDraft(item.Id, "Widgets", 1m, 50m)]))))).Code);

        // Changing an invoice is checked the same way, but lines left at their price aren't asked about again.
        var change = new ChangeInvoiceCommand(today, [new SalesLineDraft(item.Id, "Widgets", 1m, 70m)], "Price agreed");
        Assert.Equal("sales.discount_over_limit", (await Assert.ThrowsAsync<DomainException>(() =>
            As("pat", sp => sp.GetRequiredService<InvoiceService>().ChangeAsync(invoice.Id, change)))).Code);
        var kept = await Run(sp => sp.GetRequiredService<InvoiceService>().ChangeAsync(invoice.Id, change));
        Assert.Equal(70m, (await As("pat", sp => sp.GetRequiredService<InvoiceService>().ChangeAsync(invoice.Id, change with { Reason = "Memo", Memo = "Thanks" }))).Subtotal);
        Assert.Equal(70m, kept.Subtotal);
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
