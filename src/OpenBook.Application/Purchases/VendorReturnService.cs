using System.Text.Json;
using OpenBook.Application.Inventory;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Purchases;
using OpenBook.Domain.Sales;

namespace OpenBook.Application.Purchases;

/// <param name="BillId">The bill the goods were bought on: the return can't send back more of an item than it billed.</param>
/// <param name="Number">Defaults to the next vendor return number (VR-1001 to start).</param>
/// <param name="VendorReference">The vendor's return authorization number.</param>
/// <param name="WarehouseId">Where the goods leave from; null takes the bill's warehouse, else the default.</param>
public sealed record SaveVendorReturnCommand(
    Guid VendorId,
    DateOnly Date,
    IReadOnlyList<VendorReturnLineDraft> Lines,
    string Reason,
    Guid? BillId = null,
    string? Number = null,
    string? VendorReference = null,
    string? Memo = null,
    decimal RestockingFeePercent = 0m,
    Guid? WarehouseId = null);

/// <summary>How many of one line went back.</summary>
public sealed record ShippedLine(int LineNumber, decimal Quantity);

/// <param name="Lines">Null sends everything still to go.</param>
/// <param name="Reference">The vendor's credit memo number, when they've sent one.</param>
public sealed record ShipVendorReturnCommand(DateOnly Date, IReadOnlyList<ShippedLine>? Lines = null, string? Reference = null);

/// <summary>A vendor return with what's gone back so far.</summary>
public sealed record VendorReturnProgress(IReadOnlyList<VendorCredit> Credits, IReadOnlyDictionary<int, decimal> Shipped, IReadOnlyDictionary<int, decimal> Remaining)
{
    public bool Started => Credits.Any(c => c.Status == DocumentStatus.Posted);
}

/// <summary>A bill's item line and how much of it can still be sent back (L17 W5).</summary>
public sealed record ReturnableBillLine(BillLine Line, Item Item, decimal Returnable);

