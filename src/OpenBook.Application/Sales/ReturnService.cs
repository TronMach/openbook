using System.Text.Json;
using OpenBook.Application.Inventory;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Sales;

namespace OpenBook.Application.Sales;

/// <param name="Lines">Item lines priced as they'll be credited (from an invoice, its lines' drafts; on its own, usually automatic prices).</param>
/// <param name="InvoiceId">The invoice the goods were sold on: the return can't take back more of an item than it sold.</param>
/// <param name="Number">Defaults to the next return number (RA-1001 to start).</param>
/// <param name="TaxCodeId">Null takes the invoice's tax code, else the customer's; <see cref="Guid.Empty"/> for none.</param>
/// <param name="WarehouseId">Where the goods go back into stock; null takes the invoice's warehouse, else the default.</param>
public sealed record SaveReturnCommand(
    Guid CustomerId,
    DateOnly Date,
    IReadOnlyList<SalesLineDraft> Lines,
    string Reason,
    Guid? InvoiceId = null,
    string? Number = null,
    string? CustomerReference = null,
    string? Memo = null,
    decimal RestockingFeePercent = 0m,
    Guid? TaxCodeId = null,
    Guid? LocationId = null,
    Guid? WarehouseId = null);

/// <summary>What came back of one line: how many go back into stock and how many are written off (inventory products only).</summary>
/// <param name="BackInStock">For other lines (services, drop-shipped goods), how many are credited.</param>
/// <param name="Lots">Lot or serial numbers of what goes back into stock, for tracked items.</param>
public sealed record ReceivedLine(int LineNumber, decimal BackInStock, decimal WrittenOff = 0m, string? Lots = null);

/// <param name="Lines">Null takes everything still to come back, into stock.</param>
/// <param name="Number">The credit memo's number; null for the next.</param>
public sealed record ReceiveReturnCommand(DateOnly Date, IReadOnlyList<ReceivedLine>? Lines = null, string? Number = null);

/// <summary>A return authorization with what's come back of it so far.</summary>
/// <param name="Returned">By line number: how much has come back.</param>
/// <param name="Remaining">By line number: what's still to come back of each item line.</param>
public sealed record ReturnProgress(IReadOnlyList<CreditMemo> CreditMemos, IReadOnlyDictionary<int, decimal> Returned, IReadOnlyDictionary<int, decimal> Remaining)
{
    public bool Started => CreditMemos.Any(c => c.Status == DocumentStatus.Posted);
}

/// <summary>An invoice line and how much of it can still be returned (L17 W5).</summary>
public sealed record ReturnableLine(SalesLine Line, decimal Returnable);

