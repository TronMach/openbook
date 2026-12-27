using System.Text.Json;
using OpenBook.Application.Accounts;
using OpenBook.Application.Ledger;
using OpenBook.Application.Sales;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Inventory;
using OpenBook.Domain.Ledger;

namespace OpenBook.Application.Inventory;

/// <param name="AdjustmentAccountId">Null for "Inventory Shrinkage" (created on first use).</param>
public sealed record CreateInventoryAdjustmentCommand(
    DateOnly Date,
    IReadOnlyList<InventoryAdjustmentLineDraft> Lines,
    Guid? AdjustmentAccountId = null,
    string? Reference = null,
    string? Memo = null);

/// <summary>A counted quantity: what's actually on the shelf.</summary>
public sealed record CountedItem(Guid ItemId, decimal Counted);

/// <summary>A physical count of one warehouse (null for the default one) on a date.</summary>
/// <param name="AdjustmentAccountId">Null for "Inventory Shrinkage".</param>
public sealed record InventoryCountCommand(DateOnly Date, IReadOnlyList<CountedItem> Counts, Guid? WarehouseId = null, Guid? AdjustmentAccountId = null, string? Reference = null);

/// <summary>Quantity adjustments: increases open a layer at the given unit cost, decreases take FIFO cost.</summary>
public sealed class InventoryAdjustmentService(
    IInventoryStore store,
    ISalesStore sales,
    InventoryService inventory,
    WarehouseService warehouses,
    InventoryAccounts inventoryAccounts,
    AccountService accounts,
    PostingEngine engine,
    IClock clock,
    ICurrentUser user)
{
    internal const string EntityType = InventorySources.Adjustment;

    public async Task<IReadOnlyList<InventoryAdjustment>> ListAsync(CancellationToken ct = default) =>
        (await store.ListAdjustmentsAsync(ct)).OrderByDescending(a => a.Date).ThenByDescending(a => a.CreatedAt).ToList();

    public Task<InventoryAdjustment?> GetAsync(Guid id, CancellationToken ct = default) => store.GetAdjustmentAsync(id, ct);

    public async Task<InventoryAdjustment> CreateAsync(CreateInventoryAdjustmentCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        InventoryAdjustment.Validate(command.Lines);

        // Guid.Empty is the starting stock choice: Opening Balance Equity, which a new company doesn't have yet.
        var adjustmentAccount = command.AdjustmentAccountId switch
        {
            null => await inventoryAccounts.GetOrCreateShrinkageAsync(ct),
            { } none when none == Guid.Empty => await inventoryAccounts.GetOrCreateOpeningEquityAsync(ct),
            { } accountId => (await accounts.GetChartAsync(ct)).Get(accountId),
        };
        if (adjustmentAccount.Type is AccountType.AccountsReceivable or AccountType.AccountsPayable or AccountType.Bank or AccountType.CreditCard)
            throw new DomainException("inventory.adjustment_account_type", $"Adjustments can't post to '{adjustmentAccount.Name}'. Choose an expense, cost of goods sold or equity account.");
        if (!adjustmentAccount.IsActive)
            throw new DomainException("inventory.adjustment_account_inactive", $"'{adjustmentAccount.Name}' is inactive.");

        var items = await sales.GetItemsAsync(command.Lines.Select(l => l.ItemId).ToList(), ct);
        var lines = new List<(Guid ItemId, decimal QuantityChange, decimal ValueChange, StockPlace Place, string? Lots)>();
        var histories = new Dictionary<Guid, List<InventoryMovement>>();
        var postings = new List<JournalLineDraft>();
        var corrections = new List<JournalLineDraft>();
        var later = new List<(DateOnly Date, JournalLineDraft Line)>();
        var movements = new List<Func<string, Guid, DateTimeOffset, InventoryMovement>>();
        foreach (var draft in command.Lines)
        {
            var item = InventoryService.InventoryItem(items, draft.ItemId);
            if (adjustmentAccount.Id == item.InventoryAssetAccountId)
                throw new DomainException("inventory.adjustment_account_is_asset", $"'{adjustmentAccount.Name}' holds {item.Name}'s stock, so it can't be the adjustment account.");

            var place = await warehouses.CheckAsync(draft.Place ?? StockPlace.Default, ct);
            if (!histories.TryGetValue(item.Id, out var history))
                histories[item.Id] = history = (await store.ListMovementsAsync(item.Id, ct)).ToList();
            decimal value;
            string? lots;
            if (draft.QuantityChange == 0m && draft.ValueChange is { } writeDown)
            {
                foreach (var (layerId, share) in WriteDown(item, history, command.Date, -writeDown))
                {
                    movements.Add((type, id, at) => InventoryMovement.CostAdjustment(layerId, item.Id, command.Date, -share, type, id, at));
                    // So another line for the item sees it.
                    history.Add(InventoryMovement.CostAdjustment(layerId, item.Id, command.Date, -share, InventoryService.Planned, Guid.Empty, DateTimeOffset.UnixEpoch));
                }

                lines.Add((item.Id, 0m, writeDown, place, null));
                postings.Add(JournalLineDraft.Cr(item.InventoryAssetAccountId!.Value, -writeDown, $"{item.Name}: written down"));
                continue;
            }

            var named = LotText.Parse(draft.Lots, item.Tracking, Math.Abs(draft.QuantityChange), item.Name);
            if (draft.QuantityChange > 0m)
            {
                var received = InventoryService.Required(named, item);
                InventoryService.EnsureNewSerials(item, received, history);
                // Purchase cost is blank unless someone typed it: the latest receipt or the average is a better guess than nothing.
                value = decimal.Round(draft.QuantityChange * (draft.UnitCost ?? Costing.EstimatedUnitCost(item, history)), 2, MidpointRounding.AwayFromZero);
                var receipts = received.Count > 0 ? received.Select(l => (l.Quantity, (string?)l.Lot)).ToList() : [(draft.QuantityChange, (string?)null)];
                // Stock found fills what was sold before it was counted, correcting that cost (InventoryService.Receive).
                var stock = InventoryService.Receive(item, history, InventoryService.Split(receipts, value)
                    .Select(r => InventoryService.PlannedReceipt(item, command.Date, r.Quantity, r.Cost, place, r.Lot)).ToList(), command.Date);
                movements.AddRange(stock.Movements);
                corrections.AddRange(stock.Postings);
                later.AddRange(stock.Later);
                lots = LotText.Format(received, item.Tracking);
            }
            else
            {
                if (item.Tracking == ItemTracking.Serial && draft.QuantityChange != decimal.Truncate(draft.QuantityChange))
                    throw new DomainException("lot.serial_whole", $"{item.Name} is tracked by serial number, so its quantities are whole units.");
                var filter = place.BinId is null ? StockFilter.In(place.WarehouseId) : StockFilter.At(place);
                var takes = new List<FifoTake>();
                if (named.Count == 0)
                    takes.AddRange(InventoryService.TakeAndSimulate(item, history, -draft.QuantityChange, command.Date, await inventory.ForPickingAsync(item, filter, ct)));
                foreach (var (lot, quantity) in named)
                    takes.AddRange(InventoryService.TakeAndSimulate(item, history, quantity, command.Date, filter.WithLot(lot)));
                value = -takes.Sum(t => t.Cost);
                movements.AddRange(takes.Select(t => (Func<string, Guid, DateTimeOffset, InventoryMovement>)((type, id, at) => InventoryMovement.Issue(t, item.Id, command.Date, type, id, at))));
                lots = LotText.Format(takes.Where(t => t.Lot is not null).Select(t => (t.Lot!, t.Quantity)), item.Tracking);
            }

            lines.Add((item.Id, draft.QuantityChange, value, place, lots));
            if (value > 0m)
                postings.Add(JournalLineDraft.Dr(item.InventoryAssetAccountId!.Value, value, item.Name));
            else if (value < 0m)
                postings.Add(JournalLineDraft.Cr(item.InventoryAssetAccountId!.Value, -value, item.Name));
        }

        var total = lines.Sum(l => l.ValueChange);
        if (postings.Count == 0 && corrections.Count == 0)
            throw new DomainException("inventory.adjustment_zero_value", "These changes come to no value at all, so there's nothing to post. On an inventory adjustment, enter a unit cost for stock added.");
        if (total > 0m)
            postings.Add(JournalLineDraft.Cr(adjustmentAccount.Id, total, "Inventory adjustment"));
        else if (total < 0m)
            postings.Add(JournalLineDraft.Dr(adjustmentAccount.Id, -total, "Inventory adjustment"));
        postings.AddRange(corrections);

        var id = Guid.CreateVersion7();
        var memo = command.Reference is { Length: > 0 } r ? $"Inventory adjustment {r.Trim()}" : "Inventory adjustment";
        var entry = await engine.StageAsync(new PostJournalEntryCommand(command.Date, postings, command.Memo ?? memo, InventoryAdjustment.Source, id), ct);

        var adjustment = InventoryAdjustment.Create(id, command.Date, adjustmentAccount.Id, lines, entry.Id, clock.UtcNow, command.Reference, command.Memo);
        await inventory.ApplyAsync(new InventoryPlan(postings, movements) { Later = later }, EntityType, id, ct);
        store.Add(adjustment);
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Created, EntityType, id, null, Snapshot(adjustment)));
        await store.SaveChangesAsync(ct);
        return adjustment;
    }

    /// <summary>
    /// What a write-down takes off each layer: what's on hand on the date loses value, the units stay. Only what is still
    /// on hand counts, at no more than it costs now: value taken off what has been sold since would be left with no units.
    /// Layers of an average-cost item have no cost of their own, so the whole value on hand is the limit, by quantity.
    /// </summary>
    private static List<(Guid LayerId, decimal Share)> WriteDown(Domain.Sales.Item item, List<InventoryMovement> history, DateOnly date, decimal amount)
    {
        var then = history.Where(m => m.Date <= date).ToList();
        var onHand = Fifo.Layers(history).Where(l => l.RemainingQuantity > 0m).ToDictionary(l => l.LayerId);
        var held = Fifo.Layers(then).Where(l => l.RemainingQuantity > 0m).ToList();
        var left = held.Where(l => onHand.ContainsKey(l.LayerId)).Select(l => (Then: l, Now: onHand[l.LayerId])).ToList();
        decimal before;
        decimal available;
        List<decimal> weights;
        if (item.CostMethod == Domain.Sales.InventoryCostMethod.Average)
        {
            var shortfalls = history.Where(m => m.IsShortfall).Select(m => m.Id).ToHashSet();
            weights = [.. left.Select(x => Math.Min(x.Then.RemainingQuantity, x.Now.RemainingQuantity))];
            var units = weights.Sum();
            var all = onHand.Values.Sum(l => l.RemainingQuantity);
            var now = history.Where(m => !shortfalls.Contains(m.LayerId)).Sum(m => m.Cost);
            before = then.Where(m => !shortfalls.Contains(m.LayerId)).Sum(m => m.Cost);
            available = units == 0m ? 0m : Math.Max(0m, Math.Min(before, units == all ? now : decimal.Round(now * units / all, 2, MidpointRounding.ToZero)));
        }
        else
        {
            weights = [.. left.Select(x => Math.Max(0m, Math.Min(x.Then.RemainingCost, x.Now.RemainingCost)))];
            before = held.Sum(l => Math.Max(0m, l.RemainingCost));
            available = weights.Sum();
        }

        if (amount > available)
        {
            throw new DomainException("inventory.write_down_too_much", $"{item.Name} has {available:N2} of stock on hand on that date to write down."
                + (before > available ? " The rest of what was there then has been sold or used since." : ""));
        }

        var shares = Shares.ByWeight(amount, weights);
        return [.. left.Select((x, i) => (x.Then.LayerId, Share: shares[i])).Where(x => x.Share != 0m)];
    }

    /// <summary>
    /// Records a physical count: one adjustment for the differences between what was counted and what the books hold in
    /// that warehouse on the date (increases at the item's purchase cost, into no bin; decreases from any bin, FIFO).
    /// Null when everything counted matched. Lot and serial items are counted lot by lot on an ordinary adjustment.
    /// </summary>
    public async Task<InventoryAdjustment?> CountAsync(InventoryCountCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.Counts is null || command.Counts.Count == 0)
            throw new DomainException("count.nothing", "Enter the quantity counted for at least one item.");
        if (command.Counts.Select(c => c.ItemId).Distinct().Count() != command.Counts.Count)
            throw new DomainException("count.duplicate", "Count each item once.");
        var place = await warehouses.CheckAsync(new StockPlace(command.WarehouseId, null), ct);
        var items = await sales.GetItemsAsync(command.Counts.Select(c => c.ItemId).ToList(), ct);
        var held = (await inventory.StockByPlaceAsync(null, command.Date, ct)).Where(s => s.Place.WarehouseId == place.WarehouseId)
            .GroupBy(s => s.Item.Id).ToDictionary(g => g.Key, g => g.Sum(s => s.Quantity));

        var changes = new List<(Domain.Sales.Item Item, string? Lot, decimal Change)>();
        foreach (var count in command.Counts)
        {
            var item = InventoryService.InventoryItem(items, count.ItemId);
            if (count.Counted < 0m || decimal.Round(count.Counted, Domain.Sales.SalesLine.Precision) != count.Counted)
                throw new DomainException("count.quantity_invalid", $"The count for {item.Name} must be zero or more, with up to 4 decimal places.");
            if (item.Tracking != ItemTracking.None)
                throw new DomainException("count.tracked", $"{item.Name} has lot or serial numbers: count it on an inventory adjustment, lot by lot.");
            changes.Add((item, null, count.Counted - held.GetValueOrDefault(item.Id)));
        }

        return await RecordCountAsync(command.Date, place, changes, command.AdjustmentAccountId, command.Reference ?? "Physical count", ct);
    }

    /// <summary>
    /// One adjustment for what a count found and missed; null when it all matched. A product that goes by lot or serial number gets a
    /// line for the lots found and one for those missing (more when a line can't name them all).
    /// </summary>
    internal async Task<InventoryAdjustment?> RecordCountAsync(
        DateOnly date, StockPlace place, IReadOnlyList<(Domain.Sales.Item Item, string? Lot, decimal Change)> changes, Guid? accountId, string reference, CancellationToken ct)
    {
        var lines = changes.Where(c => c.Change != 0m).GroupBy(c => (c.Item.Id, Found: c.Change > 0m)).SelectMany(g =>
        {
            var item = g.First().Item;
            return item.Tracking == ItemTracking.None ? g.Select(c => new InventoryAdjustmentLineDraft(item.Id, c.Change, null, place))
                : LotText.Lines(g.Select(c => (c.Lot!, Math.Abs(c.Change))), item.Tracking)
                    .Select(l => new InventoryAdjustmentLineDraft(item.Id, l.Sum(x => x.Quantity) * (g.Key.Found ? 1m : -1m), null, place, LotText.FormatAll(l, item.Tracking)));
        }).ToList();
        return lines.Count == 0 ? null
            : await CreateAsync(new CreateInventoryAdjustmentCommand(date, lines, accountId, reference, "Physical inventory count"), ct);
    }

    public async Task<InventoryAdjustment> VoidAsync(Guid id, string reason, CancellationToken ct = default)
    {
        var adjustment = await store.GetAdjustmentAsync(id, ct) ?? throw new EntityNotFoundException(EntityType, id);
        if (adjustment.Status == DocumentStatus.Voided)
            throw new DomainException("inventory.adjustment_voided", "This adjustment is already voided.");

        // A write-down's value went with whatever left its layers since: putting it back then would leave value with no units.
        var own = await store.ListMovementsForSourceAsync(EntityType, id, ct);
        foreach (var down in own.Where(m => !m.IsReceipt && m.Quantity == 0m && m.ReversalOf is null))
        {
            var history = await store.ListMovementsAsync(down.ItemId, ct);
            var undone = history.Where(m => m.ReversalOf is not null).Select(m => m.ReversalOf!.Value).ToHashSet();
            if (history.Any(m => m.LayerId == down.LayerId && m.SourceId != id && !m.IsReceipt && (m.Date >= down.Date || m.CreatedAt > down.CreatedAt) && m.ReversalOf is null && !undone.Contains(m.Id)))
                throw new DomainException("inventory.write_down_moved", "Stock written down here has been sold, used, moved or adjusted since, so the write-down can't be voided. Void those first, or write the value back up with a new adjustment.");
        }

        var plan = await inventory.PlanReversalAsync(EntityType, id, adjustment.Date, "this adjustment", ct);
        var before = Snapshot(adjustment);
        await engine.StageVoidAsync(adjustment.JournalEntryId, reason, fromDocument: true, ct);
        // Opening stock the books already held: the entry that took its value back out goes with it.
        var held = await engine.ListAllAsync(new JournalEntryFilter(Source: InventoryAdjustment.AlreadyHeldSource, SourceId: id), ct);
        foreach (var entry in held.Where(e => e.Status == JournalEntryStatus.Posted && e.Kind == JournalEntryKind.Standard))
            await engine.StageVoidAsync(entry.Id, reason, fromDocument: true, ct);
        await inventory.ApplyAsync(plan, EntityType, id, ct);
        adjustment.Void();
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Voided, EntityType, id, before, Snapshot(adjustment)));
        await store.SaveChangesAsync(ct);
        return adjustment;
    }

    private static string Snapshot(InventoryAdjustment a) => JsonSerializer.Serialize(new
    {
        a.Date,
        a.Reference,
        a.AdjustmentAccountId,
        a.Memo,
        Status = a.Status.ToString(),
        Lines = a.Lines.Select(l => new { l.ItemId, l.QuantityChange, l.ValueChange, l.WarehouseId, l.BinId, l.Lots }),
    });
}
