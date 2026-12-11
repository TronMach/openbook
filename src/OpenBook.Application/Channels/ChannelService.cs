using System.Text;
using System.Text.Json;
using OpenBook.Application.Accounts;
using OpenBook.Application.Ledger;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Channels;
using OpenBook.Domain.Common;

namespace OpenBook.Application.Channels;

public interface IChannelStore
{
    Task<IReadOnlyList<SalesChannel>> ListChannelsAsync(CancellationToken ct);
    Task<SalesChannel?> GetChannelAsync(Guid id, CancellationToken ct);

    /// <summary>Newest first; every channel's when <paramref name="channelId"/> is null.</summary>
    Task<IReadOnlyList<ChannelPayout>> ListPayoutsAsync(Guid? channelId, CancellationToken ct);

    Task<ChannelPayout?> GetPayoutAsync(Guid id, CancellationToken ct);
    /// <summary>The channel's payout ids; dismissed ones only with <paramref name="dismissed"/>.</summary>
    Task<IReadOnlySet<string>> PayoutIdsAsync(Guid channelId, bool dismissed, CancellationToken ct);

    void Add(SalesChannel channel);
    void Add(ChannelPayout payout);
    void Remove(ChannelPayout payout);
    void Add(AuditRecord record);
    Task SaveChangesAsync(CancellationToken ct);
}

/// <summary>What an import found: payouts to add, and ones already imported (skipped).</summary>
public sealed record PayoutImportResult(IReadOnlyList<PayoutData> New, IReadOnlyList<PayoutData> AlreadyImported, IReadOnlyList<string> Warnings, IReadOnlyList<ChannelPayout> Saved)
{
    public bool CanImport => New.Count > 0;
}

/// <summary>
/// Sales channels and their payouts. A report is read by <see cref="ChannelReports"/>; payouts not seen before (by the
/// channel's id for them) wait as Pending until posted, each as one journal entry (<see cref="ChannelPayout.Source"/>).
/// </summary>
public sealed partial class ChannelService(IChannelStore store, IChannelOrderStore orders, AccountService accounts, PostingEngine engine, Sales.ISalesStore sales, IClock clock, ICurrentUser user, OpenBook.Application.Companies.ICompanyStore companies, SalesTax.ISalesTaxStore taxes, Nonprofit.INonprofitStore gifts, Inventory.WarehouseService warehouses)
{
    public const string ChannelEntity = "sales_channel";
    public const string PayoutEntity = "channel_payout";

    public const string SalesName = "Online Sales";
    public const string ShippingName = "Shipping Income";
    public const string RefundsName = "Refunds and Returns";
    public const string FeesName = "Merchant and Marketplace Fees";
    public const string TaxName = "Sales Tax Payable";
    public const string AdjustmentsName = "Marketplace Adjustments";

    public async Task<IReadOnlyList<SalesChannel>> ListAsync(bool includeInactive = false, CancellationToken ct = default) =>
        (await store.ListChannelsAsync(ct)).Where(c => includeInactive || c.IsActive).OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    public Task<SalesChannel?> GetAsync(Guid id, CancellationToken ct = default) => store.GetChannelAsync(id, ct);

    public Task<IReadOnlyList<ChannelPayout>> PayoutsAsync(Guid? channelId = null, CancellationToken ct = default) => store.ListPayoutsAsync(channelId, ct);

    public Task<ChannelPayout?> GetPayoutAsync(Guid id, CancellationToken ct = default) => store.GetPayoutAsync(id, ct);

    public async Task<SalesChannel> CreateAsync(ChannelDetails details, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(details);
        var channel = SalesChannel.Create(await ResolveAsync(details, ct), clock.UtcNow);
        await EnsureUniqueAsync(channel, ct);
        store.Add(channel);
        store.Add(Audit(AuditAction.Created, ChannelEntity, channel.Id, null, Snapshot(channel)));
        await store.SaveChangesAsync(ct);
        return channel;
    }

    public async Task<SalesChannel> UpdateAsync(Guid id, ChannelDetails details, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(details);
        var channel = await store.GetChannelAsync(id, ct) ?? throw new EntityNotFoundException(ChannelEntity, id);
        var before = Snapshot(channel);
        channel.Update(await ResolveAsync(details, ct));
        await EnsureUniqueAsync(channel, ct);
        store.Add(Audit(AuditAction.Updated, ChannelEntity, channel.Id, before, Snapshot(channel)));
        await store.SaveChangesAsync(ct);
        return channel;
    }

