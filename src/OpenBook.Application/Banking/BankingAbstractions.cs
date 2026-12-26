using OpenBook.Domain.Accounts;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Banking;
using OpenBook.Domain.Ledger;

namespace OpenBook.Application.Banking;

/// <summary>One ledger line on an account, with its entry's details. <see cref="Amount"/> is debit-positive.</summary>
public sealed record AccountLine(
    Guid JournalLineId,
    Guid JournalEntryId,
    long EntryNumber,
    DateOnly Date,
    decimal Amount,
    string? LineMemo,
    string? EntryMemo,
    string Source,
    Guid? SourceId,
    JournalEntryStatus EntryStatus,
    JournalEntryKind EntryKind,
    DateTimeOffset PostedAt,
    DateTimeOffset? VoidedAt = null)
{
    /// <summary>Voided entries and their reversals cancel out and never reach the bank, so reconciliation skips them.</summary>
    public bool IsVoidPair => EntryStatus == JournalEntryStatus.Voided || EntryKind == JournalEntryKind.Reversal;

    /// <summary>In the books at that moment: posted by then and not yet voided. A void since doesn't change what stood.</summary>
    public bool StoodAt(DateTimeOffset moment) =>
        PostedAt <= moment && EntryKind != JournalEntryKind.Reversal && !(EntryStatus == JournalEntryStatus.Voided && VoidedAt <= moment);
}

/// <summary>What tells one feed line of an account from another.</summary>
/// <param name="PossibleDuplicate">It came in as another line over again (<see cref="BankFeedItem.PossibleDuplicate"/>).</param>
public sealed record FeedIdentity(string Key, DateOnly Date, decimal Amount, bool PossibleDuplicate = false);

public interface IBankingStore
{
    /// <summary>Every sealed ledger line on the account, oldest first (date, entry number, line).</summary>
    Task<IReadOnlyList<AccountLine>> GetAccountLinesAsync(Guid accountId, CancellationToken ct);

    /// <summary>Spends, receives and transfers matching a search (payee, reference, memo or amount), newest first, untracked.</summary>
    Task<IReadOnlyList<BankTransaction>> SearchAsync(DocumentSearch search, CancellationToken ct);

    /// <summary>
    /// The account's total of sealed lines and of those cleared in finished reconciliations, both debit-positive,
    /// added up by the database.
    /// </summary>
    Task<(decimal Balance, decimal Reconciled)> GetAccountTotalsAsync(Guid accountId, CancellationToken ct);

    /// <summary>The account's reconciliations without their lines: the latest statement date finished, and the one in progress.</summary>
    Task<(DateOnly? LastCompleted, Guid? InProgress)> GetReconciliationStateAsync(Guid accountId, CancellationToken ct);

    Task<int> CountPendingFeedItemsAsync(Guid accountId, CancellationToken ct);

    /// <summary>For each entry touching the account, the other accounts it posts to.</summary>
    Task<IReadOnlyDictionary<Guid, IReadOnlyList<Guid>>> GetCounterpartAccountsAsync(Guid accountId, CancellationToken ct);

