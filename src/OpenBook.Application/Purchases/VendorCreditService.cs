using System.Text.Json;
using OpenBook.Application.Accounts;
using OpenBook.Application.Companies;
using OpenBook.Application.Ledger;
using OpenBook.Application.SalesTax;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Ledger;
using OpenBook.Domain.Purchases;
using OpenBook.Domain.SalesTax;

namespace OpenBook.Application.Purchases;

/// <param name="Reference">The vendor's credit memo number.</param>
/// <param name="UseTax">Use tax recorded on what's returned, taken back; null for none.</param>
public sealed record CreateVendorCreditCommand(
    Guid VendorId,
    DateOnly Date,
    IReadOnlyList<BillLineDraft> Lines,
    string? Reference = null,
    string? Memo = null,
    Guid? LocationId = null,
    IReadOnlyCollection<Guid>? TagIds = null,
    UseTaxInput? UseTax = null);

/// <summary>A correction to a posted vendor credit (<see cref="VendorCreditService.ChangeAsync"/>). The vendor can't change.</summary>
/// <param name="Lines">Every category line the credit should have.</param>
/// <param name="Reason">Why it's changed; kept in the audit log and on the reversed entry.</param>
/// <param name="Reference">Null keeps the vendor's credit number; blank clears it.</param>
/// <param name="TagIds">Null keeps the entry's tags.</param>
/// <param name="UseTax">Null keeps the use tax taken back, worked out again when the lines change; an empty code takes it off.</param>
public sealed record ChangeVendorCreditCommand(
    DateOnly Date,
    IReadOnlyList<BillLineDraft> Lines,
    string Reason,
    string? Reference = null,
    string? Memo = null,
    Guid? LocationId = null,
    IReadOnlyCollection<Guid>? TagIds = null,
    UseTaxInput? UseTax = null);

/// <summary>A vendor credit made when a vendor return's goods go back (L17 W5), from its warehouse.</summary>
internal sealed record VendorCreditFromReturn(Guid VendorReturnId, IReadOnlyList<OpenBook.Domain.Sales.ReturnSourceLine> Lines, bool Completes, Guid? WarehouseId);

public sealed record ApplyVendorCredit(Guid VendorCreditId, Guid BillId, decimal Amount);

public sealed record RecordVendorRefundCommand(
    Guid VendorCreditId,
    DateOnly Date,
    Guid DepositAccountId,
    decimal Amount,
    string? Reference = null,
    string? Memo = null);