    /// <summary>
    /// Replaces the channel's account rules (tried in order; the first whose words are in a payout line's description or
    /// reference sends it to its account). Payouts waiting to post follow them; posted ones stay as they are.
    /// </summary>
    public async Task<SalesChannel> SetRulesAsync(Guid id, IReadOnlyList<ChannelRuleDraft> rules, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(rules);
        var channel = await store.GetChannelAsync(id, ct) ?? throw new EntityNotFoundException(ChannelEntity, id);
        var chart = await accounts.GetChartAsync(ct);
        foreach (var rule in rules)
        {
            var account = chart.Get(rule.AccountId);
            if (!account.IsActive)
                throw new DomainException("account.inactive", $"'{account.Name}' is inactive.");
            if (account.Type is AccountType.AccountsReceivable or AccountType.AccountsPayable)
                throw new DomainException("channel.rule_account", $"'{account.Name}' holds what customers or vendors owe; a payout line can't go there.");
        }

        var before = RulesSnapshot(channel, chart);
        channel.SetRules(rules);
        store.Add(Audit(AuditAction.Updated, ChannelEntity, channel.Id, before, RulesSnapshot(channel, chart)));
        await store.SaveChangesAsync(ct);
        return channel;
    }

    private static string RulesSnapshot(SalesChannel c, ChartOfAccounts chart) => JsonSerializer.Serialize(new
    {
        Rules = c.Rules.Select(r => $"\"{r.Text}\"{(r.Type is { } t ? $" ({t})" : "")} → {chart.FullName(r.AccountId)}").ToList(),
    });

    public async Task<SalesChannel> SetActiveAsync(Guid id, bool active, CancellationToken ct = default)
    {
        var channel = await store.GetChannelAsync(id, ct) ?? throw new EntityNotFoundException(ChannelEntity, id);
        var before = Snapshot(channel);
        if (active)
            channel.Reactivate();
        else
            channel.Deactivate();
        store.Add(Audit(AuditAction.Updated, ChannelEntity, channel.Id, before, Snapshot(channel)));
        await store.SaveChangesAsync(ct);
        return channel;
    }

    /// <summary>Reads a report and says what's new; with <paramref name="save"/> the new payouts are saved as Pending.</summary>
    public async Task<PayoutImportResult> ImportAsync(Guid channelId, string fileName, byte[] content, bool save, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        var channel = await store.GetChannelAsync(channelId, ct) ?? throw new EntityNotFoundException(ChannelEntity, channelId);
        if (!channel.IsActive)
            throw new DomainException("channel.inactive", $"{channel.Name} is inactive.");
        var text = OpenBook.Application.Import.TextFiles.Decode(content);
        ChannelCurrency.Check(text, (await OpenBook.Application.Companies.CompanyStoreExtensions.GetRequiredCompanyAsync(companies, ct)).HomeCurrency.Code);
        var read = ChannelReports.Read(channel.Kind, text, fileName);
        var warnings = channel.Kind == ChannelKind.Stripe
            ? (IReadOnlyList<string>)[.. read.Warnings, "Charges for invoices paid online are recognized by their payment reference, which a downloaded file may not have. Check the sales in this payout before posting, or connect the channel."]
            : read.Warnings;
        return await AddAsync(channel, await SplitByOrdersAsync(channel, read.Payouts, ct), warnings, save, ct);
    }

    /// <summary>A Shopify payout file has charges gross: the order reports already imported say what's tax and shipping.</summary>
    private async Task<IReadOnlyList<PayoutData>> SplitByOrdersAsync(SalesChannel channel, IReadOnlyList<PayoutData> payouts, CancellationToken ct)
    {
        if (channel.Kind != ChannelKind.Shopify)
            return payouts;
        var held = (await orders.ListBatchesAsync(channel.Id, ct)).Where(b => b.Status != PayoutStatus.Dismissed).SelectMany(b => b.Lines)
            .Select(l => new ChannelOrderDraft(l.OrderId, l.Date, l.Sku, l.Title, l.Quantity, l.Sales, l.Shipping, l.Tax, l.Region)).ToList();
        return ChannelSyncService.SplitCharges(payouts, held);
    }