    Task<BankTransaction?> GetTransactionAsync(Guid id, CancellationToken ct);
    Task<IReadOnlyDictionary<Guid, BankTransaction>> GetTransactionsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct);
    Task<IReadOnlyList<BankTransaction>> ListTransactionsAsync(Guid accountId, DateOnly fromDate, DateOnly toDate, CancellationToken ct);
    Task<IReadOnlyList<string>> ListSpendReferencesAsync(Guid accountId, CancellationToken ct);

    /// <summary>Every bank transaction, untracked.</summary>
    Task<IReadOnlyList<BankTransaction>> ListAllTransactionsAsync(CancellationToken ct);

    /// <summary>All reconciliations for the account with their lines, tracked.</summary>
    Task<IReadOnlyList<Reconciliation>> ListReconciliationsAsync(Guid accountId, CancellationToken ct);

    Task<Reconciliation?> GetReconciliationAsync(Guid id, CancellationToken ct);

    /// <summary>Every feed line for the account, any status, tracked.</summary>
    Task<IReadOnlyList<BankFeedItem>> ListFeedItemsAsync(Guid accountId, CancellationToken ct);

    Task<IReadOnlyList<FeedIdentity>> ListFeedIdentitiesAsync(Guid accountId, CancellationToken ct);

    /// <summary>Posted spends not brought in from a statement or feed: what can be a check.</summary>
    Task<IReadOnlyList<BankTransaction>> ListCheckSpendsAsync(CancellationToken ct);

    Task<BankFeedItem?> GetFeedItemAsync(Guid id, CancellationToken ct);

    /// <summary>One line an import queued (untracked), or null when it queued none.</summary>
    Task<BankFeedItem?> FindFeedItemInBatchAsync(Guid importBatchId, CancellationToken ct);

    /// <summary>Feed lines matched to the entry, or added as the bank transaction it posts. Tracked.</summary>
    Task<IReadOnlyList<BankFeedItem>> ListFeedItemsTiedToEntryAsync(Guid entryId, CancellationToken ct);

    /// <summary>Every bank rule, tracked.</summary>
    Task<IReadOnlyList<BankRule>> ListRulesAsync(CancellationToken ct);

    Task<BankRule?> GetRuleAsync(Guid id, CancellationToken ct);

    /// <summary>Every bank connection with its accounts, tracked.</summary>
    Task<IReadOnlyList<BankConnection>> ListConnectionsAsync(CancellationToken ct);

    Task<BankConnection?> GetConnectionAsync(Guid id, CancellationToken ct);

    /// <summary>The company's Plaid keys (one row), tracked; null before the first save.</summary>
    Task<PlaidSettings?> GetPlaidSettingsAsync(CancellationToken ct);

    /// <summary>Every petty cash fund, tracked.</summary>
    Task<IReadOnlyList<PettyCashFund>> ListPettyCashFundsAsync(CancellationToken ct);

    /// <summary>Tracked.</summary>
    Task<IReadOnlyList<RecurringExpense>> ListRecurringExpensesAsync(CancellationToken ct);

    /// <summary>Tracked.</summary>
    Task<RecurringExpense?> GetRecurringExpenseAsync(Guid id, CancellationToken ct);

    Task<PettyCashFund?> GetPettyCashFundAsync(Guid id, CancellationToken ct);

    /// <summary>The fund's counts, newest first.</summary>
    Task<IReadOnlyList<CashCount>> ListCashCountsAsync(Guid fundId, CancellationToken ct);

    Task<PositivePaySettings?> GetPositivePaySettingsAsync(Guid accountId, CancellationToken ct);

    void Add(BankTransaction transaction);
    void Add(BankFeedItem item);
    void Add(BankConnection connection);
    void Add(PlaidSettings settings);
    void Add(PettyCashFund fund);
    void Add(RecurringExpense recurringExpense);
    void Add(CashCount count);
    void Add(PositivePaySettings settings);

    /// <summary>How the account's CSV files were last read by hand, tracked; null when nothing was chosen.</summary>
    Task<BankCsvLayout?> GetCsvLayoutAsync(Guid accountId, CancellationToken ct);
    void Add(BankCsvLayout layout);
    void Remove(BankCsvLayout layout);

    /// <summary>The check number on the document of each entry that pays money out of the account, for those that have one, by entry.</summary>
    Task<IReadOnlyDictionary<Guid, string>> GetCheckNumbersAsync(Guid accountId, CancellationToken ct);
    void Add(BankRule rule);
    void Add(Reconciliation reconciliation);
    void Remove(Reconciliation reconciliation);
    void Add(AuditRecord record);

    Task SaveChangesAsync(CancellationToken ct);
}

public static class BankingRules
{
    /// <summary>Positive means more money in the bank, or more owed on a card.</summary>
    public static decimal Natural(Account account, decimal debitPositiveAmount) =>
        account.Type.IsDebitNormal() ? debitPositiveAmount : -debitPositiveAmount;

    /// <summary>How a line reads in a register or on a statement, from <paramref name="accountId"/>'s side.</summary>
    public static string Describe(ChartOfAccounts chart, Guid accountId, AccountLine line, BankTransaction? document) => document switch
    {
        { Kind: BankTransactionKind.Transfer, TransferAccountId: { } to } t => t.AccountId == accountId
            ? $"Transfer to {chart.FullName(to)}"
            : $"Transfer from {chart.FullName(t.AccountId)}",
        _ => document?.Payee ?? line.EntryMemo ?? line.LineMemo ?? $"Journal entry {line.EntryNumber}",
    };

    /// <summary>Accounts with statements to reconcile: bank and card accounts, and investment or other asset accounts a broker reports on.</summary>
    public static bool IsReconcilable(AccountType type) =>
        BankTransaction.IsBankingAccount(type) || type is AccountType.OtherCurrentAsset or AccountType.OtherAsset;

    public static void EnsureReconcilable(Account account)
    {
        if (!IsReconcilable(account.Type))
            throw new Domain.Common.DomainException("bank.not_reconcilable", $"'{account.Name}' isn't an account with statements to reconcile: a bank, credit card, investment or other asset account.");
    }

    /// <summary>An expense the owner paid with their own money: from an equity account (what they put in) or a loan from them.</summary>
    public static bool IsOwnMoney(AccountType type) =>
        type is AccountType.Equity or AccountType.OtherCurrentLiability or AccountType.LongTermLiability;

    /// <summary>Spends come from a bank or card account, or the owner's own money; deposits only go into a bank or card account.</summary>
    public static void EnsurePayFrom(Account account, Domain.Banking.BankTransactionKind kind)
    {
        if (kind == Domain.Banking.BankTransactionKind.Spend && IsOwnMoney(account.Type))
            return;
        EnsureBankingAccount(account);
    }

    public static void EnsureBankingAccount(Account account)
    {
        if (!BankTransaction.IsBankingAccount(account.Type))
            throw new Domain.Common.DomainException("bank.not_banking_account", $"'{account.Name}' isn't a bank or credit card account.");
    }
}
