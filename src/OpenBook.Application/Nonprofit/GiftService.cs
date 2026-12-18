using System.Globalization;
using System.Text.Json;
using OpenBook.Application.Accounts;
using OpenBook.Application.Companies;
using OpenBook.Application.Forms;
using OpenBook.Application.Ledger;
using OpenBook.Application.Sales;
using OpenBook.Application.Segments;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Ledger;
using OpenBook.Domain.Nonprofit;
using OpenBook.Domain.Sales;

namespace OpenBook.Application.Nonprofit;

/// <summary>A gift's corrected details; the kind and any pledge stay as they are.</summary>
public sealed record ChangeGiftCommand(
    Guid DonorId,
    DateOnly Date,
    decimal Amount,
    Guid DebitAccountId,
    string Reason,
    Guid? IncomeAccountId = null,
    Guid? ClassId = null,
    string? Reference = null,
    string? Memo = null,
    string? Description = null,
    decimal GoodsValue = 0m,
    string? GoodsDescription = null,
    Guid? ExchangeAccountId = null);

/// <param name="DebitAccountId">Cash: the bank account it went into. In kind: the asset or expense it was recorded to.</param>
/// <param name="IncomeAccountId">Null: "Contributions" (cash) or "In-kind Contributions", created on first use; a pledge payment takes the pledge's.</param>
/// <param name="ClassId">The purpose; a pledge payment takes the pledge's.</param>
public sealed record RecordGiftCommand(
    Guid DonorId,
    DateOnly Date,
    decimal Amount,
    Guid DebitAccountId,
    GiftKind Kind = GiftKind.Cash,
    Guid? IncomeAccountId = null,
    Guid? PledgeId = null,
    Guid? ClassId = null,
    string? Reference = null,
    string? Memo = null,
    string? Description = null,
    decimal GoodsValue = 0m,
    string? GoodsDescription = null,
    PaymentMethod? Method = null,
    string? Campaign = null,
    Guid? ExchangeAccountId = null);

/// <summary>A part of one check given to another purpose (C315): its amount, contribution account and class.</summary>
public sealed record GiftPart(decimal Amount, Guid? IncomeAccountId = null, Guid? ClassId = null);

/// <param name="IncomeAccountId">Null: "Contributions", created on first use.</param>
/// <param name="AlreadyOnBooks">
/// A pledge carried over from the old books, whose receivable is already in the opening balances (C080): nothing is
/// posted now. Enter what's still owed; payments then come off the receivable as usual.
/// </param>
public sealed record PledgeCommand(Guid DonorId, DateOnly Date, decimal Amount, Guid? IncomeAccountId = null, Guid? ClassId = null, DateOnly? DueDate = null, string? Memo = null,
    bool AlreadyOnBooks = false);

/// <summary>A pledge with what's been paid on it by posted gifts.</summary>
public sealed record PledgeBalance(Pledge Pledge, string Donor, decimal Paid)
{
    public decimal Balance => Pledge.Status == DocumentStatus.Posted ? Pledge.Amount - Paid - Pledge.CancelledAmount : 0m;
}

/// <summary>A donor's giving in a year: who they are, how to reach them, the gifts and their total.</summary>
/// <param name="History">Gifts from before the move in the same year (C080), on the statement too.</param>
public sealed record Giver(Customer Donor, IReadOnlyList<Donation> Gifts, IReadOnlyList<GiftHistory>? History = null)
{
    public decimal Total => Gifts.Sum(g => g.Amount);
}

/// <summary>
/// One giving statement for a year: a donor's own, or a household's (C622) with each member's gifts, sent to
/// <paramref name="SendTo"/> (the household's primary member). <paramref name="Id"/> is the donor's or the household's.
/// </summary>
public sealed record StatementGroup(Guid Id, string Name, Customer SendTo, IReadOnlyList<Giver> Givers, Household? Household = null)
{
    public decimal Total => Givers.Sum(g => g.Total);
    public int GiftCount => Givers.Sum(g => g.Gifts.Count);
}

/// <summary>A donor at a glance. <paramref name="OpenPledges"/> is what's still to come on their pledges.</summary>
/// <param name="SoftCredits">What they're credited with on others' gifts (C622), all time; never part of their giving.</param>
public sealed record DonorGiving(decimal ThisYear, decimal LastYear, decimal AllTime, int Gifts, DateOnly? LastGift, decimal OpenPledges, decimal Grants, decimal SoftCredits = 0m)
{
    public bool Any => Gifts > 0 || OpenPledges > 0m || Grants > 0m || SoftCredits > 0m;
}

/// <summary>One gift of a batch.</summary>
/// <param name="ClassId">Its purpose, when it isn't the batch's.</param>
public sealed record GiftBatchRow(Guid DonorId, decimal Amount, string? Reference = null, string? Memo = null, Guid? ClassId = null);

/// <summary>Gifts opened together, such as a day's mail, with what they share.</summary>
/// <param name="ControlTotal">What the batch should add up to: the deposit slip's figure. Null checks nothing.</param>
public sealed record GiftBatchCommand(DateOnly Date, GiftBatchDefaults Defaults, IReadOnlyList<GiftBatchRow> Rows, decimal? ControlTotal = null);

/// <param name="OnlineGiving">The public giving page on or off (C091); null leaves it.</param>
public sealed record GiftSettingsCommand(string? Ein, string? SignerName, string? SignerTitle, string? Intro, bool? OnlineGiving = null);