    /// <summary>
    /// Lines of a file with no payout ids that are already held: such a file's id comes from its dates and total, so an
    /// overlapping one looks new. Each line held answers for one incoming, so identical lines in a file both come in once.
    /// </summary>
    private async Task<(IReadOnlyList<PayoutData> Payouts, int Left)> WithoutHeldLinesAsync(Guid channelId, IReadOnlyList<PayoutData> payouts, CancellationToken ct)
    {
        if (!payouts.Any(p => DerivedId().IsMatch(p.ExternalId)))
            return (payouts, 0);
        var held = (await store.ListPayoutsAsync(channelId, ct)).Where(p => p.Status != PayoutStatus.Dismissed).SelectMany(p => p.Lines)
            .GroupBy(l => (l.Date, l.Type, l.Amount, l.Reference)).ToDictionary(g => g.Key, g => g.Count());
        var left = 0;
        var kept = new List<PayoutData>();
        foreach (var payout in payouts)
        {
            if (!DerivedId().IsMatch(payout.ExternalId))
            {
                kept.Add(payout);
                continue;
            }

            var lines = new List<ChannelLineDraft>();
            foreach (var line in payout.Lines)
            {
                var key = (line.Date, line.Type, line.Amount, line.Reference);
                if (held.GetValueOrDefault(key) > 0)
                {
                    held[key]--;
                    left++;
                }
                else
                {
                    lines.Add(line);
                }
            }

            if (lines.Count > 0)
                kept.Add(payout with { Lines = lines });
        }

        return (kept, left);
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^\w+:\d{8}-\d{8}:")]
    private static partial System.Text.RegularExpressions.Regex DerivedId();

    /// <summary>Records a connection change on the channel (the credential itself never goes in the audit log).</summary>
    internal async Task SaveConnectionAsync(SalesChannel channel, string before, CancellationToken ct)
    {
        store.Add(Audit(AuditAction.Updated, ChannelEntity, channel.Id, before, Snapshot(channel)));
        await store.SaveChangesAsync(ct);
    }

    internal static string SnapshotOf(SalesChannel channel) => Snapshot(channel);

    /// <summary>
    /// Saves payouts not seen before (live connections use this too). A file someone imports can bring back a payout they
    /// dismissed; a live connection, which fetches the last days again every time, can't.
    /// </summary>
    internal async Task<PayoutImportResult> AddAsync(
        SalesChannel channel, IReadOnlyList<PayoutData> payouts, IReadOnlyList<string> warnings, bool save, CancellationToken ct, bool live = false)
    {
        var known = await store.PayoutIdsAsync(channel.Id, dismissed: live, ct);
        var fresh = payouts.Where(p => !known.Contains(p.ExternalId)).GroupBy(p => p.ExternalId).Select(g => g.First()).ToList();
        var old = payouts.Where(p => known.Contains(p.ExternalId)).ToList();
        (var unheld, var heldLines) = await WithoutHeldLinesAsync(channel.Id, fresh, ct);
        fresh = [.. unheld];
        if (heldLines > 0)
            warnings = [.. warnings, $"{heldLines} line(s) of this file were imported before (same date, type, amount and reference), so they're left out."];
        if (!save || fresh.Count == 0)
            return new PayoutImportResult(fresh, old, warnings, []);

        // A dismissed payout never posted: a fresh import of it takes its place.
        var ids = fresh.Select(p => p.ExternalId).ToHashSet(StringComparer.Ordinal);
        var replaced = (await store.ListPayoutsAsync(channel.Id, ct)).Where(p => p.Status == PayoutStatus.Dismissed && ids.Contains(p.ExternalId)).ToList();
        foreach (var old2 in replaced)
        {
            store.Remove(old2);
            store.Add(Audit(AuditAction.Deleted, PayoutEntity, old2.Id, PayoutSnapshot(old2, channel), null));
        }

        if (replaced.Count > 0)
            await store.SaveChangesAsync(ct);

        var saved = new List<ChannelPayout>();
        foreach (var p in fresh)
        {
            var payout = ChannelPayout.Import(channel.Id, p.ExternalId, p.Date, p.Lines, clock.UtcNow, p.PeriodStart, p.PeriodEnd, p.ReportedNet);
            store.Add(payout);
            store.Add(Audit(AuditAction.Created, PayoutEntity, payout.Id, null, PayoutSnapshot(payout, channel)));
            saved.Add(payout);
        }

        await store.SaveChangesAsync(ct);
        return new PayoutImportResult(fresh, old, warnings, saved);
    }

    /// <summary>Posts the payout as one journal entry on its date (closed periods apply).</summary>
    public async Task<ChannelPayout> PostAsync(Guid payoutId, CancellationToken ct = default)
    {
        var payout = await store.GetPayoutAsync(payoutId, ct) ?? throw new EntityNotFoundException(PayoutEntity, payoutId);
        var channel = await store.GetChannelAsync(payout.ChannelId, ct) ?? throw new EntityNotFoundException(ChannelEntity, payout.ChannelId);
        if (payout.Status != PayoutStatus.Pending)
            throw new DomainException("channel.payout_not_pending", "Only a payout waiting to be posted can be posted.");
        if (payout.Difference != 0m)
            throw new DomainException("channel.payout_unbalanced",
                $"The transactions add up to {payout.Net:N2}, but the channel reported {payout.ReportedNet:N2}. Check the report before posting.");
        var before = PayoutSnapshot(payout, channel);
        var recorded = await RecordedChargesAsync(channel, payout, ct);
        var recordedGifts = await RecordedGiftsAsync(channel, payout, ct);
        await CheckClearedChargesAsync(payout, recorded, recordedGifts, ct);
        var taxAccounts = await TaxAccountsAsync(ct);
        var postings = payout.Postings(channel, taxAccounts, await OrderRegionsAsync(channel, payout, ct));
        if (postings.Count < 2)
            throw new DomainException("channel.payout_zero", "Everything in this payout nets to zero; there's nothing to post. Dismiss it instead.");
        var entry = await engine.StageAsync(new PostJournalEntryCommand(payout.Date, channel.Classed(postings), $"{channel.Name} payout {payout.ExternalId}", ChannelPayout.Source, payout.Id,
            LocationId: channel.LocationId), ct);
        payout.Posted(entry.Id);
        foreach (var gift in recordedGifts)
        {
            gift.SettleByPayout(payout.Id);
            store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, "donation", gift.Id, null, JsonSerializer.Serialize(new { Payout = payout.ExternalId })));
        }

