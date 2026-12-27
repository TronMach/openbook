using System.Text.Json;
using OpenBook.Application.Accounts;
using OpenBook.Application.Inventory;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Inventory;
using OpenBook.Domain.Sales;

namespace OpenBook.Application.Sales;

/// <summary>One option of a style's variants: its name and values ("Size": S, M, L).</summary>
public sealed record VariantOption(string Name, IReadOnlyList<string> Values);

/// <summary>A scanned code found on an item (L25).</summary>
/// <param name="Unit">The item's unit it's printed on ("case"); null for a single one.</param>
/// <param name="Factor">How many base units that is.</param>
/// <param name="Code">The code as the item has it.</param>
public sealed record CodeMatch(Item Item, string? Unit, decimal Factor, string Code);

/// <summary>What a scanned code says (<see cref="ItemService.ReadCodeAsync"/>): the products it may be, and what a GS1 label adds.</summary>
/// <param name="Code">The code to look for: the product number on a GS1 label, else the code as read.</param>
/// <param name="Label">Null for an ordinary barcode. Without a product number it only holds a lot, say.</param>
public sealed record CodeReading(string Code, IReadOnlyList<CodeMatch> Found, Gs1Label? Label = null)
{
    private static readonly string[] Kilograms = ["kg", "kgs", "kilo", "kilos", "kilogram", "kilograms"];
    private static readonly string[] Pounds = ["lb", "lbs", "pound", "pounds"];

    /// <summary>
    /// What one scan counts of the product: one of the unit the code is on, or as many as the label says are in it, or
    /// its weight when the product is kept by weight.
    /// </summary>
    public (string? Unit, decimal Factor, decimal Quantity) Counts(CodeMatch match)
    {
        ArgumentNullException.ThrowIfNull(match);
        if (Label?.Count is { } count)
            // So many of the product number inside; or so many single ones in a pack whose count varies.
            return Label.Contents ? (match.Unit, match.Factor, count) : (null, 1m, count);
        if (Label?.Weight is { } weight)
        {
            var names = Label.InPounds ? Pounds : Kilograms;
            if (names.Contains(match.Item.Unit, StringComparer.OrdinalIgnoreCase))
                return (null, 1m, weight);
            if (match.Item.Units.FirstOrDefault(u => names.Contains(u.Name, StringComparer.OrdinalIgnoreCase)) is { } unit)
                return (null, 1m, decimal.Round(weight * unit.Factor, 4, MidpointRounding.AwayFromZero));
        }

        return (match.Unit, match.Factor, 1m);
    }
}

