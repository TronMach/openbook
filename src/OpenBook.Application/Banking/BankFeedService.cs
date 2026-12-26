using System.Text.Json;
using OpenBook.Application.Accounts;
using OpenBook.Application.Import;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Banking;
using OpenBook.Domain.Common;
using OpenBook.Domain.Ledger;

namespace OpenBook.Application.Banking;

/// <summary>A statement line to put in the review queue. Positive is money in.</summary>
public sealed record FeedLine(DateOnly Date, decimal Amount, string? Payee, string? Reference, string? Memo, string? FitId = null, int? Occurrence = null);

/// <param name="Queued">New lines now waiting for review.</param>
/// <param name="AutoAdded">Lines a rule added to the books straight away.</param>
/// <param name="Skipped">Lines already imported before.</param>
/// <param name="Queued">Lines waiting for review.</param>
/// <param name="AutoAdded">Lines a rule added.</param>
/// <param name="Skipped">Lines already imported.</param>
/// <param name="NotAdded">Why the first line a rule couldn't add was left for review, when there was one.</param>
public sealed record FeedImportResult(int Queued, int AutoAdded, int Skipped, string? NotAdded = null);

/// <summary>What a rule says to do with a line.</summary>
/// <param name="Splits">The rule's split of this line's amount, when it splits.</param>
public sealed record FeedSuggestion(Guid CategoryAccountId, string? Payee, Guid? VendorId, BankRule Rule, Guid? ClassId = null, Guid? LocationId = null,
    IReadOnlyList<BankSplit>? Splits = null);

/// <summary>A transaction already in the books that looks like the line: same amount, near its day (<see cref="BankFeedService.LooksLike"/>).</summary>
/// <param name="CheckNumber">The number of the check it was paid with, without leading zeros.</param>
/// <param name="IsPart">One of the entry's lines on this account: the bank lists a returned check and its fee for it apart.</param>
public sealed record FeedMatch(Guid JournalEntryId, long EntryNumber, DateOnly Date, decimal Amount, string Description, string Source, Guid? SourceId,
    string? CheckNumber = null, bool IsPart = false);

/// <summary>What the last line of the same payee on the account was added as, for a line no rule fits.</summary>
/// <param name="Date">That line's date.</param>
public sealed record FeedLastTime(Guid CategoryAccountId, string? Payee, Guid? VendorId, Guid? ClassId, Guid? LocationId, DateOnly Date);

/// <param name="Matches">Entries for exactly this amount.</param>
/// <param name="PartMatches">Smaller entries near it, the same way round, that several of could add up to it.</param>
/// <param name="SureMatch">The entry it can only be: nothing else has the amount, and the check number is the same or the days are close.</param>
/// <param name="LastTime">Set when no rule fits and a line of the same payee was added before.</param>
public sealed record FeedReviewItem(BankFeedItem Item, FeedSuggestion? Suggestion, IReadOnlyList<FeedMatch> Matches, IReadOnlyList<FeedMatch> PartMatches,
    Guid? SureMatch = null, FeedLastTime? LastTime = null);

/// <summary>Add a line as a new spend or receive in this category.</summary>
/// <param name="Splits">Instead of one category: lines adding up to the bank line.</param>
public sealed record AddFeedItemCommand(
    Guid CategoryAccountId,
    string? Payee = null,
    Guid? VendorId = null,
    string? Memo = null,
    Guid? ClassId = null,
    Guid? LocationId = null,
    IReadOnlyCollection<BankSplit>? Splits = null,
    IReadOnlyCollection<Guid>? TagIds = null,
    // Money out passed on to a customer (C336): its lines marked billable with the markup (null = the customer's default).
    Guid? BillToCustomerId = null,
    decimal? MarkupPercent = null);