/// <summary>
/// Goods going back to vendors (L17 W5): shipping them makes the vendor credit, stock leaving at its cost as vendor credits
/// already take it, less the restocking fee the vendor keeps.
/// </summary>
public sealed class VendorReturnService(
    IPurchasesStore store,
    Sales.ISalesStore sales,
    VendorCreditService credits,
    PurchaseAccounts accounts,
    WarehouseService warehouses,
    IUnitOfWork unitOfWork,
    IClock clock,
    ICurrentUser user)
{
    public const string FirstNumber = "VR-1001";

    public async Task<string> SuggestNumberAsync(CancellationToken ct = default) => Next(await store.ListVendorReturnNumbersAsync(ct));

    private static string Next(IReadOnlyList<string> numbers) => numbers.Count == 0 ? FirstNumber : Sales.SalesAccounts.NextNumber(numbers);

    public Task<VendorReturn?> GetAsync(Guid id, CancellationToken ct = default) => store.GetVendorReturnAsync(id, ct);

    public Task<IReadOnlyList<VendorReturn>> ListAsync(Guid? vendorId = null, CancellationToken ct = default) => store.ListVendorReturnsAsync(vendorId, ct);

    public Task<IReadOnlyList<VendorReturn>> ForBillAsync(Guid billId, CancellationToken ct = default) => store.ListVendorReturnsForBillAsync(billId, ct);

    /// <summary>The bill's item lines, each with how much (in its unit) can still go back after the bill's other returns.</summary>
    public async Task<IReadOnlyList<ReturnableBillLine>> ReturnableAsync(Guid billId, Guid? except = null, CancellationToken ct = default)
    {
        var bill = await store.GetBillAsync(billId, ct) ?? throw new EntityNotFoundException("bill", billId);
        var lines = bill.Lines.Where(l => l.ItemId is not null && l.Quantity > 0m).OrderBy(l => l.LineNumber).ToList();
        var itemsById = await sales.GetItemsAsync(lines.Select(l => l.ItemId!.Value).Distinct().ToList(), ct);
        var taken = await TakenAsync(billId, except, ct);
        var result = new List<ReturnableBillLine>();
        foreach (var line in lines)
        {
            if (!itemsById.TryGetValue(line.ItemId!.Value, out var item))
                continue;
            var left = taken.GetValueOrDefault(item.Id);
            var take = Math.Min(left, line.Quantity!.Value);
            taken[item.Id] = left - take;
            result.Add(new ReturnableBillLine(line, item, decimal.Round((line.Quantity.Value - take) / line.UnitFactor, SalesLine.Precision, MidpointRounding.ToZero)));
        }

        return result;
    }

    // Base units of each item the bill's other returns take.
    private async Task<Dictionary<Guid, decimal>> TakenAsync(Guid billId, Guid? except, CancellationToken ct)
    {
        var taken = new Dictionary<Guid, decimal>();
        foreach (var other in (await store.ListVendorReturnsForBillAsync(billId, ct)).Where(r => r.Id != except && r.Status != ReturnStatus.Cancelled))
        {
            IReadOnlyDictionary<int, decimal>? went = other.Status == ReturnStatus.Closed ? (await ProgressAsync(other, ct)).Shipped : null;
            foreach (var line in other.Lines)
                taken[line.ItemId] = taken.GetValueOrDefault(line.ItemId) + (went is null ? line.Quantity : went.GetValueOrDefault(line.LineNumber)) * line.UnitFactor;
        }

        return taken;
    }

    public async Task<VendorReturn> CreateAsync(SaveVendorReturnCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        await using var turn = await unitOfWork.BeginTurnAsync(ct);
        var used = await store.ListVendorReturnNumbersAsync(ct);
        var number = Sales.SalesAccounts.TakeNumber(command.Number ?? Next(used), used, VendorReturn.NormalizeNumber,
            n => new DomainException("return.number_taken", $"Return number {n} is already used."));
        var vendorReturn = VendorReturn.Create(Guid.CreateVersion7(), number, clock.UtcNow);
        await FillAsync(vendorReturn, command, ct);
        store.Add(vendorReturn);
        store.Add(Audit(AuditAction.Created, vendorReturn, null));
        await store.SaveChangesAsync(ct);
        await turn.CommitAsync(ct);
        return vendorReturn;
    }

    public async Task<VendorReturn> UpdateAsync(Guid id, SaveVendorReturnCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var vendorReturn = await store.GetVendorReturnAsync(id, ct) ?? throw new EntityNotFoundException(VendorReturn.EntityType, id);
        if ((await ProgressAsync(vendorReturn, ct)).Started)
            throw new DomainException("return.received", $"Goods have gone back on return {vendorReturn.Number}, so it can't be changed. Close the rest instead.");
        var before = Snapshot(vendorReturn);
        await FillAsync(vendorReturn, command, ct);
        store.Add(Audit(AuditAction.Updated, vendorReturn, before));
        await store.SaveChangesAsync(ct);
        return vendorReturn;
    }

    /// <summary>The rest won't go back: closed once anything has, else cancelled.</summary>
    public async Task<VendorReturn> CloseAsync(Guid id, CancellationToken ct = default)
    {
        var vendorReturn = await store.GetVendorReturnAsync(id, ct) ?? throw new EntityNotFoundException(VendorReturn.EntityType, id);
        var before = Snapshot(vendorReturn);
        if ((await ProgressAsync(vendorReturn, ct)).Started)
            vendorReturn.Close();
        else
            vendorReturn.Cancel();
        store.Add(Audit(AuditAction.Updated, vendorReturn, before));
        await store.SaveChangesAsync(ct);
        return vendorReturn;
    }

    public async Task<VendorReturnProgress> ProgressAsync(Guid id, CancellationToken ct = default) =>
        await ProgressAsync(await store.GetVendorReturnAsync(id, ct) ?? throw new EntityNotFoundException(VendorReturn.EntityType, id), ct);

    internal async Task<VendorReturnProgress> ProgressAsync(VendorReturn vendorReturn, CancellationToken ct)
    {
        var made = await store.ListVendorCreditsForReturnAsync(vendorReturn.Id, ct);
        var shipped = ReturnAuthorization.Returned(made.Where(c => c.Status == DocumentStatus.Posted).Select(c => c.ReturnLines));
        var remaining = vendorReturn.Lines.ToDictionary(l => l.LineNumber, l => l.Quantity - shipped.GetValueOrDefault(l.LineNumber));
        return new VendorReturnProgress(made, shipped, remaining);
    }

    /// <summary>
    /// The goods (or some) went back: makes the vendor credit in one save, at the return's costs, stock leaving at its own
    /// cost, less the restocking fee the vendor keeps. The return closes once everything has gone.
    /// </summary>
    public async Task<VendorCredit> ShipAsync(Guid id, ShipVendorReturnCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var vendorReturn = await store.GetVendorReturnAsync(id, ct) ?? throw new EntityNotFoundException(VendorReturn.EntityType, id);
        if (vendorReturn.Status != ReturnStatus.Open)
            throw new DomainException("return.not_open", $"Return {vendorReturn.Number} is {vendorReturn.Status.ToString().ToLowerInvariant()}.");
        var progress = await ProgressAsync(vendorReturn, ct);
        var shipped = command.Lines ?? progress.Remaining.Where(r => r.Value > 0m).Select(r => new ShippedLine(r.Key, r.Value)).ToList();

        var picked = new Dictionary<int, decimal>();
        foreach (var s in shipped.Where(s => s.Quantity != 0m))
        {
            var line = vendorReturn.Lines.FirstOrDefault(l => l.LineNumber == s.LineNumber)
                ?? throw new DomainException("return.line_invalid", $"Line {s.LineNumber} isn't a line of return {vendorReturn.Number}.");
            if (picked.ContainsKey(s.LineNumber))
                throw new DomainException("return.line_twice", $"Line {s.LineNumber} is given twice.");
            if (s.Quantity < 0m || decimal.Round(s.Quantity, SalesLine.Precision) != s.Quantity)
                throw new DomainException("return.quantity", "Quantities can't be below zero, and have at most 4 decimals.");
            var left = progress.Remaining.GetValueOrDefault(line.LineNumber);
            if (s.Quantity > left)
                throw new DomainException("return.exceeds_remaining", $"Only {left:0.####} of line {line.LineNumber} ({line.Description}) is still to go back.");
            picked[line.LineNumber] = s.Quantity;
        }

        if (picked.Count == 0)
            throw new DomainException("return.nothing_received", "Enter how many of at least one line went back.");

        var drafts = new List<BillLineDraft>();
        var sources = new List<ReturnSourceLine>();
        foreach (var line in vendorReturn.Lines.Where(l => picked.ContainsKey(l.LineNumber)).OrderBy(l => l.LineNumber))
        {
            var quantity = picked[line.LineNumber];
            var amount = quantity == line.Quantity ? line.Amount : decimal.Round(quantity * line.Cost, 2, MidpointRounding.AwayFromZero);
            // The account is the item's, set by the stock plan.
            drafts.Add(new BillLineDraft(Guid.Empty, amount, line.Description, line.ItemId, quantity, Unit: line.UnitName, UnitFactor: line.UnitName is null ? null : line.UnitFactor,
                DropShip: line.DropShip));
            sources.Add(new ReturnSourceLine(line.LineNumber, quantity));
        }

        var fee = ReturnAuthorization.Fee(drafts.Sum(d => d.Amount), vendorReturn.RestockingFeePercent);
        if (fee > 0m)
        {
            var percent = vendorReturn.RestockingFeePercent.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
            drafts.Add(new BillLineDraft((await accounts.GetOrCreateRestockingFeesPaidAsync(ct)).Id, -fee, $"Restocking fee {percent}%"));
        }

        var completes = progress.Remaining.All(r => r.Value - sources.Where(s => s.LineNumber == r.Key).Sum(s => s.Quantity) == 0m);
        var memo = TextCleaning.Cut($"Return {vendorReturn.Number}" + (vendorReturn.VendorReference is { } theirs ? $" (RA {theirs})" : "") + $": {vendorReturn.Reason}"
            + (vendorReturn.Memo is { } note ? $"\n{note}" : ""), 1000);
        return await credits.CreateAsync(
            new CreateVendorCreditCommand(vendorReturn.VendorId, command.Date, drafts, command.Reference, memo),
            new VendorCreditFromReturn(vendorReturn.Id, sources, completes, vendorReturn.WarehouseId), ct);
    }

    private async Task FillAsync(VendorReturn vendorReturn, SaveVendorReturnCommand command, CancellationToken ct)
    {
        var vendor = await store.GetVendorAsync(command.VendorId, ct) ?? throw new EntityNotFoundException("vendor", command.VendorId);
        if (!vendor.IsActive)
            throw new DomainException("vendor.inactive", $"{vendor.DisplayName} is inactive.");
        var lines = command.Lines ?? [];
        var itemsById = await sales.GetItemsAsync(lines.Select(l => l.ItemId).Distinct().ToList(), ct);
        foreach (var item in itemsById.Values.Where(i => !i.IsActive))
            throw new DomainException("inventory.item_inactive", $"{item.Name} is inactive.");

        Bill? bill = null;
        if (command.BillId is { } billId && billId != Guid.Empty)
        {
            bill = await store.GetBillAsync(billId, ct) ?? throw new EntityNotFoundException("bill", billId);
            if (bill.Status != DocumentStatus.Posted)
                throw new DomainException("return.bill_voided", "That bill is voided.");
            if (bill.VendorId != vendor.Id)
                throw new DomainException("return.wrong_vendor", "That bill is from a different vendor.");
        }

        var warehouseId = await warehouses.CheckAsync(command.WarehouseId ?? bill?.WarehouseId, ct);
        vendorReturn.Update(vendor.Id, command.Date, bill?.Id, lines, itemsById, command.VendorReference, command.Reason, command.Memo,
            command.RestockingFeePercent, warehouseId);

        if (bill is not null)
        {
            var billed = bill.Lines.Where(l => l.ItemId is not null).GroupBy(l => l.ItemId!.Value).ToDictionary(g => g.Key, g => g.Sum(l => l.Quantity ?? 0m));
            var taken = await TakenAsync(bill.Id, vendorReturn.Id, ct);
            foreach (var group in vendorReturn.Lines.GroupBy(l => l.ItemId))
            {
                var left = billed.GetValueOrDefault(group.Key) - taken.GetValueOrDefault(group.Key);
                if (group.Sum(l => l.BaseQuantity) > left)
                    throw new DomainException("return.more_than_sold",
                        $"{group.First().Description}: that bill had {billed.GetValueOrDefault(group.Key):0.####}, and only {Math.Max(left, 0m):0.####} of that isn't on another return.");
            }
        }
    }

    private AuditRecord Audit(AuditAction action, VendorReturn r, string? before) =>
        AuditRecord.Create(clock.UtcNow, user.Actor, action, VendorReturn.EntityType, r.Id, before, Snapshot(r));

    internal static string Snapshot(VendorReturn r) => JsonSerializer.Serialize(new
    {
        r.Number,
        r.VendorId,
        r.Date,
        r.BillId,
        r.VendorReference,
        r.Reason,
        r.Memo,
        r.RestockingFeePercent,
        r.Total,
        Status = r.Status.ToString(),
        r.WarehouseId,
        Lines = r.Lines.Select(l => new { l.LineNumber, l.ItemId, l.Description, l.Quantity, l.UnitName, l.Cost, l.Amount, l.DropShip }),
    });
}
