using OpenBook.Application.Accounts;
using OpenBook.Application.Sales;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Banking;
using OpenBook.Domain.Common;
using OpenBook.Domain.Purchases;

namespace OpenBook.Application.Purchases;

/// <summary>The documents A/P aging is worked out from, untracked, with lines.</summary>
/// <param name="BillsDatedLater">Every bill dated after the aging's date, when <paramref name="Bills"/> leaves them out: money applied to them by then is paid ahead.</param>
public sealed record PayableDocuments(
    IReadOnlyList<Bill> Bills,
    IReadOnlyList<BillPayment> Payments,
    IReadOnlyList<VendorCredit> Credits,
    IReadOnlyList<VendorRefund> Refunds,
    IReadOnlyCollection<Guid>? BillsDatedLater = null);

/// <summary>What a bill charged for an item; <paramref name="Quantity"/> in base units.</summary>
public sealed record ItemBillCost(Guid ItemId, Guid VendorId, DateOnly Date, decimal Amount, decimal Quantity);

public interface IPurchasesStore
{
    /// <summary>Tracked.</summary>
    Task<IReadOnlyList<Filing1099>> ListFilings1099Async(int year, CancellationToken ct);

    /// <summary>Tracked.</summary>
    Task<Filing1099?> GetFiling1099Async(Guid id, CancellationToken ct);

    void Add(Filing1099 filing);

    /// <summary>Purchase orders and vendor credits matching the search, newest first, each at most <see cref="DocumentSearch.Take"/>.</summary>
    Task<(IReadOnlyList<PurchaseOrder> Orders, IReadOnlyList<VendorCredit> Credits)> SearchMoreAsync(DocumentSearch search, CancellationToken ct);

    /// <summary>Amounts paid before OpenBook, tracked, for the year.</summary>
    Task<IReadOnlyList<Prior1099Payment>> ListPrior1099Async(int year, CancellationToken ct);

    void Add(Prior1099Payment payment);

    void Remove(Prior1099Payment payment);

    void Remove(Filing1099 filing);

    Task<IReadOnlyList<Vendor>> ListVendorsAsync(CancellationToken ct);
    Task<Vendor?> GetVendorAsync(Guid id, CancellationToken ct);

    /// <summary>Tracked, with lines.</summary>
    Task<Bill?> GetBillAsync(Guid id, CancellationToken ct);