        foreach (var payment in recorded)
        {
            payment.SettleByPayout(payout.Id);
            store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, "payment", payment.Id, null, JsonSerializer.Serialize(new { Payout = payout.ExternalId })));
        }

        store.Add(Audit(AuditAction.Updated, PayoutEntity, payout.Id, before, PayoutSnapshot(payout, channel)));
        await store.SaveChangesAsync(ct);
        return payout;
    }

    /// <summary>
    /// Every charge marked as already in the books must be a payment or gift this posting takes out of the holding account.
    /// One that went into a bank deposit by hand (after the payout was voided, or before a live sync marked it) would
    /// take the holding account below zero, so posting waits until it's out of that deposit. One whose payment or gift
    /// was voided since is a sale again: the money still arrived.
    /// </summary>
    private async Task CheckClearedChargesAsync(ChannelPayout payout, IReadOnlyList<Domain.Sales.CustomerPayment> recorded,
        IReadOnlyList<Domain.Nonprofit.Donation> recordedGifts, CancellationToken ct)
    {
        var settled = recorded.Select(p => p.Reference).Concat(recordedGifts.Select(g => g.Reference)).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var stray = payout.Lines.Where(l => l.Type == ChannelLineType.Cleared && l.Reference is { } r && !settled.Contains(r))
            .Select(l => l.Reference!).Distinct(StringComparer.Ordinal).ToList();
        if (stray.Count == 0)
            return;
        bool Elsewhere(Guid? depositId, Guid? payoutId) => depositId is not null || (payoutId is { } other && other != payout.Id);
        var payments = (await sales.ListPaymentsByReferenceAsync(stray, ct))
            .Where(p => p.Status == DocumentStatus.Posted && Elsewhere(p.DepositId, p.PayoutId)).ToList();
        var donations = (await gifts.FindDonationsAsync(d => d.Status == DocumentStatus.Posted && d.Reference != null && stray.Contains(d.Reference), ct))
            .Where(d => Elsewhere(d.DepositId, d.PayoutId)).ToList();
        var taken = payments.Select(p => $"the payment of {p.Amount:N2} on {p.Date:d} ({p.Reference})")
            .Concat(donations.Select(d => $"gift {d.Number} of {d.Amount:N2} on {d.Date:d} ({d.Reference})")).ToList();
        if (taken.Count > 0)
            throw new DomainException("channel.charge_deposited",
                $"This payout's charges were recorded already as {string.Join(", ", taken.Take(5))}{(taken.Count > 5 ? "…" : "")}, " +
                "which went into a bank deposit or another payout since. Posting would count that money twice. Take it out of that deposit, then post again.");
        payout.UnclearCharges(stray.ToHashSet(StringComparer.Ordinal));
    }

    /// <summary>
    /// Gifts recorded from the processor's own export, found by the charge's reference: their money reached the books as
    /// gifts, into a holding account the payout now clears, so as sales too they'd count twice.
    /// </summary>
    private async Task<IReadOnlyList<Domain.Nonprofit.Donation>> RecordedGiftsAsync(SalesChannel channel, ChannelPayout payout, CancellationToken ct)
    {
        var charged = payout.Lines.Where(l => l.Type is ChannelLineType.Sale or ChannelLineType.Cleared && l.Reference is not null)
            .GroupBy(l => l.Reference!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Sum(l => l.Amount), StringComparer.Ordinal);
        if (charged.Count == 0)
            return [];
        var wanted = charged.Keys.ToList();
        // A check's number can be an order's number too: a gift paid that way isn't the charge, and one that doesn't say how
        // it was paid (or a check split between gifts) is only when it comes to what was charged.
        var found = (await gifts.FindDonationsAsync(d => d.Status == DocumentStatus.Posted && d.Kind == Domain.Nonprofit.GiftKind.Cash
            && d.DepositId == null && d.PayoutId == null && d.Reference != null && wanted.Contains(d.Reference), ct))
            .Where(d => d.Method is not (Domain.Sales.PaymentMethod.Cash or Domain.Sales.PaymentMethod.Check))
            .GroupBy(d => d.Reference!, StringComparer.Ordinal)
            .Where(g => g.All(d => d.Method is not null) || g.Sum(d => d.Amount) == charged[g.Key])
            .SelectMany(g => g).ToList();
        if (found.Count == 0)
            return [];
        if (channel.ClearingAccountId is null)
            channel.UseClearingAccount(found[0].DebitAccountId);
        var held = found.Where(d => d.DebitAccountId == channel.ClearingAccountId).ToList();
        payout.ClearCharges(held.Select(d => d.Reference!).ToHashSet(StringComparer.Ordinal));
        return held;
    }

    /// <summary>
    /// Stripe charges for payments recorded by now, marked here and not at sync, since a payment can be recorded after its
    /// payout is fetched. The money reaches the books through the payment: as a sale too, it would count twice.
    /// </summary>
    private async Task<IReadOnlyList<Domain.Sales.CustomerPayment>> RecordedChargesAsync(SalesChannel channel, ChannelPayout payout, CancellationToken ct)
    {
        if (channel.Kind != ChannelKind.Stripe)
            return [];
        var references = payout.Lines.Where(l => l.Type is ChannelLineType.Sale or ChannelLineType.Cleared).Select(l => l.Reference).OfType<string>().Distinct().ToList();
        if (references.Count == 0)
            return [];
        var payments = (await sales.ListPaymentsByReferenceAsync(references, ct))
            .Where(p => p.Status == DocumentStatus.Posted && p.DepositId is null && p.PayoutId is null).ToList();
        if (payments.Count == 0)
            return [];
        if (channel.ClearingAccountId is null)
        {
            if ((await sales.GetOnlinePaymentSettingsAsync(ct))?.DepositAccountId is not { } clearing)
                return [];
            channel.UseClearingAccount(clearing);
        }

        payout.ClearCharges(payments.Select(p => p.Reference!).ToHashSet(StringComparer.Ordinal));
        return payments;
    }

    private async Task<Dictionary<string, Guid>> TaxAccountsAsync(CancellationToken ct) =>
        (await taxes.ListAgenciesAsync(ct)).Where(a => a.IsActive && a.Region is not null).ToDictionary(a => a.Region!, a => a.LiabilityAccountId, StringComparer.OrdinalIgnoreCase);

    /// <summary>Ship-to states of the orders the payout's tax lines name, for lines that don't say (C052).</summary>
    private async Task<IReadOnlyDictionary<string, string>> OrderRegionsAsync(SalesChannel channel, ChannelPayout payout, CancellationToken ct) =>
        await orders.OrderRegionsAsync(channel.Id, [.. payout.Lines
            .Where(l => l.Type is ChannelLineType.Tax or ChannelLineType.MarketplaceTax && l.Region is null && l.Reference is not null)
            .Select(l => l.Reference!).Distinct(StringComparer.Ordinal)], ct);

    /// <summary>
    /// Posted payouts of the channel whose sales tax went to the channel's tax account, though a state's agency would take
    /// it now (an agency named its state later, or the orders came in since): one entry each on <paramref name="date"/>
    /// moving the difference between the accounts (C052). Nothing touches the bank. Returns how many payouts moved.
    /// </summary>
    public async Task<int> MoveTaxToAgenciesAsync(Guid channelId, DateOnly date, CancellationToken ct = default)
    {
        var channel = await store.GetChannelAsync(channelId, ct) ?? throw new EntityNotFoundException(ChannelEntity, channelId);
        var taxAccounts = await TaxAccountsAsync(ct);
        var involved = taxAccounts.Values.Append(channel.TaxAccountId).ToHashSet();
        var chart = await accounts.GetChartAsync(ct);
        // What went to an agency since switched off stays there.
        var retired = (await taxes.ListAgenciesAsync(ct)).Where(a => !a.IsActive).Select(a => a.LiabilityAccountId).Where(a => !involved.Contains(a)).ToHashSet();
        var moved = 0;
        var changed = new List<string>();
        foreach (var payout in (await store.ListPayoutsAsync(channel.Id, ct)).Where(p => p.Status == PayoutStatus.Posted && p.TaxMoveEntryId is null && p.JournalEntryId is not null))
        {
            var posted = await engine.GetAsync(payout.JournalEntryId!.Value, ct);
            if (posted is null)
                continue;
            // The channel's tax account (or an agency's) may have been another when it posted: that's a liability its entry
            // has, which nothing but the tax can have gone to.
            var elsewhere = payout.Lines.Where(l => l.Type is not (ChannelLineType.Tax or ChannelLineType.MarketplaceTax))
                .Select(l => channel.RuleAccountFor(l) ?? channel.AccountFor(l.Type)).Append(channel.DepositAccountId).ToHashSet();
            var places = posted.Lines.Select(l => l.AccountId)
                .Where(a => !elsewhere.Contains(a) && !retired.Contains(a) && chart.Find(a)?.Type == AccountType.OtherCurrentLiability)
                .Concat(involved).ToHashSet();
            var was = posted.Lines.Where(l => places.Contains(l.AccountId)).GroupBy(l => l.AccountId).ToDictionary(g => g.Key, g => g.Sum(l => l.Debit - l.Credit));
            var now = payout.Postings(channel, taxAccounts, await OrderRegionsAsync(channel, payout, ct))
                .Where(l => places.Contains(l.AccountId)).GroupBy(l => l.AccountId).ToDictionary(g => g.Key, g => g.Sum(l => l.Debit - l.Credit));
            var lines = places.Select(a => (Account: a, Change: now.GetValueOrDefault(a) - was.GetValueOrDefault(a))).Where(x => x.Change != 0m)
                .Select(x => x.Change > 0m ? Domain.Ledger.JournalLineDraft.Dr(x.Account, x.Change) : Domain.Ledger.JournalLineDraft.Cr(x.Account, -x.Change)).ToList();
            if (lines.Count == 0)
                continue;
            if (lines.Sum(l => l.Debit - l.Credit) != 0m)
            {
                changed.Add(payout.ExternalId);
                continue;
            }

            var before = PayoutSnapshot(payout, channel);
            var entry = await engine.StageAsync(new PostJournalEntryCommand(date, channel.Classed(lines),
                $"{channel.Name} payout {payout.ExternalId}: sales tax to the states' agencies", ChannelPayout.TaxMoveSource, payout.Id, LocationId: channel.LocationId), ct);
            payout.TaxMoved(entry.Id);
            store.Add(Audit(AuditAction.Updated, PayoutEntity, payout.Id, before, PayoutSnapshot(payout, channel)));
            moved++;
        }

        if (moved > 0)
            await store.SaveChangesAsync(ct);
        else if (changed.Count > 0)
            throw new DomainException("channel.tax_move_accounts",
                $"The accounts these payouts' tax went to have changed too much since to move it: {string.Join(", ", changed.Take(5))}{(changed.Count > 5 ? "…" : "")}. Move it with a journal entry.");
        return moved;
    }

    /// <summary>Voids the payout's entry (a reversal on the same date); the payout waits to be posted again.</summary>
    public async Task<ChannelPayout> VoidAsync(Guid payoutId, string reason, CancellationToken ct = default)
    {
        var payout = await store.GetPayoutAsync(payoutId, ct) ?? throw new EntityNotFoundException(PayoutEntity, payoutId);
        var channel = await store.GetChannelAsync(payout.ChannelId, ct) ?? throw new EntityNotFoundException(ChannelEntity, payout.ChannelId);
        if (payout.JournalEntryId is not { } entryId)
            throw new DomainException("channel.payout_not_posted", "That payout isn't posted.");
        var before = PayoutSnapshot(payout, channel);
        await engine.StageVoidAsync(entryId, reason, fromDocument: true, ct);
        if (payout.TaxMoveEntryId is { } moveId)
            await engine.StageVoidAsync(moveId, reason, fromDocument: true, ct);
        payout.Unpost();
        foreach (var payment in await sales.ListPaymentsInPayoutAsync(payout.Id, ct))
            payment.ClearPayout();
        foreach (var gift in await gifts.FindDonationsAsync(d => d.PayoutId == payoutId, ct))
            gift.ClearPayout();
        store.Add(Audit(AuditAction.Voided, PayoutEntity, payout.Id, before, PayoutSnapshot(payout, channel)));
        await store.SaveChangesAsync(ct);
        return payout;
    }

    public async Task<ChannelPayout> SetDismissedAsync(Guid payoutId, bool dismissed, CancellationToken ct = default)
    {
        var payout = await store.GetPayoutAsync(payoutId, ct) ?? throw new EntityNotFoundException(PayoutEntity, payoutId);
        var channel = await store.GetChannelAsync(payout.ChannelId, ct) ?? throw new EntityNotFoundException(ChannelEntity, payout.ChannelId);
        var before = PayoutSnapshot(payout, channel);
        if (dismissed)
            payout.Dismiss();
        else
            payout.Restore();
        store.Add(Audit(AuditAction.Updated, PayoutEntity, payout.Id, before, PayoutSnapshot(payout, channel)));
        await store.SaveChangesAsync(ct);
        return payout;
    }

    /// <summary>Empty account ids become the usual accounts (created on first use); chosen ones are checked.</summary>
    private async Task<ChannelDetails> ResolveAsync(ChannelDetails d, CancellationToken ct)
    {
        // The warehouse it ships from, in the stored form (the default is null).
        d = d with { WarehouseId = await warehouses.CheckAsync(d.WarehouseId, ct) };
        // The marketplace's warehouse is kept as chosen (the default too, so it can differ from WarehouseId's), once checked.
        if (d.MarketplaceWarehouseId is { } own && own != Guid.Empty)
            await warehouses.CheckAsync(own, ct);
        var chart = await accounts.GetChartAsync(ct);

        async Task<Guid> Pick(Guid id, string name, AccountType type, string description, string role, params AccountType[] allowed)
        {
            if (id != Guid.Empty)
            {
                var account = chart.Find(id) ?? throw new EntityNotFoundException("account", id);
                if (!account.IsActive)
                    throw new DomainException("channel.account_inactive", $"'{account.Name}' is inactive.");
                if (account.Type is AccountType.AccountsReceivable or AccountType.AccountsPayable || allowed.Length > 0 && !allowed.Contains(account.Type))
                    throw new DomainException("channel.account_type", $"'{account.Name}' can't take the {role}.");
                return id;
            }

            var existing = chart.Ordered(includeInactive: false).Select(x => x.Account)
                .FirstOrDefault(a => a.Type == type && string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
                return existing.Id;
            var created = await accounts.CreateAsync(new CreateAccountCommand(name, type, Description: description), ct);
            chart = await accounts.GetChartAsync(ct);
            return created.Id;
        }

        if (d.DepositAccountId == Guid.Empty)
            throw new DomainException("channel.deposit_required", "Choose the account payouts are paid into.");

        // Stripe payouts can include invoices paid online, already sitting in the online payments deposit account.
        var clearing = d.ClearingAccountId is { } chosen && chosen != Guid.Empty
            ? await Pick(chosen, "", AccountType.OtherCurrentAsset, "", "invoice payments", AccountType.Bank, AccountType.OtherCurrentAsset)
            : d.Kind == ChannelKind.Stripe ? (await sales.GetOnlinePaymentSettingsAsync(ct))?.DepositAccountId : null;
        return d with
        {
            DepositAccountId = await Pick(d.DepositAccountId, "", AccountType.Bank, "", "payouts", AccountType.Bank, AccountType.OtherCurrentAsset),
            SalesAccountId = await Pick(d.SalesAccountId, SalesName, AccountType.Income, "Sales through online channels.", "sales"),
            ShippingAccountId = await Pick(d.ShippingAccountId, ShippingName, AccountType.Income, "Shipping charged to customers.", "shipping"),
            RefundsAccountId = await Pick(d.RefundsAccountId, RefundsName, AccountType.Income, "Refunds given (reduces income).", "refunds"),
            FeesAccountId = await Pick(d.FeesAccountId, FeesName, AccountType.Expense, "Payment processing and marketplace fees.", "fees"),
            TaxAccountId = await Pick(d.TaxAccountId, TaxName, AccountType.OtherCurrentLiability, "Sales tax collected and not yet paid.", "sales tax"),
            AdjustmentsAccountId = await Pick(d.AdjustmentsAccountId, AdjustmentsName, AccountType.Expense, "Reserves, reimbursements and other channel adjustments.", "adjustments"),
            ClearingAccountId = clearing,
        };
    }

    private async Task EnsureUniqueAsync(SalesChannel channel, CancellationToken ct)
    {
        if ((await store.ListChannelsAsync(ct)).Any(c => c.Id != channel.Id && string.Equals(c.Name, channel.Name, StringComparison.OrdinalIgnoreCase)))
            throw new DomainException("channel.name_taken", $"There's already a channel called {channel.Name}.");
    }

    private AuditRecord Audit(AuditAction action, string type, Guid id, string? before, string? after) =>
        AuditRecord.Create(clock.UtcNow, user.Actor, action, type, id, before, after);

    private static string Snapshot(SalesChannel c) => JsonSerializer.Serialize(new
    {
        c.Name,
        c.ClassId,
        c.LocationId,
        c.WarehouseId,
        c.MarketplaceWarehouseId,
        Kind = c.Kind.ToString(),
        c.DepositAccountId,
        c.SalesAccountId,
        c.ShippingAccountId,
        c.RefundsAccountId,
        c.FeesAccountId,
        c.TaxAccountId,
        c.AdjustmentsAccountId,
        c.ClearingAccountId,
        c.IsActive,
        Connected = c.IsConnected,
        c.ShopDomain,
    });

    private static string PayoutSnapshot(ChannelPayout p, SalesChannel c) => JsonSerializer.Serialize(new
    {
        Channel = c.Name,
        p.ExternalId,
        p.Date,
        Status = p.Status.ToString(),
        p.Net,
        p.ReportedNet,
        Lines = p.Lines.Count,
        p.JournalEntryId,
    });
}

