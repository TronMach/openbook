using System.Text.Json;
using OpenBook.Application.Companies;
using OpenBook.Application.Inventory;
using OpenBook.Application.Ledger;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Inventory;
using OpenBook.Domain.Ledger;
using OpenBook.Domain.Sales;

namespace OpenBook.Application.Sales;

/// <param name="TaxCodeId">Null takes the customer's tax code; <see cref="Guid.Empty"/> charges no sales tax.</param>
/// <param name="SalesRepId">Whose sale it takes back: null takes the customer's responsible person, <see cref="Guid.Empty"/> is nobody.</param>
public sealed record CreateCreditMemoCommand(
    Guid CustomerId,
    DateOnly Date,
    IReadOnlyList<SalesLineDraft> Lines,
    string? Number = null,
    string? Memo = null,
    Guid? TaxCodeId = null,
    Guid? LocationId = null,
    IReadOnlyCollection<Guid>? TagIds = null,
    Guid? WarehouseId = null,
    decimal? TaxAmount = null,
    Guid? SalesRepId = null);

/// <summary>A correction to a posted credit memo (<see cref="CreditService.ChangeCreditMemoAsync"/>). The customer can't change.</summary>
/// <param name="Lines">Every line the credit memo should have, tax lines left out (they're recalculated).</param>
/// <param name="Reason">Why it's changed; kept in the audit log and on the reversed entry.</param>
/// <param name="Number">Null keeps the credit memo's number.</param>
/// <param name="TaxCodeId">Null keeps the credit memo's tax code; <see cref="Guid.Empty"/> charges no sales tax.</param>
/// <param name="TagIds">Null keeps the entry's tags.</param>
/// <param name="WarehouseId">As for a new credit memo: null is the default warehouse.</param>
/// <param name="FromLines">For each of <paramref name="Lines"/>, the number of the line it continues (null for a new one), so
/// its custom field values follow it; null takes the lines as continuing the old ones in order.</param>
/// <param name="SalesRepId">Null keeps the credit memo's sales rep; <see cref="Guid.Empty"/> is nobody.</param>
public sealed record ChangeCreditMemoCommand(
    DateOnly Date,
    IReadOnlyList<SalesLineDraft> Lines,
    string Reason,
    string? Number = null,
    string? Memo = null,
    Guid? TaxCodeId = null,
    Guid? LocationId = null,
    IReadOnlyCollection<Guid>? TagIds = null,
    Guid? WarehouseId = null,
    IReadOnlyList<int?>? FromLines = null,
    decimal? TaxAmount = null,
    bool WorkOutTax = false,
    Guid? SalesRepId = null);

/// <summary>A credit memo made when a return authorization's goods come back (L17 W5).</summary>
/// <param name="Charged">The tax the returned goods' invoice charged, which the credit gives back whatever the rates and
/// exemption are on the day they come back; null for a return with no invoice.</param>
internal sealed record CreditFromReturn(Guid ReturnAuthorizationId, IReadOnlyList<ReturnSourceLine> Lines, bool Completes, TaxAsCharged? Charged = null);

public enum CreditKind
{
    CreditMemo,

    /// <summary>The unapplied part of a payment.</summary>
    Payment,
}

/// <summary>Credit a customer can use: a credit memo's balance or a payment's unapplied amount.</summary>
public sealed record AvailableCredit(CreditKind Kind, Guid Id, string Label, DateOnly Date, decimal Available);

public sealed record ApplyCredit(CreditKind Kind, Guid SourceId, Guid InvoiceId, decimal Amount);

public sealed record RefundCreditCommand(
    CreditKind Kind,
    Guid SourceId,
    DateOnly Date,
    Guid PaymentAccountId,
    decimal Amount,
    string? Reference = null,
    string? Memo = null);