    /// <summary>Tracked, with lines.</summary>
    Task<IReadOnlyList<Bill>> GetBillsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct);

    /// <summary>Untracked, newest first.</summary>
    Task<IReadOnlyList<Bill>> ListBillsAsync(Guid? vendorId, CancellationToken ct);

    /// <summary>The bills made from a purchase order, whatever their status, untracked.</summary>
    Task<IReadOnlyList<Bill>> ListBillsOfOrderAsync(Guid purchaseOrderId, CancellationToken ct);

    /// <summary>Posted bills waiting for approval or rejected, untracked.</summary>
    Task<IReadOnlyList<Bill>> ListBillsAwaitingApprovalAsync(CancellationToken ct);

    Task<bool> AnyBillsAsync(CancellationToken ct);

    /// <summary>The newest documents of each kind, for lists that show a page at a time.</summary>
    Task<RecentDocuments<Bill>> ListRecentBillsAsync(int skip, int take, CancellationToken ct);
    Task<RecentDocuments<BillPayment>> ListRecentPaymentsAsync(int skip, int take, CancellationToken ct);
    Task<RecentDocuments<VendorCredit>> ListRecentVendorCreditsAsync(int skip, int take, CancellationToken ct);

    /// <summary>The newest spends from bank and card accounts (expenses), for lists that show a page at a time.</summary>
    Task<RecentDocuments<BankTransaction>> ListRecentExpensesAsync(int skip, int take, CancellationToken ct);

    /// <summary>Bills and bill payments matching a search, newest first, untracked.</summary>
    Task<(IReadOnlyList<Bill> Bills, IReadOnlyList<BillPayment> Payments)> SearchAsync(DocumentSearch search, CancellationToken ct);

    /// <summary>These bills (those that exist), untracked, with lines.</summary>
    Task<IReadOnlyList<Bill>> FindBillsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct);

    /// <summary>Posted bill payments dated in the range (from null = since the beginning), untracked.</summary>
    Task<IReadOnlyList<BillPayment>> ListPostedPaymentsAsync(DateOnly? fromDate, DateOnly toDate, CancellationToken ct);

    /// <summary>Posted vendor refunds dated in the range (from null = since the beginning), untracked.</summary>
    Task<IReadOnlyList<VendorRefund>> ListPostedVendorRefundsAsync(DateOnly? fromDate, DateOnly toDate, CancellationToken ct);

    /// <summary>These vendor credits (those that exist), untracked, with lines.</summary>
    Task<IReadOnlyList<VendorCredit>> FindVendorCreditsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct);

    /// <summary>
    /// Only the documents that can matter to A/P aging on the date: bills dated by then that are unpaid now or settled
    /// by something dated after it, the bill payments by then applied to those or to bills dated later, the vendor
    /// credits settling those or holding credit on the date, and those credits' refunds.
    /// </summary>
    Task<PayableDocuments> ListPayablesAsync(DateOnly asOf, CancellationToken ct);

    /// <summary>Posted bills with a balance (<see cref="Bill.IsOpen"/>), untracked, newest first.</summary>
    Task<IReadOnlyList<Bill>> ListOpenBillsAsync(Guid? vendorId, CancellationToken ct);

    /// <summary>Tracked, with lines and applications.</summary>
    Task<VendorCredit?> GetVendorCreditAsync(Guid id, CancellationToken ct);

    Task<VendorDeposit?> GetVendorDepositAsync(Guid id, CancellationToken ct);

    /// <summary>Newest first; voided ones included.</summary>
    Task<IReadOnlyList<VendorDeposit>> ListVendorDepositsAsync(Guid? vendorId, CancellationToken ct);

    /// <summary>Untracked, newest first.</summary>
    Task<IReadOnlyList<VendorCredit>> ListVendorCreditsAsync(Guid? vendorId, CancellationToken ct);

    /// <summary>Vendor credits (any status) applied to the bill.</summary>
    Task<IReadOnlyList<VendorCredit>> ListVendorCreditsForBillAsync(Guid billId, CancellationToken ct);

    Task<VendorRefund?> GetVendorRefundAsync(Guid id, CancellationToken ct);

    /// <summary>Untracked, newest first.</summary>
    Task<IReadOnlyList<VendorRefund>> ListVendorRefundsAsync(Guid? vendorId, CancellationToken ct);

    /// <summary>Tracked, ordered by name.</summary>
    Task<IReadOnlyList<RecurringBill>> ListRecurringBillsAsync(CancellationToken ct);

    Task<RecurringBill?> GetRecurringBillAsync(Guid id, CancellationToken ct);

    Task<BillPayment?> GetPaymentAsync(Guid id, CancellationToken ct);
    Task<IReadOnlyList<BillPayment>> ListPaymentsAsync(Guid? vendorId, CancellationToken ct);

    /// <summary>Posted bill payments from the account that are in no ACH file and not printed, untracked.</summary>
    Task<IReadOnlyList<BillPayment>> ListPaymentsForAchAsync(Guid accountId, CancellationToken ct);

    /// <summary>Bill payments in an ACH file (that one, or any with null), whatever their status, untracked.</summary>
    Task<IReadOnlyList<BillPayment>> ListPaymentsInAchFilesAsync(Guid? batchId, CancellationToken ct);

    /// <summary>Posted bill payments not sent by ACH: what can be a check.</summary>
    Task<IReadOnlyList<BillPayment>> ListCheckPaymentsAsync(CancellationToken ct);
    Task<IReadOnlyList<BillPayment>> ListPaymentsForBillAsync(Guid billId, CancellationToken ct);

    /// <summary>Spend bank transactions (checks, payments, card charges), optionally for one vendor; newest first.</summary>
    Task<IReadOnlyList<BankTransaction>> ListExpensesAsync(Guid? vendorId, CancellationToken ct);

    /// <summary>Tracked, with lines and receipts.</summary>
    Task<PurchaseOrder?> GetPurchaseOrderAsync(Guid id, CancellationToken ct);

    /// <summary>The order a delivery into stock belongs to, by the delivery's stock id.</summary>
    Task<Guid?> FindOrderOfDeliveryAsync(Guid stockSourceId, CancellationToken ct);

    /// <summary>Untracked, newest first.</summary>
    Task<IReadOnlyList<PurchaseOrder>> ListPurchaseOrdersAsync(Guid? vendorId, CancellationToken ct);

    /// <summary>The drop-ship purchase orders made from a sales order (L17 W4), cancelled ones too; untracked.</summary>
    Task<IReadOnlyList<PurchaseOrder>> ListPurchaseOrdersForSalesOrderAsync(Guid salesOrderId, CancellationToken ct);

    /// <summary>Purchase orders dated in the range, whatever their status, untracked, newest first.</summary>
    Task<IReadOnlyList<PurchaseOrder>> ListPurchaseOrdersDatedAsync(DateOnly fromDate, DateOnly toDate, CancellationToken ct);

    Task<IReadOnlyList<PurchaseOrder>> ListOpenPurchaseOrdersAsync(CancellationToken ct);

    Task<bool> AnyPurchaseOrdersAsync(CancellationToken ct);

    Task<int> CountNewReceiptsAsync(CancellationToken ct);

    /// <summary>What posted bills charged for these items: a line's amount and base units (above zero), in no order.</summary>
    Task<IReadOnlyList<ItemBillCost>> ListBillCostsAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken ct);

    /// <summary>Bills with a line for the item dated from <paramref name="since"/> (null: all): headings (number = the bill's reference) and that item's lines added up.</summary>
    Task<IReadOnlyList<ItemDocumentRow<DocumentStatus>>> ListBillsWithItemAsync(Guid itemId, DateOnly? since, CancellationToken ct);

    /// <summary>What posted payments settled of these bills (null: of every bill), whatever their dates, for splitting each in turn.</summary>
    Task<IReadOnlyList<DocumentSettlement>> ListPaymentSettlementsAsync(IReadOnlyCollection<Guid>? billIds, CancellationToken ct);

    Task<IReadOnlyList<Guid>> ListVendorCreditIdsOnBillsAsync(IReadOnlyCollection<Guid> billIds, CancellationToken ct);

    /// <summary>What posted vendor credits settled of which bill (the source is the credit), applied in the range.</summary>
    Task<IReadOnlyList<DocumentSettlement>> ListVendorCreditApplicationsAsync(DateOnly? fromDate, DateOnly toDate, CancellationToken ct);

    Task<IReadOnlyList<VendorRefund>> ListPostedRefundsOfVendorCreditsAsync(IReadOnlyCollection<Guid> vendorCreditIds, CancellationToken ct);

    /// <summary>Purchase orders with a line for the item dated from <paramref name="since"/> (null: all): headings and that item's lines (quantity × unit cost, each to the cent) added up.</summary>
    Task<IReadOnlyList<ItemDocumentRow<PurchaseOrderStatus>>> ListPurchaseOrdersWithItemAsync(Guid itemId, DateOnly? since, CancellationToken ct);

    Task<IReadOnlyList<string>> ListPurchaseOrderNumbersAsync(CancellationToken ct);

    /// <summary>Tracked, with lines (L17 W5).</summary>
    Task<VendorReturn?> GetVendorReturnAsync(Guid id, CancellationToken ct);

    /// <summary>Untracked, with lines, newest first.</summary>
    Task<IReadOnlyList<VendorReturn>> ListVendorReturnsAsync(Guid? vendorId, CancellationToken ct);

    /// <summary>Untracked: those made from the bill.</summary>
    Task<IReadOnlyList<VendorReturn>> ListVendorReturnsForBillAsync(Guid billId, CancellationToken ct);

    Task<IReadOnlyList<string>> ListVendorReturnNumbersAsync(CancellationToken ct);

    /// <summary>Untracked: the vendor credits made from the vendor return, voided ones too.</summary>
    Task<IReadOnlyList<VendorCredit>> ListVendorCreditsForReturnAsync(Guid vendorReturnId, CancellationToken ct);

    /// <summary>Tracked; null until first saved.</summary>
    Task<PurchasingSettings?> GetPurchasingSettingsAsync(CancellationToken ct);

    /// <summary>Tracked.</summary>
    Task<VendorBankAccount?> GetVendorBankAccountAsync(Guid vendorId, CancellationToken ct);

    /// <summary>Untracked.</summary>
    Task<IReadOnlyList<VendorBankAccount>> ListVendorBankAccountsAsync(CancellationToken ct);

    /// <summary>Tracked.</summary>
    Task<AchSettings?> GetAchSettingsAsync(Guid accountId, CancellationToken ct);

    /// <summary>The accounts sending through the same bank under the same origin, this one among them.</summary>
    Task<IReadOnlyList<Guid>> ListAccountsSharingOriginAsync(AchSettings settings, CancellationToken ct);

    Task<AchBatch?> GetAchBatchAsync(Guid id, CancellationToken ct);

    /// <summary>Tracked.</summary>
    Task<AchBatch?> GetAchBatchForChangeAsync(Guid id, CancellationToken ct);

    /// <summary>Files still stored in clear, tracked.</summary>
    Task<IReadOnlyList<AchBatch>> ListUnprotectedAchBatchesAsync(CancellationToken ct);

    /// <summary>Rewrites storage so the deleted text of files stored in clear is really gone. Not inside a transaction.</summary>
    Task WipeDeletedAchFilesAsync(CancellationToken ct);

    /// <summary>Untracked, newest first, without their file content.</summary>
    Task<IReadOnlyList<AchBatch>> ListAchBatchesAsync(Guid accountId, CancellationToken ct);

    /// <summary>Tracked.</summary>
    Task<ReceiptCapture?> GetReceiptAsync(Guid id, CancellationToken ct);

    /// <summary>Untracked, newest first.</summary>
    Task<IReadOnlyList<ReceiptCapture>> ListReceiptsAsync(CancellationToken ct);

    /// <summary>Receipts whose file has this SHA-256, oldest first.</summary>
    Task<IReadOnlyList<ReceiptCapture>> ListReceiptsByFileHashAsync(string hash, CancellationToken ct);

    void Add(Vendor vendor);
    void Add(Bill bill);
    void Add(BillPayment payment);
    void Add(VendorCredit credit);
    void Add(VendorReturn vendorReturn);

    void Add(VendorDeposit deposit);
    void Add(VendorRefund refund);
    void Add(RecurringBill recurringBill);
    void Add(PurchaseOrder order);
    void Add(ReceiptCapture receipt);
    void Add(PurchasingSettings settings);
    void Add(VendorBankAccount account);
    void Remove(VendorBankAccount account);
    void Add(AchSettings settings);
    void Add(AchBatch batch);
    void Add(AuditRecord record);

    Task SaveChangesAsync(CancellationToken ct);
}