/// <summary>
/// Vendor credits: entering them, applying them to the vendor's bills (which posts nothing: both sides sit
/// in accounts payable), and recording money the vendor pays back.
/// </summary>
public sealed class VendorCreditService(
    IPurchasesStore store,
    PurchaseAccounts purchaseAccounts,
    AccountService accounts,
    PostingEngine engine,
    Inventory.InventoryService inventory,
    UseTaxService useTaxes,
    ICompanyStore companies,
    ILedgerStore ledger,
    IClock clock,
    ICurrentUser user)
{
    internal const string EntityType = "vendor_credit";
    private const string RefundType = "vendor_refund";

    public Task<VendorCredit?> GetAsync(Guid id, CancellationToken ct = default) => store.GetVendorCreditAsync(id, ct);

    public Task<IReadOnlyList<VendorCredit>> ListAsync(Guid? vendorId = null, CancellationToken ct = default) => store.ListVendorCreditsAsync(vendorId, ct);

    public Task<VendorRefund?> GetRefundAsync(Guid id, CancellationToken ct = default) => store.GetVendorRefundAsync(id, ct);

    public Task<IReadOnlyList<VendorRefund>> ListRefundsAsync(Guid? vendorId = null, CancellationToken ct = default) => store.ListVendorRefundsAsync(vendorId, ct);

    /// <summary>The vendor's credits with something left, oldest first.</summary>
    public async Task<IReadOnlyList<VendorCredit>> AvailableAsync(Guid vendorId, CancellationToken ct = default) =>
        (await store.ListVendorCreditsAsync(vendorId, ct)).Where(c => c.Balance > 0m).OrderBy(c => c.Date).ToList();

    public Task<VendorCredit> CreateAsync(CreateVendorCreditCommand command, CancellationToken ct = default) => CreateAsync(command, null, ct);

    internal async Task<VendorCredit> CreateAsync(CreateVendorCreditCommand command, VendorCreditFromReturn? fromReturn, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);
        var vendor = await store.GetVendorAsync(command.VendorId, ct) ?? throw new EntityNotFoundException("vendor", command.VendorId);
        if (!vendor.IsActive)
            throw new DomainException("vendor.inactive", $"{vendor.DisplayName} is inactive.");

        // Item lines send stock back: they credit the item's asset, and the stock leaves at its cost.
        var chart = await accounts.GetChartAsync(ct);
        foreach (var accountId in (command.Lines ?? []).Where(l => l.ItemId is null).Select(l => l.AccountId).Distinct())
            Bill.EnsureCategoryAccount(chart.Get(accountId));
        VendorReturn? vendorReturn = null;
        if (fromReturn is not null)
        {
            vendorReturn = await store.GetVendorReturnAsync(fromReturn.VendorReturnId, ct) ?? throw new EntityNotFoundException(VendorReturn.EntityType, fromReturn.VendorReturnId);
            if (vendorReturn.Status != OpenBook.Domain.Sales.ReturnStatus.Open)
                throw new DomainException("return.not_open", $"Return {vendorReturn.Number} is {vendorReturn.Status.ToString().ToLowerInvariant()}.");
            if (vendorReturn.VendorId != vendor.Id)
                throw new DomainException("return.wrong_vendor", $"Return {vendorReturn.Number} is for a different vendor.");
        }

        var (drafts, stock) = await inventory.PlanVendorReturnAsync(command.Lines ?? [], command.Date, fromReturn?.WarehouseId,
            async c => (await purchaseAccounts.GetOrCreatePriceVarianceAsync(c)).Id, ct);
        var lines = Bill.LinesFrom(drafts);
        var useTax = await useTaxes.PlanAsync(command.UseTax, null, UseTaxDocument.VendorCredit, command.Date, TaxLines(lines), ct);
        var payables = await purchaseAccounts.GetOrCreatePayablesAsync(ct);

        var id = Guid.CreateVersion7();
        var reference = string.IsNullOrWhiteSpace(command.Reference) ? null : command.Reference.Trim();
        var memo = reference is null ? $"Vendor credit · {vendor.DisplayName}" : $"Vendor credit {reference} · {vendor.DisplayName}";
        var entry = await engine.StageAsync(new PostJournalEntryCommand(
            command.Date, [.. VendorCredit.Postings(payables.Id, lines, memo), .. stock.Postings, .. useTax?.Postings ?? []], memo, VendorCredit.Source, id,
            LocationId: command.LocationId, TagIds: command.TagIds), ct);
        var owed = useTaxes.Apply(useTax, null, UseTaxDocument.VendorCredit, id, command.Date, entry);
        await inventory.ApplyAsync(stock, OpenBook.Domain.Inventory.InventorySources.VendorCredit, id, ct);

        var credit = VendorCredit.Create(id, vendor.Id, payables.Id, command.Date, lines, entry.Id, clock.UtcNow, reference, command.Memo);
        credit.SetLocation(command.LocationId);
        if (fromReturn is not null)
            credit.SetReturn(fromReturn.VendorReturnId, fromReturn.Lines);
        store.Add(credit);
        store.Add(Audit(AuditAction.Created, EntityType, credit.Id, null, UseTaxService.Snapshot(Snapshot(credit), owed)));
        if (vendorReturn is not null && fromReturn!.Completes)
        {
            var returnBefore = VendorReturnService.Snapshot(vendorReturn);
            vendorReturn.Close();
            store.Add(Audit(AuditAction.Updated, VendorReturn.EntityType, vendorReturn.Id, returnBefore, VendorReturnService.Snapshot(vendorReturn)));
        }
        await store.SaveChangesAsync(ct);
        return credit;
    }

    /// <summary>
    /// Corrects a posted vendor credit in place, in one save: its entry is voided (the reversal dated the original date)
    /// and a new one posted on its date. It keeps its id, so applications and refunds stay. The total can't go below
    /// what's applied and refunded, nor the date past the first application; if the postings change, refund dates in a
    /// closed period need the closing password (cash basis spreads each refund over the current lines).
    /// </summary>
    public async Task<VendorCredit> ChangeAsync(Guid id, ChangeVendorCreditCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(command.Lines);
        if (string.IsNullOrWhiteSpace(command.Reason))
            throw new DomainException("vendorcredit.change_reason_required", "Say why the vendor credit is being changed.");

        var credit = await store.GetVendorCreditAsync(id, ct) ?? throw new EntityNotFoundException(EntityType, id);
        if (credit.Status == DocumentStatus.Voided)
            throw new DomainException("vendorcredit.voided", "This vendor credit is voided, so it can't be changed.");
        var vendor = await store.GetVendorAsync(credit.VendorId, ct) ?? throw new EntityNotFoundException("vendor", credit.VendorId);

        if (command.Lines.Any(l => l.ItemId is not null) || credit.Lines.Any(l => l.ItemId is not null))
            throw new DomainException("vendorcredit.items_fixed", "A vendor credit that sends stock back can't be changed. Void it and enter it again.");
        var lines = Bill.LinesFrom(command.Lines);
        var chart = await accounts.GetChartAsync(ct);
        foreach (var accountId in lines.Select(l => l.AccountId).Distinct())
            Bill.EnsureCategoryAccount(chart.Get(accountId), credit.Lines.Any(l => l.AccountId == accountId));
        // As on the sales side: aging counts a refund only from its credit's date, so the credit can't move past one.
        if (credit.AmountRefunded > 0m && (await store.ListVendorRefundsAsync(credit.VendorId, ct)).Any(r => r.VendorCreditId == credit.Id && r.Status == DocumentStatus.Posted && r.Date < command.Date))
            throw new DomainException("refund.before_source", "This vendor credit has a refund dated before that, and a refund can't come before its credit.");
        var used = credit.AmountApplied + credit.AmountRefunded;
        if (lines.Sum(l => l.Amount) < used)
            throw new DomainException("vendorcredit.total_below_used",
                $"This credit has {used:N2} applied or refunded, so its total can't go below that.");

        if (credit.AmountRefunded > 0m && !BillService.SamePostings(credit.Lines, lines))
        {
            var company = await companies.GetRequiredCompanyAsync(ct);
            var refunds = (await store.ListVendorRefundsAsync(credit.VendorId, ct)).Where(r => r.VendorCreditId == credit.Id && r.Status == DocumentStatus.Posted);
            foreach (var refundedOn in refunds.Select(r => r.Date).Distinct().Order())
                engine.EnsureOpen(company, refundedOn, $"changing the lines of a vendor credit refunded on {refundedOn:yyyy-MM-dd}");
        }

        var tagIds = command.TagIds ?? (await ledger.GetEntryTagsAsync([credit.JournalEntryId], ct)).Select(t => t.TagId).ToList();
        var reference = command.Reference is null ? credit.Reference : string.IsNullOrWhiteSpace(command.Reference) ? null : command.Reference.Trim();
        var taxedBefore = await useTaxes.ForAsync(credit.Id, ct);
        var useTax = await useTaxes.PlanAsync(command.UseTax, taxedBefore, UseTaxDocument.VendorCredit, command.Date, TaxLines(lines), ct);
        var before = UseTaxService.Snapshot(Snapshot(credit), taxedBefore);

        await engine.StageVoidAsync(credit.JournalEntryId, $"Vendor credit changed: {command.Reason.Trim()}", fromDocument: true, ct);
        var memo = reference is null ? $"Vendor credit · {vendor.DisplayName}" : $"Vendor credit {reference} · {vendor.DisplayName}";
        var entry = await engine.StageAsync(new PostJournalEntryCommand(
            command.Date, [.. VendorCredit.Postings(credit.PayableAccountId, lines, memo), .. useTax?.Postings ?? []], memo, VendorCredit.Source, credit.Id,
            LocationId: command.LocationId, TagIds: tagIds), ct);
        var owed = useTaxes.Apply(useTax, taxedBefore, UseTaxDocument.VendorCredit, credit.Id, command.Date, entry);

        credit.Change(reference, command.Date, lines, entry.Id, command.Memo);
        credit.SetLocation(command.LocationId);
        store.Add(Audit(AuditAction.Updated, EntityType, credit.Id, before, DocumentChanges.WithReason(UseTaxService.Snapshot(Snapshot(credit), owed), command.Reason)));
        await store.SaveChangesAsync(ct);
        return credit;
    }

    private static IEnumerable<(Guid AccountId, Guid? ClassId, Guid? ItemId, decimal Amount)> TaxLines(IEnumerable<BillLine> lines) =>
        lines.Select(l => (l.AccountId, l.ClassId, l.ItemId, l.Amount));

    /// <summary>The vendor credit's corrections, oldest first.</summary>
    public Task<IReadOnlyList<DocumentChange>> ChangesAsync(Guid id, CancellationToken ct = default) =>
        DocumentChanges.ListAsync(ledger, EntityType, id, ct);

    public async Task<VendorCredit> VoidAsync(Guid id, string reason, CancellationToken ct = default)
    {
        var credit = await store.GetVendorCreditAsync(id, ct) ?? throw new EntityNotFoundException(EntityType, id);
        if (credit.Status == DocumentStatus.Voided)
            throw new DomainException("vendorcredit.already_voided", "This vendor credit is already voided.");
        if (credit.AmountApplied > 0m)
            throw new DomainException("vendorcredit.applied", "This credit is applied to bills, so it can't be voided. Remove it from them first.");
        if (credit.AmountRefunded > 0m)
            throw new DomainException("vendorcredit.refunded", "This credit was refunded. Void the refund first.");

        var stock = await inventory.PlanReversalAsync(OpenBook.Domain.Inventory.InventorySources.VendorCredit, credit.Id, credit.Date, "this vendor credit", ct);
        var before = Snapshot(credit);
        await engine.StageVoidAsync(credit.JournalEntryId, reason, fromDocument: true, ct);
        await inventory.ApplyAsync(stock, OpenBook.Domain.Inventory.InventorySources.VendorCredit, credit.Id, ct);
        await useTaxes.VoidAsync(credit.Id, ct);
        credit.Void();
        store.Add(Audit(AuditAction.Voided, EntityType, credit.Id, before, Snapshot(credit)));
        // The goods it sent back are waiting on the vendor return again.
        if (credit.VendorReturnId is { } returnId && await store.GetVendorReturnAsync(returnId, ct) is { Status: OpenBook.Domain.Sales.ReturnStatus.Closed } vendorReturn)
        {
            var returnBefore = VendorReturnService.Snapshot(vendorReturn);
            vendorReturn.Reopen();
            store.Add(Audit(AuditAction.Updated, VendorReturn.EntityType, vendorReturn.Id, returnBefore, VendorReturnService.Snapshot(vendorReturn)));
        }
        await store.SaveChangesAsync(ct);
        return credit;
    }

    /// <summary>
    /// Applies credit to the vendor's open bills, in one save. Nothing posts, but the date needs to be open, since aging
    /// as of a past date changes. It can be taken back with <see cref="UnapplyAsync"/>.
    /// </summary>
    public async Task ApplyAsync(Guid vendorId, DateOnly date, IReadOnlyList<ApplyVendorCredit> applications, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(applications);
        var lines = applications.Where(a => a.Amount != 0m).ToList();
        if (lines.Count == 0)
            throw new DomainException("credit.nothing_applied", "Enter an amount to apply.");

        var bills = (await store.GetBillsAsync(lines.Select(a => a.BillId).Distinct().ToList(), ct)).ToDictionary(b => b.Id);
        var credits = new Dictionary<Guid, VendorCredit>();
        foreach (var creditId in lines.Select(a => a.VendorCreditId).Distinct())
            credits[creditId] = await store.GetVendorCreditAsync(creditId, ct) ?? throw new EntityNotFoundException(EntityType, creditId);

        // Check everything first, so a refusal leaves nothing changed in memory.
        var billTotals = new Dictionary<Guid, decimal>();
        var creditTotals = new Dictionary<Guid, decimal>();
        foreach (var line in lines)
        {
            Money.EnsureCents(line.Amount);
            if (line.Amount < 0m)
                throw new DomainException("credit.amount_not_positive", "Enter an amount above zero.");
            var bill = bills.GetValueOrDefault(line.BillId) ?? throw new EntityNotFoundException(BillService.EntityType, line.BillId);
            var credit = credits[line.VendorCreditId];
            if (bill.VendorId != vendorId || bill.Status != DocumentStatus.Posted || credit.VendorId != vendorId)
                throw new DomainException("credit.wrong_vendor", "That credit and bill must both be this vendor's.");
            if (!bill.CanBePaid)
                throw new DomainException("bill.not_approved", $"The bill {bill.Reference} is waiting for approval or rejected, so credit can't settle it.");
            if (bill.PayableAccountId != credit.PayableAccountId)
                throw new DomainException("credit.mixed_payables", "That credit and that bill are kept in different accounts for money you owe, so the credit can't go on that bill.");
            if (date < credit.Date)
                throw new DomainException("credit.applied_before_payment", "Credit can't be applied before the credit's date.");

            billTotals[bill.Id] = billTotals.GetValueOrDefault(bill.Id) + line.Amount;
            creditTotals[credit.Id] = creditTotals.GetValueOrDefault(credit.Id) + line.Amount;
            if (billTotals[bill.Id] > bill.Balance)
                throw new DomainException("payment.exceeds_balance", $"That bill has only {bill.Balance:N2} left to pay.");
            if (creditTotals[credit.Id] > credit.Balance)
                throw new DomainException("credit.exceeds_available", $"That credit has only {credit.Balance:N2} left.");
        }

        engine.EnsureOpen(await companies.GetRequiredCompanyAsync(ct), date, "applying vendor credit");

        var billsBefore = bills.Values.ToDictionary(b => b.Id, BillService.Snapshot);
        var creditsBefore = credits.Values.ToDictionary(c => c.Id, Snapshot);
        foreach (var line in lines)
        {
            bills[line.BillId].ApplyPayment(line.Amount);
            credits[line.VendorCreditId].Apply(line.BillId, line.Amount, date);
        }

        foreach (var bill in bills.Values)
            store.Add(Audit(AuditAction.Updated, BillService.EntityType, bill.Id, billsBefore[bill.Id], BillService.Snapshot(bill)));
        foreach (var credit in credits.Values)
            store.Add(Audit(AuditAction.Updated, EntityType, credit.Id, creditsBefore[credit.Id], Snapshot(credit)));
        await store.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Takes a vendor credit back off a bill: the bill is owed again and the credit is available again. Nothing posts.
    /// The date it was applied on needs to be open, as for applying it.
    /// </summary>
    public async Task UnapplyAsync(Guid vendorCreditId, Guid billId, CancellationToken ct = default)
    {
        var credit = await store.GetVendorCreditAsync(vendorCreditId, ct) ?? throw new EntityNotFoundException(EntityType, vendorCreditId);
        var application = credit.Applications.FirstOrDefault(a => a.BillId == billId)
            ?? throw new DomainException("credit.not_applied", "This credit isn't applied to that bill.");
        var bill = await store.GetBillAsync(billId, ct) ?? throw new EntityNotFoundException(BillService.EntityType, billId);
        engine.EnsureOpen(await companies.GetRequiredCompanyAsync(ct), application.AppliedOn, "removing a vendor credit from a bill");

        var creditBefore = Snapshot(credit);
        var billBefore = BillService.Snapshot(bill);
        bill.RemovePayment(application.Amount);
        credit.RemoveApplication(billId);
        store.Add(Audit(AuditAction.Updated, BillService.EntityType, bill.Id, billBefore, BillService.Snapshot(bill)));
        store.Add(Audit(AuditAction.Updated, EntityType, credit.Id, creditBefore, Snapshot(credit)));
        await store.SaveChangesAsync(ct);
    }

    /// <summary>Money the vendor paid back: debits the bank, credits accounts payable.</summary>
    public async Task<VendorRefund> RecordRefundAsync(RecordVendorRefundCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var credit = await store.GetVendorCreditAsync(command.VendorCreditId, ct) ?? throw new EntityNotFoundException(EntityType, command.VendorCreditId);
        Money.EnsureCents(command.Amount);
        if (command.Amount <= 0m)
            throw new DomainException("refund.amount_not_positive", "Enter an amount above zero.");
        if (command.Amount > credit.Balance)
            throw new DomainException("refund.exceeds_credit", $"This credit has only {credit.Balance:N2} left.");
        if (command.Date < credit.Date)
            throw new DomainException("refund.before_source", "A refund can't be dated before the credit it pays back.");
        var account = (await accounts.GetChartAsync(ct)).Get(command.DepositAccountId);
        if (account.Type is not (AccountType.Bank or AccountType.CreditCard or AccountType.OtherCurrentAsset) || !account.IsActive)
            throw new DomainException("refund.account_type", $"'{account.Name}' can't receive a refund; choose a bank, card or Undeposited Funds account.");
        var vendor = await store.GetVendorAsync(credit.VendorId, ct) ?? throw new EntityNotFoundException("vendor", credit.VendorId);

        var id = Guid.CreateVersion7();
        var memo = $"Refund from {vendor.DisplayName}";
        var entry = await engine.StageAsync(new PostJournalEntryCommand(
            command.Date,
            [JournalLineDraft.Dr(account.Id, command.Amount), JournalLineDraft.Cr(credit.PayableAccountId, command.Amount)],
            memo,
            VendorRefund.Source,
            id), ct);

        var refund = VendorRefund.Create(id, credit, command.Date, command.Amount, account.Id, entry.Id, clock.UtcNow, command.Reference, command.Memo);
        var before = Snapshot(credit);
        credit.RecordRefund(command.Amount);
        store.Add(refund);
        store.Add(Audit(AuditAction.Updated, EntityType, credit.Id, before, Snapshot(credit)));
        store.Add(Audit(AuditAction.Created, RefundType, refund.Id, null, Snapshot(refund)));
        await store.SaveChangesAsync(ct);
        return refund;
    }

    public async Task<VendorRefund> VoidRefundAsync(Guid id, string reason, CancellationToken ct = default)
    {
        var refund = await store.GetVendorRefundAsync(id, ct) ?? throw new EntityNotFoundException(RefundType, id);
        if (refund.Status == DocumentStatus.Voided)
            throw new DomainException("refund.already_voided", "This refund is already voided.");

        var before = Snapshot(refund);
        await engine.StageVoidAsync(refund.JournalEntryId, reason, fromDocument: true, ct);
        refund.Void();
        if (await store.GetVendorCreditAsync(refund.VendorCreditId, ct) is { } credit)
            credit.RemoveRefund(refund.Amount);
        store.Add(Audit(AuditAction.Voided, RefundType, refund.Id, before, Snapshot(refund)));
        await store.SaveChangesAsync(ct);
        return refund;
    }

    private AuditRecord Audit(AuditAction action, string type, Guid id, string? before, string after) =>
        AuditRecord.Create(clock.UtcNow, user.Actor, action, type, id, before, after);

    private static string Snapshot(VendorCredit c) => JsonSerializer.Serialize(new
    {
        c.VendorId,
        c.Reference,
        c.Date,
        c.Total,
        c.AmountRefunded,
        Status = c.Status.ToString(),
        c.Memo,
        c.VendorReturnId,
        Lines = c.Lines.Select(l => new { l.AccountId, l.Amount, l.Description }),
        Applications = c.Applications.Select(a => new { a.BillId, a.Amount, a.AppliedOn }),
    });

    private static string Snapshot(VendorRefund r) => JsonSerializer.Serialize(new
    {
        r.VendorId,
        r.VendorCreditId,
        r.Date,
        r.Amount,
        r.DepositAccountId,
        r.Reference,
        r.Memo,
        Status = r.Status.ToString(),
    });
}