/// <summary>
/// Customer credit: credit memos, applying credit (from credit memos or unapplied payments) to invoices,
/// and refunding it. Applying credit posts nothing, since both sides already sit in accounts receivable.
/// </summary>
public sealed class CreditService(
    ISalesStore store,
    SalesAccounts salesAccounts,
    SalesLineBuilder lineBuilder,
    InvoiceService invoices,
    PostingEngine engine,
    InventoryService inventory,
    WarehouseService warehouses,
    CustomFields.CustomFieldStamper customFields,
    ICompanyStore companies,
    ILedgerStore ledger,
    Projects.IProjectStore projects,
    SalesReps salesReps,
    InventoryAccounts inventoryAccounts,
    IUnitOfWork unitOfWork,
    IClock clock,
    ICurrentUser user)
{
    private const string CreditMemoType = "credit_memo";
    private const string RefundType = "refund";

    public Task<CreditMemo?> GetCreditMemoAsync(Guid id, CancellationToken ct = default) => store.GetCreditMemoAsync(id, ct);

    public Task<IReadOnlyList<CreditMemo>> ListCreditMemosAsync(Guid? customerId = null, CancellationToken ct = default) =>
        store.ListCreditMemosAsync(customerId, ct);

    public Task<CustomerRefund?> GetRefundAsync(Guid id, CancellationToken ct = default) => store.GetRefundAsync(id, ct);

    public Task<IReadOnlyList<CustomerRefund>> ListRefundsAsync(Guid? customerId = null, CancellationToken ct = default) =>
        store.ListRefundsAsync(customerId, ct);

    /// <summary>The customer's unused credit, oldest first.</summary>
    public async Task<IReadOnlyList<AvailableCredit>> AvailableAsync(Guid customerId, CancellationToken ct = default)
    {
        var memos = (await store.ListCreditMemosAsync(customerId, ct)).Where(c => c.Balance > 0m)
            .Select(c => new AvailableCredit(CreditKind.CreditMemo, c.Id, $"Credit memo {c.Number}", c.Date, c.Balance));
        var payments = (await store.ListPaymentsAsync(customerId, ct)).Where(p => p.Unapplied > 0m)
            .Select(p => new AvailableCredit(CreditKind.Payment, p.Id, p.Reference is null ? "Unapplied payment" : $"Unapplied payment {p.Reference}", p.Date, p.Unapplied));
        return memos.Concat(payments).OrderBy(c => c.Date).ToList();
    }

    public Task<CreditMemo> CreateCreditMemoAsync(CreateCreditMemoCommand command, CancellationToken ct = default) =>
        CreateCreditMemoAsync(command, null, ct);

    /// <summary>Where written-off returns' cost goes: Inventory Shrinkage, as stock counts use.</summary>
    private async Task<Guid> ShrinkageAsync(CancellationToken ct) => (await inventoryAccounts.GetOrCreateShrinkageAsync(ct)).Id;

    internal async Task<CreditMemo> CreateCreditMemoAsync(CreateCreditMemoCommand command, CreditFromReturn? fromReturn, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);

        // Until it's saved: two credit memos, or one and an invoice, made at the same moment mustn't draw the same number.
        await using var turn = await unitOfWork.BeginTurnAsync(ct);
        var customer = await store.GetCustomerAsync(command.CustomerId, ct) ?? throw new EntityNotFoundException("customer", command.CustomerId);
        if (!customer.IsActive)
            throw new DomainException("customer.inactive", $"{customer.DisplayName} is inactive.");

        var memoNumbers = await store.ListCreditMemoNumbersAsync(ct);
        var number = SalesAccounts.TakeNumber(command.Number, [.. await store.ListInvoiceNumbersAsync(ct), .. memoNumbers], CreditMemo.NormalizeNumber,
            n => new DomainException("creditmemo.number_taken", memoNumbers.Contains(n, StringComparer.OrdinalIgnoreCase)
                ? $"Credit memo number {n} is already used."
                : $"Number {n} is already used by an invoice."));

        var (lines, taxCodeId, exemption) = fromReturn?.Charged is { } charged
            ? await lineBuilder.BuildCorrectionAsync(command.Lines ?? [], customer, command.TaxCodeId, command.Date, charged, command.TaxAmount, false, ct)
            : await lineBuilder.BuildAsync(command.Lines ?? [], customer, command.TaxCodeId, command.Date, command.TaxAmount, ct);
        var receivables = await salesAccounts.GetOrCreateReceivablesAsync(ct);
        var warehouseId = await warehouses.CheckAsync(command.WarehouseId, ct);
        var salesRepId = await salesReps.ForNewAsync(command.SalesRepId, customer.Id, ct);
        ReturnAuthorization? authorization = null;
        if (fromReturn is not null)
        {
            authorization = await store.GetReturnAuthorizationAsync(fromReturn.ReturnAuthorizationId, ct)
                ?? throw new EntityNotFoundException(ReturnAuthorization.EntityType, fromReturn.ReturnAuthorizationId);
            if (authorization.Status != ReturnStatus.Open)
                throw new DomainException("return.not_open", $"Return {authorization.Number} is {authorization.Status.ToString().ToLowerInvariant()}.");
            if (authorization.CustomerId != customer.Id)
                throw new DomainException("return.wrong_customer", $"Return {authorization.Number} is for a different customer.");
        }

        var stock = await inventory.PlanReturnAsync(lines, command.Date, warehouseId, ct, ShrinkageAsync);
        var id = Guid.CreateVersion7();
        var memo = $"Credit memo {number} · {customer.DisplayName}";
        var entry = await engine.StageAsync(
            new PostJournalEntryCommand(command.Date, [.. CreditMemo.Postings(receivables.Id, lines, memo), .. stock.Postings], memo, CreditMemo.Source, id,
                LocationId: command.LocationId, TagIds: command.TagIds), ct);
        await inventory.ApplyAsync(stock, InventorySources.CreditMemo, id, ct);

        var credit = CreditMemo.Create(id, number, customer.Id, receivables.Id, command.Date, lines, entry.Id, clock.UtcNow, command.Memo, taxCodeId, exemption);
        credit.SetLocation(command.LocationId);
        credit.SetWarehouse(warehouseId);
        credit.SetSalesRep(salesRepId);
        if (fromReturn is not null)
            credit.SetReturn(fromReturn.ReturnAuthorizationId, fromReturn.Lines);
        await SalesAddresses.KeepAsync(store, credit.CustomerId, credit.KeepAddresses, ct);
        store.Add(credit);
        store.Add(Audit(AuditAction.Created, CreditMemoType, credit.Id, null, Snapshot(credit)));
        if (authorization is not null && fromReturn!.Completes)
        {
            var returnBefore = ReturnService.Snapshot(authorization);
            authorization.Close();
            store.Add(Audit(AuditAction.Updated, ReturnAuthorization.EntityType, authorization.Id, returnBefore, ReturnService.Snapshot(authorization)));
        }
        await customFields.StampAsync(CreditMemoType, credit.Id, customer.Id, credit.Lines.Select(l => (l.LineNumber, l.ItemId)), ct, typed: (command.Lines ?? []).Select(d => d.Fields).ToList());
        await store.SaveChangesAsync(ct);
        await turn.CommitAsync(ct);
        return credit;
    }

    /// <summary>
    /// Corrects a posted credit memo in place, in one save: its entry is voided (the reversal dated the original date),
    /// returned stock taken out again and put back as changed, and a new entry posted on its date. It keeps its id and
    /// number, so applications and refunds stay. The total can't go below what's applied and refunded, nor the date past
    /// the first application; if the income lines change, refunds dated in a closed period need the closing password
    /// (cash basis spreads each refund over the current lines).
    /// </summary>
    public async Task<CreditMemo> ChangeCreditMemoAsync(Guid id, ChangeCreditMemoCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(command.Lines);
        if (string.IsNullOrWhiteSpace(command.Reason))
            throw new DomainException("creditmemo.change_reason_required", "Say why the credit memo is being changed.");
        if (command.FromLines is { } from && from.Count != command.Lines.Count)
            throw new DomainException("creditmemo.from_lines_count", "Say which old line each line continues, one for each line.");

        var credit = await store.GetCreditMemoAsync(id, ct) ?? throw new EntityNotFoundException(CreditMemoType, id);
        if (credit.Status == DocumentStatus.Voided)
            throw new DomainException("creditmemo.voided", $"Credit memo {credit.Number} is voided, so it can't be changed.");
        var customer = await store.GetCustomerAsync(credit.CustomerId, ct) ?? throw new EntityNotFoundException("customer", credit.CustomerId);

        var number = CreditMemo.NormalizeNumber(command.Number ?? credit.Number);
        if (!string.Equals(number, credit.Number, StringComparison.OrdinalIgnoreCase)
            && ((await store.ListCreditMemoNumbersAsync(ct)).Contains(number, StringComparer.OrdinalIgnoreCase)
                || (await store.ListInvoiceNumbersAsync(ct)).Contains(number, StringComparer.OrdinalIgnoreCase)))
            throw new DomainException("creditmemo.number_taken", $"Number {number} is already used by an invoice or another credit memo.");

        var drafts = command.Lines.ToList();
        var (lines, taxCodeId, exemption) = await lineBuilder.BuildCorrectionAsync(drafts, customer, command.TaxCodeId, command.Date,
            new TaxAsCharged(credit.TaxCodeId, credit.TaxExemption, credit.CustomerId, credit.Lines, command.FromLines), command.TaxAmount, command.WorkOutTax, ct);
        // What came back against a return authorization is counted there: prices and wording may change, the goods may not.
        if (credit.ReturnAuthorizationId is not null && !SameGoods(credit.Lines, lines))
            throw new DomainException("creditmemo.from_return",
                $"Credit memo {credit.Number} was made when a return's goods came back, so what came back can't change here. Void it and receive the goods again.");
        if (credit.AmountRefunded > 0m && (await store.ListRefundsAsync(credit.CustomerId, ct)).Any(r => r.CreditMemoId == credit.Id && r.Status == DocumentStatus.Posted && r.Date < command.Date))
            throw new DomainException("refund.before_source", "This credit memo has a refund dated before that, and a refund can't come before its credit.");
        var used = credit.AmountApplied + credit.AmountRefunded;
        if (lines.Sum(l => l.Amount) < used)
            throw new DomainException("creditmemo.total_below_used",
                $"Credit memo {credit.Number} has {used:N2} applied or refunded, so its total can't go below that.");

        if (credit.AmountRefunded > 0m && !InvoiceService.SameIncome(credit.Lines, lines))
        {
            var company = await companies.GetRequiredCompanyAsync(ct);
            var refunds = (await store.ListRefundsAsync(credit.CustomerId, ct)).Where(r => r.CreditMemoId == credit.Id && r.Status == DocumentStatus.Posted);
            foreach (var refundedOn in refunds.Select(r => r.Date).Distinct().Order())
                engine.EnsureOpen(company, refundedOn, $"changing the lines of credit memo {credit.Number}, refunded on {refundedOn:yyyy-MM-dd}");
        }

        var salesRepId = await salesReps.ForChangeAsync(command.SalesRepId, credit.SalesRepId, ct);
        var warehouseId = command.WarehouseId == credit.WarehouseId ? credit.WarehouseId : await warehouses.CheckAsync(command.WarehouseId, ct);
        var tagIds = command.TagIds ?? (await ledger.GetEntryTagsAsync([credit.JournalEntryId], ct)).Select(t => t.TagId).ToList();
        var before = Snapshot(credit);

        var back = await inventory.PlanReversalAsync(InventorySources.CreditMemo, credit.Id, credit.Date, $"credit memo {credit.Number}", ct);
        await engine.StageVoidAsync(credit.JournalEntryId, $"Credit memo changed: {command.Reason.Trim()}", fromDocument: true, ct);
        await inventory.ApplyAsync(back, InventorySources.CreditMemo, credit.Id, ct);
        var stock = await inventory.PlanReturnAsync(lines, command.Date, warehouseId, ct, ShrinkageAsync);
        var memo = $"Credit memo {number} · {customer.DisplayName}";
        var entry = await engine.StageAsync(
            new PostJournalEntryCommand(command.Date, [.. CreditMemo.Postings(credit.ReceivableAccountId, lines, memo), .. stock.Postings], memo, CreditMemo.Source, credit.Id,
                LocationId: command.LocationId, TagIds: tagIds), ct);
        await inventory.ApplyAsync(stock, InventorySources.CreditMemo, credit.Id, ct);

        credit.Change(number, command.Date, lines, entry.Id, command.Memo, taxCodeId, exemption);
        credit.SetLocation(command.LocationId);
        credit.SetWarehouse(warehouseId);
        credit.SetSalesRep(salesRepId);

        // Drafts become lines 1, 2, ... in order (tax lines after them); custom field values follow their line.
        await customFields.MoveLinesAsync(CreditMemoType, credit.Id, drafts.Count, command.FromLines, ct, drafts.Select(d => (d.ItemId, d.Fields)).ToList(), credit.CustomerId);
        store.Add(Audit(AuditAction.Updated, CreditMemoType, credit.Id, before, DocumentChanges.WithReason(Snapshot(credit), command.Reason)));
        await store.SaveChangesAsync(ct);
        return credit;
    }

    /// <summary>The credit memo's corrections, oldest first.</summary>
    public Task<IReadOnlyList<DocumentChange>> CreditMemoChangesAsync(Guid id, CancellationToken ct = default) =>
        DocumentChanges.ListAsync(ledger, CreditMemoType, id, ct);

    public async Task<CreditMemo> VoidCreditMemoAsync(Guid id, string reason, CancellationToken ct = default)
    {
        var credit = await store.GetCreditMemoAsync(id, ct) ?? throw new EntityNotFoundException(CreditMemoType, id);
        if (credit.Status == DocumentStatus.Voided)
            throw new DomainException("creditmemo.already_voided", $"Credit memo {credit.Number} is already voided.");
        if (credit.AmountApplied > 0m)
            throw new DomainException("creditmemo.applied", $"Credit memo {credit.Number} is applied to invoices, so it can't be voided. Remove it from them first.");
        if (credit.AmountRefunded > 0m)
            throw new DomainException("creditmemo.refunded", $"Credit memo {credit.Number} was refunded. Void the refund first.");

        // Time it took back off an invoice is billed there again, so it mustn't stay waiting to be billed too.
        var taken = await projects.ListTimeTakenBackByAsync(credit.Id, ct);
        if (taken.Any(t => t.InvoiceId is not null))
            throw new DomainException("creditmemo.time_billed_again", $"Time that credit memo {credit.Number} took off an invoice has been billed again since. Void that invoice first.");
        var standing = (await store.FindInvoicesAsync(taken.Select(t => t.TakenBackInvoiceId).OfType<Guid>().ToHashSet(), ct))
            .Where(i => i.Status == DocumentStatus.Posted).Select(i => i.Id).ToHashSet();

        var stock = await inventory.PlanReversalAsync(InventorySources.CreditMemo, credit.Id, credit.Date, $"credit memo {credit.Number}", ct);
        var before = Snapshot(credit);
        await engine.StageVoidAsync(credit.JournalEntryId, reason, fromDocument: true, ct);
        await inventory.ApplyAsync(stock, InventorySources.CreditMemo, credit.Id, ct);
        credit.Void();
        store.Add(Audit(AuditAction.Voided, CreditMemoType, credit.Id, before, Snapshot(credit)));
        // The goods it took back are waiting on the return authorization again.
        if (credit.ReturnAuthorizationId is { } returnId && await store.GetReturnAuthorizationAsync(returnId, ct) is { Status: ReturnStatus.Closed } authorization)
        {
            var returnBefore = ReturnService.Snapshot(authorization);
            authorization.Reopen();
            store.Add(Audit(AuditAction.Updated, ReturnAuthorization.EntityType, authorization.Id, returnBefore, ReturnService.Snapshot(authorization)));
        }
        foreach (var t in taken)
        {
            var timeBefore = Projects.TimeService.Snapshot(t);
            t.UndoTakeBack(t.TakenBackInvoiceId is { } invoiceId && standing.Contains(invoiceId));
            store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, Projects.TimeService.EntityType, t.Id, timeBefore, Projects.TimeService.Snapshot(t)));
        }

        await store.SaveChangesAsync(ct);
        return credit;
    }

    /// <summary>
    /// Applies credit to the customer's invoices, all in one save. Nothing posts, but the date needs to be open, since
    /// aging as of a past date changes. On a cash-basis company the payment's date does too, because the applied amount
    /// counts as income on that date. Credit memos can be taken back with <see cref="UnapplyAsync"/>.
    /// </summary>
    public async Task ApplyAsync(Guid customerId, DateOnly date, IReadOnlyList<ApplyCredit> applications, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(applications);
        var lines = applications.Where(a => a.Amount != 0m).ToList();
        if (lines.Count == 0)
            throw new DomainException("credit.nothing_applied", "Enter an amount to apply.");

        var invoiceList = await store.GetInvoicesAsync(lines.Select(a => a.InvoiceId).Distinct().ToList(), ct);
        var invoiceById = invoiceList.ToDictionary(i => i.Id);
        var memos = new Dictionary<Guid, CreditMemo>();
        var payments = (await store.GetPaymentsAsync(lines.Where(a => a.Kind == CreditKind.Payment).Select(a => a.SourceId).Distinct().ToList(), ct))
            .ToDictionary(p => p.Id);
        foreach (var memoId in lines.Where(a => a.Kind == CreditKind.CreditMemo).Select(a => a.SourceId).Distinct())
            memos[memoId] = await store.GetCreditMemoAsync(memoId, ct) ?? throw new EntityNotFoundException(CreditMemoType, memoId);

        // Check everything first, so a refusal leaves nothing changed in memory.
        var billed = await PaymentService.BilledAsync(store, customerId, ct);
        var invoiceTotals = new Dictionary<Guid, decimal>();
        var sourceTotals = new Dictionary<Guid, decimal>();
        foreach (var line in lines)
        {
            Money.EnsureCents(line.Amount);
            if (line.Amount < 0m)
                throw new DomainException("credit.amount_not_positive", "Enter an amount above zero.");
            var invoice = invoiceById.GetValueOrDefault(line.InvoiceId) ?? throw new EntityNotFoundException("invoice", line.InvoiceId);
            if (!billed.Contains(invoice.CustomerId) || invoice.Status != DocumentStatus.Posted)
                throw new DomainException("credit.invoice_invalid", $"Invoice {invoice.Number} isn't an open invoice for this customer.");

            var (available, sourceCustomer, sourceDate, receivable) = line.Kind switch
            {
                CreditKind.CreditMemo => (memos[line.SourceId].Balance, memos[line.SourceId].CustomerId, memos[line.SourceId].Date, memos[line.SourceId].ReceivableAccountId),
                _ => payments.GetValueOrDefault(line.SourceId) is { } p
                    ? (p.Unapplied, p.CustomerId, p.Date, p.ReceivableAccountId)
                    : throw new EntityNotFoundException(PaymentService.EntityType, line.SourceId),
            };
            if (sourceCustomer != customerId)
                throw new DomainException("credit.wrong_customer", "That credit belongs to a different customer.");
            if (receivable != invoice.ReceivableAccountId)
                throw new DomainException("credit.mixed_receivables", "That credit and that invoice are kept in different accounts for money owed to you, so the credit can't go on that invoice.");
            if (date < sourceDate)
                throw new DomainException("credit.applied_before_payment", "Credit can't be applied before it was received.");

            invoiceTotals[invoice.Id] = invoiceTotals.GetValueOrDefault(invoice.Id) + line.Amount;
            sourceTotals[line.SourceId] = sourceTotals.GetValueOrDefault(line.SourceId) + line.Amount;
            if (invoiceTotals[invoice.Id] > invoice.Balance)
                throw new DomainException("payment.exceeds_balance", $"Invoice {invoice.Number} has only {invoice.Balance:N2} left to pay.");
            if (sourceTotals[line.SourceId] > available)
                throw new DomainException("credit.exceeds_available", $"Only {available:N2} of that credit is available.");
        }

        var company = await companies.GetRequiredCompanyAsync(ct);
        engine.EnsureOpen(company, date, "applying credit");
        if (company.DefaultReportBasis == ReportBasis.Cash)
        {
            foreach (var paidOn in lines.Where(l => l.Kind == CreditKind.Payment).Select(l => payments[l.SourceId].Date).Distinct().Where(d => d != date).Order())
                engine.EnsureOpen(company, paidOn, $"applying credit from a payment dated {paidOn:yyyy-MM-dd}, which counts as income on that date");
        }

        var before = new Dictionary<(string, Guid), string>();
        foreach (var line in lines)
        {
            var invoice = invoiceById[line.InvoiceId];
            before.TryAdd(("invoice", invoice.Id), InvoiceService.Snapshot(invoice));
            invoice.ApplyPayment(line.Amount);
            if (line.Kind == CreditKind.CreditMemo)
            {
                before.TryAdd((CreditMemoType, line.SourceId), Snapshot(memos[line.SourceId]));
                memos[line.SourceId].Apply(invoice.Id, line.Amount, date);
            }
            else
            {
                before.TryAdd((PaymentService.EntityType, line.SourceId), PaymentService.Snapshot(payments[line.SourceId]));
                payments[line.SourceId].ApplyCredit(invoice.Id, line.Amount, date);
            }
        }

        foreach (var ((type, id), snapshot) in before)
        {
            var after = type switch
            {
                "invoice" => InvoiceService.Snapshot(invoiceById[id]),
                CreditMemoType => Snapshot(memos[id]),
                _ => PaymentService.Snapshot(payments[id]),
            };
            store.Add(Audit(AuditAction.Updated, type, id, snapshot, after));
        }

        await store.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Takes a credit memo back off an invoice: the invoice owes that amount again and the credit is available again.
    /// Nothing posts. The date it was applied on needs to be open, as for applying it.
    /// </summary>
    public async Task UnapplyAsync(Guid creditMemoId, Guid invoiceId, CancellationToken ct = default)
    {
        var credit = await store.GetCreditMemoAsync(creditMemoId, ct) ?? throw new EntityNotFoundException(CreditMemoType, creditMemoId);
        var application = credit.Applications.FirstOrDefault(a => a.InvoiceId == invoiceId)
            ?? throw new DomainException("credit.not_applied", $"Credit memo {credit.Number} isn't applied to that invoice.");
        var invoice = await invoices.GetAsync(invoiceId, ct) ?? throw new EntityNotFoundException("invoice", invoiceId);
        engine.EnsureOpen(await companies.GetRequiredCompanyAsync(ct), application.AppliedOn, $"removing credit memo {credit.Number} from invoice {invoice.Number}");

        var creditBefore = Snapshot(credit);
        var invoiceBefore = InvoiceService.Snapshot(invoice);
        invoice.RemovePayment(application.Amount);
        credit.RemoveApplication(invoiceId);
        store.Add(Audit(AuditAction.Updated, "invoice", invoice.Id, invoiceBefore, InvoiceService.Snapshot(invoice)));
        store.Add(Audit(AuditAction.Updated, CreditMemoType, credit.Id, creditBefore, Snapshot(credit)));
        await store.SaveChangesAsync(ct);
    }

    /// <summary>Pays credit back to the customer: debits accounts receivable, credits the bank or card.</summary>
    public async Task<CustomerRefund> RefundAsync(RefundCreditCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        Money.EnsureCents(command.Amount);
        if (command.Amount <= 0m)
            throw new DomainException("refund.amount_not_positive", "Enter an amount above zero.");
        var account = await salesAccounts.GetPaymentAccountAsync(command.PaymentAccountId, ct);

        CreditMemo? memo = null;
        CustomerPayment? payment = null;
        Guid customerId, receivableId;
        decimal available;
        string label;
        if (command.Kind == CreditKind.CreditMemo)
        {
            memo = await store.GetCreditMemoAsync(command.SourceId, ct) ?? throw new EntityNotFoundException(CreditMemoType, command.SourceId);
            (customerId, receivableId, available, label) = (memo.CustomerId, memo.ReceivableAccountId, memo.Balance, $"credit memo {memo.Number}");
        }
        else
        {
            payment = await store.GetPaymentAsync(command.SourceId, ct) ?? throw new EntityNotFoundException(PaymentService.EntityType, command.SourceId);
            (customerId, receivableId, available, label) = (payment.CustomerId, payment.ReceivableAccountId, payment.Unapplied, "unapplied payment");
        }

        if (command.Amount > available)
            throw new DomainException("refund.exceeds_credit", $"Only {available:N2} of that credit is available.");
        if (command.Date < (memo?.Date ?? payment!.Date))
            throw new DomainException("refund.before_source", "A refund can't be dated before the credit it pays back.");
        var customer = await store.GetCustomerAsync(customerId, ct) ?? throw new EntityNotFoundException("customer", customerId);

        var id = Guid.CreateVersion7();
        var entryMemo = $"Refund to {customer.DisplayName} · {label}";
        var entry = await engine.StageAsync(new PostJournalEntryCommand(
            command.Date,
            [JournalLineDraft.Dr(receivableId, command.Amount), JournalLineDraft.Cr(account.Id, command.Amount)],
            entryMemo,
            CustomerRefund.Source,
            id), ct);

        var refund = CustomerRefund.Create(id, customerId, command.Date, command.Amount, account.Id, receivableId,
            memo?.Id, payment?.Id, entry.Id, clock.UtcNow, command.Reference, command.Memo);
        if (memo is not null)
        {
            var before = Snapshot(memo);
            memo.RecordRefund(command.Amount);
            store.Add(Audit(AuditAction.Updated, CreditMemoType, memo.Id, before, Snapshot(memo)));
        }
        else
        {
            var before = PaymentService.Snapshot(payment!);
            payment!.RecordRefund(command.Amount);
            store.Add(Audit(AuditAction.Updated, PaymentService.EntityType, payment.Id, before, PaymentService.Snapshot(payment)));
        }

        store.Add(refund);
        store.Add(Audit(AuditAction.Created, RefundType, refund.Id, null, Snapshot(refund)));
        await store.SaveChangesAsync(ct);
        return refund;
    }

    public async Task<CustomerRefund> VoidRefundAsync(Guid id, string reason, CancellationToken ct = default)
    {
        var refund = await store.GetRefundAsync(id, ct) ?? throw new EntityNotFoundException(RefundType, id);
        if (refund.Status == DocumentStatus.Voided)
            throw new DomainException("refund.already_voided", "This refund is already voided.");

        var before = Snapshot(refund);
        await engine.StageVoidAsync(refund.JournalEntryId, reason, fromDocument: true, ct);
        refund.Void();
        if (refund.CreditMemoId is { } memoId && await store.GetCreditMemoAsync(memoId, ct) is { } memo)
            memo.RemoveRefund(refund.Amount);
        if (refund.CustomerPaymentId is { } paymentId && await store.GetPaymentAsync(paymentId, ct) is { } payment)
            payment.RemoveRefund(refund.Amount);
        store.Add(Audit(AuditAction.Voided, RefundType, refund.Id, before, Snapshot(refund)));
        await store.SaveChangesAsync(ct);
        return refund;
    }

    /// <summary>The same goods came back: each item's quantity, kept in stock or not, drop shipped or not.</summary>
    private static bool SameGoods(IEnumerable<SalesLine> a, IEnumerable<SalesLine> b)
    {
        static Dictionary<(Guid, bool, bool), decimal> Goods(IEnumerable<SalesLine> lines) =>
            lines.Where(l => l.Kind == SalesLineKind.Item && l.ItemId is not null)
                .GroupBy(l => (l.ItemId!.Value, l.WriteOff, l.DropShip))
                .ToDictionary(g => g.Key, g => g.Sum(l => l.BaseQuantity));
        var (first, second) = (Goods(a), Goods(b));
        return first.Count == second.Count && first.All(f => second.TryGetValue(f.Key, out var q) && q == f.Value);
    }

    private AuditRecord Audit(AuditAction action, string type, Guid id, string? before, string after) =>
        AuditRecord.Create(clock.UtcNow, user.Actor, action, type, id, before, after);

    private static string Snapshot(CreditMemo c) => JsonSerializer.Serialize(new
    {
        c.Number,
        c.CustomerId,
        c.Date,
        c.Total,
        c.AmountRefunded,
        Status = c.Status.ToString(),
        c.Memo,
        c.TaxCodeId,
        c.TaxExemption,
        c.SalesRepId,
        c.ReturnAuthorizationId,
        Lines = c.Lines.Select(l => new { Kind = l.Kind.ToString(), l.ItemId, l.Description, l.Quantity, l.UnitName, l.Rate, l.Amount, l.Taxable, l.TaxRateId, l.DropShip, l.WriteOff }),
        Applications = c.Applications.Select(a => new { a.InvoiceId, a.Amount, a.AppliedOn }),
    });

    private static string Snapshot(CustomerRefund r) => JsonSerializer.Serialize(new
    {
        r.CustomerId,
        r.Date,
        r.Amount,
        r.PaymentAccountId,
        r.CreditMemoId,
        r.CustomerPaymentId,
        r.Reference,
        r.Memo,
        Status = r.Status.ToString(),
    });
}
