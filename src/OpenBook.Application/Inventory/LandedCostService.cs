using System.Text.Json;
using OpenBook.Application.Accounts;
using OpenBook.Application.Ledger;
using OpenBook.Application.Purchases;
using OpenBook.Application.Sales;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Inventory;
using OpenBook.Domain.Ledger;
using OpenBook.Domain.Purchases;

namespace OpenBook.Application.Inventory;

/// <param name="FromAccountId">Where the cost was entered (null: "Landed Cost Clearing", created on first use).</param>
/// <param name="ItemIds">Only the stock of these items on the bills gets the cost (C077); empty or null for all of it.</param>
public sealed record CreateLandedCostCommand(
    DateOnly Date, decimal Amount, IReadOnlyList<Guid> BillIds, LandedCostMethod Method = LandedCostMethod.ByValue, Guid? FromAccountId = null, string? Memo = null,
    IReadOnlyList<Guid>? ItemIds = null);

/// <summary>A posted bill that brought stock in, which a landed cost can go on.</summary>
/// <param name="ItemIds">The items it brought in.</param>
public sealed record LandedCostCandidate(Bill Bill, string VendorName, decimal StockQuantity, decimal StockValue, IReadOnlyList<Guid>? ItemIds = null);

/// <summary>
/// Landed costs: spreads a cost (freight, duty, insurance) over the stock received on chosen bills. Each received
/// line's share is split by how much of it is still on hand: that part is added to its cost layer (and the item's
/// inventory asset account), the rest goes to the item's cost of goods sold.
/// </summary>
public sealed class LandedCostService(
    IInventoryStore store,
    ISalesStore sales,
    IPurchasesStore purchases,
    InventoryService inventory,
    InventoryAccounts inventoryAccounts,
    AccountService accounts,
    PostingEngine engine,
    IClock clock,
    ICurrentUser user)
{
    internal const string EntityType = InventorySources.LandedCost;

    public async Task<IReadOnlyList<LandedCost>> ListAsync(CancellationToken ct = default) =>
        (await store.ListLandedCostsAsync(ct)).OrderByDescending(l => l.Date).ThenByDescending(l => l.CreatedAt).ToList();

    public Task<LandedCost?> GetAsync(Guid id, CancellationToken ct = default) => store.GetLandedCostAsync(id, ct);

    /// <summary>Posted bills with stock still recorded against them, newest first.</summary>
    public async Task<IReadOnlyList<LandedCostCandidate>> CandidatesAsync(CancellationToken ct = default)
    {
        var receipts = Received(await store.ListMovementsAsync(null, ct)).ToLookup(m => m.SourceId);
        var vendors = (await purchases.ListVendorsAsync(ct)).ToDictionary(v => v.Id, v => v.DisplayName);
        var candidates = new List<LandedCostCandidate>();
        foreach (var b in (await purchases.ListBillsAsync(null, ct)).Where(b => b.Status == DocumentStatus.Posted).OrderByDescending(b => b.Date))
        {
            // A bill from an order also reaches the stock its order's deliveries brought in before it.
            var layers = receipts[b.Id].Concat((await DeliveriesAsync(b, ct)).SelectMany(id => receipts[id])).ToList();
            if (layers.Count > 0)
                candidates.Add(new LandedCostCandidate(b, vendors.GetValueOrDefault(b.VendorId) ?? "", layers.Sum(m => m.Quantity), layers.Sum(m => m.Cost),
                    [.. layers.Select(m => m.ItemId).Distinct()]));
        }

        return candidates;
    }

    /// <summary>The account landed costs come out of by default.</summary>
    public Task<Account> DefaultAccountAsync(CancellationToken ct = default) => inventoryAccounts.GetOrCreateLandedCostAsync(ct);

    public async Task<LandedCost> CreateAsync(CreateLandedCostCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        LandedCost.ValidateAmount(command.Amount);
        var billIds = (command.BillIds ?? []).Distinct().ToList();
        if (billIds.Count == 0)
            throw new DomainException("landed_cost.no_bills", "Choose the bills whose stock the cost goes on.");

        var from = command.FromAccountId is { } chosen ? (await accounts.GetChartAsync(ct)).Get(chosen) : await inventoryAccounts.GetOrCreateLandedCostAsync(ct);
        if (from.Type is AccountType.AccountsReceivable or AccountType.AccountsPayable or AccountType.Bank or AccountType.CreditCard)
            throw new DomainException("landed_cost.account_type",
                $"Landed costs can't come straight out of '{from.Name}'. Enter the freight bill or expense to a clearing or expense account, then spread it from there.");
        if (!from.IsActive)
            throw new DomainException("landed_cost.account_inactive", $"'{from.Name}' is inactive.");

        var bills = (await purchases.GetBillsAsync(billIds, ct)).ToDictionary(b => b.Id);
        var received = new List<InventoryMovement>();
        // Each layer's bill: its own, or the bill from the order whose delivery received it.
        var billOf = new Dictionary<Guid, Guid>();
        foreach (var billId in billIds)
        {
            var bill = bills.GetValueOrDefault(billId) ?? throw new EntityNotFoundException("bill", billId);
            if (bill.Status != DocumentStatus.Posted)
                throw new DomainException("landed_cost.bill_voided", $"Bill {bill.Reference ?? bill.Date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)} is voided.");
            if (bill.Date > command.Date)
                throw new DomainException("landed_cost.before_bill", "The landed cost can't be dated before the bills it goes on.");
            // A fixed order, so rounding always lands on the same line. Stock its order's deliveries received counts too.
            var layers = Received(await store.ListMovementsForSourceAsync(InventorySources.Bill, billId, ct)).ToList();
            foreach (var delivery in await DeliveriesAsync(bill, ct))
                layers.AddRange(Received(await store.ListMovementsForSourceAsync(InventorySources.PurchaseReceipt, delivery, ct)));
            var added = layers.Where(l => received.All(r => r.Id != l.Id)).OrderBy(m => m.ItemId).ThenBy(m => m.Id).ToList();
            foreach (var layer in added)
                billOf[layer.Id] = billId;
            received.AddRange(added);
        }

        // Only some of the products, when the cost was theirs alone (duty on one line of a shipment, say).
        if (command.ItemIds is { Count: > 0 } chosenItems)
        {
            var only = chosenItems.ToHashSet();
            received = [.. received.Where(r => only.Contains(r.ItemId))];
            if (received.Count == 0)
                throw new DomainException("landed_cost.no_chosen_items", "None of the products chosen came in on those bills.");
        }

        var items = await sales.GetItemsAsync(received.Select(r => r.ItemId).Distinct().ToList(), ct);
        var measures = command.Method switch
        {
            LandedCostMethod.ByWeight => received.Select(r => items[r.ItemId].Weight).ToList(),
            LandedCostMethod.ByVolume => received.Select(r => items[r.ItemId].Volume).ToList(),
            _ => null,
        };
        var shares = LandedCost.Allocate(command.Amount, received.Select(r => (r.Quantity, r.Cost)).ToList(), command.Method, measures);
        if (items.Values.FirstOrDefault(i => i.InventoryAssetAccountId == from.Id) is { } own)
            throw new DomainException("landed_cost.account_is_stock", $"'{from.Name}' is where {own.Name} is kept, so the cost would come out of the same account it goes into. Use the account the freight or duty was entered to.");
        var lines = new List<(Guid BillId, Guid LayerId, Guid ItemId, decimal Amount, decimal ToStock)>();
        var postings = new List<JournalLineDraft>();
        var movements = new List<Func<string, Guid, DateTimeOffset, InventoryMovement>>();
        for (var i = 0; i < received.Count; i++)
        {
            var receipt = received[i];
            var share = shares[i];
            var item = items[receipt.ItemId];
            var history = await store.ListMovementsAsync(item.Id, ct);
            var layer = Fifo.Layers(history).Single(l => l.LayerId == receipt.Id);

            // Stock from the layer that went into assemblies carries its share into them; the rest is on hand or gone.
            var reversed = history.Where(m => m.ReversalOf is not null).Select(m => m.ReversalOf!.Value).ToHashSet();
            var intoAssemblies = history
                .Where(m => m.LayerId == receipt.Id && m.Quantity < 0m && m.SourceType == InventorySources.AssemblyBuild && m.ReversalOf is null && !reversed.Contains(m.Id))
                .ToList();
            var built = intoAssemblies
                .GroupBy(m => m.SourceId)
                .Select(g => (BuildId: g.Key, Quantity: -g.Sum(m => m.Quantity)))
                .ToList();
            var intoBuilds = 0m;
            foreach (var (buildId, quantity) in built)
            {
                var part = Portion(share, quantity, receipt.Quantity);
                intoBuilds += part;
                await CarryIntoBuildAsync(buildId, part, billOf[receipt.Id], command.Date, lines, postings, movements, ct);
            }

            // The rest goes on the stock on hand on the cost's date (not built into assemblies since: they have their share),
            // so a back-dated cost doesn't reach cost of goods sold before the sales it's for. What was sold since carries
            // it out with the rest of the layer; only a layer that's all gone now sends it to cost of goods sold.
            var onHandThen = history.Where(m => m.LayerId == receipt.Id && m.Date <= command.Date).Sum(m => m.Quantity)
                + intoAssemblies.Where(m => m.Date > command.Date).Sum(m => m.Quantity);
            var carried = layer.RemainingQuantity > 0m ? Math.Max(0m, onHandThen) : 0m;
            // Each part rounds on its own; whatever comes last can't take more than is left of the share.
            var toStock = Math.Min(Portion(share, carried, receipt.Quantity), share - intoBuilds);
            lines.Add((billOf[receipt.Id], receipt.Id, item.Id, share - intoBuilds, toStock));
            if (toStock != 0m)
            {
                postings.Add(JournalLineDraft.Dr(item.InventoryAssetAccountId!.Value, toStock, $"Landed cost: {item.Name}"));
                var layerId = receipt.Id;
                movements.Add((type, id, at) => InventoryMovement.CostAdjustment(layerId, item.Id, command.Date, toStock, type, id, at));
            }

            if (share - intoBuilds - toStock != 0m)
                postings.Add(JournalLineDraft.Dr(item.CostAccountId!.Value, share - intoBuilds - toStock, $"Landed cost: {item.Name} already sold"));
        }

        postings.Add(JournalLineDraft.Cr(from.Id, command.Amount, "Landed cost"));
        var landedId = Guid.CreateVersion7();
        var entry = await engine.StageAsync(new PostJournalEntryCommand(command.Date, postings, command.Memo ?? "Landed cost", LandedCost.Source, landedId), ct);
        var landed = LandedCost.Create(landedId, command.Date, from.Id, command.Amount, command.Method, lines, entry.Id, clock.UtcNow, command.Memo);
        await inventory.ApplyAsync(new InventoryPlan(postings, movements), EntityType, landedId, ct);
        store.Add(landed);
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Created, EntityType, landedId, null, Snapshot(landed)));
        await store.SaveChangesAsync(ct);
        return landed;
    }

    /// <summary>Takes the cost back off the layers, refused once stock from them has moved since (the cost has been used).</summary>
    public async Task<LandedCost> VoidAsync(Guid id, string reason, CancellationToken ct = default)
    {
        var landed = await store.GetLandedCostAsync(id, ct) ?? throw new EntityNotFoundException(EntityType, id);
        if (landed.Status == DocumentStatus.Voided)
            throw new DomainException("landed_cost.voided", "This landed cost is already voided.");

        var own = await store.ListMovementsForSourceAsync(EntityType, id, ct);
        foreach (var adjustment in own.Where(m => m.ReversalOf is null))
        {
            // What was undone since, and moves between places, leave the cost where it was.
            var history = await store.ListMovementsAsync(adjustment.ItemId, ct);
            var undone = history.Where(m => m.ReversalOf is not null).Select(m => m.ReversalOf!.Value).ToHashSet();
            var later = history.Any(m => m.LayerId == adjustment.LayerId && !(m.SourceType == EntityType && m.SourceId == id)
                && m.ReversalOf is null && !undone.Contains(m.Id) && m.SourceType != InventorySources.Transfer
                && (m.CreatedAt > adjustment.CreatedAt || (m.CreatedAt == adjustment.CreatedAt && m.Id.CompareTo(adjustment.Id) > 0)));
            if (later)
            {
                var item = (await sales.GetItemsAsync([adjustment.ItemId], ct)).GetValueOrDefault(adjustment.ItemId);
                throw new DomainException("inventory.layer_used",
                    $"Some of the {item?.Name ?? "stock"} this cost went on has been sold or adjusted since, so it can't be voided. Post a correcting adjustment instead.");
            }
        }

        var plan = await inventory.PlanReversalAsync(EntityType, id, landed.Date, "this landed cost", ct);
        var before = Snapshot(landed);
        await engine.StageVoidAsync(landed.JournalEntryId, reason, fromDocument: true, ct);
        await inventory.ApplyAsync(plan, EntityType, id, ct);
        landed.Void();
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Voided, EntityType, id, before, Snapshot(landed)));
        await store.SaveChangesAsync(ct);
        return landed;
    }

    /// <summary>
    /// A build's share of a landed cost: spread over the assembly layers it made (by quantity), each split between the
    /// assemblies still on hand (added to the layer) and those already sold (the assembly's cost of goods sold).
    /// </summary>
    private async Task CarryIntoBuildAsync(
        Guid buildId, decimal amount, Guid billId, DateOnly date,
        List<(Guid BillId, Guid LayerId, Guid ItemId, decimal Amount, decimal ToStock)> lines,
        List<JournalLineDraft> postings, List<Func<string, Guid, DateTimeOffset, InventoryMovement>> movements, CancellationToken ct)
    {
        if (amount == 0m)
            return;
        var outputs = // Not a component sold short: its shortfall layer is a receipt of less than nothing.
        (await store.ListMovementsForSourceAsync(InventorySources.AssemblyBuild, buildId, ct)).Where(m => m.IsReceipt && m.Quantity > 0m).ToList();
        var assembly = (await sales.GetItemsAsync(outputs.Select(o => o.ItemId).Distinct().ToList(), ct)).Values.Single();
        var history = await store.ListMovementsAsync(assembly.Id, ct);
        var layers = Fifo.Layers(history).ToDictionary(l => l.LayerId);
        var parts = Shares.ByWeight(amount, [.. outputs.Select(o => o.Quantity)]);
        for (var i = 0; i < outputs.Count; i++)
        {
            var (layerId, quantity, part) = (outputs[i].Id, outputs[i].Quantity, parts[i]);
            var toStock = Portion(part, Math.Max(0m, layers[layerId].RemainingQuantity), quantity);
            lines.Add((billId, layerId, assembly.Id, part, toStock));
            if (toStock != 0m)
            {
                postings.Add(JournalLineDraft.Dr(assembly.InventoryAssetAccountId!.Value, toStock, $"Landed cost: {assembly.Name}"));
                movements.Add((type, id, at) => InventoryMovement.CostAdjustment(layerId, assembly.Id, date, toStock, type, id, at));
            }

            if (part - toStock != 0m)
                postings.Add(JournalLineDraft.Dr(assembly.CostAccountId!.Value, part - toStock, $"Landed cost: {assembly.Name} already sold"));
        }
    }

    /// <summary>The share of <paramref name="amount"/> for <paramref name="quantity"/> of <paramref name="of"/>, to the cent.</summary>
    private static decimal Portion(decimal amount, decimal quantity, decimal of) =>
        quantity <= 0m ? 0m : quantity >= of ? amount : decimal.Round(amount * quantity / of, 2, MidpointRounding.AwayFromZero);

    /// <summary>Bill receipts not undone by a void.</summary>
    /// <summary>The stock sources of the deliveries received into stock on the bill's purchase order, if it has one.</summary>
    private async Task<IReadOnlyList<Guid>> DeliveriesAsync(Bill bill, CancellationToken ct) =>
        bill.PurchaseOrderId is { } orderId && await purchases.GetPurchaseOrderAsync(orderId, ct) is { } order
            ? [.. order.Receipts.Where(r => !r.IsVoided && r.StockSourceId is not null).Select(r => r.StockSourceId!.Value).Distinct()]
            : [];

    private static IEnumerable<InventoryMovement> Received(IReadOnlyList<InventoryMovement> movements)
    {
        var reversed = movements.Where(m => m.ReversalOf is not null).Select(m => m.ReversalOf!.Value).ToHashSet();
        return movements.Where(m => m.IsReceipt && m.SourceType is InventorySources.Bill or InventorySources.PurchaseReceipt && m.ReversalOf is null && !reversed.Contains(m.Id));
    }

    private static string Snapshot(LandedCost l) => JsonSerializer.Serialize(new
    {
        l.Date,
        l.FromAccountId,
        l.Amount,
        Method = l.Method.ToString(),
        l.Memo,
        Status = l.Status.ToString(),
        Lines = l.Lines.Select(x => new { x.BillId, x.ItemId, x.Amount, x.ToStock }),
    });
}