/// <summary>
/// The bank feed: imported statement lines wait in a review queue, where each is added as a new transaction,
/// matched to one already in the books, or excluded. Bank rules suggest categories (or add lines outright).
/// Re-importing the same file skips lines already in the queue.
/// </summary>
public sealed class BankFeedService(
    IBankingStore bank,
    AccountService accounts,
    BankingService banking,
    BankImportService csvImport,
    OpenBook.Application.Sales.BillableExpenseService billable,
    OpenBook.Application.Sales.ISalesStore sales,
    OpenBook.Application.Purchases.IPurchasesStore purchases,
    IUnitOfWork unitOfWork,
    IClock clock,
    ICurrentUser user)
{
    internal const string EntityType = "bank_feed_item";
    public const int MatchWindowDays = 7;

    /// <summary>
    /// How long after its date an entry is looked for on the bank's lines: a mailed check takes weeks to clear. Under a
    /// month, so a monthly payment's last one isn't taken for this one.
    /// </summary>
    public const int ClearingDays = 25;

    /// <summary>How long after its date an entry can be matched by hand: banks may refuse a check after six months.</summary>
    public const int LatestClearingDays = 180;

    /// <summary>How far apart in days the bank's line and the only entry for its amount may be to be the same without a look.</summary>
    public const int SureDays = 3;
    private const int MostPartMatches = 30;

    /// <summary>Reads a CSV or OFX/QFX/QBO statement and flags lines already imported or already in the books.</summary>
    public async Task<BankImportPreview> PreviewAsync(Guid accountId, string text, BankImportOptions options, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        BankImportPreview preview;
        if (Ofx.LooksLikeOfx(text))
        {
            BankingRules.EnsureBankingAccount((await accounts.GetChartAsync(ct)).Get(accountId));
            var statement = Ofx.Parse(text);
            if (statement.Transactions.Count > BankImportService.MaxRows)
                throw new DomainException("import.too_many_rows", $"Import at most {BankImportService.MaxRows} transactions at a time.");
            var rows = statement.Transactions.Select((t, i) => new BankImportRow(
                i + 1, t.Date, t.Amount, t.Name, t.CheckNumber, t.Memo, false, t.Amount == 0m ? "The amount is zero." : null, t.FitId)).ToList();
            rows = await csvImport.FlagDuplicatesAsync(accountId, rows, ct);
            var used = new List<string> { "OFX statement" };
            if (statement.AccountId is { } number)
                used.Add($"Account ending {Last4(number)}");
            if (statement.LedgerBalance is { } balance)
                used.Add(FormattableString.Invariant($"Statement balance {balance:N2}{(statement.LedgerBalanceDate is { } d ? $" on {d:yyyy-MM-dd}" : "")}"));
            preview = new BankImportPreview(rows, DateOrder.YearFirst, false, false, used);
        }
        else
        {
            preview = await csvImport.PreviewAsync(accountId, text, options, ct);
        }

        var known = await FeedKeysAsync(accountId, ct);
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        return preview with
        {
            Rows = preview.Rows.Select(r =>
            {
                if (r.Date is not { } date || r.Amount is not { } amount)
                    return r;
                var occurrence = Occurrence(seen, BankFeedItem.KeyFor(date, amount, r.Payee, r.Reference, r.FitId));
                var key = known.KeyFor(BankFeedItem.KeyFor(date, amount, r.Payee, r.Reference, r.FitId, occurrence), r.FitId, date, amount);
                var imported = !known.Add(key) || r.AlreadyImported;
                // An id the bank changed, or text it reworded, brings a line in again: the feed's own lines are compared too.
                return r with
                {
                    AlreadyImported = imported,
                    PossibleDuplicate = r.PossibleDuplicate || (!imported && known.Holds(date, amount)),
                    Occurrence = occurrence,
                };
            }).ToList(),
        };
    }

    /// <summary>
    /// Queues new lines (skipping ones imported before) and runs the bank rules over them. A line under a new id that the
    /// feed may hold already from another source is flagged and left for review.
    /// </summary>
    public async Task<FeedImportResult> QueueAsync(Guid accountId, IReadOnlyCollection<FeedLine> lines, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(lines);
        BankingRules.EnsureBankingAccount((await accounts.GetChartAsync(ct)).Get(accountId));
        if (lines.Count == 0)
            throw new DomainException("import.nothing_selected", "Choose at least one transaction to import.");
        if (lines.Count > BankImportService.MaxRows)
            throw new DomainException("import.too_many_rows", $"Import at most {BankImportService.MaxRows} transactions at a time.");

        var known = await FeedKeysAsync(accountId, ct);
        var batchId = Guid.CreateVersion7();
        var rules = await ActiveRulesAsync(ct);
        int queued = 0, autoAdded = 0, skipped = 0;
        string? notAdded = null;
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        var fresh = new List<BankFeedItem>();
        foreach (var line in lines)
        {
            // Which repeat it is in the file, as the preview counted: the page sends only the rows chosen.
            var occurrence = line.Occurrence ?? Occurrence(seen, BankFeedItem.KeyFor(line.Date, line.Amount, line.Payee, line.Reference, line.FitId));
            var item = BankFeedItem.Create(accountId, line.Date, line.Amount, line.Payee, line.Reference, line.Memo, line.FitId, batchId, clock.UtcNow, occurrence);
            var key = known.KeyFor(item.DedupeKey, item.FitId, item.Date, item.Amount);
            if (key != item.DedupeKey)
                item.IdReused();
            if (!known.Add(key))
            {
                known.CameAgain(key);
                skipped++;
                continue;
            }

            fresh.Add(item);
        }

        List<FeedMatch>? inTheBooks = null;
        List<(DateOnly Date, decimal Amount)>? open = null;
        foreach (var item in fresh)
        {
            // A bank connected again, or through another service, numbers its lines afresh: one the feed holds already
            // looks new, and the entry it was added as no longer shows as a match. Only once every line is known to be new
            // or not, because a held line that came again in this import answers for itself.
            if (known.AnswersElsewhere(item))
                item.FlagPossibleDuplicate();
            bank.Add(item);
            var rule = rules.FirstOrDefault(r => r.Fits(item));
            item.SuggestedBy(rule?.Id);
            // A line that looks like something already entered waits for review, as the page's bulk Add holds it back:
            // added, it would be in the books twice. So does one for just what an open invoice or bill owes: it's likely the payment.
            inTheBooks ??= rule is { AutoAdd: true } ? await MatchCandidatesAsync(accountId, ct) : null;
            if (rule is { AutoAdd: true } && !item.PossibleDuplicate
                && !inTheBooks!.Any(c => LooksLike(c, item)) && !(open ??= await OpenDocumentsAsync(accountId, ct)).Any(d => d.Amount == item.Amount && d.Date <= item.Date))
            {
                // One line a rule can't post (a closed period, a category switched off since) waits for review and stops nothing else.
                try
                {
                    var transaction = await banking.StageAsync(Command(item, new AddFeedItemCommand(rule.CategoryAccountId, rule.Payee, rule.VendorId, ClassId: rule.ClassId, LocationId: rule.LocationId, Splits: rule.SplitsFor(Math.Abs(item.Amount)))), batchId, ct);
                    item.MarkAdded(transaction.Id, rule.Id, clock.UtcNow, user.Actor);
                    autoAdded++;
                }
                catch (DomainException ex) when (ex is not ConcurrencyConflictException)
                {
                    notAdded ??= $"Rule '{rule.Name}' couldn't add {item.Payee ?? "a line"}, so it's waiting for review: {ex.Message}";
                    queued++;
                }
            }
            else
            {
                queued++;
            }
        }

        bank.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Created, "bank_feed_import", batchId, null,
            JsonSerializer.Serialize(new { AccountId = accountId, Queued = queued, AutoAdded = autoAdded, Skipped = skipped })));
        await bank.SaveChangesAsync(ct);
        return new FeedImportResult(queued, autoAdded, skipped, notAdded);
    }

    /// <summary>The queue for an account, oldest first, with rule suggestions and possible matches.</summary>
    public async Task<IReadOnlyList<FeedReviewItem>> ReviewAsync(Guid accountId, BankFeedStatus status = BankFeedStatus.Pending, CancellationToken ct = default)
    {
        var items = (await bank.ListFeedItemsAsync(accountId, ct)).Where(i => i.Status == status).OrderBy(i => i.Date).ThenBy(i => i.Id).ToList();
        if (items.Count == 0)
            return [];
        var rules = await ActiveRulesAsync(ct);
        var candidates = await MatchCandidatesAsync(accountId, ct);
        var sure = status == BankFeedStatus.Pending ? await SureMatchesAsync(accountId, items, candidates, ct) : new Dictionary<Guid, Guid>();
        var lastTimes = status == BankFeedStatus.Pending
            ? await LastTimesAsync(accountId, [.. items.Where(i => !rules.Any(r => r.Fits(i)))], ct) : new Dictionary<Guid, FeedLastTime>();
        return items.Select(item =>
        {
            var rule = item.Status == BankFeedStatus.Pending ? rules.FirstOrDefault(r => r.Fits(item)) : null;
            var suggestion = rule is null ? null : new FeedSuggestion(rule.CategoryAccountId, rule.Payee, rule.VendorId, rule, rule.ClassId, rule.LocationId, rule.SplitsFor(Math.Abs(item.Amount)));
            var matches = item.Status == BankFeedStatus.Pending
                ? candidates.Where(c => LooksLike(c, item))
                    .OrderByDescending(c => c.JournalEntryId == sure.GetValueOrDefault(item.Id)).ThenByDescending(c => SameCheck(c, item))
                    .ThenBy(c => Math.Abs(c.Date.DayNumber - item.Date.DayNumber)).Take(5).ToList()
                : [];
            var parts = item.Status == BankFeedStatus.Pending
                ? candidates.Where(c => !c.IsPart && c.Amount != item.Amount && Math.Sign(c.Amount) == Math.Sign(item.Amount) && Math.Abs(c.Amount) < Math.Abs(item.Amount)
                        && Math.Abs(c.Date.DayNumber - item.Date.DayNumber) <= MatchWindowDays)
                    .OrderBy(c => c.Date).ThenBy(c => c.EntryNumber).Take(MostPartMatches).ToList()
                : [];
            return new FeedReviewItem(item, suggestion, matches, parts, sure.TryGetValue(item.Id, out var entry) ? entry : null, lastTimes.GetValueOrDefault(item.Id));
        }).ToList();
    }

    /// <summary>Matches every line that can only be one entry (<see cref="FeedReviewItem.SureMatch"/>), all in one save.</summary>
    /// <returns>How many lines were matched.</returns>
    public async Task<int> MatchSureAsync(Guid accountId, CancellationToken ct = default)
    {
        BankingRules.EnsureBankingAccount((await accounts.GetChartAsync(ct)).Get(accountId));
        var items = (await bank.ListFeedItemsAsync(accountId, ct)).Where(i => i.Status == BankFeedStatus.Pending).ToList();
        var sure = await SureMatchesAsync(accountId, items, await MatchCandidatesAsync(accountId, ct), ct);
        foreach (var item in items)
        {
            if (!sure.TryGetValue(item.Id, out var entry))
                continue;
            var before = Snapshot(item);
            item.MarkMatched([entry], clock.UtcNow, user.Actor);
            bank.Add(Audit(item, before));
        }

        if (sure.Count > 0)
            await bank.SaveChangesAsync(ct);
        return sure.Count;
    }

    /// <summary>
    /// The lines that can only be one entry. With the same check number and amount it's that check, however long it took to
    /// clear. Otherwise there's one entry for the amount, within <see cref="SureDays"/>, no other line or open invoice or bill
    /// it could be, and no check number that says otherwise.
    /// </summary>
    private async Task<IReadOnlyDictionary<Guid, Guid>> SureMatchesAsync(Guid accountId, List<BankFeedItem> pending, List<FeedMatch> candidates, CancellationToken ct)
    {
        var sure = new Dictionary<Guid, Guid>();
        var byAmount = candidates.ToLookup(c => c.Amount);
        List<(DateOnly Date, decimal Amount)>? open = null;
        foreach (var item in pending.Where(i => !i.PossibleDuplicate))
        {
            var likely = byAmount[item.Amount].Where(c => LooksLike(c, item)).ToList();
            if (likely.Count == 0)
                continue;
            var twins = pending.Where(i => i.Id != item.Id && i.Amount == item.Amount).ToList();
            var check = likely.Where(c => SameCheck(c, item)).ToList();
            if (check.Count > 0)
            {
                if (check.Count == 1 && !twins.Any(t => SameCheck(check[0], t)))
                    sure[item.Id] = check[0].JournalEntryId;
                continue;
            }

            if (likely.Count != 1 || twins.Any(t => LooksLike(likely[0], t))
                || Math.Abs(likely[0].Date.DayNumber - item.Date.DayNumber) > SureDays
                || likely[0].CheckNumber is not null && FeedText.CheckNumber(item) is not null)
                continue;
            open ??= await OpenDocumentsAsync(accountId, ct);
            if (!open.Any(d => d.Amount == item.Amount && d.Date <= item.Date))
                sure[item.Id] = likely[0].JournalEntryId;
        }

        return sure;
    }

    /// <summary>For each line, how the latest added line of the same payee went into the books, if its one category can still be used.</summary>
    private async Task<IReadOnlyDictionary<Guid, FeedLastTime>> LastTimesAsync(Guid accountId, List<BankFeedItem> pending, CancellationToken ct)
    {
        var result = new Dictionary<Guid, FeedLastTime>();
        var wanted = pending.Select(i => (Item: i, Who: FeedText.Who(i))).Where(x => x.Who is not null).ToLookup(x => (x.Item.IsMoneyIn, x.Who!), x => x.Item);
        if (wanted.Count == 0)
            return result;
        var latest = (await bank.ListFeedItemsAsync(accountId, ct))
            .Where(i => i.Status == BankFeedStatus.Added && i.BankTransactionId is not null)
            .Select(i => (Item: i, Key: (i.IsMoneyIn, FeedText.Who(i) ?? "")))
            .Where(x => wanted.Contains(x.Key))
            .GroupBy(x => x.Key).Select(g => g.OrderByDescending(x => x.Item.Date).ThenByDescending(x => x.Item.Id).First()).ToList();
        var transactions = await bank.GetTransactionsAsync([.. latest.Select(x => x.Item.BankTransactionId!.Value)], ct);
        var chart = await accounts.GetChartAsync(ct);
        foreach (var (item, key) in latest)
        {
            if (transactions.GetValueOrDefault(item.BankTransactionId!.Value) is not { Status: BankTransactionStatus.Posted } transaction
                || await banking.SplitsAsync(transaction, ct) is not [var split]
                || chart.Find(split.AccountId) is not { IsActive: true })
                continue;
            foreach (var line in wanted[key])
                result[line.Id] = new FeedLastTime(split.AccountId, transaction.Payee, transaction.VendorId, split.ClassId, transaction.LocationId, item.Date);
        }

        return result;
    }

    /// <summary>
    /// Where a feed line (by its id) or an import (by its batch id, as the audit log names them) is reviewed: its
    /// account and the line's status. Null when there's neither, or an import queued no lines.
    /// </summary>
    public async Task<(Guid AccountId, BankFeedStatus Status)?> LocateAsync(Guid id, CancellationToken ct = default)
    {
        if (await bank.GetFeedItemAsync(id, ct) is { } item)
            return (item.AccountId, item.Status);
        return await bank.FindFeedItemInBatchAsync(id, ct) is { } first ? (first.AccountId, BankFeedStatus.Pending) : null;
    }

    public Task<int> PendingCountAsync(Guid accountId, CancellationToken ct = default) => bank.CountPendingFeedItemsAsync(accountId, ct);

    /// <summary>Records the line as a new spend (money out) or receive (money in) in the chosen category.</summary>
    public async Task<BankTransaction> AddAsync(Guid itemId, AddFeedItemCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var item = await PendingAsync(itemId, ct);
        if (command.BillToCustomerId is not null && item.IsMoneyIn)
            throw new DomainException("feed.billable_money_in", "Only money going out can be billed on to a customer.");
        // The expense and its billable marks are saved together, or neither is.
        await using var tx = command.BillToCustomerId is null ? null : await unitOfWork.BeginAsync(ct);
        var before = Snapshot(item);
        var transaction = await banking.StageAsync(Command(item, command), item.ImportBatchId, ct);
        item.MarkAdded(transaction.Id, ruleId: null, clock.UtcNow, user.Actor);
        bank.Add(Audit(item, before));
        await bank.SaveChangesAsync(ct);
        if (command.BillToCustomerId is { } customer)
        {
            await billable.MarkAllAsync(OpenBook.Domain.Sales.BillableSource.Expense, transaction.Id, customer, command.MarkupPercent, ct: ct);
            await tx!.CommitAsync(ct);
        }

        return transaction;
    }

    /// <summary>The line is already in the books (a deposit, a check, a bill payment): link it rather than adding it again.</summary>
    public Task MatchAsync(Guid itemId, Guid journalEntryId, CancellationToken ct = default) => MatchAsync(itemId, [journalEntryId], ct);

    /// <summary>One line from the bank standing for several entries (a batch of bill payments, a day's card takings): they must add up to it.</summary>
    public async Task MatchAsync(Guid itemId, IReadOnlyCollection<Guid> journalEntryIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(journalEntryIds);
        var ids = journalEntryIds.Distinct().ToList();
        if (ids.Count == 0)
            throw new DomainException("feed.match_not_found", "Choose what this line matches.");
        var item = await PendingAsync(itemId, ct);
        var available = (await MatchCandidatesAsync(item.AccountId, ct)).ToLookup(c => c.JournalEntryId);
        // One entry can stand for the line by one of its own lines; several are each taken whole.
        var chosen = ids.Select(id => (ids.Count == 1 ? available[id].FirstOrDefault(c => c.Amount == item.Amount) : null) ?? available[id].FirstOrDefault(c => !c.IsPart)
            ?? throw new DomainException("feed.match_not_found", "That transaction isn't on this account, is voided, or is already matched.")).ToList();
        var total = chosen.Sum(c => c.Amount);
        if (total != item.Amount)
            throw new DomainException("feed.match_amount", $"{(chosen.Count == 1 ? "That transaction is" : "Those transactions add up to")} {total:N2}, not {item.Amount:N2}.");
        if (chosen.FirstOrDefault(c => !IsNear(c, item, LatestClearingDays)) is { } far)
        {
            throw new DomainException("feed.match_window", far.Date > item.Date
                ? $"That transaction is dated {far.Date:MMM d, yyyy}, more than {MatchWindowDays} days after the bank's line, so it can't be what the bank shows. If its date is wrong, change it first."
                : $"That transaction is dated {far.Date:MMM d, yyyy}, more than {LatestClearingDays} days before the bank's line. If its date is wrong, change it first; if the bank's line is something else, add the line.");
        }

        var before = Snapshot(item);
        item.MarkMatched(ids, clock.UtcNow, user.Actor);
        bank.Add(Audit(item, before));
        await bank.SaveChangesAsync(ct);
    }

    public async Task ExcludeAsync(Guid itemId, CancellationToken ct = default)
    {
        var item = await PendingAsync(itemId, ct);
        var before = Snapshot(item);
        item.Exclude(clock.UtcNow, user.Actor);
        bank.Add(Audit(item, before));
        await bank.SaveChangesAsync(ct);
    }

    /// <summary>Puts a reviewed line back in the queue. If it was added, its transaction is voided first.</summary>
    public async Task ReopenAsync(Guid itemId, CancellationToken ct = default)
    {
        var item = await bank.GetFeedItemAsync(itemId, ct) ?? throw new EntityNotFoundException(EntityType, itemId);
        if (item.Status == BankFeedStatus.Added && item.BankTransactionId is { } transactionId
            && await bank.GetTransactionAsync(transactionId, ct) is { Status: BankTransactionStatus.Posted })
            await banking.VoidAsync(transactionId, "Sent back to the bank feed for review", ct);

        // Voiding has already put the line back.
        if (item.Status == BankFeedStatus.Pending)
            return;

        var before = Snapshot(item);
        item.Reopen();
        bank.Add(Audit(item, before));
        await bank.SaveChangesAsync(ct);
    }

    private static RecordBankTransactionCommand Command(BankFeedItem item, AddFeedItemCommand command) => new(
        item.IsMoneyIn ? BankTransactionKind.Receive : BankTransactionKind.Spend,
        item.AccountId,
        item.Date,
        Splits(item, command),
        Clean(command.Payee) ?? (command.VendorId is null ? item.Payee : null),
        item.Reference,
        Clean(command.Memo) ?? item.Memo,
        item.IsMoneyIn ? null : command.VendorId,
        command.LocationId,
        command.TagIds);

    private static IReadOnlyCollection<BankSplit> Splits(BankFeedItem item, AddFeedItemCommand command)
    {
        if (command.Splits is not { Count: > 0 } splits)
            return [new BankSplit(command.CategoryAccountId, Math.Abs(item.Amount), null, command.ClassId)];
        if (splits.Sum(s => s.Amount) != Math.Abs(item.Amount))
            throw new DomainException("feed.split_total", $"The lines add up to {splits.Sum(s => s.Amount):N2}, not {Math.Abs(item.Amount):N2}.");
        return splits;
    }

    private async Task<BankFeedItem> PendingAsync(Guid itemId, CancellationToken ct)
    {
        var item = await bank.GetFeedItemAsync(itemId, ct) ?? throw new EntityNotFoundException(EntityType, itemId);
        return item.Status == BankFeedStatus.Pending ? item : throw new DomainException("feed.not_pending", "This item has already been reviewed.");
    }

    private async Task<FeedKeys> FeedKeysAsync(Guid accountId, CancellationToken ct) =>
        new(await bank.ListFeedIdentitiesAsync(accountId, ct));

    /// <summary>
    /// The keys an account's feed holds. A bank's id says which line it is, and a line keeps it though its posting date
    /// moves a little. An id that comes with another amount, or a date well away, is a different line the bank
    /// numbered the same: it's kept under a key of its own, so it isn't dropped, and that key is the same on every import.
    /// </summary>
    private sealed class FeedKeys
    {
        private readonly HashSet<string> _keys = new(StringComparer.Ordinal);
        private readonly Dictionary<string, (DateOnly Date, decimal Amount)> _idHolders = new(StringComparer.Ordinal);
        private readonly HashSet<(DateOnly, decimal)> _stored = [];

        /// <summary>Stored lines that haven't come again in this import, by date and amount: each can answer for one new line.</summary>
        private readonly Dictionary<(DateOnly, decimal), List<string>> _unanswered = [];

        public FeedKeys(IReadOnlyList<FeedIdentity> lines)
        {
            foreach (var line in lines)
            {
                _keys.Add(line.Key);
                _idHolders.TryAdd(line.Key, (line.Date, line.Amount));
                _stored.Add((line.Date, line.Amount));
                if (!_unanswered.TryGetValue((line.Date, line.Amount), out var keys))
                    _unanswered[(line.Date, line.Amount)] = keys = [];
                keys.Add(line.Key);
            }

            // A line flagged when it came in has had its answer: the line it may be doesn't answer for another.
            var flagged = lines.Where(l => l.PossibleDuplicate).ToList();
            var flaggedKeys = flagged.Select(l => l.Key).ToHashSet(StringComparer.Ordinal);
            foreach (var line in flagged)
            {
                var keys = _unanswered[(line.Date, line.Amount)];
                if (keys.FindIndex(k => !flaggedKeys.Contains(k)) is var at and >= 0)
                    keys.RemoveAt(at);
            }
        }

        /// <summary>The stored line with this key came in again, so it isn't what another line is.</summary>
        public void CameAgain(string key)
        {
            if (_idHolders.TryGetValue(key, out var holder) && _unanswered.TryGetValue(holder, out var keys))
                keys.Remove(key);
        }

        /// <summary>
        /// Whether a line stored before, from another source, has the new line's date and amount and hasn't answered for
        /// another. Two lines known by their text alone are told apart by it, so one of them has the bank's id.
        /// </summary>
        public bool AnswersElsewhere(BankFeedItem item)
        {
            if (!_unanswered.TryGetValue((item.Date, item.Amount), out var keys))
                return false;
            var hasId = !string.IsNullOrEmpty(item.FitId);
            var at = keys.FindIndex(k => hasId || k.StartsWith("fit:", StringComparison.Ordinal));
            if (at < 0)
                return false;
            keys.RemoveAt(at);
            return true;
        }

        public bool Holds(DateOnly date, decimal amount) => _stored.Contains((date, amount));

        public bool Add(string key) => _keys.Add(key);

        public string KeyFor(string key, string? fitId, DateOnly date, decimal amount)
        {
            if (string.IsNullOrEmpty(fitId) || _idHolders.TryAdd(key, (date, amount)))
                return key;
            var holder = _idHolders[key];
            return holder.Amount == amount && Math.Abs(holder.Date.DayNumber - date.DayNumber) <= MatchWindowDays ? key : BankFeedItem.ReusedKey(key, date, amount);
        }
    }

    /// <summary>
    /// The account's feed lines standing for a document about to be corrected: matched to its entry, or added as the
    /// bank transaction <paramref name="transactionId"/>. They're what the bank reported, so the document's money in
    /// the account has to stay the same; matched ones then follow the new entry (<see cref="BankFeedItem.FollowEntry"/>).
    /// </summary>
    internal static async Task<IReadOnlyList<BankFeedItem>> TiedToAsync(IBankingStore bank, Guid accountId, Guid entryId, Guid? transactionId, CancellationToken ct) =>
        (await bank.ListFeedItemsAsync(accountId, ct))
            .Where(i => i.Status == BankFeedStatus.Matched && i.MatchedEntryIds.Contains(entryId)
                || i.Status == BankFeedStatus.Added && transactionId is not null && i.BankTransactionId == transactionId)
            .ToList();

    private async Task<List<BankRule>> ActiveRulesAsync(CancellationToken ct) =>
        (await bank.ListRulesAsync(ct)).Where(r => r.IsActive).OrderBy(r => r.Priority).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>
    /// Posted entries touching the account and not yet matched to a feed line. The amount is from the
    /// holder's view, which is the debit-positive ledger amount for both banks and cards.
    /// </summary>
    private async Task<List<FeedMatch>> MatchCandidatesAsync(Guid accountId, CancellationToken ct)
    {
        var chart = await accounts.GetChartAsync(ct);
        var feed = await bank.ListFeedItemsAsync(accountId, ct);
        var matched = FeedCoverage.ByEntry(feed);
        var added = feed.Where(i => i.Status == BankFeedStatus.Added && i.BankTransactionId is not null).Select(i => i.BankTransactionId!.Value).ToHashSet();
        var lines = (await bank.GetAccountLinesAsync(accountId, ct)).Where(l => !l.IsVoidPair).ToList();
        var documents = await bank.GetTransactionsAsync(lines.Where(l => l.SourceId is not null).Select(l => l.SourceId!.Value).Distinct().ToList(), ct);
        var checks = await bank.GetCheckNumbersAsync(accountId, ct);
        var found = new List<FeedMatch>();
        foreach (var entry in lines.Where(l => !(l.SourceId is { } s && added.Contains(s))).GroupBy(l => l.JournalEntryId))
        {
            var left = FeedCoverage.Left([.. entry], matched.GetValueOrDefault(entry.Key));
            var total = left.Sum(l => l.Amount);
            if (total == 0m)
                continue;
            var first = left[0];
            var whole = new FeedMatch(entry.Key, first.EntryNumber, first.Date, total,
                BankingRules.Describe(chart, accountId, first, first.SourceId is { } id ? documents.GetValueOrDefault(id) : null),
                first.Source, first.SourceId, FeedText.Number(checks.GetValueOrDefault(entry.Key)));
            found.Add(whole);
            // The bank may list the lines of one entry apart: a returned check and its fee, a pay day's checks.
            if (left.Count > 1)
            {
                found.AddRange(left.Where(l => l.Amount != total && l.Amount != 0m).DistinctBy(l => l.Amount)
                    .Select(l => whole with { Amount = l.Amount, IsPart = true, Description = l.LineMemo is { } memo ? $"{whole.Description} · {memo}" : whole.Description }));
            }
        }

        return found;
    }

    /// <summary>Whether an entry is likely what the bank's line shows: the same amount, from a week after the line's day to <see cref="ClearingDays"/> before it, or <see cref="LatestClearingDays"/> with the same check number.</summary>
    internal static bool LooksLike(FeedMatch entry, BankFeedItem item) =>
        entry.Amount == item.Amount && IsNear(entry, item, entry.CheckNumber is not null && SameCheck(entry, item) ? LatestClearingDays : ClearingDays);

    private static bool SameCheck(FeedMatch entry, BankFeedItem item) => entry.CheckNumber is { } number && number == FeedText.CheckNumber(item);

    private static bool IsNear(FeedMatch entry, BankFeedItem item, int before) => item.Date.DayNumber - entry.Date.DayNumber is var days && days >= -MatchWindowDays && days <= before;

    /// <summary>What each open invoice (money in) and bill (money out) owes, for a bank account's lines, as <see cref="FeedDocumentService"/> offers them.</summary>
    private async Task<List<(DateOnly Date, decimal Amount)>> OpenDocumentsAsync(Guid accountId, CancellationToken ct) =>
        (await accounts.GetChartAsync(ct)).Find(accountId)?.Type != OpenBook.Domain.Accounts.AccountType.Bank ? []
        :
        [
            .. (await sales.ListOpenInvoicesAsync(null, ct)).Select(i => (i.Date, i.Balance)),
            .. (await purchases.ListOpenBillsAsync(null, ct)).Where(b => b.CanBePaid).Select(b => (b.Date, -b.Balance)),
        ];

    /// <summary>1 for the first line with this key in the file, 2 for the next identical one, and so on.</summary>
    private static int Occurrence(Dictionary<string, int> seen, string baseKey) =>
        seen[baseKey] = seen.GetValueOrDefault(baseKey) + 1;

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static string Last4(string number) => number.Length <= 4 ? number : number[^4..];

    private AuditRecord Audit(BankFeedItem item, string before) =>
        AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, EntityType, item.Id, before, Snapshot(item));

    internal static string Snapshot(BankFeedItem i) => JsonSerializer.Serialize(new
    {
        i.AccountId,
        i.Date,
        i.Amount,
        i.Payee,
        i.Reference,
        Status = i.Status.ToString(),
        i.BankTransactionId,
        i.MatchedJournalEntryId,
        MoreEntries = i.MoreEntries.Select(m => m.JournalEntryId).ToList(),
        i.RuleId,
    });
}