/// <summary>The accounts purchases post to: payables, and what bills are paid from.</summary>
public sealed class PurchaseAccounts(AccountService accounts)
{
    /// <summary>"Purchase Price Variance" (cost of goods sold), created on first use.</summary>
    public async Task<Account> GetOrCreatePriceVarianceAsync(CancellationToken ct) =>
        (await accounts.GetChartAsync(ct)).Ordered(includeInactive: false).Select(x => x.Account)
            .FirstOrDefault(a => a.Type == AccountType.CostOfGoodsSold && string.Equals(a.Name, PurchaseOrderService.PriceVarianceName, StringComparison.OrdinalIgnoreCase))
        ?? await accounts.CreateUsualAsync(new CreateAccountCommand(PurchaseOrderService.PriceVarianceName, AccountType.CostOfGoodsSold,
            Description: "What bills cost more (or less) than goods were received at."), ct);

    public const string RestockingFeesPaidName = "Restocking Fees Paid";

    /// <summary>"Restocking Fees Paid" (cost of goods sold), created on first use: what vendors keep back from returns (L17 W5).</summary>
    public async Task<Account> GetOrCreateRestockingFeesPaidAsync(CancellationToken ct) =>
        (await accounts.GetChartAsync(ct)).Ordered(includeInactive: false).Select(x => x.Account)
            .FirstOrDefault(a => a.Type == AccountType.CostOfGoodsSold && string.Equals(a.Name, RestockingFeesPaidName, StringComparison.OrdinalIgnoreCase))
        ?? await accounts.CreateUsualAsync(new CreateAccountCommand(RestockingFeesPaidName, AccountType.CostOfGoodsSold,
            Description: "Restocking fees vendors keep back from goods sent back."), ct);

