using System.Text.Json;
using OpenBook.Application.Pricing;
using OpenBook.Application.SalesTax;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Sales;

namespace OpenBook.Application.Sales;

/// <param name="Balance">What they owe: open invoices less unused credit, as on the aging and statements.</param>
/// <param name="Level">0 at the top; sub-customers count up from 1.</param>
/// <param name="FullName">"Parent:Child".</param>
/// <param name="Credit">Unused credit memos and unapplied payments.</param>
/// <summary>A customer with its place in the tree and full name ("Parent:Child"), without balances.</summary>
public sealed record CustomerEntry(Customer Customer, int Level, string FullName);

public sealed record CustomerSummary(Customer Customer, decimal Balance, int OpenInvoices, decimal Overdue, int Level = 0, string? FullName = null, decimal Credit = 0m);

public sealed class CustomerService(ISalesStore store, ISalesTaxStore taxes, IPricingStore pricing, ReceivablesService receivables, IClock clock, ICurrentUser user,
    CustomerAccess access)
{
    private const string EntityType = "customer";

    /// <param name="today">For working out what's overdue.</param>
    /// <summary>
    /// A sentence for sales forms when a customer is on credit hold, or owes (with what's billed with them) at or over their
    /// credit limit; null otherwise. Sales go ahead either way.
    /// </summary>
    public async Task<string?> CreditWarningAsync(Guid customerId, CancellationToken ct = default)
    {
        var customers = await store.ListCustomersAsync(ct);
        var byId = customers.ToDictionary(c => c.Id);
        if (!byId.TryGetValue(customerId, out var customer))
            return null;
        var billTo = byId[CustomerTree.BillTo(customerId, byId)];
        if (billTo.CreditHold)
            return $"{billTo.DisplayName} is on credit hold. Check with whoever looks after their account before selling on credit.";
        if (billTo.CreditLimit is not { } limit)
            return null;
        var owed = (await ListAsync(CompanyTime.Today, includeInactive: true, ct)).Where(s => CustomerTree.BillTo(s.Customer.Id, byId) == billTo.Id).Sum(s => s.Balance);
        return owed >= limit ? $"{billTo.DisplayName} owes {owed:N2} against a credit limit of {limit:N2}." : null;
    }

    /// <summary>
    /// Customers in tree order with their full names, for pickers and names: no balances, so no A/R aging behind it.
    /// Use <see cref="ListAsync"/> only where balances are shown.
    /// </summary>
    public async Task<IReadOnlyList<CustomerEntry>> ListRecordsAsync(bool includeInactive = false, CancellationToken ct = default)
    {
        var customers = await store.ListCustomersAsync(ct);
        var names = CustomerTree.FullNames(customers);
        return CustomerTree.Ordered(customers.Where(c => includeInactive || c.IsActive))
            .Select(x => new CustomerEntry(x.Customer, x.Level, names[x.Customer.Id]))
            .ToList();
    }

    public async Task<IReadOnlyList<CustomerSummary>> ListAsync(DateOnly today, bool includeInactive = false, CancellationToken ct = default)
    {
        var customers = await store.ListCustomersAsync(ct);
        var names = CustomerTree.FullNames(customers);
        var open = (await store.ListOpenInvoicesAsync(null, ct)).ToLookup(i => i.CustomerId);
        var credit = (await receivables.AgingAsync(today, ct)).Customers.ToDictionary(a => a.Customer.Id, a => a.Credits.Sum(c => c.Amount));
        return CustomerTree.Ordered(customers.Where(c => includeInactive || c.IsActive))
            .Select(x => new CustomerSummary(
                x.Customer,
                open[x.Customer.Id].Sum(i => i.Balance) - credit.GetValueOrDefault(x.Customer.Id),
                open[x.Customer.Id].Count(),
                open[x.Customer.Id].Where(i => i.IsOverdue(today)).Sum(i => i.Balance),
                x.Level,
                names[x.Customer.Id],
                credit.GetValueOrDefault(x.Customer.Id)))
            .ToList();
    }

    /// <summary>
    /// Who gets a statement: everyone with a balance, sub-customers billed with a parent counted in the parent's, once each.
    /// </summary>
    public async Task<IReadOnlyList<CustomerSummary>> StatementListAsync(DateOnly today, CancellationToken ct = default)
    {
        var all = await ListAsync(today, includeInactive: true, ct);
        var byId = all.ToDictionary(s => s.Customer.Id, s => s.Customer);
        return all.GroupBy(s => CustomerTree.BillTo(s.Customer.Id, byId))
            .Select(g => all.Single(s => s.Customer.Id == g.Key) with { Balance = g.Sum(s => s.Balance), OpenInvoices = g.Sum(s => s.OpenInvoices), Overdue = g.Sum(s => s.Overdue) })
            .Where(s => s.Balance != 0m)
            .ToList();
    }

    public Task<Customer?> GetAsync(Guid id, CancellationToken ct = default) => store.GetCustomerAsync(id, ct);

    /// <summary>Who is billed for this customer, however many levels up.</summary>
    public async Task<Guid> BillToAsync(Guid id, CancellationToken ct = default) =>
        CustomerTree.BillTo(id, (await store.ListCustomersAsync(ct)).ToDictionary(c => c.Id));

    /// <summary>"Parent:Child" for every customer.</summary>
    public async Task<IReadOnlyDictionary<Guid, string>> FullNamesAsync(CancellationToken ct = default) =>
        CustomerTree.FullNames(await store.ListCustomersAsync(ct));

    /// <summary>The customer's direct sub-customers, by name.</summary>
    public async Task<IReadOnlyList<Customer>> ChildrenAsync(Guid id, CancellationToken ct = default) =>
        (await store.ListCustomersAsync(ct)).Where(c => c.ParentId == id).OrderBy(c => c.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();

    public async Task<Customer> CreateAsync(CustomerDetails details, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(details);
        var reach = await access.CurrentAsync(ct);
        // Someone limited to their own customers doesn't choose price lists (L22 S4): theirs start at list prices.
        if (!reach.All)
            details = details with { PriceLevelId = null };
        await EnsureUniqueAsync(details.DisplayName, except: null, ct);
        await CheckTaxCodeAsync(details.TaxCodeId, current: null, ct);
        await CheckPriceLevelAsync(details.PriceLevelId, current: null, ct);
        await CheckParentAsync(null, details.ParentId, current: null, ct);
        if (!reach.All && reach.WorkerId is null)
            throw new DomainException("customer.no_sales_rep",
                "Your permission set reaches only your own customers, and no one on Projects → People is linked to your username, so a new customer would be out of your reach. Ask an administrator to link you.");
        var customer = Customer.Create(details);
        // Someone limited to their own customers looks after what they add, or they couldn't open it.
        if (!reach.All)
            customer.SetResponsible(reach.WorkerId);
        store.Add(customer);
        store.Add(Audit(AuditAction.Created, customer, before: null));
        await store.SaveChangesAsync(ct);
        access.Admit(customer.Id);
        return customer;
    }

    public async Task<Customer> UpdateAsync(Guid id, CustomerDetails details, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(details);
        var customer = await store.GetCustomerAsync(id, ct) ?? throw new EntityNotFoundException(EntityType, id);
        // Someone limited to their own customers keeps the customer's price list as the office set it (L22 S4).
        if (!(await access.CurrentAsync(ct)).All)
            details = details with { PriceLevelId = customer.PriceLevelId };
        await EnsureUniqueAsync(details.DisplayName, except: id, ct);
        await CheckTaxCodeAsync(details.TaxCodeId, customer.TaxCodeId, ct);
        await CheckPriceLevelAsync(details.PriceLevelId, customer.PriceLevelId, ct);
        await CheckParentAsync(customer.Id, details.ParentId, customer.ParentId, ct);
        if (customer.BillWithParent && (!details.BillWithParent || details.ParentId != customer.ParentId))
            await EnsureNotSettledByOthersAsync(customer, ct);
        var before = Snapshot(customer);
        customer.Update(details);
        store.Add(Audit(AuditAction.Updated, customer, before));
        await store.SaveChangesAsync(ct);
        return customer;
    }

    /// <summary>
    /// A statement lists an account's own documents, so while another customer's money settles this one's invoices
    /// they have to stay on one account, or each statement shows half of it.
    /// </summary>
    private async Task EnsureNotSettledByOthersAsync(Customer customer, CancellationToken ct)
    {
        var documents = await store.ListReceivablesForAsync([customer.Id], ct);
        var own = documents.Invoices.Where(i => i.CustomerId == customer.Id).Select(i => i.Id).ToHashSet();
        var others = documents.Payments.Where(p => p.Status == DocumentStatus.Posted && p.CustomerId != customer.Id).SelectMany(p => p.Applications.Select(a => a.InvoiceId))
            .Concat(documents.CreditMemos.Where(c => c.Status == DocumentStatus.Posted && c.CustomerId != customer.Id).SelectMany(c => c.Applications.Select(a => a.InvoiceId)))
            .Concat(documents.Retainers.Where(r => r.Status == DocumentStatus.Posted && r.CustomerId != customer.Id).SelectMany(r => r.Applications.Where(a => !a.IsVoided).Select(a => a.InvoiceId)));
        if (others.Any(own.Contains))
            throw new DomainException("customer.settled_by_parent", $"Payments or credits from the customer billed for {customer.DisplayName} are applied to its invoices, so it stays billed with them.");
    }

    public async Task<Customer> SetActiveAsync(Guid id, bool active, CancellationToken ct = default)
    {
        var customer = await store.GetCustomerAsync(id, ct) ?? throw new EntityNotFoundException(EntityType, id);
        if (customer.IsActive == active)
            return customer;
        if (!active && (await store.ListInvoicesAsync(id, ct)).Any(i => i.IsOpen))
            throw new DomainException("customer.has_balance", $"{customer.DisplayName} has unpaid invoices, so they can't be made inactive.");
        if (!active && (await store.ListRecurringInvoicesAsync(ct)).FirstOrDefault(r => r.CustomerId == id && r.IsActive) is { } recurring)
            throw new DomainException("customer.has_recurring", $"{customer.DisplayName} has a recurring invoice, \"{recurring.Name}\". Stop it first, or it would fail each time it comes due.");
        var all = await store.ListCustomersAsync(ct);
        if (!active && all.Any(c => c.ParentId == id && c.IsActive))
            throw new DomainException("customer.has_active_children", $"{customer.DisplayName} has active sub-customers. Make those inactive first.");
        if (active && customer.ParentId is { } parentId && all.FirstOrDefault(c => c.Id == parentId) is { IsActive: false } inactiveParent)
            throw new DomainException("customer.parent_inactive", $"{inactiveParent.DisplayName} is inactive. Make it active first.");

        var before = Snapshot(customer);
        if (active)
            customer.Reactivate();
        else
            customer.Deactivate();
        store.Add(Audit(AuditAction.Updated, customer, before));
        await store.SaveChangesAsync(ct);
        return customer;
    }

    /// <summary>
    /// "Customers on this list" (L20 E8): puts <paramref name="add"/> on the price level and takes <paramref name="remove"/>
    /// (those on it) back to list prices, each audited as a change to the customer, in one save. Returns how many changed.
    /// </summary>
    public async Task<int> SetPriceLevelAsync(Guid levelId, IReadOnlyCollection<Guid> add, IReadOnlyCollection<Guid> remove, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(add);
        ArgumentNullException.ThrowIfNull(remove);
        if (!(await access.CurrentAsync(ct)).All)
            throw new DomainException("customer.price_level_locked", "Price lists are chosen by someone who can reach every customer.");
        var level = await pricing.GetLevelAsync(levelId, ct) ?? throw new EntityNotFoundException("price_level", levelId);
        if (add.Count > 0 && !level.IsActive)
            throw new DomainException("pricing.level_inactive", $"Price level '{level.Name}' is inactive.");
        var changed = 0;
        foreach (var (id, target) in add.Distinct().Select(id => (id, (Guid?)levelId)).Concat(remove.Distinct().Except(add).Select(id => (id, (Guid?)null))))
        {
            var customer = await store.GetCustomerAsync(id, ct) ?? throw new EntityNotFoundException(EntityType, id);
            if (customer.PriceLevelId == target || (target is null && customer.PriceLevelId != levelId))
                continue;
            var before = Snapshot(customer);
            customer.SetPriceLevel(target);
            store.Add(Audit(AuditAction.Updated, customer, before));
            changed++;
        }

        if (changed > 0)
            await store.SaveChangesAsync(ct);
        return changed;
    }

    internal AuditRecord Audit(AuditAction action, Customer c, string? before) =>
        AuditRecord.Create(clock.UtcNow, user.Actor, action, EntityType, c.Id, before, Snapshot(c));

    private async Task EnsureUniqueAsync(string name, Guid? except, CancellationToken ct)
    {
        var normalized = Customer.NormalizeName(name);
        if ((await store.ListAllCustomersAsync(ct)).Any(c => c.Id != except && string.Equals(c.DisplayName, normalized, StringComparison.OrdinalIgnoreCase)))
            throw new DomainException("customer.name_taken", $"There's already a customer named '{normalized}'.");
    }

    /// <summary>
    /// A newly chosen parent must exist and be active, can't be the customer or one of its sub-customers, and
    /// the tree stays within <see cref="CustomerTree.MaxDepth"/> levels.
    /// </summary>
    private async Task CheckParentAsync(Guid? customerId, Guid? parentId, Guid? current, CancellationToken ct)
    {
        if (parentId is not { } id || id == Guid.Empty)
            return;
        var customers = await store.ListCustomersAsync(ct);
        var byId = customers.ToDictionary(c => c.Id);
        var parent = byId.GetValueOrDefault(id) ?? throw new EntityNotFoundException(EntityType, id);
        if (id != current && !parent.IsActive)
            throw new DomainException("customer.parent_inactive", $"{parent.DisplayName} is inactive.");
        var below = 0;
        if (customerId is { } self)
        {
            if (id == self)
                throw new DomainException("customer.parent_cycle", "A customer can't be its own sub-customer.");
            var descendants = CustomerTree.Descendants(self, customers);
            if (descendants.Contains(id))
                throw new DomainException("customer.parent_cycle", $"{parent.DisplayName} is one of this customer's sub-customers.");
            below = descendants.Count == 0 ? 0 : descendants.Max(d => CustomerTree.Depth(d, byId)) - CustomerTree.Depth(self, byId);
        }

        if (CustomerTree.Depth(id, byId) + 1 + below > CustomerTree.MaxDepth)
            throw new DomainException("customer.too_deep", $"Sub-customers go at most {CustomerTree.MaxDepth} levels deep.");
    }

    /// <summary>A newly assigned price level must exist and be active; keeping an inactive one is allowed.</summary>
    private async Task CheckPriceLevelAsync(Guid? levelId, Guid? current, CancellationToken ct)
    {
        if (levelId is not { } id || id == Guid.Empty || id == current)
            return;
        var level = await pricing.GetLevelAsync(id, ct) ?? throw new EntityNotFoundException("price_level", id);
        if (!level.IsActive)
            throw new DomainException("pricing.level_inactive", $"Price level '{level.Name}' is inactive.");
    }

    /// <summary>A new default tax code must exist and be active; keeping an inactive one is allowed.</summary>
    private async Task CheckTaxCodeAsync(Guid? taxCodeId, Guid? current, CancellationToken ct)
    {
        if (taxCodeId is not { } id || id == Guid.Empty || id == current)
            return;
        var code = await taxes.GetCodeAsync(id, ct) ?? throw new EntityNotFoundException("tax_code", id);
        if (!code.IsActive)
            throw new DomainException("tax.code_inactive", $"Tax code '{code.Name}' is inactive.");
    }

    private static string Snapshot(Customer c) => JsonSerializer.Serialize(new
    {
        c.DisplayName,
        c.CompanyName,
        c.Email,
        c.Phone,
        c.BillingAddress,
        c.ShippingAddress,
        c.PaymentTermsDays,
        c.Notes,
        c.TaxCodeId,
        c.ExemptionCertificate,
        ExemptionReason = c.ExemptionReason?.ToString(),
        c.ExemptionExpiresOn,
        c.ExemptionStartsOn,
        c.ExemptionRegions,
        c.PriceLevelId,
        c.TerritoryId,
        c.ParentId,
        c.BillWithParent,
        c.NoReminders,
        c.NoLateFees,
        c.CreditLimit,
        c.CreditHold,
        c.IsActive,
    });
}