/// <summary>
/// Customers' return authorizations (L17 W5): what they may send back and at what credit. Receiving the goods makes the
/// credit memo, with what went back into stock and what was written off, less the restocking fee.
/// </summary>
public sealed class ReturnService(
    ISalesStore store,
    SalesLineBuilder lineBuilder,
    CreditService credits,
    ItemService items,
    WarehouseService warehouses,
    IUnitOfWork unitOfWork,
    IClock clock,
    ICurrentUser user)
{
    public const string FirstNumber = "RA-1001";

    public async Task<string> SuggestNumberAsync(CancellationToken ct = default) => Next(await store.ListReturnAuthorizationNumbersAsync(ct));

    private static string Next(IReadOnlyList<string> numbers) => numbers.Count == 0 ? FirstNumber : SalesAccounts.NextNumber(numbers);

    public Task<ReturnAuthorization?> GetAsync(Guid id, CancellationToken ct = default) => store.GetReturnAuthorizationAsync(id, ct);

    public Task<IReadOnlyList<ReturnAuthorization>> ListAsync(Guid? customerId = null, CancellationToken ct = default) =>
        store.ListReturnAuthorizationsAsync(customerId, ct);

    public Task<IReadOnlyList<ReturnAuthorization>> ForInvoiceAsync(Guid invoiceId, CancellationToken ct = default) =>
        store.ListReturnAuthorizationsForInvoiceAsync(invoiceId, ct);

    /// <summary>
    /// The invoice's product and service lines, each with how much can still be returned: what it sold less what its
    /// other returns (open ones in full, closed ones as far as goods came back) take, item by item in base units.
    /// </summary>
    public async Task<IReadOnlyList<ReturnableLine>> ReturnableAsync(Guid invoiceId, Guid? except = null, CancellationToken ct = default)
    {
        var invoice = await store.GetInvoiceAsync(invoiceId, ct) ?? throw new EntityNotFoundException("invoice", invoiceId);
        var taken = await TakenAsync(invoiceId, except, ct);
        var result = new List<ReturnableLine>();
        foreach (var line in invoice.Lines.Where(l => l.Kind == SalesLineKind.Item && l.ItemId is not null && l.Quantity > 0m).OrderBy(l => l.LineNumber))
        {
            var left = taken.GetValueOrDefault(line.ItemId!.Value);
            var take = Math.Min(left, line.BaseQuantity);
            taken[line.ItemId.Value] = left - take;
            var returnable = decimal.Round((line.BaseQuantity - take) / line.UnitFactor, SalesLine.Precision, MidpointRounding.ToZero);
            result.Add(new ReturnableLine(line, returnable));
        }

        return result;
    }

    // Base units of each item the invoice's other returns take.
    private async Task<Dictionary<Guid, decimal>> TakenAsync(Guid invoiceId, Guid? except, CancellationToken ct)
    {
        var taken = new Dictionary<Guid, decimal>();
        foreach (var other in (await store.ListReturnAuthorizationsForInvoiceAsync(invoiceId, ct)).Where(r => r.Id != except && r.Status != ReturnStatus.Cancelled))
        {
            IReadOnlyDictionary<int, decimal>? came = other.Status == ReturnStatus.Closed ? (await ProgressAsync(other, ct)).Returned : null;
            foreach (var line in other.Lines.Where(l => l.Kind == SalesLineKind.Item && l.ItemId is not null))
            {
                var quantity = came is null ? line.Quantity : came.GetValueOrDefault(line.LineNumber);
                taken[line.ItemId!.Value] = taken.GetValueOrDefault(line.ItemId.Value) + quantity * line.UnitFactor;
            }
        }

        return taken;
    }

    public async Task<ReturnAuthorization> CreateAsync(SaveReturnCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        // Until it's saved: two returns made at the same moment mustn't draw the same number.
        await using var turn = await unitOfWork.BeginTurnAsync(ct);
        var used = await store.ListReturnAuthorizationNumbersAsync(ct);
        var number = SalesAccounts.TakeNumber(command.Number ?? Next(used), used, ReturnAuthorization.NormalizeNumber,
            n => new DomainException("return.number_taken", $"Return number {n} is already used."));
        var authorization = ReturnAuthorization.Create(Guid.CreateVersion7(), number, clock.UtcNow);
        await FillAsync(authorization, command, ct);
        store.Add(authorization);
        store.Add(Audit(AuditAction.Created, authorization, null));
        await store.SaveChangesAsync(ct);
        await turn.CommitAsync(ct);
        return authorization;
    }

    /// <summary>Replaces everything but the number, until anything has come back.</summary>
    public async Task<ReturnAuthorization> UpdateAsync(Guid id, SaveReturnCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var authorization = await store.GetReturnAuthorizationAsync(id, ct) ?? throw new EntityNotFoundException(ReturnAuthorization.EntityType, id);
        if ((await ProgressAsync(authorization, ct)).Started)
            throw new DomainException("return.received", $"Goods have come back on return {authorization.Number}, so it can't be changed. Close the rest instead.");
        var before = Snapshot(authorization);
        await FillAsync(authorization, command, ct);
        store.Add(Audit(AuditAction.Updated, authorization, before));
        await store.SaveChangesAsync(ct);
        return authorization;
    }

    /// <summary>The rest won't come back: closed once anything has, else cancelled.</summary>
    public async Task<ReturnAuthorization> CloseAsync(Guid id, CancellationToken ct = default)
    {
        var authorization = await store.GetReturnAuthorizationAsync(id, ct) ?? throw new EntityNotFoundException(ReturnAuthorization.EntityType, id);
        var before = Snapshot(authorization);
        if ((await ProgressAsync(authorization, ct)).Started)
            authorization.Close();
        else
            authorization.Cancel();
        store.Add(Audit(AuditAction.Updated, authorization, before));
        await store.SaveChangesAsync(ct);
        return authorization;
    }

    public async Task<ReturnProgress> ProgressAsync(Guid id, CancellationToken ct = default) =>
        await ProgressAsync(await store.GetReturnAuthorizationAsync(id, ct) ?? throw new EntityNotFoundException(ReturnAuthorization.EntityType, id), ct);

    internal async Task<ReturnProgress> ProgressAsync(ReturnAuthorization authorization, CancellationToken ct)
    {
        var made = await store.ListCreditMemosForReturnAsync(authorization.Id, ct);
        var returned = ReturnAuthorization.Returned(made.Where(c => c.Status == DocumentStatus.Posted).Select(c => c.ReturnLines));
        var remaining = authorization.Lines.Where(l => l.Kind == SalesLineKind.Item && l.ItemId is not null)
            .ToDictionary(l => l.LineNumber, l => l.Quantity - returned.GetValueOrDefault(l.LineNumber));
        return new ReturnProgress(made, returned, remaining);
    }

    /// <summary>
    /// The goods (or some of them) came back: makes the credit memo in one save, each line credited at the return's price,
    /// what goes back into stock restocked, what's written off kept out of it, less the restocking fee. The return closes
    /// once everything has come back.
    /// </summary>
    public async Task<CreditMemo> ReceiveAsync(Guid id, ReceiveReturnCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var authorization = await store.GetReturnAuthorizationAsync(id, ct) ?? throw new EntityNotFoundException(ReturnAuthorization.EntityType, id);
        if (authorization.Status != ReturnStatus.Open)
            throw new DomainException("return.not_open", $"Return {authorization.Number} is {authorization.Status.ToString().ToLowerInvariant()}.");
        var progress = await ProgressAsync(authorization, ct);
        var received = command.Lines
            ?? progress.Remaining.Where(r => r.Value > 0m).Select(r => new ReceivedLine(r.Key, r.Value)).ToList();

        var itemsById = await store.GetItemsAsync(authorization.Lines.Where(l => l.ItemId is not null).Select(l => l.ItemId!.Value).Distinct().ToList(), ct);
        var picked = new Dictionary<int, ReceivedLine>();
        foreach (var r in received.Where(r => r.BackInStock != 0m || r.WrittenOff != 0m))
        {
            var line = authorization.Lines.FirstOrDefault(l => l.LineNumber == r.LineNumber && l.Kind == SalesLineKind.Item && l.ItemId is not null)
                ?? throw new DomainException("return.line_invalid", $"Line {r.LineNumber} isn't a product or service line of return {authorization.Number}.");
            if (picked.ContainsKey(r.LineNumber))
                throw new DomainException("return.line_twice", $"Line {r.LineNumber} is given twice.");
            if (r.BackInStock < 0m || r.WrittenOff < 0m || decimal.Round(r.BackInStock, SalesLine.Precision) != r.BackInStock || decimal.Round(r.WrittenOff, SalesLine.Precision) != r.WrittenOff)
                throw new DomainException("return.quantity", "Quantities can't be below zero, and have at most 4 decimals.");
            var item = itemsById.GetValueOrDefault(line.ItemId!.Value);
            if (r.WrittenOff != 0m && (line.DropShip || item?.Type != ItemType.Inventory))
                throw new DomainException("return.write_off_line", $"Line {r.LineNumber} ({line.Description}) isn't stock of yours, so it can't be written off.");
            var left = progress.Remaining.GetValueOrDefault(line.LineNumber);
            if (r.BackInStock + r.WrittenOff > left)
                throw new DomainException("return.exceeds_remaining", $"Only {left:0.####} of line {line.LineNumber} ({line.Description}) is still to come back.");
            picked[r.LineNumber] = r;
        }

        if (picked.Count == 0)
            throw new DomainException("return.nothing_received", "Enter how many of at least one line came back.");

        var drafts = new List<SalesLineDraft>();
        var sources = new List<ReturnSourceLine>();
        foreach (var line in authorization.Lines.Where(l => picked.ContainsKey(l.LineNumber)).OrderBy(l => l.LineNumber))
        {
            var r = picked[line.LineNumber];
            var draft = line.ToDraft() with { AutoPrice = false, Lots = null };
            if (r.BackInStock != 0m)
                drafts.Add(draft with { Quantity = r.BackInStock, Lots = string.IsNullOrWhiteSpace(r.Lots) ? null : r.Lots.Trim() });
            if (r.WrittenOff != 0m)
                drafts.Add(draft with { Quantity = r.WrittenOff, WriteOff = true });
            sources.Add(new ReturnSourceLine(line.LineNumber, r.BackInStock + r.WrittenOff));
        }

        var goods = drafts.Sum(d => decimal.Round(d.Quantity * d.Rate, 2, MidpointRounding.AwayFromZero));
        var fee = ReturnAuthorization.Fee(goods, authorization.RestockingFeePercent);
        if (fee > 0m)
        {
            var feeItem = await items.RestockingFeeItemAsync(ct);
            var percent = authorization.RestockingFeePercent.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
            drafts.Add(new SalesLineDraft(feeItem.Id, $"Restocking fee {percent}%", 1m, -fee));
        }

        // Tax goes back as the invoice charged it: the rates and exemption it had, not those on the day the goods came back.
        // Lines aren't matched to the invoice's (FromLines empty), so each keeps the return's own price and account.
        TaxAsCharged? charged = null;
        if (authorization.InvoiceId is { } invoiceId && await store.GetInvoiceAsync(invoiceId, ct) is { Status: DocumentStatus.Posted } invoice)
            charged = new TaxAsCharged(invoice.TaxCodeId, invoice.TaxExemption, invoice.CustomerId, invoice.Lines, []);

        var completes = progress.Remaining.All(r => r.Value - sources.Where(s => s.LineNumber == r.Key).Sum(s => s.Quantity) == 0m);
        var memo = TextCleaning.Cut($"Return {authorization.Number}" + (authorization.CustomerReference is { } theirs ? $" (your ref. {theirs})" : "") + $": {authorization.Reason}"
            + (authorization.Memo is { } note ? $"\n{note}" : ""), 1000);
        return await credits.CreateCreditMemoAsync(
            new CreateCreditMemoCommand(authorization.CustomerId, command.Date, drafts, command.Number, memo,
                TaxCodeId: authorization.TaxCodeId ?? Guid.Empty, LocationId: authorization.LocationId, WarehouseId: authorization.WarehouseId),
            new CreditFromReturn(authorization.Id, sources, completes, charged), ct);
    }

    private async Task FillAsync(ReturnAuthorization authorization, SaveReturnCommand command, CancellationToken ct)
    {
        var customer = await store.GetCustomerAsync(command.CustomerId, ct) ?? throw new EntityNotFoundException("customer", command.CustomerId);
        if (!customer.IsActive)
            throw new DomainException("customer.inactive", $"{customer.DisplayName} is inactive.");

        Invoice? invoice = null;
        if (command.InvoiceId is { } invoiceId && invoiceId != Guid.Empty)
        {
            invoice = await store.GetInvoiceAsync(invoiceId, ct) ?? throw new EntityNotFoundException("invoice", invoiceId);
            if (invoice.Status != DocumentStatus.Posted)
                throw new DomainException("return.invoice_voided", $"Invoice {invoice.Number} is voided.");
            if (invoice.CustomerId != customer.Id)
                throw new DomainException("return.wrong_customer", $"Invoice {invoice.Number} is for a different customer.");
        }

        // Priced as they'll be credited; tax is worked out on each credit memo.
        var (lines, _, _) = await lineBuilder.BuildAsync(command.Lines ?? [], customer, Guid.Empty, command.Date, ct);
        if (invoice is not null)
        {
            var sold = invoice.Lines.Where(l => l.Kind == SalesLineKind.Item && l.ItemId is not null)
                .GroupBy(l => l.ItemId!.Value).ToDictionary(g => g.Key, g => g.Sum(l => l.BaseQuantity));
            var taken = await TakenAsync(invoice.Id, authorization.Id, ct);
            foreach (var group in lines.Where(l => l.Kind == SalesLineKind.Item && l.ItemId is not null).GroupBy(l => l.ItemId!.Value))
            {
                var left = sold.GetValueOrDefault(group.Key) - taken.GetValueOrDefault(group.Key);
                if (group.Sum(l => l.BaseQuantity) > left)
                    throw new DomainException("return.more_than_sold",
                        $"{group.First().Description}: invoice {invoice.Number} sold {sold.GetValueOrDefault(group.Key):0.####}, and only {Math.Max(left, 0m):0.####} of that isn't on another return.");
            }
        }

        var taxCodeId = command.TaxCodeId ?? (invoice is not null ? invoice.TaxCodeId ?? Guid.Empty : customer.TaxCodeId ?? Guid.Empty);
        var warehouseId = await warehouses.CheckAsync(command.WarehouseId ?? invoice?.WarehouseId, ct);
        authorization.Update(customer.Id, command.Date, invoice?.Id, lines, command.CustomerReference, command.Reason, command.Memo,
            command.RestockingFeePercent, taxCodeId, command.LocationId ?? invoice?.LocationId, warehouseId);
    }

    private AuditRecord Audit(AuditAction action, ReturnAuthorization r, string? before) =>
        AuditRecord.Create(clock.UtcNow, user.Actor, action, ReturnAuthorization.EntityType, r.Id, before, Snapshot(r));

    internal static string Snapshot(ReturnAuthorization r) => JsonSerializer.Serialize(new
    {
        r.Number,
        r.CustomerId,
        r.Date,
        r.InvoiceId,
        r.CustomerReference,
        r.Reason,
        r.Memo,
        r.RestockingFeePercent,
        r.Total,
        Status = r.Status.ToString(),
        r.TaxCodeId,
        r.LocationId,
        r.WarehouseId,
        Lines = r.Lines.Select(l => new { l.LineNumber, Kind = l.Kind.ToString(), l.ItemId, l.Description, l.Quantity, l.UnitName, l.Rate, l.Amount, l.DropShip }),
    });
}
