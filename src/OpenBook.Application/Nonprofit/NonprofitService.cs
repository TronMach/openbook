using System.Linq.Expressions;
using System.Text.Json;
using OpenBook.Application.Accounts;
using OpenBook.Application.Companies;
using OpenBook.Application.Ledger;
using OpenBook.Application.Reporting;
using OpenBook.Application.Segments;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Ledger;
using OpenBook.Domain.Nonprofit;
using OpenBook.Domain.Segments;

namespace OpenBook.Application.Nonprofit;

public interface INonprofitStore
{
    Task<IReadOnlyList<RestrictionRelease>> ListReleasesAsync(CancellationToken ct);
    Task<RestrictionRelease?> GetReleaseAsync(Guid id, CancellationToken ct);

    Task<IReadOnlyList<Donation>> ListDonationsAsync(CancellationToken ct);

    /// <summary>
    /// The gifts matching the test, tracked, as <see cref="ListDonationsAsync"/> would give them filtered: the database
    /// is asked for those rows only, and gifts the scope has added or changed are tested as they stand.
    /// </summary>
    Task<IReadOnlyList<Donation>> FindDonationsAsync(Expression<Func<Donation, bool>> test, CancellationToken ct);

    /// <summary>The highest gift number, counting gifts added in this scope; 0 with none.</summary>
    Task<int> MaxDonationNumberAsync(CancellationToken ct);

    /// <summary>Each gift's campaign (where it has one) and date: two columns, for the forms' suggestions.</summary>
    Task<IReadOnlyList<(string Campaign, DateOnly Date)>> ListCampaignUsesAsync(CancellationToken ct);

    Task<IReadOnlyList<AllocationRule>> ListAllocationRulesAsync(CancellationToken ct);
    Task<AllocationRule?> GetAllocationRuleAsync(Guid id, CancellationToken ct);
    Task<IReadOnlyList<AllocationRun>> ListAllocationRunsAsync(CancellationToken ct);
    Task<AllocationRun?> GetAllocationRunAsync(Guid id, CancellationToken ct);
    void Add(AllocationRule rule);
    void Add(AllocationRun run);

    /// <summary>Gifts, pledges and grants a search finds, newest first.</summary>
    Task<(IReadOnlyList<Donation> Gifts, IReadOnlyList<Pledge> Pledges, IReadOnlyList<Grant> Grants)> SearchAsync(DocumentSearch search, CancellationToken ct);

    Task<int> CountUnthankedDonationsAsync(CancellationToken ct);
    Task<Donation?> GetDonationAsync(Guid id, CancellationToken ct);
    Task<IReadOnlyList<Pledge>> ListPledgesAsync(CancellationToken ct);
    Task<Pledge?> GetPledgeAsync(Guid id, CancellationToken ct);
    Task<GiftSettings?> GetSettingsAsync(CancellationToken ct);
    Task<IReadOnlyList<Grant>> ListGrantsAsync(CancellationToken ct);
    Task<IReadOnlyList<RecurringGift>> ListRecurringGiftsAsync(CancellationToken ct);
    Task<RecurringGift?> GetRecurringGiftAsync(Guid id, CancellationToken ct);
    Task<Grant?> GetGrantAsync(Guid id, CancellationToken ct);

    void Add(RestrictionRelease release);
    void Add(Donation donation);
    void Add(Pledge pledge);

    /// <summary>Gifts started on the public giving page (C091), by the processor's session.</summary>
    Task<DonationCheckout?> FindDonationCheckoutAsync(string sessionId, CancellationToken ct);
    Task<DonationCheckout?> GetDonationCheckoutAsync(Guid id, CancellationToken ct);

    /// <summary>Those neither recorded nor closed, untracked, newest first.</summary>
    Task<IReadOnlyList<DonationCheckout>> ListOpenDonationCheckoutsAsync(CancellationToken ct);
    void Add(DonationCheckout checkout);