/// <summary>
/// Gifts and pledges from donors (customer records), and the letters that thank them: an acknowledgment per gift and a
/// giving statement per year, with the IRS wording on what the donor received in return.
/// </summary>
public sealed class GiftService(
    INonprofitStore store, ISalesStore sales, AccountService accounts, SegmentService segments, PostingEngine engine, NonprofitService nonprofit,
    ICompanyStore companies, IFormRenderer renderer, FormDesignService designs, IUnitOfWork unitOfWork, IClock clock, ICurrentUser user,
    Banking.IBankingStore bank, SalesAccounts salesAccounts)
{
    public const string DonationEntity = "donation";
    public const string PledgeEntity = "pledge";
    public const string SettingsEntity = "gift_settings";
    public const string ContributionsName = "Contributions";
    public const string InKindName = "In-kind Contributions";
    public const string PledgesReceivableName = "Pledges Receivable";

    public async Task<GiftSettings> GetSettingsAsync(CancellationToken ct = default) => await store.GetSettingsAsync(ct) ?? new GiftSettings();

    public async Task<GiftSettings> SaveSettingsAsync(GiftSettingsCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var settings = await store.GetSettingsAsync(ct);
        var isNew = settings is null;
        settings ??= new GiftSettings();
        var before = isNew ? null : Snapshot(settings);
        settings.Update(command.Ein, command.SignerName, command.SignerTitle, command.Intro);
        if (command.OnlineGiving is { } online)
            settings.SetOnlineGiving(online);
        if (isNew)
            store.Add(settings);
        if (Snapshot(settings) != before)
        {
            store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, isNew ? AuditAction.Created : AuditAction.Updated, SettingsEntity, settings.Id, before, Snapshot(settings)));
            await store.SaveChangesAsync(ct);
        }

        return settings;
    }

    /// <summary>Gifts newest first; voided ones included.</summary>
    public Task<int> UnthankedCountAsync(CancellationToken ct = default) => store.CountUnthankedDonationsAsync(ct);

    public async Task<IReadOnlyList<Donation>> ListAsync(DateOnly? from = null, DateOnly? to = null, Guid? donorId = null, CancellationToken ct = default) =>
        (await store.FindDonationsAsync(d => (from == null || d.Date >= from) && (to == null || d.Date <= to) && (donorId == null || d.DonorId == donorId), ct))
            .OrderByDescending(d => d.Date).ThenByDescending(d => d.Number).ToList();

    public Task<Donation?> GetAsync(Guid id, CancellationToken ct = default) => store.GetDonationAsync(id, ct);

    /// <summary>What a donor has given and promised, for their page.</summary>
    public async Task<DonorGiving> GivingAsync(Guid donorId, CancellationToken ct = default)
    {
        var all = (await store.ListDonationsAsync(ct)).Where(d => d.Counts).ToList();
        var theirs = all.Where(d => d.DonorId == donorId).ToList();
        var year = CompanyTime.Today.Year;
        var pledged = (await store.ListPledgesAsync(ct)).Where(p => p.DonorId == donorId && p.Status == DocumentStatus.Posted)
            .Sum(p => p.Amount - p.CancelledAmount - Paid(p.Id, all));
        var grants = (await store.ListGrantsAsync(ct)).Where(g => g.FunderId == donorId && g.Status != GrantStatus.Voided).Sum(g => g.Amount);
        // Gifts from before the move count with the rest (C080).
        var given = theirs.Select(d => (d.Date, d.Amount)).Concat((await store.ListGiftHistoryAsync(donorId, ct)).Select(h => (h.Date, h.Amount))).ToList();
        var counted = all.Select(d => d.Id).ToHashSet();
        var softCredits = (await store.ListSoftCreditsAsync(null, donorId, ct)).Where(c => counted.Contains(c.DonationId)).Sum(c => c.Amount);
        return new DonorGiving(given.Where(d => d.Date.Year == year).Sum(d => d.Amount), given.Where(d => d.Date.Year == year - 1).Sum(d => d.Amount),
            given.Sum(d => d.Amount), given.Count, given.Count == 0 ? null : given.Max(d => d.Date), pledged, grants, softCredits);
    }

    /// <summary>A batch of gifts, all or none. A refusal names the donor it's about.</summary>
    public async Task<IReadOnlyList<Donation>> RecordBatchAsync(GiftBatchCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(command.Rows);
        ArgumentNullException.ThrowIfNull(command.Defaults);
        if (command.Rows.Count == 0)
            throw new DomainException("donation.batch_empty", "Enter at least one gift.");
        var total = command.Rows.Sum(r => r.Amount);
        if (command.ControlTotal is { } control && control != total)
            throw new DomainException("donation.batch_total", $"The gifts add up to {total.ToString("N2", CultureInfo.CurrentCulture)}, not {control.ToString("N2", CultureInfo.CurrentCulture)}.");

        var gifts = new List<Donation>();
        await using var transaction = await unitOfWork.BeginAsync(ct);
        foreach (var row in command.Rows)
        {
            try
            {
                gifts.Add(await RecordAsync(new RecordGiftCommand(row.DonorId, command.Date, row.Amount, command.Defaults.DebitAccountId, IncomeAccountId: command.Defaults.IncomeAccountId,
                    ClassId: row.ClassId ?? command.Defaults.ClassId, Reference: row.Reference, Memo: row.Memo, Method: command.Defaults.Method,
                    Campaign: command.Defaults.Campaign), ct));
            }
            catch (DomainException ex) when (ex is not ConcurrencyConflictException)
            {
                var donor = await sales.GetCustomerAsync(row.DonorId, ct);
                throw new DomainException(ex.Code, $"{donor?.DisplayName}: {ex.Message}");
            }
        }

        await transaction.CommitAsync(ct);
        return gifts;
    }

    public async Task<Donation> RecordAsync(RecordGiftCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        Donation.Check(command.Kind, command.Amount, command.Description, command.GoodsValue, command.GoodsDescription, command.PledgeId);

        // Until it's saved: two gifts recorded at the same moment mustn't draw the same number.
        await using var turn = await unitOfWork.BeginTurnAsync(ct);
        var donor = await DonorAsync(command.DonorId, ct);
        var chart = await accounts.GetChartAsync(ct);

        var debit = chart.Find(command.DebitAccountId) ?? throw new DomainException("donation.account_required",
            command.Kind == GiftKind.Cash ? "Choose the bank account it went into." : "Choose the account the gift was recorded to.");
        if (!debit.IsActive)
            throw new DomainException("donation.account_inactive", $"'{debit.Name}' is inactive.");
        if (command.Kind == GiftKind.Cash && debit.Type is not (AccountType.Bank or AccountType.OtherCurrentAsset))
            throw new DomainException("donation.deposit_bank", "Money gifts go into a bank account or Undeposited Funds.");
        if (command.Kind == GiftKind.InKind && (debit.Type is AccountType.Bank or AccountType.AccountsReceivable or AccountType.AccountsPayable or AccountType.CreditCard
                                                || debit.Type.ClassOf() is AccountClass.Liability or AccountClass.Equity or AccountClass.Income))
            throw new DomainException("donation.in_kind_account", "Record an in-kind gift to the asset or expense it became.");

        Pledge? pledge = null;
        Guid incomeId;
        var classId = command.ClassId == Guid.Empty ? null : command.ClassId;
        if (command.PledgeId is { } pledgeId)
        {
            pledge = await store.GetPledgeAsync(pledgeId, ct) ?? throw new EntityNotFoundException(PledgeEntity, pledgeId);
            if (pledge.Status != DocumentStatus.Posted)
                throw new DomainException("donation.pledge_voided", "That pledge is voided.");
            if (pledge.DonorId != donor.Id)
                throw new DomainException("donation.pledge_donor", "That pledge is from another donor.");
            var balance = pledge.Amount - pledge.CancelledAmount - await PaidAsync(pledge.Id, ct);
            if (command.Amount > balance)
                throw new DomainException("donation.pledge_overpaid", $"Only {balance.ToString("N2", CultureInfo.CurrentCulture)} is left on that pledge.");
            incomeId = pledge.IncomeAccountId;
            classId = pledge.ClassId;
        }
        else
            incomeId = (await IncomeAccountAsync(chart, command.IncomeAccountId, command.Kind == GiftKind.InKind ? InKindName : ContributionsName, ct)).Id;

        var id = Guid.CreateVersion7();
        var memo = $"Gift from {donor.DisplayName}";
        var debitClass = debit.Type.ClassOf() == AccountClass.Expense ? classId : null;
        JournalEntry entry;
        JournalEntry? cash = null;
        var exchangeId = await ExchangeAccountAsync(chart, command.ExchangeAccountId, command.GoodsValue, pledge is not null, ct);
        if (pledge is null)
        {
            entry = await engine.StageAsync(new PostJournalEntryCommand(command.Date,
                GiftLines(debit.Id, debitClass, incomeId, exchangeId, classId, command.Amount, command.GoodsValue, memo),
                command.Memo ?? memo, Donation.Source, id), ct);
        }
        else
        {
            entry = await engine.StageAsync(new PostJournalEntryCommand(command.Date,
                [JournalLineDraft.Dr(debit.Id, command.Amount, memo), JournalLineDraft.Cr(pledge.ReceivableAccountId, command.Amount, memo, classId)],
                command.Memo ?? memo, Donation.Source, id), ct);
            // Cash basis left the pledge out, so it recognizes the income as the money comes in. One carried over is in the
            // opening balances on both bases, so its money only comes off the receivable.
            if (pledge.JournalEntryId is not null)
                cash = await engine.StageAsync(new PostJournalEntryCommand(command.Date,
                    [JournalLineDraft.Dr(pledge.ReceivableAccountId, command.Amount, memo, classId), JournalLineDraft.Cr(incomeId, command.Amount, memo, classId)],
                    $"{memo} (pledge {pledge.Number}, cash basis)", Donation.Source, id, EntryBasis.CashOnly), ct);
        }

        // The highest number, not every gift: a batch or an import records hundreds in one scope.
        var number = await store.MaxDonationNumberAsync(ct) + 1;
        var donation = Donation.Create(id, number, donor.Id, command.Date, command.Kind, command.Amount, debit.Id, incomeId, pledge?.Id, classId,
            command.Reference, command.Memo, command.Description, command.GoodsValue, command.GoodsDescription, entry.Id, cash?.Id, clock.UtcNow);
        donation.SetMethod(command.Kind == GiftKind.Cash ? command.Method : null);
        donation.SetCampaign(command.Campaign);
        donation.SetExchangeAccount(exchangeId);
        store.Add(donation);
        store.Add(Audit(AuditAction.Posted, donation, null));
        await store.SaveChangesAsync(ct);
        await turn.CommitAsync(ct);
        return donation;
    }

    public const int MaxParts = 10;

    /// <summary>
    /// One check split between purposes (C315): the command's amount is the whole check; each part becomes a gift of its
    /// own to its purpose, and the first gift (the command's purpose) keeps what's left, with any value received. Same
    /// donor, date, check number, method and campaign, into the same account, in one transaction, so a deposit from
    /// Undeposited Funds takes them together. Money gifts only, not pledge payments.
    /// </summary>
    public async Task<IReadOnlyList<Donation>> RecordSplitAsync(RecordGiftCommand command, IReadOnlyList<GiftPart> parts, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(parts);
        if (parts.Count == 0)
            return [await RecordAsync(command, ct)];
        if (command.Kind != GiftKind.Cash || command.PledgeId is not null)
            throw new DomainException("donation.split_cash_only", "Only a money gift that doesn't pay a pledge can be split between purposes.");
        if (parts.Count > MaxParts)
            throw new DomainException("donation.split_too_many", $"A gift can be split into at most {MaxParts + 1} purposes.");
        if (parts.Any(p => p.Amount <= 0m || decimal.Round(p.Amount, 2) != p.Amount))
            throw new DomainException("donation.split_amount", "Each part is an amount above zero, in cents.");
        var rest = command.Amount - parts.Sum(p => p.Amount);
        if (rest <= 0m)
            throw new DomainException("donation.split_over", $"The parts come to {parts.Sum(p => p.Amount):N2}, which leaves nothing of the {command.Amount:N2} for the first purpose.");
        // The first gift's letter carries what the donor received; the others say nothing was, so they'd be fully deductible.
        if (command.GoodsValue > rest)
            throw new DomainException("donation.split_goods",
                $"The first purpose keeps {rest.ToString("N2", CultureInfo.CurrentCulture)}, less than the {command.GoodsValue.ToString("N2", CultureInfo.CurrentCulture)} the donor received. Give it at least that, so the letters say what may be deducted.");

        await using var transaction = await unitOfWork.BeginAsync(ct);
        var gifts = new List<Donation> { await RecordAsync(command with { Amount = rest }, ct) };
        foreach (var part in parts)
            gifts.Add(await RecordAsync(command with
            {
                Amount = part.Amount,
                IncomeAccountId = part.IncomeAccountId ?? command.IncomeAccountId,
                ClassId = part.ClassId,
                GoodsValue = 0m,
                GoodsDescription = null,
                ExchangeAccountId = null,
            }, ct));
        await transaction.CommitAsync(ct);
        return gifts;
    }

    /// <summary>Changes the campaign a gift is credited to (posts nothing; a voided gift too, for the record).</summary>
    public async Task<Donation> SetCampaignAsync(Guid id, string? campaign, CancellationToken ct = default)
    {
        var donation = await store.GetDonationAsync(id, ct) ?? throw new EntityNotFoundException(DonationEntity, id);
        var before = Snapshot(donation);
        donation.SetCampaign(campaign);
        store.Add(Audit(AuditAction.Updated, donation, before));
        await store.SaveChangesAsync(ct);
        return donation;
    }

    /// <summary>The campaigns gifts have been credited to, for the forms' suggestions; the most recently used first.</summary>
    public async Task<IReadOnlyList<string>> CampaignsAsync(CancellationToken ct = default) =>
        [.. (await store.ListCampaignUsesAsync(ct))
            .GroupBy(d => d.Campaign, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Max(d => d.Date)).ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => g.OrderByDescending(d => d.Date).First().Campaign)];

    /// <summary>
    /// Corrects a posted gift in place (same id and number): its entry is voided (the reversal dated the original date) and
    /// a new one posted, in one save. The kind stays; a payment on a pledge is voided and recorded again instead. While
    /// the gift is in a bank deposit, a processor's payout or matched to a bank feed line, its amount and account stay.
    /// Taking restricted money off a purpose needs it not to have been released.
    /// </summary>
    public async Task<Donation> ChangeAsync(Guid id, ChangeGiftCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (string.IsNullOrWhiteSpace(command.Reason))
            throw new DomainException("donation.change_reason_required", "Say why the gift is being changed.");
        var donation = await store.GetDonationAsync(id, ct) ?? throw new EntityNotFoundException(DonationEntity, id);
        if (donation.Status != DocumentStatus.Posted)
            throw new DomainException("donation.voided", "This gift is voided, so it can't be changed.");
        if (donation.PledgeId is not null)
            throw new DomainException("donation.change_pledge", "This gift pays a pledge. Void it and record it again to change it.");
        Donation.Check(donation.Kind, command.Amount, command.Description, command.GoodsValue, command.GoodsDescription, null);
        var donor = await DonorAsync(command.DonorId, ct, activeOnly: command.DonorId != donation.DonorId);
        var chart = await accounts.GetChartAsync(ct);
        var debit = chart.Find(command.DebitAccountId) ?? throw new DomainException("donation.account_required", "Choose the account the gift went to.");
        if (debit.Id != donation.DebitAccountId && !debit.IsActive)
            throw new DomainException("donation.account_inactive", $"'{debit.Name}' is inactive.");
        if (donation.Kind == GiftKind.Cash && debit.Type is not (AccountType.Bank or AccountType.OtherCurrentAsset))
            throw new DomainException("donation.deposit_bank", "Money gifts go into a bank account or Undeposited Funds.");
        if (donation.Kind == GiftKind.InKind && (debit.Type is AccountType.Bank or AccountType.AccountsReceivable or AccountType.AccountsPayable or AccountType.CreditCard
                                                 || debit.Type.ClassOf() is AccountClass.Liability or AccountClass.Equity or AccountClass.Income))
            throw new DomainException("donation.in_kind_account", "Record an in-kind gift to the asset or expense it became.");

        var moneyStays = command.Amount == donation.Amount && debit.Id == donation.DebitAccountId;
        if ((donation.DepositId is not null || donation.PayoutId is not null) && !moneyStays)
            throw new DomainException("donation.deposited_fixed",
                $"Gift {donation.Number} is in a {(donation.DepositId is not null ? "bank deposit" : "processor's payout")}, so its amount and account stay. Void that first to change them.");
        if (donation.DepositId is { } depositedIn && await sales.GetDepositAsync(depositedIn, ct) is { } deposit && command.Date > deposit.Date)
            throw new DomainException("donation.after_deposit", $"Gift {donation.Number} went into a bank deposit on {deposit.Date:yyyy-MM-dd}, so it can't be dated after that.");
        var feed = await Banking.BankFeedService.TiedToAsync(bank, donation.DebitAccountId, donation.JournalEntryId, null, ct);
        if (feed.Count > 0 && !moneyStays)
            throw new DomainException("donation.feed_matched", $"Gift {donation.Number} is matched to a line from the bank feed, so its amount and account stay. Undo the match first.");

        var classId = command.ClassId == Guid.Empty ? null : command.ClassId;
        var incomeId = command.IncomeAccountId is { } chosen && chosen == donation.IncomeAccountId
            ? chosen
            : (await IncomeAccountAsync(chart, command.IncomeAccountId, donation.Kind == GiftKind.InKind ? InKindName : ContributionsName, ct)).Id;
        // What leaves the old purpose: all of it when the purpose changes, else what the amount drops by.
        var samePurpose = incomeId == donation.IncomeAccountId && classId == donation.ClassId;
        var contributed = donation.Amount - donation.ExchangePart;
        var newExchange = command.ExchangeAccountId is { } x && x != Guid.Empty && command.GoodsValue > 0m ? Math.Min(command.GoodsValue, command.Amount) : 0m;
        var leaving = samePurpose ? Math.Max(0m, contributed - (command.Amount - newExchange)) : contributed;
        if (leaving > 0m)
            await nonprofit.EnsureNotReleasedAsync(donation.IncomeAccountId, donation.ClassId, leaving, donation.Date, ct);
        // A later date leaves the old purpose without the whole gift until then.
        if (command.Date > donation.Date)
            await nonprofit.EnsureHeldUntilAsync(donation.IncomeAccountId, donation.ClassId, contributed, donation.Date, command.Date, ct);
        var exchangeId = await ExchangeAccountAsync(chart, command.ExchangeAccountId, command.GoodsValue, false, ct, keep: donation.ExchangeAccountId);

        var before = Snapshot(donation);
        var oldEntry = donation.JournalEntryId;
        var (location, tags) = await engine.SegmentsOfAsync(oldEntry, ct);
        await engine.StageVoidAsync(oldEntry, $"Gift changed: {command.Reason.Trim()}", fromDocument: true, keepFeedLines: true, ct);
        var memo = $"Gift from {donor.DisplayName}";
        var debitClass = debit.Type.ClassOf() == AccountClass.Expense ? classId : null;
        var entry = await engine.StageAsync(new PostJournalEntryCommand(command.Date,
            GiftLines(debit.Id, debitClass, incomeId, exchangeId, classId, command.Amount, command.GoodsValue, memo),
            command.Memo ?? memo, Donation.Source, donation.Id, LocationId: location, TagIds: tags), ct);
        donation.SetExchangeAccount(exchangeId);
        donation.Change(donor.Id, command.Date, command.Amount, debit.Id, incomeId, classId, command.Reference, command.Memo,
            command.Description, command.GoodsValue, command.GoodsDescription, entry.Id);
        foreach (var item in feed)
            item.FollowEntry(oldEntry, entry.Id);
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, DonationEntity, donation.Id, before,
            DocumentChanges.WithReason(Snapshot(donation), command.Reason)));
        await FitSoftCreditsAsync(donation, ct);
        await store.SaveChangesAsync(ct);
        return donation;
    }

    /// <summary>
    /// After a correction: a soft credit is never the payer's own, nor more than the gift. One for the gift's new donor is
    /// taken off, and one above its new amount comes down to it.
    /// </summary>
    private async Task FitSoftCreditsAsync(Donation donation, CancellationToken ct)
    {
        foreach (var credit in await store.ListSoftCreditsAsync(donation.Id, null, ct))
        {
            var before = SoftCreditService.Snapshot(credit);
            if (credit.DonorId == donation.DonorId)
            {
                store.Remove(credit);
                store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Deleted, SoftCreditService.EntityType, credit.Id, before, null));
            }
            else if (credit.LimitTo(donation.Amount))
            {
                store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, SoftCreditService.EntityType, credit.Id, before, SoftCreditService.Snapshot(credit)));
            }
        }
    }

    public async Task<Donation> VoidAsync(Guid id, string reason, CancellationToken ct = default)
    {
        var donation = await store.GetDonationAsync(id, ct) ?? throw new EntityNotFoundException(DonationEntity, id);
        if (donation.Status == DocumentStatus.Voided)
            throw new DomainException("donation.already_voided", "This gift is already voided.");
        // A pledge payment took no income on the accrual basis: the pledge did, and it's owed again.
        if (donation.PledgeId is null)
            await nonprofit.EnsureNotReleasedAsync(donation.IncomeAccountId, donation.ClassId, donation.Amount - donation.ExchangePart, donation.Date, ct);
        var before = Snapshot(donation);
        await engine.StageVoidAsync(donation.JournalEntryId, reason, fromDocument: true, ct);
        if (donation.CashEntryId is { } cash)
            await engine.StageVoidAsync(cash, reason, fromDocument: true, ct);
        donation.Void();
        store.Add(Audit(AuditAction.Voided, donation, before));
        await store.SaveChangesAsync(ct);
        return donation;
    }

    /// <summary>
    /// A money gift that came back unpaid (a bounced check, C132): posts, on the day it came back, the gift's entry in reverse
    /// against the bank it went into (the deposit's, or its own bank account): Dr the contribution (and exchange) accounts,
    /// or for a pledge payment Dr the pledge receivable (owed again) and, on the cash basis, the income taken back; Cr the
    /// bank. The bank's fee, if any, goes Dr "Bank Service Charges" (or the account chosen) / Cr the bank. The gift and its
    /// deposit stand as they happened; the gift stops counting on statements, letters and pledge balances. Refused while
    /// the gift is still in Undeposited Funds (void it instead) or came in through a processor's payout.
    /// </summary>
    public async Task<Donation> ReturnAsync(Guid id, DateOnly date, decimal fee, Guid? feeAccountId, string reason, CancellationToken ct = default)
    {
        var donation = await store.GetDonationAsync(id, ct) ?? throw new EntityNotFoundException(DonationEntity, id);
        if (donation.Status != DocumentStatus.Posted)
            throw new DomainException("donation.voided", "This gift is voided.");
        if (donation.PayoutId is not null)
            throw new DomainException("donation.in_payout", "This gift came in through a processor's payout: record the processor's refund or dispute there.");
        var chart = await accounts.GetChartAsync(ct);
        Guid bankId;
        if (donation.DepositId is { } depositId)
        {
            var deposit = await sales.GetDepositAsync(depositId, ct) ?? throw new EntityNotFoundException("deposit", depositId);
            if (date < deposit.Date)
                throw new DomainException("donation.return_before_deposit", $"It went into the bank on {deposit.Date:yyyy-MM-dd}, so it can't have come back before that.");
            bankId = deposit.BankAccountId;
        }
        else if (chart.Find(donation.DebitAccountId) is { Type: AccountType.Bank })
            bankId = donation.DebitAccountId;
        else
            throw new DomainException("donation.not_in_bank", "This gift hasn't been deposited yet, so the bank hasn't taken it back. Void the gift instead.");

        // Checked here, so a refusal leaves the gift as it was.
        donation.MarkReturned(date, bankId, Guid.Empty, null, fee, reason);
        donation.UndoReturn();
        if (donation.PledgeId is null)
            await nonprofit.EnsureNotReleasedAsync(donation.IncomeAccountId, donation.ClassId, donation.Amount - donation.ExchangePart, date, ct);

        // What the gift was recorded with may be inactive since: the check still bounced.
        engine.Carry(new[] { donation.IncomeAccountId, donation.ExchangeAccountId, donation.ClassId }.OfType<Guid>());
        var donor = await DonorAsync(donation.DonorId, ct, activeOnly: false);
        var memo = $"Gift returned · {donor.DisplayName}{(donation.Reference is { } r ? $" · {r}" : "")}";
        List<JournalLineDraft> lines;
        JournalEntry? cash = null;
        if (donation.PledgeId is { } pledgeId)
        {
            var pledge = await store.GetPledgeAsync(pledgeId, ct) ?? throw new EntityNotFoundException(PledgeEntity, pledgeId);
            lines = [JournalLineDraft.Dr(pledge.ReceivableAccountId, donation.Amount, memo, donation.ClassId), JournalLineDraft.Cr(bankId, donation.Amount, memo)];
            if (donation.CashEntryId is not null)
                cash = await engine.StageAsync(new PostJournalEntryCommand(date,
                    [JournalLineDraft.Dr(donation.IncomeAccountId, donation.Amount, memo, donation.ClassId), JournalLineDraft.Cr(pledge.ReceivableAccountId, donation.Amount, memo, donation.ClassId)],
                    $"{memo} (pledge {pledge.Number}, cash basis)", Donation.ReturnSource, donation.Id, EntryBasis.CashOnly), ct);
        }
        else
        {
            lines = [.. GiftLines(bankId, null, donation.IncomeAccountId, donation.ExchangeAccountId, donation.ClassId, donation.Amount, donation.GoodsValue, memo)
                .Select(l => l with { Debit = l.Credit, Credit = l.Debit })];
        }

        if (fee > 0m)
        {
            var feeAccount = feeAccountId is { } chosen && chosen != Guid.Empty ? chosen : (await salesAccounts.GetOrCreateBankChargesAsync(ct)).Id;
            lines.Add(JournalLineDraft.Dr(feeAccount, fee, $"{memo}: bank fee"));
            lines.Add(JournalLineDraft.Cr(bankId, fee, $"{memo}: bank fee"));
        }

        var entry = await engine.StageAsync(new PostJournalEntryCommand(date, lines, memo, Donation.ReturnSource, donation.Id), ct);
        var before = Snapshot(donation);
        donation.MarkReturned(date, bankId, entry.Id, cash?.Id, fee, reason);
        store.Add(Audit(AuditAction.Updated, donation, before));
        await store.SaveChangesAsync(ct);
        return donation;
    }

    /// <summary>Takes back a return recorded by mistake (the check cleared after all): its entries are voided and the gift counts again.</summary>
    public async Task<Donation> UndoReturnAsync(Guid id, string reason, CancellationToken ct = default)
    {
        var donation = await store.GetDonationAsync(id, ct) ?? throw new EntityNotFoundException(DonationEntity, id);
        if (donation.ReturnEntryId is not { } entryId)
            throw new DomainException("donation.not_returned", "This gift hasn't come back from the bank.");
        if (donation.PledgeId is { } pledgeId)
        {
            var pledge = await store.GetPledgeAsync(pledgeId, ct) ?? throw new EntityNotFoundException(PledgeEntity, pledgeId);
            var left = pledge.Amount - pledge.CancelledAmount - await PaidAsync(pledge.Id, ct);
            if (pledge.Status != DocumentStatus.Posted || donation.Amount > left)
                throw new DomainException("donation.pledge_paid_since", $"Pledge {pledge.Number} has been paid or cancelled since, so this gift can't pay it again.");
        }

        await engine.StageVoidAsync(entryId, reason, fromDocument: true, ct);
        if (donation.ReturnCashEntryId is { } cash)
            await engine.StageVoidAsync(cash, reason, fromDocument: true, ct);
        var before = Snapshot(donation);
        donation.UndoReturn();
        store.Add(Audit(AuditAction.Updated, donation, before));
        await store.SaveChangesAsync(ct);
        return donation;
    }

    /// <summary>Marks gifts as thanked (letters printed or sent another way).</summary>
    public async Task<int> MarkAcknowledgedAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var marked = 0;
        foreach (var id in ids.Distinct())
        {
            var donation = await store.GetDonationAsync(id, ct) ?? throw new EntityNotFoundException(DonationEntity, id);
            if (donation.AcknowledgedAt is not null)
                continue;
            var before = Snapshot(donation);
            donation.MarkAcknowledged(clock.UtcNow);
            store.Add(Audit(AuditAction.Updated, donation, before));
            marked++;
        }

        if (marked > 0)
            await store.SaveChangesAsync(ct);
        return marked;
    }

    public async Task<IReadOnlyList<PledgeBalance>> ListPledgesAsync(Guid? donorId = null, CancellationToken ct = default)
    {
        var gifts = await store.ListDonationsAsync(ct);
        var names = await DonorNamesAsync(ct);
        return (await store.ListPledgesAsync(ct)).Where(p => donorId is null || p.DonorId == donorId)
            .OrderByDescending(p => p.Date).ThenByDescending(p => p.Number)
            .Select(p => new PledgeBalance(p, names.GetValueOrDefault(p.DonorId, "?"), Paid(p.Id, gifts))).ToList();
    }

    public async Task<PledgeBalance?> GetPledgeAsync(Guid id, CancellationToken ct = default) =>
        await store.GetPledgeAsync(id, ct) is { } p
            ? new PledgeBalance(p, (await DonorNamesAsync(ct)).GetValueOrDefault(p.DonorId, "?"), await PaidAsync(p.Id, ct))
            : null;

    /// <summary>Records a promise to give: Dr "Pledges Receivable" / Cr the contribution account, accrual basis only.</summary>
    public async Task<Pledge> PledgeAsync(PledgeCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        Pledge.Check(command.Date, command.Amount, command.DueDate);

        // As for a gift: the number is the next one until it's saved.
        await using var turn = await unitOfWork.BeginTurnAsync(ct);
        var donor = await DonorAsync(command.DonorId, ct);
        var chart = await accounts.GetChartAsync(ct);
        var income = await IncomeAccountAsync(chart, command.IncomeAccountId, ContributionsName, ct);
        var receivable = await PledgesReceivableAsync(ct);
        var classId = command.ClassId == Guid.Empty ? null : command.ClassId;

        var id = Guid.CreateVersion7();
        var memo = $"Pledge from {donor.DisplayName}";
        var entry = command.AlreadyOnBooks ? null : await engine.StageAsync(new PostJournalEntryCommand(command.Date,
            [JournalLineDraft.Dr(receivable.Id, command.Amount, memo, classId), JournalLineDraft.Cr(income.Id, command.Amount, memo, classId)],
            command.Memo ?? memo, Pledge.Source, id, EntryBasis.AccrualOnly), ct);
        var number = (await store.ListPledgesAsync(ct)).Select(p => p.Number).DefaultIfEmpty(0).Max() + 1;
        var pledge = Pledge.Create(id, number, donor.Id, command.Date, command.Amount, receivable.Id, income.Id, classId, command.DueDate, command.Memo, entry?.Id, clock.UtcNow);
        store.Add(pledge);
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Posted, PledgeEntity, pledge.Id, null, Snapshot(pledge)));
        await store.SaveChangesAsync(ct);
        await turn.CommitAsync(ct);
        return pledge;
    }

    public async Task<Pledge> VoidPledgeAsync(Guid id, string reason, CancellationToken ct = default)
    {
        var pledge = await store.GetPledgeAsync(id, ct) ?? throw new EntityNotFoundException(PledgeEntity, id);
        if (pledge.Status == DocumentStatus.Voided)
            throw new DomainException("pledge.already_voided", "This pledge is already voided.");
        if (await PaidAsync(pledge.Id, ct) > 0m)
            throw new DomainException("pledge.has_payments", "Gifts have been paid on this pledge. Void them first.");
        // One carried over posted nothing, so voiding it takes nothing back.
        if (pledge.JournalEntryId is not null)
            await nonprofit.EnsureNotReleasedAsync(pledge.IncomeAccountId, pledge.ClassId, pledge.Amount, pledge.Date, ct);
        var before = Snapshot(pledge);
        if (pledge.JournalEntryId is { } entryId)
            await engine.StageVoidAsync(entryId, reason, fromDocument: true, ct);
        pledge.Void();
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Voided, PledgeEntity, pledge.Id, before, Snapshot(pledge)));
        await store.SaveChangesAsync(ct);
        return pledge;
    }

    /// <summary>
    /// Replaces a pledge's installment schedule (posting nothing; empty clears it), audited <c>Updated</c> on the pledge.
    /// </summary>
    public async Task<Pledge> SetInstallmentsAsync(Guid id, IReadOnlyList<(DateOnly DueDate, decimal Amount)> installments, CancellationToken ct = default)
    {
        var pledge = await store.GetPledgeAsync(id, ct) ?? throw new EntityNotFoundException(PledgeEntity, id);
        var before = Schedule(pledge);
        pledge.SetInstallments(installments);
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, PledgeEntity, pledge.Id, before, Schedule(pledge)));
        await store.SaveChangesAsync(ct);
        return pledge;
    }

    private static string Schedule(Pledge p) => JsonSerializer.Serialize(new
    {
        Installments = p.Installments.Select(i => $"{i.DueDate:yyyy-MM-dd} {i.Amount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}").ToList(),
    });

    /// <summary>
    /// The donor won't pay the rest: reverses the unpaid part (Dr the contribution account / Cr the receivable, on its
    /// class, accrual basis only, or both for a pledge carried over in the opening balances). Payments can't be recorded
    /// after it, unless it's undone.
    /// </summary>
    public async Task<Pledge> CancelRestAsync(Guid id, DateOnly on, CancellationToken ct = default)
    {
        var pledge = await store.GetPledgeAsync(id, ct) ?? throw new EntityNotFoundException(PledgeEntity, id);
        var unpaid = pledge.Amount - await PaidAsync(pledge.Id, ct);
        pledge.Cancel(unpaid, on, Guid.Empty); // checks before anything is staged
        pledge.UndoCancel();
        await nonprofit.EnsureNotReleasedAsync(pledge.IncomeAccountId, pledge.ClassId, unpaid, on, ct);
        var before = Snapshot(pledge);
        var memo = $"Rest of pledge {pledge.Number} cancelled";
        var entry = await engine.StageAsync(new PostJournalEntryCommand(on,
            [JournalLineDraft.Dr(pledge.IncomeAccountId, unpaid, memo, pledge.ClassId), JournalLineDraft.Cr(pledge.ReceivableAccountId, unpaid, memo, pledge.ClassId)],
            memo, Pledge.CancelSource, pledge.Id, pledge.JournalEntryId is null ? EntryBasis.Both : EntryBasis.AccrualOnly), ct);
        pledge.Cancel(unpaid, on, entry.Id);
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, PledgeEntity, pledge.Id, before, Snapshot(pledge)));
        await store.SaveChangesAsync(ct);
        return pledge;
    }

    public async Task<Pledge> UndoCancelAsync(Guid id, string reason, CancellationToken ct = default)
    {
        var pledge = await store.GetPledgeAsync(id, ct) ?? throw new EntityNotFoundException(PledgeEntity, id);
        if (pledge.CancelEntryId is not { } entry)
            throw new DomainException("pledge.not_cancelled", "Nothing on this pledge is cancelled.");
        var before = Snapshot(pledge);
        await engine.StageVoidAsync(entry, reason, fromDocument: true, ct);
        pledge.UndoCancel();
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, PledgeEntity, pledge.Id, before, Snapshot(pledge)));
        await store.SaveChangesAsync(ct);
        return pledge;
    }

    /// <summary>Every donor who gave in the year (posted gifts), by name.</summary>
    public async Task<IReadOnlyList<Giver>> GiversAsync(int year, CancellationToken ct = default)
    {
        var (first, last) = (new DateOnly(year, 1, 1), new DateOnly(year, 12, 31));
        var gifts = await store.FindDonationsAsync(d => d.Status == DocumentStatus.Posted && d.ReturnedOn == null && d.Date >= first && d.Date <= last, ct);
        var history = (await store.ListGiftHistoryAsync(null, ct)).Where(h => h.Date >= first && h.Date <= last).ToList();
        var donors = (await sales.ListCustomersAsync(ct)).ToDictionary(c => c.Id);
        return gifts.Select(g => g.DonorId).Concat(history.Select(h => h.DonorId)).Distinct()
            .Select(id => new Giver(donors[id], gifts.Where(g => g.DonorId == id).OrderBy(d => d.Date).ThenBy(d => d.Number).ToList(),
                history.Where(h => h.DonorId == id).OrderBy(h => h.Date).ToList()))
            .OrderBy(g => g.Donor.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>
    /// The year's statements: a household's members who gave go together on one (C622), the rest one per donor, in name
    /// order. Soft credits aren't on any: a statement is the payer's record.
    /// </summary>
    public async Task<IReadOnlyList<StatementGroup>> StatementGroupsAsync(int year, CancellationToken ct = default)
    {
        var givers = await GiversAsync(year, ct);
        var households = await store.ListHouseholdsAsync(ct);
        var customers = (await sales.ListCustomersAsync(ct)).ToDictionary(c => c.Id);
        var groups = new List<StatementGroup>();
        foreach (var household in households)
        {
            var members = givers.Where(g => household.Has(g.Donor.Id)).ToList();
            if (members.Count > 0)
                groups.Add(new StatementGroup(household.Id, household.Name, customers.GetValueOrDefault(household.PrimaryDonorId) ?? members[0].Donor, members, household));
        }

        var grouped = groups.SelectMany(g => g.Givers).Select(g => g.Donor.Id).ToHashSet();
        groups.AddRange(givers.Where(g => !grouped.Contains(g.Donor.Id)).Select(g => new StatementGroup(g.Donor.Id, g.Donor.DisplayName, g.Donor, [g])));
        return [.. groups.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>A household's giving statement for a calendar year: its members' gifts on one letter (C622).</summary>
    public async Task<RenderedForm> HouseholdStatementAsync(Guid householdId, int year, CancellationToken ct = default)
    {
        var group = (await StatementGroupsAsync(year, ct)).FirstOrDefault(g => g.Id == householdId && g.Household is not null)
                    ?? (await store.GetHouseholdAsync(householdId, ct) is null
                        ? throw new EntityNotFoundException(HouseholdService.EntityType, householdId)
                        : throw new DomainException("donation.none_in_year", $"No gifts from this household in {year}."));
        var company = await companies.GetRequiredCompanyAsync(ct);
        using var region = CompanyRegion.Use(company);
        var letter = await StatementLetterAsync(company, group, year, ct);
        return new RenderedForm(FormService.FileName(company, $"Giving statement {year}", group.Name), renderer.Render([letter]), group.SendTo.Id,
            $"Giving statement {year}");
    }

    /// <summary>A statement group's letter: a donor's own, or a household's with each gift under its giver's name.</summary>
    private Task<DonorLetter> StatementLetterAsync(Domain.Companies.Company company, StatementGroup group, int year, CancellationToken ct)
    {
        if (group.Household is not { } household)
        {
            var giver = group.Givers[0];
            return LetterAsync(company, giver.Donor, $"Giving statement {year}", YearEnd(year), giver.Gifts, year, ct, giver.History);
        }

        var names = group.Givers.ToDictionary(g => g.Donor.Id, g => g.Donor.DisplayName);
        return LetterAsync(company, group.SendTo, $"Giving statement {year}", YearEnd(year), [.. group.Givers.SelectMany(g => g.Gifts)], year, ct,
            [.. group.Givers.SelectMany(g => g.History ?? [])], household.AddressedTo, names);
    }

    /// <summary>The thank-you letter for one gift.</summary>
    public async Task<RenderedForm> AcknowledgmentAsync(Guid id, CancellationToken ct = default)
    {
        var donation = await store.GetDonationAsync(id, ct) ?? throw new EntityNotFoundException(DonationEntity, id);
        if (donation.Status != DocumentStatus.Posted)
            throw new DomainException("donation.voided", "This gift is voided.");
        if (!donation.Counts)
            throw new DomainException("donation.returned", "This gift came back from the bank, so there's nothing to thank the donor for.");
        var company = await companies.GetRequiredCompanyAsync(ct);
        using var region = CompanyRegion.Use(company);
        var donor = await DonorAsync(donation.DonorId, ct, activeOnly: false);
        var letter = await LetterAsync(company, donor, "Thank you", donation.Date, [donation], year: null, ct);
        return new RenderedForm(FormService.FileName(company, "Gift acknowledgment", donation.Number.ToString(CultureInfo.InvariantCulture)),
            renderer.Render([letter]), donor.Id, $"Gift acknowledgment {donation.Number}");
    }

    /// <summary>
    /// A pledge statement for the donor, as of <paramref name="asOf"/>: what they promised, each payment so far, what's
    /// left, and what's due or overdue by the schedule.
    /// </summary>
    public async Task<RenderedForm> PledgeStatementAsync(Guid id, DateOnly asOf, CancellationToken ct = default)
    {
        var pledge = await store.GetPledgeAsync(id, ct) ?? throw new EntityNotFoundException(PledgeEntity, id);
        if (pledge.Status != DocumentStatus.Posted)
            throw new DomainException("pledge.voided", "This pledge is voided.");
        var company = await companies.GetRequiredCompanyAsync(ct);
        using var region = CompanyRegion.Use(company);
        var donor = await DonorAsync(pledge.DonorId, ct, activeOnly: false);
        var settings = await GetSettingsAsync(ct);
        var pledgeId = pledge.Id;
        var payments = (await store.FindDonationsAsync(d => d.PledgeId == pledgeId && d.Status == DocumentStatus.Posted && d.ReturnedOn == null && d.Date <= asOf, ct)).OrderBy(d => d.Date).ToList();
        var paid = payments.Sum(p => p.Amount);
        var standing = pledge.Amount - (pledge.CancelledOn <= asOf ? pledge.CancelledAmount : 0m);
        var left = standing - paid;
        var overdue = Math.Max(0m, Math.Min(pledge.DueBy(asOf), standing) - paid);
        var money = (decimal amount) => $"{company.HomeCurrency.Code} {amount.ToString("N2", CultureInfo.CurrentCulture)}";
        var paragraphs = new List<string> { $"Promised: {money(standing)}. Paid so far: {money(paid)}. Still to come: {money(left)}." };
        if (overdue > 0m)
            paragraphs.Add($"By the schedule, {money(overdue)} was due by {asOf.ToString("MMM d, yyyy", CultureInfo.CurrentCulture)}.");
        if (pledge.NextDueAfter(asOf) is { } next && left > 0m)
            paragraphs.Add($"The next payment is due {next.ToString("MMM d, yyyy", CultureInfo.CurrentCulture)}.");
        paragraphs.Add("Thank you for your commitment. Please get in touch if anything here doesn't match your records.");
        var letter = new DonorLetter(
            FormService.CompanyParty(company),
            FormService.CustomerParty(donor),
            $"Pledge statement {pledge.Number}",
            asOf,
            $"Your pledge of {pledge.Date.ToString("MMM d, yyyy", CultureInfo.CurrentCulture)}, as of {asOf.ToString("MMM d, yyyy", CultureInfo.CurrentCulture)}. Payments received:",
            [.. payments.Select(p => new DonorLetterGift(p.Date, p.Reference is { } r ? $"Payment ({r})" : "Payment", p.Amount))],
            paragraphs,
            settings.SignerName,
            settings.SignerTitle,
            company.HomeCurrency.Code,
            await designs.DefaultStyleAsync(ct));
        return new RenderedForm(FormService.FileName(company, "Pledge statement", pledge.Number.ToString(CultureInfo.InvariantCulture)),
            renderer.Render([letter]), donor.Id, $"Pledge statement {pledge.Number}");
    }

    /// <summary>Thank-you letters for several gifts in one PDF, to print together (voided and returned gifts are left out).</summary>
    public async Task<RenderedForm> AcknowledgmentsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var company = await companies.GetRequiredCompanyAsync(ct);
        using var region = CompanyRegion.Use(company);
        var letters = new List<DonorLetter>();
        foreach (var id in ids.Distinct())
        {
            if (await store.GetDonationAsync(id, ct) is not { Counts: true } donation)
                continue;
            var donor = await DonorAsync(donation.DonorId, ct, activeOnly: false);
            letters.Add(await LetterAsync(company, donor, "Thank you", donation.Date, [donation], year: null, ct));
        }

        if (letters.Count == 0)
            throw new DomainException("donation.none_chosen", "Tick at least one gift.");
        return new RenderedForm(FormService.FileName(company, "Gift acknowledgments", ""), renderer.Render(letters), Guid.Empty, "Gift acknowledgments");
    }

    /// <summary>A donor's giving statement for a calendar year.</summary>
    public async Task<RenderedForm> YearStatementAsync(Guid donorId, int year, CancellationToken ct = default)
    {
        var giver = (await GiversAsync(year, ct)).FirstOrDefault(g => g.Donor.Id == donorId)
                    ?? throw new DomainException("donation.none_in_year", $"No gifts from this donor in {year}.");
        var company = await companies.GetRequiredCompanyAsync(ct);
        using var region = CompanyRegion.Use(company);
        var letter = await LetterAsync(company, giver.Donor, $"Giving statement {year}", YearEnd(year), giver.Gifts, year, ct, giver.History);
        return new RenderedForm(FormService.FileName(company, $"Giving statement {year}", giver.Donor.DisplayName), renderer.Render([letter]), donorId,
            $"Giving statement {year}");
    }

    /// <summary>Every donor's giving statement for the year in one PDF, a letter per donor, to print.</summary>
    public async Task<RenderedForm> YearStatementsAsync(int year, CancellationToken ct = default)
    {
        var groups = await StatementGroupsAsync(year, ct);
        if (groups.Count == 0)
            throw new DomainException("donation.none_in_year", $"No gifts were recorded in {year}.");
        var company = await companies.GetRequiredCompanyAsync(ct);
        using var region = CompanyRegion.Use(company);
        var letters = new List<DonorLetter>();
        // A household's members share one letter (C622).
        foreach (var group in groups)
            letters.Add(await StatementLetterAsync(company, group, year, ct));
        return new RenderedForm(FormService.FileName(company, $"Giving statements {year}", ""), renderer.Render(letters), Guid.Empty, $"Giving statements {year}");
    }

    /// <summary>
    /// Who gets the year's statements by email, in name order: each donor who gave, a household's members once as the
    /// household (C622). The ids are donors' or households'; the email source tells them apart.
    /// </summary>
    public async Task<IReadOnlyList<Guid>> DonorsInYearAsync(int year, CancellationToken ct = default) =>
        [.. (await StatementGroupsAsync(year, ct)).Select(g => g.Id)];

    /// <summary>Marks a gift thanked once its acknowledgment is emailed (saved by the caller) and gives the audit record.</summary>
    internal async Task<AuditRecord> MarkAcknowledgedAsync(Guid id, CancellationToken ct)
    {
        var donation = await store.GetDonationAsync(id, ct) ?? throw new EntityNotFoundException(DonationEntity, id);
        var before = Snapshot(donation);
        donation.MarkAcknowledged(clock.UtcNow);
        return Audit(AuditAction.Emailed, donation, before);
    }

    /// <summary>The letter's wording: the gifts, what the donor got in return (or that they got nothing), and the tax-exempt statement.</summary>
    private async Task<DonorLetter> LetterAsync(
        Domain.Companies.Company company, Customer donor, string title, DateOnly date, IReadOnlyList<Donation> donations, int? year, CancellationToken ct,
        IReadOnlyList<GiftHistory>? history = null, string? addressedTo = null, IReadOnlyDictionary<Guid, string>? giverNames = null)
    {
        // A household's letter (C622) names whose gift each line is.
        string Whose(Guid donorId, string text) => giverNames is null ? text : $"{giverNames.GetValueOrDefault(donorId, "?")}: {text}";
        var settings = await GetSettingsAsync(ct);
        var names = await segments.NamesAsync(ct);
        var pledges = (await store.ListPledgesAsync(ct)).ToDictionary(p => p.Id, p => p.Number);
        var org = company.LegalName ?? company.Name;
        string Money(decimal amount) => $"{company.HomeCurrency.Code} {amount.ToString("N2", CultureInfo.CurrentCulture)}";

        string Describe(Donation d)
        {
            var text = d.Kind == GiftKind.InKind ? $"In-kind gift: {d.Description}" : d.PledgeId is { } p ? $"Payment on pledge {pledges.GetValueOrDefault(p)}" : "Gift";
            if (d.ClassId is { } c && names.GetValueOrDefault(c) is { } purpose)
                text += $" for {purpose[(purpose.LastIndexOf(':') + 1)..]}";
            if (d.Reference is { } reference)
                text += $" (ref. {reference})";
            return text;
        }

        // Gifts in the books and gifts from before the move (C080), as one list in date order.
        var gifts = donations.Select(d => (d.Date, d.Amount, d.Kind, d.GoodsValue, d.GoodsDescription, d.Deductible, Text: Whose(d.DonorId, Describe(d))))
            .Concat((history ?? []).Select(h => (h.Date, h.Amount, h.Kind, h.GoodsValue, h.GoodsDescription, h.Deductible,
                Text: Whose(h.DonorId, (h.Kind == GiftKind.InKind ? $"In-kind gift: {h.Description}" : h.Description ?? "Gift") + (h.Reference is { } r ? $" (ref. {r})" : "")))))
            .OrderBy(g => g.Date).ToList();
        var intro = settings.Intro ?? (year is { } y
            ? $"Thank you for your generous support of {org} in {y}. These are the gifts we received from you this year."
            : $"Thank you for your generous gift to {org}.");
        var paragraphs = new List<string>();
        var withGoods = gifts.Where(g => g.GoodsValue > 0m).ToList();
        foreach (var g in withGoods)
        {
            // An in-kind gift isn't valued here: only what the donor received is.
            paragraphs.Add(g.Kind == GiftKind.InKind
                ? $"In return for your gift on {g.Date.ToString("d", CultureInfo.CurrentCulture)}, you received {g.GoodsDescription}, with an estimated fair market value of {Money(g.GoodsValue)}."
                : $"In return for your gift of {Money(g.Amount)} on {g.Date.ToString("d", CultureInfo.CurrentCulture)}, you received {g.GoodsDescription}, " +
                  $"with an estimated fair market value of {Money(g.GoodsValue)}. The part of that gift you may deduct is limited to {Money(g.Deductible)}.");
        }

        if (withGoods.Count == 0)
            paragraphs.Add(gifts.Count == 1 ? "No goods or services were provided in exchange for this contribution." : "No goods or services were provided in exchange for these contributions.");
        else if (withGoods.Count < gifts.Count)
            paragraphs.Add("No goods or services were provided in exchange for your other contributions.");
        if (gifts.Any(g => g.Kind == GiftKind.InKind))
            paragraphs.Add("In-kind gifts are described, not valued: their value for tax purposes is for you to determine.");
        paragraphs.Add(settings.Ein is { } ein
            ? $"{org} is a tax-exempt organization under section 501(c)(3) of the Internal Revenue Code (EIN {ein}). Please keep this letter for your tax records."
            : "Please keep this letter for your tax records.");

        var party = FormService.CustomerParty(donor);
        return new DonorLetter(
            FormService.CompanyParty(company),
            addressedTo is null ? party : party with { Name = addressedTo },
            title,
            date,
            intro,
            gifts.Select(g => new DonorLetterGift(g.Date, g.Text, g.Kind == GiftKind.InKind ? 0m : g.Amount)).ToList(),
            paragraphs,
            settings.SignerName,
            settings.SignerTitle,
            company.HomeCurrency.Code,
            await designs.DefaultStyleAsync(ct));
    }

    private static DateOnly YearEnd(int year) => new(year, 12, 31);

    /// <summary>What's been paid on the pledge: its posted gifts, read on their own.</summary>
    private async Task<decimal> PaidAsync(Guid pledgeId, CancellationToken ct) =>
        Paid(pledgeId, await store.FindDonationsAsync(d => d.PledgeId == pledgeId, ct));

    internal static decimal Paid(Guid pledgeId, IEnumerable<Donation> gifts) =>
        gifts.Where(d => d.PledgeId == pledgeId && d.Counts).Sum(d => d.Amount);

    private async Task<Customer> DonorAsync(Guid id, CancellationToken ct, bool activeOnly = true)
    {
        var donor = await sales.GetCustomerAsync(id, ct) ?? throw new DomainException("donation.donor_required", "Choose the donor.");
        if (activeOnly && !donor.IsActive)
            throw new DomainException("donation.donor_inactive", $"{donor.DisplayName} is inactive.");
        return donor;
    }

    private async Task<Dictionary<Guid, string>> DonorNamesAsync(CancellationToken ct) =>
        (await sales.ListCustomersAsync(ct)).ToDictionary(c => c.Id, c => c.DisplayName);

    /// <summary>A gift's lines: the debit for all of it; the exchange part (goods value, up to the gift) to the exchange account when there is one, the rest to the contribution account.</summary>
    private static List<JournalLineDraft> GiftLines(Guid debitId, Guid? debitClass, Guid incomeId, Guid? exchangeId, Guid? classId, decimal amount, decimal goodsValue, string memo)
    {
        var exchange = exchangeId is null ? 0m : Math.Min(goodsValue, amount);
        var lines = new List<JournalLineDraft> { JournalLineDraft.Dr(debitId, amount, memo, debitClass) };
        if (amount - exchange > 0m)
            lines.Add(JournalLineDraft.Cr(incomeId, amount - exchange, memo, classId));
        if (exchange > 0m)
            lines.Add(JournalLineDraft.Cr(exchangeId!.Value, exchange, $"{memo}: value received", classId));
        return lines;
    }

    /// <summary>The account for a gift's exchange part: an active income account that isn't donor-restricted, only when goods were received.</summary>
    /// <param name="keep">The gift's own account, which it keeps though it's inactive now.</param>
    private static Task<Guid?> ExchangeAccountAsync(ChartOfAccounts chart, Guid? id, decimal goodsValue, bool pledgePayment, CancellationToken ct, Guid? keep = null)
    {
        _ = ct;
        if (id is not { } chosen || chosen == Guid.Empty || goodsValue <= 0m)
            return Task.FromResult<Guid?>(null);
        if (pledgePayment)
            throw new DomainException("donation.exchange_pledge", "A pledge payment goes to the pledge; record what the donor received on a separate gift.");
        var account = chart.Find(chosen) ?? throw new EntityNotFoundException("account", chosen);
        if (account.Type is not (AccountType.Income or AccountType.OtherIncome) || account.DonorRestricted)
            throw new DomainException("donation.exchange_account", $"'{account.Name}' can't take the value received: choose an income account without donor restrictions, such as special event revenue.");
        if (!account.IsActive && account.Id != keep)
            throw new DomainException("donation.account_inactive", $"'{account.Name}' is inactive.");
        return Task.FromResult<Guid?>(account.Id);
    }

    private async Task<Account> IncomeAccountAsync(ChartOfAccounts chart, Guid? id, string defaultName, CancellationToken ct)
    {
        if (id is { } chosen && chosen != Guid.Empty)
        {
            var account = chart.Find(chosen) ?? throw new EntityNotFoundException("account", chosen);
            if (account.Type is not (AccountType.Income or AccountType.OtherIncome))
                throw new DomainException("donation.income_type", $"'{account.Name}' isn't an income account.");
            if (!account.IsActive)
                throw new DomainException("donation.account_inactive", $"'{account.Name}' is inactive.");
            return account;
        }

        return chart.Ordered(includeInactive: false).Select(x => x.Account)
                   .FirstOrDefault(a => a.Type == AccountType.Income && string.Equals(a.Name, defaultName, StringComparison.OrdinalIgnoreCase))
               ?? await accounts.CreateAsync(new CreateAccountCommand(defaultName, AccountType.Income), ct);
    }

    private async Task<Account> PledgesReceivableAsync(CancellationToken ct) =>
        (await accounts.GetChartAsync(ct)).Ordered(includeInactive: false).Select(x => x.Account)
            .FirstOrDefault(a => a.Type == AccountType.OtherCurrentAsset && string.Equals(a.Name, PledgesReceivableName, StringComparison.OrdinalIgnoreCase))
        ?? await accounts.CreateAsync(new CreateAccountCommand(PledgesReceivableName, AccountType.OtherCurrentAsset, Description: "Promised gifts not yet received."), ct);

    private AuditRecord Audit(AuditAction action, Donation d, string? before) =>
        AuditRecord.Create(clock.UtcNow, user.Actor, action, DonationEntity, d.Id, before, Snapshot(d));

    private static string Snapshot(Donation d) => JsonSerializer.Serialize(new
    {
        d.Number,
        d.DonorId,
        d.Date,
        Kind = d.Kind.ToString(),
        d.Amount,
        d.DebitAccountId,
        d.IncomeAccountId,
        d.PledgeId,
        d.ClassId,
        d.Reference,
        d.Memo,
        d.Description,
        d.GoodsValue,
        d.GoodsDescription,
        d.ExchangeAccountId,
        Method = d.Method?.ToString(),
        d.Campaign,
        Status = d.Status.ToString(),
        d.AcknowledgedAt,
        d.ReturnedOn,
        d.ReturnFee,
        d.ReturnReason,
    });

    private static string Snapshot(Pledge p) => JsonSerializer.Serialize(new
    {
        p.Number,
        p.DonorId,
        p.Date,
        p.Amount,
        p.IncomeAccountId,
        p.ClassId,
        p.DueDate,
        p.Memo,
        Status = p.Status.ToString(),
        p.CancelledAmount,
        p.CancelledOn,
    });

    private static string Snapshot(GiftSettings s) => JsonSerializer.Serialize(new { s.Ein, s.SignerName, s.SignerTitle, s.Intro, s.OnlineGiving });
}