    /// <summary>
    /// The first active A/P account in chart order. If there is none, "Accounts Payable" is created and saved
    /// right away, as QuickBooks does: the posting engine looks accounts up in the database.
    /// </summary>
    public async Task<Account> GetOrCreatePayablesAsync(CancellationToken ct)
    {
        var chart = await accounts.GetChartAsync(ct);
        var existing = chart.Ordered(includeInactive: false).Select(x => x.Account).FirstOrDefault(a => a.Type == AccountType.AccountsPayable);
        if (existing is not null)
            return existing;

        var name = chart.FindByFullName("Accounts Payable") is null ? "Accounts Payable" : "Accounts Payable (A/P)";
        return await accounts.CreateAsync(new CreateAccountCommand(name, AccountType.AccountsPayable), ct);
    }

    /// <summary>Bills are paid from a bank account or charged to a credit card.</summary>
    public async Task<Account> GetPaymentAccountAsync(Guid id, CancellationToken ct)
    {
        var account = (await accounts.GetChartAsync(ct)).Get(id);
        if (!BankTransaction.IsBankingAccount(account.Type))
            throw new DomainException("purchases.payment_account_type", $"'{account.Name}' isn't a bank or credit card account.");
        if (!account.IsActive)
            throw new DomainException("purchases.payment_account_inactive", $"'{account.Name}' is inactive.");
        return account;
    }
}