    /// <summary>Gifts from before the move (C080), one donor's or all.</summary>
    Task<IReadOnlyList<GiftHistory>> ListGiftHistoryAsync(Guid? donorId, CancellationToken ct);
    Task<GiftHistory?> GetGiftHistoryAsync(Guid id, CancellationToken ct);
    void Add(GiftHistory gift);
    void Remove(GiftHistory gift);

    /// <summary>Households and soft credits (C622).</summary>
    Task<IReadOnlyList<Household>> ListHouseholdsAsync(CancellationToken ct);
    Task<Household?> GetHouseholdAsync(Guid id, CancellationToken ct);
    void Add(Household household);
    void Remove(Household household);
    Task<IReadOnlyList<SoftCredit>> ListSoftCreditsAsync(Guid? donationId, Guid? donorId, CancellationToken ct);
    Task<SoftCredit?> GetSoftCreditAsync(Guid id, CancellationToken ct);
    void Add(SoftCredit credit);
    void Remove(SoftCredit credit);
    void Add(GiftSettings settings);
    void Add(Grant grant);
    void Add(RecurringGift recurringGift);
    void Add(AuditRecord record);

    Task SaveChangesAsync(CancellationToken ct);
}

/// <summary>
/// Restricted money for one purpose (a class; null = no class, such as a time restriction) as of a date.
/// <paramref name="Spent"/> is what the purpose's expenses came to since its first restricted gift, and
/// <paramref name="Suggested"/> the part of that not yet released, up to the balance.
/// </summary>
public sealed record RestrictedPurpose(Guid? ClassId, string Name, decimal Received, decimal Released, decimal Balance, decimal Spent, decimal Suggested);

/// <param name="ClassId">The purpose; null or <see cref="Guid.Empty"/> for one without a class.</param>
public sealed record ReleaseCommand(DateOnly Date, Guid? ClassId, decimal Amount, string? Memo = null);