/// <summary>Posted payouts over a period, by channel: what each part came to (dated by the payout).</summary>
public sealed class ChannelSalesReport(ChannelService channels, OpenBook.Application.Companies.ICompanyStore companies)
{
    public async Task<OpenBook.Application.Reporting.ReportTable> TableAsync(DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        var company = await OpenBook.Application.Companies.CompanyStoreExtensions.GetRequiredCompanyAsync(companies, ct);
        var payouts = (await channels.PayoutsAsync(null, ct)).Where(p => p.Status == PayoutStatus.Posted && p.Date >= from && p.Date <= to).ToList();
        var rows = new List<OpenBook.Application.Reporting.ReportTableRow>();
        var types = new[] { ChannelLineType.Sale, ChannelLineType.Shipping, ChannelLineType.Refund, ChannelLineType.Fee, ChannelLineType.Tax, ChannelLineType.MarketplaceTax, ChannelLineType.Adjustment, ChannelLineType.Cleared };

        OpenBook.Application.Reporting.ReportTableRow Row(OpenBook.Application.Reporting.ReportCell name, IReadOnlyCollection<ChannelPayout> ps, OpenBook.Application.Reporting.ReportRowStyle style) =>
            new([name, new OpenBook.Application.Reporting.ReportCell((decimal)ps.Count), .. types.Select(t => (OpenBook.Application.Reporting.ReportCell)ps.Sum(p => p.Total(t))), ps.Sum(p => p.Net)], 0, style);

        foreach (var channel in await channels.ListAsync(includeInactive: true, ct))
        {
            var mine = payouts.Where(p => p.ChannelId == channel.Id).ToList();
            if (mine.Count > 0)
                rows.Add(Row(new OpenBook.Application.Reporting.ReportCell(channel.Name, new OpenBook.Application.Reporting.ReportLink("sales_channel", channel.Id)), mine,
                    OpenBook.Application.Reporting.ReportRowStyle.Normal));
        }

        rows.Add(Row("Total", payouts, OpenBook.Application.Reporting.ReportRowStyle.Total));
        return new OpenBook.Application.Reporting.ReportTable(
            "Sales by channel",
            [company.Name, OpenBook.Application.Reporting.Comparisons.Describe(from, to)],
            [
                new("Channel"), new("Payouts", OpenBook.Application.Reporting.ColumnFormat.Number), new("Sales", OpenBook.Application.Reporting.ColumnFormat.Money),
                new("Shipping", OpenBook.Application.Reporting.ColumnFormat.Money), new("Refunds", OpenBook.Application.Reporting.ColumnFormat.Money),
                new("Fees", OpenBook.Application.Reporting.ColumnFormat.Money), new("Sales tax", OpenBook.Application.Reporting.ColumnFormat.Money),
                new("Tax paid by marketplace", OpenBook.Application.Reporting.ColumnFormat.Money), new("Adjustments", OpenBook.Application.Reporting.ColumnFormat.Money),
                new("Invoices paid online", OpenBook.Application.Reporting.ColumnFormat.Money),
                new("Net paid", OpenBook.Application.Reporting.ColumnFormat.Money),
            ],
            rows,
            Note: "Posted payouts dated in the period. Refunds, fees and marketplace-paid tax are negative. Payouts waiting to be posted aren't counted.");
    }
}