/// <summary>Products and services.</summary>
public sealed class ItemService(ISalesStore store, Purchases.IPurchasesStore purchases, AccountService accounts, IInventoryStore inventory, InventoryAccounts inventoryAccounts, IClock clock, ICurrentUser user,
    CustomerAccess access)
{
    private const string EntityType = "item";

    /// <summary>Active items and those a document being corrected already has, which it can keep though they've been deactivated.</summary>
    public async Task<IReadOnlyList<Item>> ListForDocumentAsync(IEnumerable<Guid?> onDocument, CancellationToken ct = default)
    {
        var kept = onDocument.OfType<Guid>().ToHashSet();
        return (await ListAsync(includeInactive: true, ct)).Where(i => i.IsActive || kept.Contains(i.Id)).ToList();
    }

    public async Task<IReadOnlyList<Item>> ListAsync(bool includeInactive = false, CancellationToken ct = default) =>
        (await store.ListItemsAsync(ct))
            .Where(i => includeInactive || i.IsActive)
            .OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    public async Task<Item?> GetAsync(Guid id, CancellationToken ct = default) =>
        (await store.GetItemsAsync([id], ct)).GetValueOrDefault(id);

    /// <summary>The item with this barcode (ignoring case and surrounding spaces), active or not.</summary>
    public async Task<Item?> FindByBarcodeAsync(string barcode, CancellationToken ct = default) =>
        await FindCodeAsync(barcode, ct) is [var match, ..] ? match.Item : null;

    /// <summary>
    /// What a scanned code is (L25): the item, active or not, and the unit it's printed on. The very same code wins; else
    /// another way of writing a retail code (<see cref="Barcodes"/>), which items entered before that rule may share, so
    /// there can be several to choose from (active ones first). Nothing when no item has it.
    /// </summary>
    public async Task<IReadOnlyList<CodeMatch>> FindCodeAsync(string? barcode, CancellationToken ct = default)
    {
        var code = barcode?.Trim();
        if (string.IsNullOrEmpty(code) || code.Length > 50)
            return [];
        var matches = (await store.ListItemsByCodeAsync(Barcodes.Forms(code), ct))
            .Select(i => i.FindCode(code) is { } found ? new CodeMatch(i, found.Unit, i.UnitFor(found.Unit).Factor, found.Code) : null)
            .OfType<CodeMatch>()
            .OrderByDescending(m => m.Item.IsActive).ThenBy(m => m.Item.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        return matches.FirstOrDefault(m => string.Equals(m.Code, code, StringComparison.OrdinalIgnoreCase)) is { } exact ? [exact] : matches;
    }

    /// <summary>
    /// What a scanned code is, GS1 labels included (L25 I6): one on a case may hold the product, its lot and its expiry date.
    /// A product that has the whole text as its barcode comes first.
    /// </summary>
    public async Task<CodeReading> ReadCodeAsync(string? scanned, CancellationToken ct = default)
    {
        var code = scanned?.Trim() ?? "";
        if (await FindCodeAsync(code, ct) is { Count: > 0 } found)
            return new CodeReading(code, found);
        return Gs1.Read(code, CompanyTime.TodayAt(clock.UtcNow, CompanyTime.Zone)) is not { } label ? new CodeReading(code, [])
            : label.Product is null ? new CodeReading(code, [], label) : new CodeReading(label.Product, await FindCodeAsync(label.Product, ct), label);
    }

    /// <summary>
    /// Puts a scanned code on an item: as its own barcode (or its unit's) when it has none yet, else among its other
    /// barcodes. Refused when any item has the code already.
    /// </summary>
    public async Task<Item> AddCodeAsync(Guid id, string code, string? unit = null, CancellationToken ct = default)
    {
        var item = await GetAsync(id, ct) ?? throw new EntityNotFoundException(EntityType, id);
        var clean = Item.NormalizeBarcode(code) ?? throw new DomainException("item.barcode_required", "Scan or type the barcode first.");
        if (item.FindCode(clean) is not null)
            throw new DomainException("item.barcode_taken", $"{item.Name} already has the barcode {clean}.");
        var (name, _) = item.UnitFor(unit);
        var details = item.Details();
        details = name is null
            ? item.Barcode is null ? details with { Barcode = clean } : details with { OtherBarcodes = [.. item.OtherBarcodes, new ItemBarcode(clean)] }
            : item.Units.First(u => u.Name == name).Barcode is null
                ? details with { Units = [.. item.Units.Select(u => u.Name == name ? u with { Barcode = clean } : u)] }
                : details with { OtherBarcodes = [.. item.OtherBarcodes, new ItemBarcode(clean, name)] };
        return await UpdateAsync(id, details, ct);
    }

    /// <summary>Replaces the item's other barcodes.</summary>
    public async Task<Item> SetOtherBarcodesAsync(Guid id, IReadOnlyList<ItemBarcode> barcodes, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(barcodes);
        var item = await GetAsync(id, ct) ?? throw new EntityNotFoundException(EntityType, id);
        return await UpdateAsync(id, item.Details() with { OtherBarcodes = barcodes }, ct);
    }

    public async Task<Item> CreateAsync(ItemDetails details, CancellationToken ct = default)
    {
        details = await WithInventoryAccountsAsync(details, ct);
        await ValidateAsync(details, except: null, ct);
        var item = Item.Create(details);
        store.Add(item);
        store.Add(Audit(AuditAction.Created, item, before: null));
        await store.SaveChangesAsync(ct);
        return item;
    }

    /// <summary>
    /// What checking an item needs, read once for a whole file of them: every item and the chart. The items are the ones this
    /// scope keeps up to date, so a change made since shows; accounts made since don't, so make those first
    /// (<see cref="WithInventoryAccountsAsync"/>).
    /// </summary>
    internal sealed record Known(List<Item> Items, ChartOfAccounts Chart);

    internal async Task<Known> ReadKnownAsync(CancellationToken ct) => new([.. await store.ListItemsAsync(ct)], await accounts.GetChartAsync(ct));

    /// <summary><see cref="CreateAsync"/> for one of many: checked against <paramref name="known"/>, which it joins, and saved with <see cref="SaveStagedAsync"/>.</summary>
    internal async Task<Item> StageAsync(ItemDetails details, Known known, CancellationToken ct)
    {
        await ValidateAsync(details, except: null, known, ct);
        var item = Item.Create(details);
        store.Add(item);
        store.Add(Audit(AuditAction.Created, item, before: null));
        known.Items.Add(item);
        return item;
    }

    internal Task SaveStagedAsync(CancellationToken ct) => store.SaveChangesAsync(ct);

    public const int MaxVariantOptions = 3;
    public const int MaxVariantValues = 20;
    public const int MaxVariantsAtOnce = 100;

    /// <summary>
    /// Makes an item for each combination of the options ("Size": S, M, L × "Colour": Red, Blue) as a variant of the
    /// style (C329): named "T-shirt - M / Red", with the style's details (not its barcode) and quantity breaks.
    /// Combinations it already has are left alone. Bundles and assemblies don't take variants.
    /// </summary>
    public async Task<IReadOnlyList<Item>> CreateVariantsAsync(Guid styleId, IReadOnlyList<VariantOption> options, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var style = await GetAsync(styleId, ct) ?? throw new EntityNotFoundException(EntityType, styleId);
        if (style.VariantOfId is not null)
            throw new DomainException("item.variant_of_variant", $"{style.Name} is a variant itself, so it can't have variants.");
        if (style.IsBundle || style.IsAssembly)
            throw new DomainException("item.variants_components", "Bundles and assemblies don't take variants: make variants of their components.");
        var cleaned = options
            .Select(o => (Name: o.Name?.Trim() ?? "", Values: (o.Values ?? []).Select(v => v?.Trim() ?? "").Where(v => v.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList()))
            .Where(o => o.Name.Length > 0 || o.Values.Count > 0)
            .ToList();
        if (cleaned.Count == 0)
            throw new DomainException("item.variants_none", "Name an option and its values, such as Size: S, M, L.");
        if (cleaned.Count > MaxVariantOptions)
            throw new DomainException("item.variants_options", $"Use at most {MaxVariantOptions} options.");
        if (cleaned.Any(o => o.Name.Length == 0 || o.Values.Count == 0))
            throw new DomainException("item.variants_option_incomplete", "Each option needs a name and at least one value.");
        if (cleaned.Any(o => o.Values.Count > MaxVariantValues))
            throw new DomainException("item.variants_values", $"Give an option at most {MaxVariantValues} values.");
        IEnumerable<IReadOnlyList<string>> combinations = [[]];
        foreach (var option in cleaned)
            combinations = combinations.SelectMany(c => option.Values.Select(v => (IReadOnlyList<string>)[.. c, v])).ToList();
        var all = combinations.ToList();
        if (all.Count > MaxVariantsAtOnce)
            throw new DomainException("item.variants_too_many", $"That's {all.Count} variants; make at most {MaxVariantsAtOnce} at once.");

        var items = await store.ListItemsAsync(ct);
        var created = new List<Item>();
        foreach (var values in all)
        {
            var name = Item.NormalizeName($"{style.Name} - {string.Join(" / ", values)}");
            if (items.Any(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase)) || created.Any(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase)))
                continue;
            var variant = Item.Create(style.Details() with { Name = name, Barcode = null, OtherBarcodes = [], Units = [.. style.Units.Select(u => u with { Barcode = null })] });
            variant.SetQuantityBreaks(style.QuantityBreaks.Select(b => (b.FromQuantity, b.Kind, b.Value)));
            variant.MakeVariantOf(style, string.Join(", ", cleaned.Select((o, i) => $"{o.Name}: {values[i]}")));
            created.Add(variant);
        }

        foreach (var variant in created)
        {
            store.Add(variant);
            store.Add(Audit(AuditAction.Created, variant, before: null));
        }

        await store.SaveChangesAsync(ct);
        return created;
    }

    /// <summary>Active income accounts, in chart order.</summary>
    public async Task<IReadOnlyList<Account>> IncomeAccountsAsync(CancellationToken ct = default) =>
        (await accounts.GetChartAsync(ct)).Ordered(includeInactive: false).Select(x => x.Account)
            .Where(a => a.Type.ClassOf() == AccountClass.Income).ToList();

    /// <summary>
    /// A service or a product not counted in stock, made from a picker while filling in a form. With no account given
    /// it goes to the first income account, and a chart without one gets a "Sales" account.
    /// </summary>
    public async Task<Item> CreateQuickAsync(string name, ItemType type, decimal rate, bool taxable, Guid? incomeAccountId, CancellationToken ct = default)
    {
        var account = incomeAccountId;
        if (account is null)
        {
            var income = await IncomeAccountsAsync(ct);
            account = income.Count > 0 ? income[0].Id : (await accounts.CreateUsualAsync(new CreateAccountCommand("Sales", AccountType.Income), ct)).Id;
        }

        return await CreateAsync(new ItemDetails(name, type, account.Value, rate, Taxable: taxable), ct);
    }

    /// <summary>
    /// "Services", for a new company that sells them, so a first invoice has something to put on a line at once: the
    /// income account with "Service" in its name, else the first. Nothing when there are items or no income account.
    /// </summary>
    public async Task<Item?> CreateStarterServiceAsync(CancellationToken ct = default)
    {
        if ((await store.ListItemsAsync(ct)).Count > 0)
            return null;
        var income = await IncomeAccountsAsync(ct);
        var account = income.FirstOrDefault(a => a.Name.Contains("Service", StringComparison.OrdinalIgnoreCase)) ?? (income.Count > 0 ? income[0] : null);
        return account is null ? null : await CreateAsync(new ItemDetails("Services", ItemType.Service, account.Id), ct);
    }

    public const string ShippingItemName = "Shipping";
    public const string ShippingAccountName = "Shipping and Delivery Income";

    /// <summary>
    /// The item a shipping charge goes on: the company's own service or non-inventory item named "Shipping" (made active
    /// again if need be), else a new untaxed service on "Shipping and Delivery Income" (made on first use). Whether
    /// shipping is taxed is the item's Taxable box.
    /// </summary>
    public async Task<Item> ShippingItemAsync(CancellationToken ct = default)
    {
        if ((await store.ListItemsAsync(ct)).FirstOrDefault(i => string.Equals(i.Name, ShippingItemName, StringComparison.OrdinalIgnoreCase)) is { } named)
        {
            if (named.Type is not (ItemType.Service or ItemType.NonInventory))
                throw new DomainException("item.shipping_not_service", $"Your item \"{named.Name}\" isn't a service or non-inventory product, so a shipping charge can't go on it. Change its type, or rename it.");
            return named.IsActive ? named : await SetActiveAsync(named.Id, true, ct);
        }

        var account = (await accounts.GetChartAsync(ct)).FindByFullName(ShippingAccountName) is { Type: AccountType.Income, IsActive: true } income
            ? income
            : await accounts.CreateUsualAsync(new CreateAccountCommand(ShippingAccountName, AccountType.Income), ct);
        return await CreateAsync(new ItemDetails(ShippingItemName, ItemType.Service, account.Id, 0m, "Shipping and delivery charged to customers.", Taxable: false), ct);
    }

    public const string RestockingFeeItemName = "Restocking fee";
    public const string RestockingFeeAccountName = "Restocking Fees";

    /// <summary>
    /// The item a return's restocking fee goes on (L17 W5): the company's own service or non-inventory item named
    /// "Restocking fee" (made active again if need be), else a new untaxed service on "Restocking Fees" income.
    /// </summary>
    public async Task<Item> RestockingFeeItemAsync(CancellationToken ct = default)
    {
        if ((await store.ListItemsAsync(ct)).FirstOrDefault(i => string.Equals(i.Name, RestockingFeeItemName, StringComparison.OrdinalIgnoreCase)) is { } named)
        {
            if (named.Type is not (ItemType.Service or ItemType.NonInventory))
                throw new DomainException("item.restocking_not_service", $"Your item \"{named.Name}\" isn't a service or non-inventory product, so a restocking fee can't go on it. Change its type, or rename it.");
            return named.IsActive ? named : await SetActiveAsync(named.Id, true, ct);
        }

        var account = (await accounts.GetChartAsync(ct)).FindByFullName(RestockingFeeAccountName) is { Type: AccountType.Income, IsActive: true } income
            ? income
            : await accounts.CreateUsualAsync(new CreateAccountCommand(RestockingFeeAccountName, AccountType.Income), ct);
        return await CreateAsync(new ItemDetails(RestockingFeeItemName, ItemType.Service, account.Id, 0m, "Kept back from the credit for goods returned.", Taxable: false), ct);
    }

    public Task<Item> UpdateAsync(Guid id, ItemDetails details, CancellationToken ct = default) => UpdateAsync(id, details, known: null, ct);

    /// <param name="known">Given for one of many, which isn't saved until <see cref="SaveStagedAsync"/>.</param>
    internal async Task<Item> UpdateAsync(Guid id, ItemDetails details, Known? known, CancellationToken ct)
    {
        var item = await GetAsync(id, ct) ?? throw new EntityNotFoundException(EntityType, id);
        // Someone whose permission set hides cost never sees the field, so the item keeps its cost (L22 S5).
        if (await access.HideCostAsync(ct))
            details = details with { PurchaseCost = item.PurchaseCost };
        // Likewise the item's own price when the set hides list prices (L22 S4).
        if (await access.HideListPriceAsync(ct))
            details = details with { Rate = item.Rate };
        details = await WithInventoryAccountsAsync(details, ct);
        await ValidateAsync(details, except: id, known ?? await ReadKnownAsync(ct), ct);
        if ((item.IsInventory || Item.IsTracked(details.Type)) && await inventory.HasMovementsAsync(id, ct))
        {
            if (details.Type != item.Type)
                throw new DomainException("item.type_locked", $"{item.Name} has stock history, so its type can't change. Make it inactive and add a new item instead.");
            if (details.InventoryAssetAccountId != item.InventoryAssetAccountId)
                throw new DomainException("item.asset_account_locked", $"{item.Name} has stock history, so its inventory asset account can't change.");
            if (details.CostMethod != item.CostMethod)
                throw new DomainException("item.cost_method_locked", $"{item.Name} has stock history, so its costing method can't change.");
            if (details.Tracking != item.Tracking)
                throw new DomainException("item.tracking_locked", $"{item.Name} has stock history, so its lot or serial tracking can't change.");
        }

        if (details.Type == ItemType.Assembly && item.Type != ItemType.Assembly
            && (await store.GetItemsAsync(item.Components.Select(c => c.ComponentItemId).ToList(), ct)).Values.FirstOrDefault(c => !c.IsInventory) is { } untracked)
            throw new DomainException("item.component_untracked", $"{untracked.Name} isn't an inventory product or assembly. Assemblies are built from tracked stock.");

        var parents = item.Type == details.Type ? [] : (await store.ListItemsAsync(ct)).Where(i => i.Components.Any(c => c.ComponentItemId == id)).ToList();
        foreach (var parent in parents)
        {
            if (details.Type == ItemType.Bundle)
                throw new DomainException("item.component_bundle", $"{item.Name} is a component of {parent.Name}, so it can't become a bundle.");
            if (parent.IsAssembly && !Item.IsTracked(details.Type))
                throw new DomainException("item.component_untracked", $"{item.Name} is a component of the assembly {parent.Name}, so its stock must stay tracked.");
        }

        var before = Snapshot(item);
        item.Update(details);
        store.Add(Audit(AuditAction.Updated, item, before));
        if (known is null)
            await store.SaveChangesAsync(ct);
        return item;
    }

    /// <summary>
    /// The few details the item panel on a document changes (L20 E5): name, description, sales price, taxable, income
    /// account, category and whether it's active. Everything else stays as it is; the same checks as the item page.
    /// </summary>
    public async Task<Item> QuickChangeAsync(Guid id, ItemQuickChange change, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(change);
        var item = await GetAsync(id, ct) ?? throw new EntityNotFoundException(EntityType, id);
        var details = item.Details() with
        {
            Name = change.Name, Description = change.Description, Rate = change.Rate, Taxable = change.Taxable,
            IncomeAccountId = change.IncomeAccountId, Category = change.Category ?? "",
        };
        if (details != item.Details())
            item = await UpdateAsync(id, details, ct);
        return item.IsActive == change.Active ? item : await SetActiveAsync(id, change.Active, ct);
    }

    public const string RetainageItemName = "Retainage";

    /// <summary>
    /// The item progress invoices hold retainage with (C338): the one marked (active again if it was deactivated), else an
    /// active service named "Retainage" on an other current asset account, else a new one. An item of that name that
    /// posts somewhere else is left alone: money held with it would come off income.
    /// </summary>
    internal async Task<Item> GetOrCreateRetainageAsync(Func<CancellationToken, Task<Account>> account, CancellationToken ct)
    {
        var all = await store.ListItemsAsync(ct);
        var item = all.Where(i => i.IsRetainage).OrderByDescending(i => i.IsActive).ThenBy(i => i.Id).FirstOrDefault();
        if (item is { IsActive: true })
            return item;
        if (item is not null)
            return await SetActiveAsync(item.Id, true, ct);

        var chart = await accounts.GetChartAsync(ct);
        if (all.FirstOrDefault(i => i.IsActive && i.Type == ItemType.Service && string.Equals(i.Name, RetainageItemName, StringComparison.OrdinalIgnoreCase)) is { } named
            && chart.Find(named.IncomeAccountId) is { Type: AccountType.OtherCurrentAsset } held)
        {
            var before = Snapshot(named);
            named.MarkRetainage(held);
            store.Add(Audit(AuditAction.Updated, named, before));
            await store.SaveChangesAsync(ct);
            return named;
        }

        bool Taken(string name) => all.Any(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase));
        var name = RetainageItemName;
        for (var n = 1; Taken(name); n++)
            name = n == 1 ? "Retainage held" : $"Retainage held ({n})";
        var posting = await account(ct);
        var details = new ItemDetails(name, ItemType.Service, posting.Id, 0m, "Retainage held back on progress invoices, and released when it's billed.", Taxable: false);
        await ValidateAsync(details, except: null, ct);
        var created = Item.Create(details);
        created.MarkRetainage(posting);
        store.Add(created);
        store.Add(Audit(AuditAction.Created, created, before: null));
        await store.SaveChangesAsync(ct);
        return created;
    }

    public async Task<Item> SetActiveAsync(Guid id, bool active, CancellationToken ct = default)
    {
        if (await GetAsync(id, ct) is { } same && same.IsActive == active)
            return same;
        var item = await StageActiveAsync(id, active, ct);
        await store.SaveChangesAsync(ct);
        return item;
    }

    /// <summary><see cref="SetActiveAsync"/> for one of many, saved with <see cref="SaveStagedAsync"/>.</summary>
    internal async Task<Item> StageActiveAsync(Guid id, bool active, CancellationToken ct)
    {
        var item = await GetAsync(id, ct) ?? throw new EntityNotFoundException(EntityType, id);
        if (item.IsActive == active)
            return item;
        var before = Snapshot(item);
        if (active)
            item.Reactivate();
        else
            item.Deactivate();
        store.Add(Audit(AuditAction.Updated, item, before));
        return item;
    }

    /// <summary>
    /// Sets a bundle's or assembly's components. Bundles take any items but bundles; assemblies take tracked items
    /// (inventory products and other assemblies), never one that contains this assembly.
    /// </summary>
    /// <summary>Replaces the item's other units (L17 W3), checked as any change to the item is; audited with it.</summary>
    public async Task<Item> SetUnitsAsync(Guid id, IReadOnlyList<ItemUnit> units, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(units);
        var item = await GetAsync(id, ct) ?? throw new EntityNotFoundException(EntityType, id);
        return await UpdateAsync(id, item.Details() with { Units = units }, ct);
    }

    public async Task<Item> SetComponentsAsync(Guid id, IReadOnlyList<(Guid ItemId, decimal Quantity)> components, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(components);
        var item = await GetAsync(id, ct) ?? throw new EntityNotFoundException(EntityType, id);
        var all = (await store.ListItemsAsync(ct)).ToDictionary(i => i.Id);
        foreach (var (componentId, _) in components)
        {
            var component = all.GetValueOrDefault(componentId) ?? throw new EntityNotFoundException(EntityType, componentId);
            // One already on the item stays: retiring a part mustn't stop the other lines being changed.
            if (!component.IsActive && item.Components.All(c => c.ComponentItemId != componentId))
                throw new DomainException("item.component_inactive", $"{component.Name} is inactive.");
            if (component.IsBundle)
                throw new DomainException("item.component_bundle", $"{component.Name} is a bundle; bundles can't go inside other items. Add its components instead.");
            if (item.IsAssembly && !component.IsInventory)
                throw new DomainException("item.component_untracked", $"{component.Name} isn't an inventory product or assembly. Assemblies are built from tracked stock.");
            if (item.IsAssembly && Contains(all, componentId, id, []))
                throw new DomainException("item.component_cycle", $"{component.Name} is built from {item.Name}, so it can't also go into it.");
        }

        var before = Snapshot(item);
        item.SetComponents(components);
        store.Add(Audit(AuditAction.Updated, item, before));
        await store.SaveChangesAsync(ct);
        return item;
    }

    /// <summary>Whether <paramref name="target"/> is in <paramref name="itemId"/>'s components, at any depth.</summary>
    private static bool Contains(IReadOnlyDictionary<Guid, Item> all, Guid itemId, Guid target, HashSet<Guid> seen)
    {
        if (itemId == target)
            return true;
        if (!seen.Add(itemId) || all.GetValueOrDefault(itemId) is not { } item)
            return false;
        return item.Components.Any(c => Contains(all, c.ComponentItemId, target, seen));
    }

    internal AuditRecord Audit(AuditAction action, Item i, string? before) =>
        AuditRecord.Create(clock.UtcNow, user.Actor, action, EntityType, i.Id, before, Snapshot(i));

    internal async Task ValidateAsync(ItemDetails details, Guid? except, CancellationToken ct) =>
        await ValidateAsync(details, except, await ReadKnownAsync(ct), ct);

    private async Task ValidateAsync(ItemDetails details, Guid? except, Known known, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(details);
        var name = Item.NormalizeName(details.Name);
        var (items, chart) = known;
        if (items.Any(i => i.Id != except && string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new DomainException("item.name_taken", $"There's already a product or service named '{name}'.");
        // A barcode is one item's (or one of its units') only: the item's codes are checked against every other item's. Another
        // way of writing a retail code (Barcodes) counts too, but only for a code the item is given now: books from before
        // L25 may hold both, and mustn't be kept from saving anything else.
        var had = except is { } self ? items.FirstOrDefault(i => i.Id == self)?.Codes ?? [] : [];
        foreach (var barcode in new[] { details.Barcode }.Concat((details.Units ?? []).Select(u => u.Barcode)).Concat((details.OtherBarcodes ?? []).Select(b => b.Code))
            .Select(Item.NormalizeBarcode).OfType<string>())
        {
            var forms = had.Any(h => string.Equals(h.Code, barcode, StringComparison.OrdinalIgnoreCase)) ? [barcode] : Barcodes.Forms(barcode);
            if (items.FirstOrDefault(i => i.Id != except && i.HasAnyCode(forms)) is { } other)
                throw new DomainException("item.barcode_taken", $"{other.Name} already has the barcode {barcode}.");
        }

        Item.EnsureIncomeAccount(chart.Get(details.IncomeAccountId), details.Type);
        if (Item.IsTracked(details.Type))
        {
            Item.EnsureInventoryAssetAccount(chart.Get(details.InventoryAssetAccountId ?? Guid.Empty));
            Item.EnsureCostAccount(chart.Get(details.CostAccountId ?? Guid.Empty));
        }

        if (details.PreferredVendorId is { } vendorId && vendorId != Guid.Empty)
        {
            var vendor = await purchases.GetVendorAsync(vendorId, ct) ?? throw new EntityNotFoundException("vendor", vendorId);
            if (!vendor.IsActive && (except is null || (await GetAsync(except.Value, ct))?.PreferredVendorId != vendorId))
                throw new DomainException("item.vendor_inactive", $"{vendor.DisplayName} is inactive. Choose an active vendor.");
        }
    }

    /// <summary>An inventory item without accounts gets "Inventory Asset" and "Cost of Goods Sold" (created on first use).</summary>
    internal async Task<ItemDetails> WithInventoryAccountsAsync(ItemDetails details, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(details);
        if (!Item.IsTracked(details.Type))
            return details;
        if (details.InventoryAssetAccountId is null || details.InventoryAssetAccountId == Guid.Empty)
            details = details with { InventoryAssetAccountId = (await inventoryAccounts.GetOrCreateAssetAsync(ct)).Id };
        if (details.CostAccountId is null || details.CostAccountId == Guid.Empty)
            details = details with { CostAccountId = (await inventoryAccounts.GetOrCreateCostAsync(ct)).Id };
        return details;
    }

    private static string Snapshot(Item i) => JsonSerializer.Serialize(new
    {
        i.Name,
        Type = i.Type.ToString(),
        i.Description,
        i.Rate,
        i.IncomeAccountId,
        i.Taxable,
        i.IsActive,
        i.InventoryAssetAccountId,
        i.CostAccountId,
        i.ReorderPoint,
        i.PurchaseCost,
        CostMethod = i.CostMethod.ToString(),
        Tracking = i.Tracking.ToString(),
        i.AutoBuild,
        SellShort = i.SellShort.ToString(),
        i.Barcode,
        i.PreferredVendorId,
        i.ReorderQuantity,
        i.LeadTimeDays,
        i.Category,
        i.Weight,
        i.Volume,
        i.Unit,
        i.PackUnit,
        i.PackSize,
        i.VariantOfId,
        i.VariantOptions,
        i.IsRetainage,
        Components = i.Components.Select(c => new { c.ComponentItemId, c.Quantity }).ToList(),
        QuantityBreaks = i.QuantityBreaks.Select(b => new { b.FromQuantity, Kind = b.Kind.ToString(), b.Value }).ToList(),
        Units = i.Units.Select(u => new { u.Name, u.Factor, u.Price, u.Barcode }).ToList(),
        OtherBarcodes = i.OtherBarcodes.Select(b => new { b.Code, b.Unit }).ToList(),
    });
}