/// <summary>
/// Donor restrictions: what's held for each purpose and releasing it once spent (or once its time comes). The
/// restriction lives on the accounts (<see cref="Account.DonorRestricted"/>) and the purpose on the class, so
/// gifts, grants and opening balances need nothing new to record it.
/// </summary>
public sealed class NonprofitService(
    INonprofitStore store, ILedgerStore ledgerStore, AccountService accounts, SegmentService segments, ReportLedger ledger, PostingEngine engine,
    IClock clock, ICurrentUser user)
{
    public const string EntityType = "restriction_release";
    public const string ReleasedParentName = "Net Assets Released from Restrictions";
    public const string ReleasedFromName = "Released From Restricted";
    public const string ReleasedToName = "Released To Unrestricted";

    public async Task<IReadOnlyList<RestrictionRelease>> ListReleasesAsync(CancellationToken ct = default) =>
        (await store.ListReleasesAsync(ct)).OrderByDescending(r => r.Date).ThenByDescending(r => r.CreatedAt).ToList();

    public Task<RestrictionRelease?> GetReleaseAsync(Guid id, CancellationToken ct = default) => store.GetReleaseAsync(id, ct);

    /// <summary>Every purpose with restricted activity through the date (accrual: restrictions follow the gifts as recorded).</summary>
    public async Task<IReadOnlyList<RestrictedPurpose>> PurposesAsync(DateOnly asOf, CancellationToken ct = default)
    {
        var chart = await accounts.GetChartAsync(ct);
        var releasedFrom = FindReleaseAccount(chart, restricted: true)?.Id;
        // Nothing restricted, nothing held: most companies, so the ledger isn't read for them.
        if (releasedFrom is null && !chart.All.Any(a => a.DonorRestricted))
            return [];
        var names = await segments.NamesAsync(ct);
        var lines = await ledger.LinesAsync(ReportBasis.Accrual, null, asOf, ct);

        // A gift voided since never was one: it doesn't start the count of spending against the purpose.
        var undone = (await ledgerStore.ListEntryHeadersAsync(ct))
            .Where(e => e.Status == JournalEntryStatus.Voided || e.Kind == JournalEntryKind.Reversal).Select(e => e.Id).ToHashSet();
        var held = new List<(Guid? ClassId, decimal Received, decimal Released, DateOnly? FirstGift)>();
        foreach (var group in lines.GroupBy(l => l.ClassId))
        {
            decimal received = 0m, released = 0m;
            DateOnly? firstGift = null;
            foreach (var line in group)
            {
                var account = chart.Get(line.AccountId);
                if (line.AccountId == releasedFrom)
                    released += line.Amount;
                else if (account.DonorRestricted)
                {
                    received -= line.Amount;
                    if (line.Amount < 0m && !undone.Contains(line.JournalEntryId) && (firstGift is null || line.Date < firstGift))
                        firstGift = line.Date;
                }
            }

            if (received != 0m || released != 0m)
                held.Add((group.Key, received, released, firstGift));
        }

        // Spending on a class counts for the nearest class up its tree that holds restricted money, so nothing counts twice.
        var parents = (await segments.ListAsync(SegmentKind.Class, includeInactive: true, ct)).ToDictionary(c => c.Segment.Id, c => c.Segment.ParentId);
        var since = held.Where(h => h.FirstGift is not null).ToDictionary(h => h.ClassId ?? Guid.Empty, h => h.FirstGift!.Value);
        Guid? PurposeOf(Guid? classId)
        {
            for (var at = classId; at is { } id; at = parents.GetValueOrDefault(id))
            {
                if (since.ContainsKey(id))
                    return id;
            }

            return null;
        }

        var spentOn = lines
            .Where(l => chart.Get(l.AccountId).Type.ClassOf() == AccountClass.Expense)
            .Select(l => (Line: l, Purpose: l.ClassId is null ? (since.ContainsKey(Guid.Empty) ? Guid.Empty : (Guid?)null) : PurposeOf(l.ClassId)))
            .Where(x => x.Purpose is { } p && x.Line.Date >= since[p])
            .GroupBy(x => x.Purpose!.Value)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Line.Amount));

        var purposes = new List<RestrictedPurpose>();
        foreach (var (classId, received, released, _) in held)
        {
            var spent = spentOn.GetValueOrDefault(classId ?? Guid.Empty);
            var balance = received - released;
            var suggested = classId is null ? 0m : Math.Max(0m, Math.Min(balance, spent - released));
            var name = classId is { } id ? names.GetValueOrDefault(id) ?? "?" : SegmentRules.NotSpecified;
            purposes.Add(new RestrictedPurpose(classId, name, received, released, balance, spent, suggested));
        }

        return purposes.OrderBy(p => p.ClassId is null).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>
    /// Refuses taking back restricted income (a gift, a pledge, a grant) that's been released: the purpose would fall below
    /// zero, so the release goes first. Counted on every day from <paramref name="date"/> to today: a later gift may cover it
    /// now and still leave the purpose short in between.
    /// </summary>
    public async Task EnsureNotReleasedAsync(Guid incomeAccountId, Guid? classId, decimal amount, DateOnly date, CancellationToken ct = default)
    {
        if (amount <= 0m || !(await accounts.GetChartAsync(ct)).Get(incomeAccountId).DonorRestricted)
            return;
        var today = CompanyTime.TodayAt(clock.UtcNow, CompanyTime.Zone);
        var (held, day) = await LowestHeldAsync(classId, date, today, ct);
        if (held < amount)
            throw new DomainException("gift.released",
                $"Only {held:N2} of this purpose is still restricted{(day < today ? $" on {day:yyyy-MM-dd}" : "")}; the rest has been released. Void that release first.");
    }

    /// <summary>
    /// Refuses moving restricted income (a gift) to a later date when the purpose would fall below zero in between: from
    /// <paramref name="from"/> until the day before <paramref name="until"/> the purpose goes without
    /// <paramref name="amount"/>, so it must hold at least that on each of those days (checked on the first and on every
    /// day something posts to the purpose, the only days its balance can drop).
    /// </summary>
    public async Task EnsureHeldUntilAsync(Guid incomeAccountId, Guid? classId, decimal amount, DateOnly from, DateOnly until, CancellationToken ct = default)
    {
        if (amount <= 0m || until <= from || !(await accounts.GetChartAsync(ct)).Get(incomeAccountId).DonorRestricted)
            return;
        var (held, day) = await LowestHeldAsync(classId, from, until.AddDays(-1), ct);
        if (held < amount)
            throw new DomainException("gift.released",
                $"Only {held:N2} of this purpose is still restricted on {day:yyyy-MM-dd}; the rest has been released. Keep the gift's date, or void that release first.");
    }

    /// <summary>
    /// The least this purpose holds on any day from <paramref name="from"/> to <paramref name="to"/> (on <paramref name="from"/>
    /// alone when that's later), and the first day it's that low: the balance <see cref="PurposesAsync"/> gives, day by day.
    /// </summary>
    private async Task<(decimal Held, DateOnly Day)> LowestHeldAsync(Guid? classId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var chart = await accounts.GetChartAsync(ct);
        var releasedFrom = FindReleaseAccount(chart, restricted: true)?.Id;
        var held = 0m;
        (decimal Held, DateOnly Day)? lowest = null;
        foreach (var day in (await ledger.LinesAsync(ReportBasis.Accrual, null, to < from ? from : to, ct))
            .Where(l => l.ClassId == classId && (l.AccountId == releasedFrom || chart.Get(l.AccountId).DonorRestricted))
            .GroupBy(l => l.Date).OrderBy(g => g.Key))
        {
            // Nothing on the first day itself: what was held when it began.
            if (day.Key > from && lowest is null)
                lowest = (held, from);
            held -= day.Sum(l => l.Amount);
            if (day.Key >= from && (lowest is null || held < lowest.Value.Held))
                lowest = (held, day.Key);
        }

        return lowest ?? (held, from);
    }

    /// <summary>
    /// Releases restricted money for a purpose: Dr "Released From Restricted", Cr "Released To Unrestricted", both on
    /// the class. Refused beyond the least the purpose holds on any day from the date to today.
    /// </summary>
    public async Task<RestrictionRelease> ReleaseAsync(ReleaseCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var classId = command.ClassId == Guid.Empty ? null : command.ClassId;
        // In a turn: two releases at once would each find the same money held.
        await using var turn = await engine.TurnAsync(ct);
        // Later releases count too: a backdated one mustn't take what's been released since, even where a gift after them
        // makes up for it today.
        var (held, day) = await LowestHeldAsync(classId, command.Date, CompanyTime.TodayAt(clock.UtcNow, CompanyTime.Zone), ct);
        if (command.Amount > held)
        {
            var on = day == command.Date ? "on that date" : $"on {day:yyyy-MM-dd}, after what was released since";
            throw new DomainException("release.more_than_restricted",
                held <= 0m ? $"Nothing is held with donor restrictions for this purpose {on}."
                : $"Only {held:N2} is held with donor restrictions for this purpose {on}.");
        }

        var (from, to) = await ReleaseAccountsAsync(ct);
        var id = Guid.CreateVersion7();
        if (command.Memo?.Trim().Length > RestrictionRelease.MaxMemoLength)
            throw new DomainException("release.memo_too_long", $"Memo can be at most {RestrictionRelease.MaxMemoLength} characters.");
        var memo = string.IsNullOrWhiteSpace(command.Memo) ? "Released from donor restrictions" : command.Memo.Trim();
        var entry = await engine.StageAsync(new PostJournalEntryCommand(command.Date,
            [JournalLineDraft.Dr(from.Id, command.Amount, memo, classId), JournalLineDraft.Cr(to.Id, command.Amount, memo, classId)],
            memo, RestrictionRelease.Source, id), ct);
        var release = RestrictionRelease.Create(id, command.Date, classId, command.Amount, command.Memo, entry.Id, clock.UtcNow);
        store.Add(release);
        store.Add(Audit(AuditAction.Posted, release, null));
        await store.SaveChangesAsync(ct);
        await turn.CommitAsync(ct);
        return release;
    }

    public async Task<RestrictionRelease> VoidAsync(Guid id, string reason, CancellationToken ct = default)
    {
        var release = await store.GetReleaseAsync(id, ct) ?? throw new EntityNotFoundException(EntityType, id);
        if (release.Status == DocumentStatus.Voided)
            throw new DomainException("release.already_voided", "This release is already voided.");
        var before = Snapshot(release);
        await engine.StageVoidAsync(release.JournalEntryId, reason, fromDocument: true, ct);
        release.Void();
        store.Add(Audit(AuditAction.Voided, release, before));
        await store.SaveChangesAsync(ct);
        return release;
    }

    /// <summary>
    /// The usual functional classes: "Programs" (program services; add each program under it), "Management and
    /// General" and "Fundraising", created where missing (an existing class of the same name gets the area if it has
    /// none), and class tracking turned on. Returns how many were created or changed.
    /// </summary>
    public async Task<int> SetUpFunctionalClassesAsync(CancellationToken ct = default)
    {
        var changed = 0;
        var existing = await segments.ListAsync(SegmentKind.Class, includeInactive: true, ct);
        foreach (var (name, area) in new[] { ("Programs", FunctionalArea.Program), ("Management and General", FunctionalArea.ManagementAndGeneral), ("Fundraising", FunctionalArea.Fundraising) })
        {
            var segment = existing.Select(c => c.Segment).FirstOrDefault(s => s.ParentId is null && string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
            if (segment is null)
            {
                segment = await segments.CreateAsync(SegmentKind.Class, name, null, ct);
                changed++;
            }
            else if (segment.FunctionalArea is not null)
                continue;
            else
                changed++;
            await segments.SetFunctionalAreaAsync(segment.Id, area, ct);
        }

        var tracking = await segments.GetTrackingAsync(ct);
        if (!tracking.Classes)
            await segments.SetTrackingAsync(tracking with { Classes = true }, ct);
        return changed;
    }

    /// <summary>The release pair under "Net Assets Released from Restrictions" (income), created on first use.</summary>
    public async Task<(Account From, Account To)> ReleaseAccountsAsync(CancellationToken ct = default)
    {
        var chart = await accounts.GetChartAsync(ct);
        if (FindReleaseAccount(chart, restricted: true) is { } from && FindReleaseAccount(chart, restricted: false) is { } to)
            return (from, to);

        var parent = chart.Ordered(includeInactive: false).Select(x => x.Account)
                         .FirstOrDefault(a => a.ParentId is null && a.Type == AccountType.Income && string.Equals(a.Name, ReleasedParentName, StringComparison.OrdinalIgnoreCase))
                     ?? await accounts.CreateAsync(new CreateAccountCommand(ReleasedParentName, AccountType.Income,
                         Description: "Moves restricted amounts to unrestricted once the purpose is met"), ct);
        from = FindReleaseAccount(chart, restricted: true)
               ?? await accounts.CreateAsync(new CreateAccountCommand(ReleasedFromName, AccountType.Income, ParentId: parent.Id, DonorRestricted: true), ct);
        to = FindReleaseAccount(chart, restricted: false)
             ?? await accounts.CreateAsync(new CreateAccountCommand(ReleasedToName, AccountType.Income, ParentId: parent.Id), ct);
        return (from, to);
    }

    /// <summary>An active child of "Net Assets Released from Restrictions" with the given restriction.</summary>
    public static Account? FindReleaseAccount(ChartOfAccounts chart, bool restricted) =>
        chart.Ordered(includeInactive: false).Select(x => x.Account)
            .FirstOrDefault(a => a.ParentId is { } p && a.DonorRestricted == restricted && a.Type == AccountType.Income
                                 && string.Equals(chart.Get(p).Name, ReleasedParentName, StringComparison.OrdinalIgnoreCase));

    private AuditRecord Audit(AuditAction action, RestrictionRelease r, string? before) =>
        AuditRecord.Create(clock.UtcNow, user.Actor, action, EntityType, r.Id, before, Snapshot(r));

    private static string Snapshot(RestrictionRelease r) => JsonSerializer.Serialize(new
    {
        r.Date,
        r.ClassId,
        r.Amount,
        r.Memo,
        Status = r.Status.ToString(),
    });
}
