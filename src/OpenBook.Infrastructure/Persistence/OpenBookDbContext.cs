using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Attachments;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Banking;
using OpenBook.Domain.Common;
using OpenBook.Domain.Companies;
using OpenBook.Domain.Email;
using OpenBook.Domain.Inventory;
using OpenBook.Domain.Ledger;
using OpenBook.Domain.Notes;
using OpenBook.Domain.Pricing;
using OpenBook.Domain.Purchases;
using OpenBook.Domain.Reporting;
using OpenBook.Domain.Sales;
using OpenBook.Domain.SalesTax;
using OpenBook.Domain.Segments;
using OpenBook.Domain.Webhooks;

namespace OpenBook.Infrastructure.Persistence;

/// <summary>
/// New journal entries are inserted unsealed, then sealed in the same transaction. The seal is what
/// fires the database's balance check (see <see cref="SqliteLedgerTriggers"/>): SQLite has no deferred
/// constraints, so this is how the DB verifies a whole entry rather than one line at a time.
/// </summary>
public sealed class OpenBookDbContext(DbContextOptions<OpenBookDbContext> options) : DbContext(options), OpenBook.Application.Sales.ICustomerFilter, OpenBook.Application.Payroll.IPayrollSight
{
    internal const string IsSealed = nameof(IsSealed);

    /// <summary>The name of the query filter that keeps someone limited to their own customers to those (L22).</summary>
    public const string CustomerFilter = "Customers";

    // Read by the customer filter each time a query runs: off unless Limit was called for this scope.
    private bool _customersLimited;
    private readonly List<Guid> _reachableCustomers = [];

    public bool CustomersLimited => _customersLimited;

    public bool HidesPay { get; private set; }

    public void Hide() => HidesPay = true;

    public IDisposable See(bool pay)
    {
        var before = HidesPay;
        HidesPay = !pay;
        return new Restore(() => HidesPay = before);
    }

    private sealed class Restore(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }

    public void Limit(IEnumerable<Guid> reachable)
    {
        ArgumentNullException.ThrowIfNull(reachable);
        _reachableCustomers.Clear();
        _reachableCustomers.AddRange(reachable.Distinct());
        _customersLimited = true;
    }

    public async Task<bool> InReachAsync(string entityType, Guid id, CancellationToken ct = default) =>
        !_customersLimited || entityType switch
        {
            "customer" => await Customers.AnyAsync(x => x.Id == id, ct),
            "invoice" => await Invoices.AnyAsync(x => x.Id == id, ct),
            "payment" => await CustomerPayments.AnyAsync(x => x.Id == id, ct),
            "sales_receipt" => await SalesReceipts.AnyAsync(x => x.Id == id, ct),
            "estimate" => await Estimates.AnyAsync(x => x.Id == id, ct),
            "credit_memo" => await CreditMemos.AnyAsync(x => x.Id == id, ct),
            "refund" => await CustomerRefunds.AnyAsync(x => x.Id == id, ct),
            "write_off" => await BadDebtWriteOffs.AnyAsync(x => x.Id == id, ct),
            "sales_order" => await SalesOrders.AnyAsync(x => x.Id == id, ct),
            "return_authorization" => await ReturnAuthorizations.AnyAsync(x => x.Id == id, ct),
            "retainer" => await Retainers.AnyAsync(x => x.Id == id, ct),
            "recurring_invoice" => await RecurringInvoices.AnyAsync(x => x.Id == id, ct),
            _ => true,
        };

    public void Admit(Guid customerId)
    {
        if (_customersLimited && !_reachableCustomers.Contains(customerId))
            _reachableCustomers.Add(customerId);
    }

    public DbSet<OpenBook.Domain.Channels.SalesChannel> SalesChannels => Set<OpenBook.Domain.Channels.SalesChannel>();
    public DbSet<OpenBook.Domain.Channels.ChannelPayout> ChannelPayouts => Set<OpenBook.Domain.Channels.ChannelPayout>();
    public DbSet<OpenBook.Domain.Channels.ChannelOrderBatch> ChannelOrderBatches => Set<OpenBook.Domain.Channels.ChannelOrderBatch>();
    public DbSet<OpenBook.Domain.Channels.ChannelSku> ChannelSkus => Set<OpenBook.Domain.Channels.ChannelSku>();
    public DbSet<OpenBook.Domain.Channels.ChannelReturn> ChannelReturns => Set<OpenBook.Domain.Channels.ChannelReturn>();
    public DbSet<OpenBook.Domain.Settlements.Carrier> Carriers => Set<OpenBook.Domain.Settlements.Carrier>();
    public DbSet<OpenBook.Domain.Settlements.Settlement> Settlements => Set<OpenBook.Domain.Settlements.Settlement>();
    public DbSet<OpenBook.Domain.Settlements.OwnerOperator> OwnerOperators => Set<OpenBook.Domain.Settlements.OwnerOperator>();
    public DbSet<OpenBook.Domain.Settlements.Truck> Trucks => Set<OpenBook.Domain.Settlements.Truck>();
    public DbSet<OpenBook.Domain.Settlements.OwnerCharge> OwnerCharges => Set<OpenBook.Domain.Settlements.OwnerCharge>();
    public DbSet<OpenBook.Domain.Settlements.TruckReceipt> TruckReceipts => Set<OpenBook.Domain.Settlements.TruckReceipt>();
    public DbSet<OpenBook.Domain.Settlements.OwnerSettlement> OwnerSettlements => Set<OpenBook.Domain.Settlements.OwnerSettlement>();
    public DbSet<OpenBook.Domain.Payroll.Employee> Employees => Set<OpenBook.Domain.Payroll.Employee>();
    public DbSet<OpenBook.Domain.Payroll.Paycheck> Paychecks => Set<OpenBook.Domain.Payroll.Paycheck>();
    public DbSet<OpenBook.Domain.Payroll.PayRegisterImport> PayRegisterImports => Set<OpenBook.Domain.Payroll.PayRegisterImport>();
    public DbSet<OpenBook.Domain.Payroll.PayrollSettings> PayrollSettings => Set<OpenBook.Domain.Payroll.PayrollSettings>();
    public DbSet<OpenBook.Domain.Payroll.EmployeeBenefit> EmployeeBenefits => Set<OpenBook.Domain.Payroll.EmployeeBenefit>();
    public DbSet<OpenBook.Domain.Payroll.TimeOffPolicy> TimeOffPolicies => Set<OpenBook.Domain.Payroll.TimeOffPolicy>();
    public DbSet<OpenBook.Domain.Payroll.EmployeeTimeOff> EmployeeTimeOff => Set<OpenBook.Domain.Payroll.EmployeeTimeOff>();
    public DbSet<OpenBook.Domain.Payroll.TimeOffEntry> TimeOffEntries => Set<OpenBook.Domain.Payroll.TimeOffEntry>();
    public DbSet<OpenBook.Domain.Payroll.TimeOffTaken> TimeOffTaken => Set<OpenBook.Domain.Payroll.TimeOffTaken>();
    public DbSet<OpenBook.Domain.Payroll.EmployeeBankAccount> EmployeeBankAccounts => Set<OpenBook.Domain.Payroll.EmployeeBankAccount>();
    public DbSet<OpenBook.Domain.Payroll.PayRun> PayRuns => Set<OpenBook.Domain.Payroll.PayRun>();
    public DbSet<OpenBook.Domain.Payroll.PayrollPayment> PayrollPayments => Set<OpenBook.Domain.Payroll.PayrollPayment>();
    public DbSet<OpenBook.Domain.Payroll.PayrollFiling> PayrollFilings => Set<OpenBook.Domain.Payroll.PayrollFiling>();
    public DbSet<OpenBook.Domain.Payroll.StatePayrollSetup> StatePayrollSetups => Set<OpenBook.Domain.Payroll.StatePayrollSetup>();
    public DbSet<OpenBook.Domain.Settlements.ReserveInterestRun> ReserveInterestRuns => Set<OpenBook.Domain.Settlements.ReserveInterestRun>();
    public DbSet<OpenBook.Domain.Settlements.Load> Loads => Set<OpenBook.Domain.Settlements.Load>();
    public DbSet<OpenBook.Domain.Nonprofit.RestrictionRelease> RestrictionReleases => Set<OpenBook.Domain.Nonprofit.RestrictionRelease>();
    public DbSet<OpenBook.Domain.Nonprofit.Donation> Donations => Set<OpenBook.Domain.Nonprofit.Donation>();
    public DbSet<OpenBook.Domain.Nonprofit.Pledge> Pledges => Set<OpenBook.Domain.Nonprofit.Pledge>();
    public DbSet<OpenBook.Domain.Nonprofit.GiftSettings> GiftSettings => Set<OpenBook.Domain.Nonprofit.GiftSettings>();
    public DbSet<OpenBook.Domain.Nonprofit.Grant> Grants => Set<OpenBook.Domain.Nonprofit.Grant>();
    public DbSet<OpenBook.Domain.Nonprofit.RecurringGift> RecurringGifts => Set<OpenBook.Domain.Nonprofit.RecurringGift>();
    public DbSet<UserSession> UserSessions => Set<UserSession>();
    public DbSet<SignInSettings> SignInSettings => Set<SignInSettings>();
    public DbSet<UserInvite> UserInvites => Set<UserInvite>();
    public DbSet<PermissionSet> PermissionSets => Set<PermissionSet>();
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<JournalEntry> JournalEntries => Set<JournalEntry>();
    public DbSet<AuditRecord> AuditRecords => Set<AuditRecord>();
    public DbSet<AuditLink> AuditLinks => Set<AuditLink>();
    public DbSet<Company> Companies => Set<Company>();
    public DbSet<User> Users => Set<User>();
    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();
    public DbSet<Note> Notes => Set<Note>();
    public DbSet<WebhookSubscription> WebhookSubscriptions => Set<WebhookSubscription>();
    public DbSet<WebhookDelivery> WebhookDeliveries => Set<WebhookDelivery>();
    public DbSet<BankTransaction> BankTransactions => Set<BankTransaction>();
    public DbSet<Reconciliation> Reconciliations => Set<Reconciliation>();
    public DbSet<BankFeedItem> BankFeedItems => Set<BankFeedItem>();
    public DbSet<BankRule> BankRules => Set<BankRule>();
    public DbSet<BankConnection> BankConnections => Set<BankConnection>();
    public DbSet<PlaidSettings> PlaidSettings => Set<PlaidSettings>();
    public DbSet<PettyCashFund> PettyCashFunds => Set<PettyCashFund>();
    public DbSet<RecurringExpense> RecurringExpenses => Set<RecurringExpense>();
    public DbSet<CashCount> CashCounts => Set<CashCount>();
    public DbSet<PositivePaySettings> PositivePaySettings => Set<PositivePaySettings>();
    public DbSet<BankCsvLayout> BankCsvLayouts => Set<BankCsvLayout>();

    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Territory> Territories => Set<Territory>();
    public DbSet<TerritoryCover> TerritoryCovers => Set<TerritoryCover>();
    public DbSet<Item> Items => Set<Item>();
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<CustomerPayment> CustomerPayments => Set<CustomerPayment>();
    public DbSet<SalesReceipt> SalesReceipts => Set<SalesReceipt>();
    public DbSet<Estimate> Estimates => Set<Estimate>();
    public DbSet<CreditMemo> CreditMemos => Set<CreditMemo>();
    public DbSet<CustomerRefund> CustomerRefunds => Set<CustomerRefund>();
    public DbSet<BadDebtWriteOff> BadDebtWriteOffs => Set<BadDebtWriteOff>();
    public DbSet<SalesOrder> SalesOrders => Set<SalesOrder>();
    public DbSet<ReturnAuthorization> ReturnAuthorizations => Set<ReturnAuthorization>();
    public DbSet<PurchaseOrder> PurchaseOrders => Set<PurchaseOrder>();
    public DbSet<ScanSession> ScanSessions => Set<ScanSession>();
    public DbSet<ScanEntry> ScanEntries => Set<ScanEntry>();
    public DbSet<OnlinePaymentSettings> OnlinePaymentSettings => Set<OnlinePaymentSettings>();
    public DbSet<PaymentLink> PaymentLinks => Set<PaymentLink>();
    public DbSet<PortalAccess> PortalAccess => Set<PortalAccess>();
    public DbSet<OnlineRefund> OnlineRefunds => Set<OnlineRefund>();
    public DbSet<SavedCard> SavedCards => Set<SavedCard>();
    public DbSet<CardCharge> CardCharges => Set<CardCharge>();
    public DbSet<ReceiptCapture> ReceiptCaptures => Set<ReceiptCapture>();
    public DbSet<OpenBook.Domain.Documents.BillsMailbox> BillsMailboxes => Set<OpenBook.Domain.Documents.BillsMailbox>();
    public DbSet<OpenBook.Domain.Documents.BillsMailboxProgress> BillsMailboxProgress => Set<OpenBook.Domain.Documents.BillsMailboxProgress>();
    public DbSet<OpenBook.Domain.Documents.CapturedDocument> CapturedDocuments => Set<OpenBook.Domain.Documents.CapturedDocument>();
    public DbSet<OpenBook.Domain.Documents.DocumentItemCode> DocumentItemCodes => Set<OpenBook.Domain.Documents.DocumentItemCode>();
    public DbSet<OpenBook.Domain.Documents.VendorFileLayout> VendorFileLayouts => Set<OpenBook.Domain.Documents.VendorFileLayout>();
    public DbSet<CustomerItem> CustomerItems => Set<CustomerItem>();
    public DbSet<OpenBook.Domain.Documents.DocumentReadingSettings> DocumentReadingSettings => Set<OpenBook.Domain.Documents.DocumentReadingSettings>();
    public DbSet<OpenBook.Domain.Common.HashKey> HashKeys => Set<OpenBook.Domain.Common.HashKey>();
    public DbSet<OpenBook.Domain.Documents.CheckPayerLink> CheckPayerLinks => Set<OpenBook.Domain.Documents.CheckPayerLink>();
    public DbSet<OpenBook.Domain.CustomFields.CustomField> CustomFields => Set<OpenBook.Domain.CustomFields.CustomField>();
    public DbSet<FormDesign> FormDesigns => Set<FormDesign>();
    public DbSet<FormFont> FormFonts => Set<FormFont>();
    public DbSet<PrintQueueItem> PrintQueue => Set<PrintQueueItem>();
    public DbSet<EmailTemplate> EmailTemplates => Set<EmailTemplate>();
    public DbSet<SentEmail> SentEmails => Set<SentEmail>();
    public DbSet<DocumentLink> DocumentLinks => Set<DocumentLink>();
    public DbSet<SentText> SentTexts => Set<SentText>();
    public DbSet<TextSettings> TextSettings => Set<TextSettings>();
    public DbSet<OpenBook.Domain.CustomFields.CustomFieldValue> CustomFieldValues => Set<OpenBook.Domain.CustomFields.CustomFieldValue>();
    public DbSet<PurchasingSettings> PurchasingSettings => Set<PurchasingSettings>();
    public DbSet<VendorBankAccount> VendorBankAccounts => Set<VendorBankAccount>();
    public DbSet<AchSettings> AchSettings => Set<AchSettings>();
    public DbSet<AchBatch> AchBatches => Set<AchBatch>();
    public DbSet<Retainer> Retainers => Set<Retainer>();
    public DbSet<BillableExpense> BillableExpenses => Set<BillableExpense>();
    public DbSet<OpenBook.Domain.Projects.Project> Projects => Set<OpenBook.Domain.Projects.Project>();
    public DbSet<OpenBook.Domain.Projects.Worker> Workers => Set<OpenBook.Domain.Projects.Worker>();
    public DbSet<OpenBook.Domain.Projects.TimeEntry> TimeEntries => Set<OpenBook.Domain.Projects.TimeEntry>();
    public DbSet<OpenBook.Domain.Projects.PreBill> PreBills => Set<OpenBook.Domain.Projects.PreBill>();
    public DbSet<OpenBook.Domain.Projects.TimeSheet> TimeSheets => Set<OpenBook.Domain.Projects.TimeSheet>();
    public DbSet<OpenBook.Domain.Projects.ExpenseClaim> ExpenseClaims => Set<OpenBook.Domain.Projects.ExpenseClaim>();
    public DbSet<OpenBook.Domain.Nonprofit.GiftHistory> GiftHistory => Set<OpenBook.Domain.Nonprofit.GiftHistory>();
    public DbSet<OpenBook.Domain.Nonprofit.Household> Households => Set<OpenBook.Domain.Nonprofit.Household>();
    public DbSet<OpenBook.Domain.Nonprofit.SoftCredit> SoftCredits => Set<OpenBook.Domain.Nonprofit.SoftCredit>();
    public DbSet<OpenBook.Domain.Nonprofit.DonationCheckout> DonationCheckouts => Set<OpenBook.Domain.Nonprofit.DonationCheckout>();
    public DbSet<OpenBook.Domain.Nonprofit.AllocationRule> AllocationRules => Set<OpenBook.Domain.Nonprofit.AllocationRule>();
    public DbSet<OpenBook.Domain.Nonprofit.AllocationRun> AllocationRuns => Set<OpenBook.Domain.Nonprofit.AllocationRun>();
    public DbSet<OpenBook.Domain.Projects.MileageTrip> MileageTrips => Set<OpenBook.Domain.Projects.MileageTrip>();
    public DbSet<OpenBook.Domain.Projects.MileageRate> MileageRates => Set<OpenBook.Domain.Projects.MileageRate>();
    public DbSet<OpenBook.Domain.Projects.BillingRate> BillingRates => Set<OpenBook.Domain.Projects.BillingRate>();
    public DbSet<OpenBook.Domain.Assets.FixedAsset> FixedAssets => Set<OpenBook.Domain.Assets.FixedAsset>();
    public DbSet<OpenBook.Domain.Assets.DepreciationRun> DepreciationRuns => Set<OpenBook.Domain.Assets.DepreciationRun>();
    public DbSet<OpenBook.Domain.Assets.Loan> Loans => Set<OpenBook.Domain.Assets.Loan>();
    public DbSet<ReportSubscription> ReportSubscriptions => Set<ReportSubscription>();
    public DbSet<DashboardPreference> DashboardPreferences => Set<DashboardPreference>();
    public DbSet<JobLease> JobLeases => Set<JobLease>();
    public DbSet<IdempotentRequest> IdempotentRequests => Set<IdempotentRequest>();
    public DbSet<ViewPreference> ViewPreferences => Set<ViewPreference>();
    public DbSet<ForecastScenario> ForecastScenarios => Set<ForecastScenario>();
    public DbSet<AdjustingEntry> AdjustingEntries => Set<AdjustingEntry>();
    public DbSet<AuditRequest> AuditRequests => Set<AuditRequest>();
    public DbSet<OpenBook.Domain.Capture.CaptureDevice> CaptureDevices => Set<OpenBook.Domain.Capture.CaptureDevice>();
    public DbSet<OpenBook.Domain.Capture.CaptureDraft> CaptureDrafts => Set<OpenBook.Domain.Capture.CaptureDraft>();
    public DbSet<OpenBook.Domain.Drafts.DocumentDraft> DocumentDrafts => Set<OpenBook.Domain.Drafts.DocumentDraft>();
    public DbSet<CollectionSettings> CollectionSettings => Set<CollectionSettings>();
    public DbSet<CommissionSettings> CommissionSettings => Set<CommissionSettings>();
    public DbSet<CommissionRate> CommissionRates => Set<CommissionRate>();
    public DbSet<CommissionRun> CommissionRuns => Set<CommissionRun>();
    public DbSet<InvoiceReminder> InvoiceReminders => Set<InvoiceReminder>();
    public DbSet<ScheduledEmail> ScheduledEmails => Set<ScheduledEmail>();
    public DbSet<RecurringInvoice> RecurringInvoices => Set<RecurringInvoice>();
    public DbSet<BankDeposit> BankDeposits => Set<BankDeposit>();
    public DbSet<EmailSettings> EmailConfigurations => Set<EmailSettings>();
    public DbSet<UserPasskey> UserPasskeys => Set<UserPasskey>();
    public DbSet<MicrosoftMailSignIn> MicrosoftMail => Set<MicrosoftMailSignIn>();
    public DbSet<BackupSchedule> BackupSchedules => Set<BackupSchedule>();
    public DbSet<Vendor> Vendors => Set<Vendor>();
    public DbSet<RecurringEntry> RecurringEntries => Set<RecurringEntry>();
    public DbSet<Bill> Bills => Set<Bill>();
    public DbSet<BillPayment> BillPayments => Set<BillPayment>();
    public DbSet<VendorCredit> VendorCredits => Set<VendorCredit>();
    public DbSet<VendorReturn> VendorReturns => Set<VendorReturn>();
    public DbSet<VendorDeposit> VendorDeposits => Set<VendorDeposit>();
    public DbSet<OpenBook.Domain.Accounts.Partner> Partners => Set<OpenBook.Domain.Accounts.Partner>();
    public DbSet<OpenBook.Domain.Accounts.PartnerAllocation> PartnerAllocations => Set<OpenBook.Domain.Accounts.PartnerAllocation>();
    public DbSet<VendorRefund> VendorRefunds => Set<VendorRefund>();
    public DbSet<RecurringBill> RecurringBills => Set<RecurringBill>();
    public DbSet<Attachment> Attachments => Set<Attachment>();
    public DbSet<AttachmentContent> AttachmentContents => Set<AttachmentContent>();
    public DbSet<TaxAgency> TaxAgencies => Set<TaxAgency>();
    public DbSet<TaxRate> TaxRates => Set<TaxRate>();
    public DbSet<TaxCode> TaxCodes => Set<TaxCode>();
    public DbSet<SalesTaxPayment> SalesTaxPayments => Set<SalesTaxPayment>();
    public DbSet<SalesTaxFiling> SalesTaxFilings => Set<SalesTaxFiling>();
    public DbSet<UseTax> UseTaxes => Set<UseTax>();
    public DbSet<TaxAreaFile> TaxAreaFiles => Set<TaxAreaFile>();
    public DbSet<NexusThreshold> NexusThresholds => Set<NexusThreshold>();
    public DbSet<Budget> Budgets => Set<Budget>();
    public DbSet<InventoryMovement> InventoryMovements => Set<InventoryMovement>();
    public DbSet<InventoryAdjustment> InventoryAdjustments => Set<InventoryAdjustment>();
    public DbSet<AssemblyBuild> AssemblyBuilds => Set<AssemblyBuild>();
    public DbSet<Warehouse> Warehouses => Set<Warehouse>();
    public DbSet<LotDetail> LotDetails => Set<LotDetail>();
    public DbSet<PendingBuild> PendingBuilds => Set<PendingBuild>();
    public DbSet<Bin> Bins => Set<Bin>();
    public DbSet<StockTransfer> StockTransfers => Set<StockTransfer>();
    public DbSet<LandedCost> LandedCosts => Set<LandedCost>();
    public DbSet<SavedReport> SavedReports => Set<SavedReport>();
    public DbSet<PriceLevel> PriceLevels => Set<PriceLevel>();
    public DbSet<PriceRule> PriceRules => Set<PriceRule>();
    public DbSet<Filing1099> Filings1099 => Set<Filing1099>();
    public DbSet<Prior1099Payment> Prior1099Payments => Set<Prior1099Payment>();
    public DbSet<OnlinePaymentNotice> OnlinePaymentNotices => Set<OnlinePaymentNotice>();
    public DbSet<Segment> Segments => Set<Segment>();
    public DbSet<LineSegment> LineSegments => Set<LineSegment>();
    public DbSet<EntryTag> EntryTags => Set<EntryTag>();

    /// <summary>Price list lines' custom field values (L20 E9) as JSON; empty text when there are none.</summary>
    private static readonly ValueConverter<IReadOnlyDictionary<Guid, string>, string> FieldValuesJson = new(
        values => values.Count == 0 ? string.Empty : System.Text.Json.JsonSerializer.Serialize(values, (System.Text.Json.JsonSerializerOptions?)null),
        json => json.Length == 0 ? new Dictionary<Guid, string>()
            : System.Text.Json.JsonSerializer.Deserialize<Dictionary<Guid, string>>(json, (System.Text.Json.JsonSerializerOptions?)null) ?? new Dictionary<Guid, string>());

    private static readonly Microsoft.EntityFrameworkCore.ChangeTracking.ValueComparer<IReadOnlyDictionary<Guid, string>> FieldValuesComparer = new(
        (a, b) => a!.Count == b!.Count && a.All(p => b.ContainsKey(p.Key) && b[p.Key] == p.Value),
        v => v.Aggregate(0, (h, p) => HashCode.Combine(h, p.Key, p.Value)),
        v => new Dictionary<Guid, string>(v));

    /// <summary>Money columns are integer minor units, so SQL sums are exact on every provider.</summary>
    private static readonly ValueConverter<decimal, long> MinorUnits = new(amount => (long)(amount * 100m), minor => minor / 100m);

    /// <summary>Unit prices and quantities: integer ten-thousandths (4 decimal places).</summary>
    private static readonly ValueConverter<decimal?, long?> NullableMinorUnits =
        new(amount => amount == null ? null : (long)(amount.Value * 100m), minor => minor == null ? null : minor.Value / 100m);

    private static readonly ValueConverter<decimal, long> TenThousandths = new(value => (long)(value * 10000m), stored => stored / 10000m);

    private static readonly ValueConverter<decimal?, long?> NullableTenThousandths =
        new(value => value == null ? null : (long)(value.Value * 10000m), stored => stored == null ? null : stored.Value / 10000m);

    /// <summary>
    /// Shadow concurrency token on records that two people (or a person and a background job) may change at once:
    /// incremented on every save that modifies the row, so the second of two overlapping saves fails instead of
    /// silently overwriting the first (an invoice's amount paid, a feed line added twice, a payout posted twice).
    /// </summary>
    internal const string VersionProperty = "Version";

    private static readonly Type[] Versioned =
    [
        typeof(Invoice), typeof(CreditMemo), typeof(CustomerPayment), typeof(SalesReceipt), typeof(Estimate), typeof(SalesOrder), typeof(Retainer),
        typeof(PaymentLink), typeof(ScheduledEmail), typeof(RecurringInvoice), typeof(OnlineRefund), typeof(SavedCard), typeof(CardCharge),
        typeof(OpenBook.Domain.Drafts.DocumentDraft),
        typeof(Bill), typeof(BillPayment), typeof(VendorCredit), typeof(VendorDeposit), typeof(ReceiptCapture), typeof(PurchaseOrder), typeof(ScanSession), typeof(RecurringBill), typeof(RecurringExpense),
        typeof(BankFeedItem), typeof(RecurringEntry), typeof(Reconciliation),
        typeof(Domain.Nonprofit.Donation), typeof(Domain.Nonprofit.Pledge), typeof(Domain.Nonprofit.Grant), typeof(Domain.Nonprofit.RecurringGift),
        typeof(Domain.Nonprofit.DonationCheckout),
        typeof(Domain.Assets.Loan),
        // An approver approves what they read: the claimant may hand it in again changed meanwhile.
        typeof(Domain.Projects.ExpenseClaim),
        typeof(Domain.Channels.ChannelPayout), typeof(Domain.Channels.ChannelOrderBatch),
        typeof(Domain.Settlements.Carrier), typeof(Domain.Settlements.Settlement),
        typeof(Domain.Settlements.OwnerOperator), typeof(Domain.Settlements.Truck), typeof(Domain.Settlements.OwnerCharge), typeof(Domain.Settlements.OwnerSettlement), typeof(Domain.Settlements.ReserveInterestRun), typeof(Domain.Settlements.Load),
        // Payroll (L10): two accountants may open the same employee, draft paycheck or pay run.
        typeof(Domain.Payroll.Employee), typeof(Domain.Payroll.Paycheck), typeof(Domain.Payroll.PayRun), typeof(Domain.Payroll.EmployeeBankAccount),
        typeof(Domain.Payroll.TimeOffPolicy), typeof(Domain.Payroll.TimeOffTaken),
        typeof(Item), typeof(Customer), typeof(Vendor), typeof(BankTransaction), typeof(BankDeposit),
        // Settings pages note the version when they open and check it when they save (2026-11-14).
        typeof(Company), typeof(EmailSettings), typeof(SignInSettings), typeof(OnlinePaymentSettings), typeof(OpenBook.Domain.Documents.DocumentReadingSettings), typeof(OpenBook.Domain.Documents.BillsMailbox),
        typeof(CollectionSettings), typeof(CommissionSettings), typeof(OpenBook.Domain.Nonprofit.GiftSettings), typeof(PurchasingSettings), typeof(AchSettings), typeof(PlaidSettings), typeof(TextSettings), typeof(BackupSchedule),
        typeof(FormDesign),
    ];

    /// <summary>Whether anything has been saved through this context, so an operation that then hit a conflict can't simply be run again.</summary>
    public bool HasSaved { get; internal set; }

    public void ForgetEarlierSaves() => HasSaved = false;

    /// <summary>The highest entry number added and not saved yet, so one save can hold several entries.</summary>
    internal long HighestStagedEntry { get; set; }

    /// <summary>Forgets everything loaded, changed or added.</summary>
    internal void Forget()
    {
        ChangeTracker.Clear();
        HighestStagedEntry = 0;
    }

    /// <summary>Any constant will do: advisory locks belong to the database, and OpenBook takes no other.</summary>
    private const long TurnLock = 0x4F70656E426F6F6B;

    private Guid? _turnTakenIn;

    /// <summary>
    /// Waits, inside the current transaction, for other turns and for saves of entries to finish, and makes the next
    /// ones wait until it's over. A SQLite transaction that isn't only reading has the file's one write lock from its
    /// start, so there's nothing to take; on PostgreSQL it's an advisory lock that the transaction's end releases.
    /// </summary>
    internal async Task TakeTurnAsync(CancellationToken ct)
    {
        if (Database.CurrentTransaction is not { } transaction || transaction.TransactionId == _turnTakenIn || !Database.IsNpgsql())
            return;
        try
        {
            await Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({TurnLock})", ct);
        }
        catch (Npgsql.NpgsqlException ex) when (ex.InnerException is TimeoutException)
        {
            throw Busy();
        }

        _turnTakenIn = transaction.TransactionId;
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        if (ChangeTracker.Entries<JournalEntry>().Any(e => e.State == EntityState.Added))
            throw new NotSupportedException("Journal entries must be saved with SaveChangesAsync.");
        foreach (var itemId in StockMovedItemIds())
            TouchItem(Items.Local.FirstOrDefault(i => i.Id == itemId) ?? Items.Find(itemId));
        BumpVersions();
        try
        {
            var written = base.SaveChanges(acceptAllChangesOnSuccess);
            HasSaved = true;
            return written;
        }
        catch (DbUpdateException ex) when (IsConflict(ex))
        {
            throw new ConcurrencyConflictException(ex);
        }
        catch (DbUpdateException ex) when (IsBusy(ex))
        {
            throw Busy();
        }
    }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        foreach (var itemId in StockMovedItemIds())
            TouchItem(Items.Local.FirstOrDefault(i => i.Id == itemId) ?? await Items.FindAsync([itemId], cancellationToken));
        BumpVersions();
        try
        {
            var written = await SaveAndSealAsync(acceptAllChangesOnSuccess, cancellationToken);
            HasSaved = true;
            return written;
        }
        catch (DbUpdateException ex) when (IsConflict(ex))
        {
            throw new ConcurrencyConflictException(ex);
        }
        catch (Exception ex) when (IsBusy(ex))
        {
            throw Busy();
        }
    }

    /// <summary>A long save holding a SQLite file's one write lock (a big import, say), past the wait for it.</summary>
    internal static bool IsBusy(Exception ex) =>
        (ex is DbUpdateException ? ex.InnerException : ex) is Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 5 or 6 };

    internal static Domain.Common.DomainException Busy() =>
        new("save.busy", "OpenBook is busy with a long job, such as an import, so this wasn't saved. Try again in a moment.");

    /// <summary>
    /// Collisions with another save, not mistakes in this one: a versioned row changed since it was read, or a unique
    /// number (an entry or document number) taken in between, which services check beforehand; on PostgreSQL also a
    /// serialization failure or deadlock.
    /// </summary>
    /// <summary>
    /// What the triggers say of a posted entry being voided. In a save it means someone else voided it since it was read
    /// (two people changing one invoice), so it's a conflict like a stale version.
    /// </summary>
    private const string EntryAlreadyVoided = "ledger: posted journal entries are immutable";

    private static bool IsConflict(DbUpdateException ex) =>
        ex is DbUpdateConcurrencyException
        || ex.InnerException is Microsoft.Data.Sqlite.SqliteException { SqliteExtendedErrorCode: 2067 or 1555 } // UNIQUE, PRIMARY KEY
        || ex.InnerException is Npgsql.PostgresException { SqlState: "23505" or "40001" or "40P01" }
        || ex.InnerException is Microsoft.Data.Sqlite.SqliteException or Npgsql.PostgresException && ex.InnerException.Message.Contains(EntryAlreadyVoided, StringComparison.Ordinal);

    /// <summary>
    /// Items gaining stock movements in this save. Stock is an append-only ledger, so taking the last units changes no
    /// existing row; the item's version is bumped instead, and two documents planned from the same stock (the item
    /// loaded before its movements were read) can't both save.
    /// </summary>
    private List<Guid> StockMovedItemIds() =>
        ChangeTracker.Entries<InventoryMovement>().Where(e => e.State == EntityState.Added).Select(e => e.Entity.ItemId).Distinct().ToList();

    private void TouchItem(Item? item)
    {
        if (item is not null && Entry(item) is { State: EntityState.Unchanged or EntityState.Modified } entry)
            entry.Property(VersionProperty).IsModified = true;
    }

    /// <summary>
    /// A change to an owned row is a change to its owner: what's used of a credit is summed from its applications, so
    /// applying it leaves the owner's own row as it was, and two people could spend one credit without this.
    /// </summary>
    private void TouchOwners()
    {
        // What's paid on a pledge is summed from its gifts: the same goes for it.
        // Listed first: asking for other entries below may detect changes, which would alter what's being enumerated.
        foreach (var gift in ChangeTracker.Entries<Domain.Nonprofit.Donation>().Where(e => e.State is EntityState.Added or EntityState.Modified && e.Entity.PledgeId is not null).ToList())
        {
            if (ChangeTracker.Entries<Domain.Nonprofit.Pledge>().FirstOrDefault(p => p.Entity.Id == gift.Entity.PledgeId) is { State: EntityState.Unchanged or EntityState.Modified } pledge)
                pledge.Property(VersionProperty).IsModified = true;
        }

        // What's used of a vendor deposit is summed from the bill payments made from it.
        foreach (var payment in ChangeTracker.Entries<BillPayment>().Where(e => e.State is EntityState.Added or EntityState.Modified && e.Entity.VendorDepositId is not null).ToList())
        {
            if (ChangeTracker.Entries<VendorDeposit>().FirstOrDefault(d => d.Entity.Id == payment.Entity.VendorDepositId) is { State: EntityState.Unchanged or EntityState.Modified } deposit)
                deposit.Property(VersionProperty).IsModified = true;
        }

        // A tick is a row of its own: finishing a reconciliation must notice one made meanwhile.
        foreach (var line in ChangeTracker.Entries<ReconciliationLine>().Where(e => e.State is EntityState.Added or EntityState.Deleted).ToList())
        {
            var reconciliation = (Guid?)line.Property("ReconciliationId").CurrentValue;
            if (ChangeTracker.Entries<Reconciliation>().FirstOrDefault(r => r.Entity.Id == reconciliation) is { State: EntityState.Unchanged or EntityState.Modified } tracked)
                tracked.Property(VersionProperty).IsModified = true;
        }

        var entries = ChangeTracker.Entries().ToList();
        var owners = new HashSet<(Type, object)>();
        foreach (var entry in entries)
        {
            if (entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted
                && entry.Metadata.FindOwnership() is { } ownership
                && ownership.PrincipalEntityType.FindProperty(VersionProperty) is not null
                && entry.Property(ownership.Properties[0].Name).CurrentValue is { } ownerId)
            {
                owners.Add((ownership.PrincipalEntityType.ClrType, ownerId));
            }
        }

        if (owners.Count == 0)
            return;
        foreach (var entry in entries)
        {
            if (entry.State is EntityState.Unchanged or EntityState.Modified
                && entry.Metadata.FindProperty(VersionProperty) is not null
                && owners.Contains((entry.Metadata.ClrType, entry.Property("Id").CurrentValue!)))
            {
                entry.Property(VersionProperty).IsModified = true;
            }
        }
    }

    private void BumpVersions()
    {
        TouchOwners();
        foreach (var entry in ChangeTracker.Entries())
        {
            if (entry.State == EntityState.Modified && entry.Metadata.FindProperty(VersionProperty) is not null)
            {
                var version = entry.Property(VersionProperty);
                version.CurrentValue = (int)version.OriginalValue! + 1;
            }
        }
    }

    private async Task<int> SaveAndSealAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken)
    {
        var newEntryIds = ChangeTracker.Entries<JournalEntry>()
            .Where(e => e.State == EntityState.Added)
            .Select(e => e.Entity.Id)
            .ToList();
        if (newEntryIds.Count == 0)
            return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);

        var ownTransaction = Database.CurrentTransaction is null
            ? await Database.BeginTransactionAsync(cancellationToken)
            : null;
        try
        {
            // Whoever holds the turn read the last entry number after everyone's earlier saves; none may come in between now.
            await TakeTurnAsync(cancellationToken);
            var written = await base.SaveChangesAsync(acceptAllChangesOnSuccess: false, cancellationToken);
            // In pieces: SQLite takes at most 32,766 values in a statement, and a large import has more entries than that.
            foreach (var part in newEntryIds.Chunk(5_000))
            {
                await JournalEntries
                    .IgnoreQueryFilters()
                    .Where(e => part.Contains(e.Id))
                    .ExecuteUpdateAsync(s => s.SetProperty(e => EF.Property<bool>(e, IsSealed), true), cancellationToken);
            }

            if (ownTransaction is not null)
                await ownTransaction.CommitAsync(cancellationToken);
            if (acceptAllChangesOnSuccess)
                ChangeTracker.AcceptAllChanges();
            return written;
        }
        finally
        {
            if (ownTransaction is not null)
                await ownTransaction.DisposeAsync();
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Account>(b =>
        {
            b.ToTable("Accounts");
            b.HasKey(a => a.Id);
            b.Property(a => a.Name).HasMaxLength(200);
            b.Property(a => a.Number).HasMaxLength(20);
            b.Property(a => a.Description).HasMaxLength(500);
            b.Property(a => a.Type).HasConversion<string>().HasMaxLength(30);
            b.Property(a => a.TaxLineKey).HasMaxLength(40);
            b.Property(a => a.ImportCode).HasMaxLength(20);
            b.HasIndex(a => a.Number).IsUnique();
            b.HasOne<Account>().WithMany().HasForeignKey(a => a.ParentId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<JournalEntry>(b =>
        {
            b.ToTable("JournalEntries");
            b.HasKey(e => e.Id);
            b.Property<bool>(IsSealed);
            b.HasQueryFilter(e => EF.Property<bool>(e, IsSealed));
            b.HasIndex(e => e.Number).IsUnique();
            b.HasIndex(e => e.Date);
            b.Property(e => e.Currency).HasConversion(c => c.Code, code => new Currency(code)).HasMaxLength(3);
            b.Property(e => e.Memo).HasMaxLength(1000);
            b.Property(e => e.Kind).HasConversion<string>().HasMaxLength(20);
            b.Property(e => e.Basis).HasConversion<string>().HasMaxLength(20);
            b.Property(e => e.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(e => e.Source).HasMaxLength(40);
            b.Property(e => e.VoidReason).HasMaxLength(500);
            b.Ignore(e => e.TotalDebits);
            b.Ignore(e => e.TotalCredits);

            // At most one reversal per entry: a second void is rejected by the database too.
            b.HasIndex(e => e.ReversesEntryId).IsUnique();
            b.HasOne<JournalEntry>().WithOne().HasForeignKey<JournalEntry>(e => e.ReversesEntryId).OnDelete(DeleteBehavior.Restrict);

            b.HasMany(e => e.Lines).WithOne().HasForeignKey("JournalEntryId").OnDelete(DeleteBehavior.Restrict);
            b.Navigation(e => e.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<JournalLine>(b =>
        {
            b.ToTable("JournalLines", t => t.HasCheckConstraint("CK_JournalLines_AmountMinor_NonZero", "\"AmountMinor\" <> 0"));
            b.HasKey(l => l.Id);

            // Stored as integer minor units so SUMs in SQL are exact on every provider.
            b.Property(l => l.Amount)
                .HasColumnName("AmountMinor")
                .HasConversion(MinorUnits);
            b.Property(l => l.Memo).HasMaxLength(1000);
            b.Ignore(l => l.Debit);
            b.Ignore(l => l.Credit);
            b.HasIndex("JournalEntryId", nameof(JournalLine.LineNumber)).IsUnique();
            b.HasIndex(l => l.AccountId);
            b.HasOne<Account>().WithMany().HasForeignKey(l => l.AccountId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<AuditRecord>(b =>
        {
            b.ToTable("AuditRecords");
            b.HasKey(r => r.Id);
            b.Property(r => r.Actor).HasMaxLength(200);
            b.Property(r => r.Action).HasConversion<string>().HasMaxLength(20);
            b.Property(r => r.EntityType).HasMaxLength(60);
            b.HasIndex(r => new { r.EntityType, r.EntityId });
        });

        // The tamper-evident chain over the audit log: append-only like it (triggers in the migration AuditChain).
        modelBuilder.Entity<AuditLink>(b =>
        {
            b.ToTable("AuditChain");
            b.HasKey(l => l.Position);
            b.Property(l => l.Position).ValueGeneratedNever();
            b.Property(l => l.Hash).HasMaxLength(64);
            b.HasIndex(l => l.AuditRecordId).IsUnique();
            b.HasOne<AuditRecord>().WithMany().HasForeignKey(l => l.AuditRecordId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Company>(b =>
        {
            b.ToTable("Companies");
            b.HasKey(c => c.Id);
            b.Property(c => c.Name).HasMaxLength(200);
            b.Property(c => c.LegalName).HasMaxLength(200);
            b.Property(c => c.BusinessType).HasConversion<string>().HasMaxLength(30);
            b.Property(c => c.HomeCurrency).HasConversion(c => c.Code, code => new Currency(code)).HasMaxLength(3);
            b.Property(c => c.Email).HasMaxLength(320);
            b.Property(c => c.Phone).HasMaxLength(50);
            b.Property(c => c.Address).HasMaxLength(1000);
            b.Property(c => c.DefaultReportBasis).HasConversion<string>().HasMaxLength(20);
            b.Property(c => c.Edition).HasConversion<string>().HasMaxLength(30);
            b.Property(c => c.DefaultViewMode).HasConversion<string>().HasMaxLength(20);
            b.Property(c => c.TimeZoneId).HasMaxLength(64);
            b.Property(c => c.Region).HasMaxLength(10);
            b.Ignore(c => c.TimeZone);
            b.Property(c => c.ClosingPasswordHash).HasMaxLength(500);
            b.Property(c => c.PriceRounding).HasConversion<string>().HasMaxLength(20);
            b.Property(c => c.LocationLabel).HasMaxLength(30);
        });

        modelBuilder.Entity<BackupSchedule>(b =>
        {
            b.ToTable("BackupSchedules");
            b.HasKey(s => s.Id);
            b.Property(s => s.Id).ValueGeneratedNever();
            b.Property(s => s.Frequency).HasConversion<string>().HasMaxLength(20);
            b.Property(s => s.Weekday).HasConversion<string>().HasMaxLength(20);
            b.Property(s => s.Destination).HasConversion<string>().HasMaxLength(20);
            b.Property(s => s.FolderPath).HasMaxLength(500);
            b.Property(s => s.ServiceUrl).HasMaxLength(300);
            b.Property(s => s.Region).HasMaxLength(50);
            b.Property(s => s.Bucket).HasMaxLength(63);
            b.Property(s => s.Prefix).HasMaxLength(200);
            b.Property(s => s.AccessKeyId).HasMaxLength(128);
            b.Property(s => s.ProtectedSecretKey).HasMaxLength(2000);
            b.Property(s => s.LastFileName).HasMaxLength(200);
            b.Property(s => s.LastError).HasMaxLength(1000);
        });

        // Not Versioned: renewing the token, as any email may, mustn't make someone's open settings page stale.
        modelBuilder.Entity<MicrosoftMailSignIn>(b =>
        {
            b.ToTable("MicrosoftMail");
            b.HasKey(m => m.Purpose);
            b.Property(m => m.Purpose).HasConversion<string>().HasMaxLength(20);
            b.Property(m => m.ClientId).HasMaxLength(40);
            b.Property(m => m.Tenant).HasMaxLength(100);
            b.Property(m => m.ProtectedSecret).HasMaxLength(2000);
            b.Property(m => m.Mailbox).HasMaxLength(320);
            b.Ignore(m => m.HasApp);
            b.Ignore(m => m.IsConnected);
        });

        modelBuilder.Entity<EmailSettings>(b =>
        {
            b.ToTable("EmailSettings");
            b.HasKey(s => s.Id);
            b.Property(s => s.Id).ValueGeneratedNever();
            b.Property(s => s.Delivery).HasConversion<string>().HasMaxLength(20);
            b.Property(s => s.Security).HasConversion<string>().HasMaxLength(20);
            b.Property(s => s.SignIn).HasConversion<string>().HasMaxLength(20);
            b.Property(s => s.Host).HasMaxLength(255);
            b.Property(s => s.Username).HasMaxLength(320);
            b.Property(s => s.ProtectedPassword).HasMaxLength(2000);
            b.Property(s => s.FromAddress).HasMaxLength(320);
            b.Property(s => s.FromName).HasMaxLength(200);
            b.Property(s => s.BccAddress).HasMaxLength(320);
            b.Property(s => s.LinkAddress).HasMaxLength(300);
            b.Ignore(s => s.IsConfigured);
        });

        modelBuilder.Entity<BankTransaction>(b =>
        {
            b.ToTable("BankTransactions");
            b.HasKey(t => t.Id);
            b.Property(t => t.Kind).HasConversion<string>().HasMaxLength(20);
            b.Property(t => t.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(t => t.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
            b.Property(t => t.Payee).HasMaxLength(200);
            b.Property(t => t.Reference).HasMaxLength(30);
            b.Property(t => t.Memo).HasMaxLength(1000);
            b.Ignore(t => t.SignedAmount);
            b.HasIndex(t => new { t.AccountId, t.Date });
            b.HasIndex(t => t.JournalEntryId).IsUnique();
            b.HasIndex(t => t.ImportBatchId);
            b.HasOne<Vendor>().WithMany().HasForeignKey(t => t.VendorId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(t => t.AccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(t => t.TransferAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(t => t.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<BankFeedItem>(b =>
        {
            b.ToTable("BankFeedItems");
            b.HasKey(i => i.Id);
            b.Property(i => i.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
            b.Property(i => i.Payee).HasMaxLength(200);
            b.Property(i => i.Reference).HasMaxLength(30);
            b.Property(i => i.Memo).HasMaxLength(1000);
            b.Property(i => i.FitId).HasMaxLength(255);
            b.Property(i => i.DedupeKey).HasMaxLength(600);
            b.Property(i => i.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(i => i.ResolvedBy).HasMaxLength(100);
            b.Ignore(i => i.IsMoneyIn);
            // The same statement line can't be queued twice for an account.
            b.HasIndex(i => new { i.AccountId, i.DedupeKey }).IsUnique();
            b.HasIndex(i => new { i.AccountId, i.Status });
            b.HasOne<Account>().WithMany().HasForeignKey(i => i.AccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<BankTransaction>().WithMany().HasForeignKey(i => i.BankTransactionId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(i => i.MatchedJournalEntryId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<BankRule>().WithMany().HasForeignKey(i => i.RuleId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(i => i.MoreEntries, m =>
            {
                m.ToTable("BankFeedItemEntries");
                m.Property<Guid>("BankFeedItemId");
                m.WithOwner().HasForeignKey("BankFeedItemId");
                m.HasKey("BankFeedItemId", nameof(BankFeedMatch.JournalEntryId));
                m.HasIndex(x => x.JournalEntryId);
                m.HasOne<JournalEntry>().WithMany().HasForeignKey(x => x.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(i => i.MoreEntries).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<BankConnection>(b =>
        {
            b.ToTable("BankConnections");
            b.HasKey(c => c.Id);
            b.Property(c => c.Provider).HasConversion<string>().HasMaxLength(20);
            b.Property(c => c.Name).HasMaxLength(BankConnection.MaxNameLength);
            b.Property(c => c.ProtectedAccess).HasMaxLength(4000);
            b.Property(c => c.LastError).HasMaxLength(1000);
            b.OwnsMany(c => c.Accounts, a =>
            {
                a.ToTable("BankConnectionAccounts");
                a.WithOwner().HasForeignKey(x => x.ConnectionId);
                a.HasKey(x => new { x.ConnectionId, x.RemoteId });
                a.Property(x => x.RemoteId).HasMaxLength(200);
                a.Property(x => x.Name).HasMaxLength(200);
                a.Property(x => x.Institution).HasMaxLength(200);
                a.Property(x => x.Currency).HasMaxLength(10);
                a.Property(x => x.Balance).HasColumnName("BalanceMinor").HasConversion(NullableMinorUnits);
                a.HasIndex(x => x.AccountId);
                a.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(c => c.Accounts).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<PlaidSettings>(b =>
        {
            b.ToTable("PlaidSettings");
            b.HasKey(s => s.Id);
            b.Property(s => s.ClientId).HasMaxLength(OpenBook.Domain.Banking.PlaidSettings.MaxClientIdLength);
            b.Property(s => s.ProtectedSecret).HasMaxLength(2000);
            b.Property(s => s.Environment).HasConversion<string>().HasMaxLength(20);
        });

        modelBuilder.Entity<PettyCashFund>(b =>
        {
            b.ToTable("PettyCashFunds");
            b.HasKey(f => f.Id);
            b.Property(f => f.FloatAmount).HasColumnName("FloatMinor").HasConversion(MinorUnits);
            b.Property(f => f.Custodian).HasMaxLength(100);
            b.HasIndex(f => f.AccountId).IsUnique();
            b.HasOne<Account>().WithMany().HasForeignKey(f => f.AccountId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<CashCount>(b =>
        {
            b.ToTable("CashCounts");
            b.HasKey(c => c.Id);
            b.Property(c => c.Counted).HasColumnName("CountedMinor").HasConversion(MinorUnits);
            b.Property(c => c.BookBalance).HasColumnName("BookBalanceMinor").HasConversion(MinorUnits);
            b.Ignore(c => c.Difference);
            b.Property(c => c.Breakdown).HasMaxLength(1000);
            b.Property(c => c.Note).HasMaxLength(500);
            b.Property(c => c.CountedBy).HasMaxLength(100);
            b.HasIndex(c => new { c.FundId, c.Date });
            b.HasOne<PettyCashFund>().WithMany().HasForeignKey(c => c.FundId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<BankTransaction>().WithMany().HasForeignKey(c => c.AdjustmentTransactionId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Filing1099>(b =>
        {
            b.ToTable("Filings1099");
            b.HasKey(f => f.Id);
            b.Property(f => f.Box).HasConversion<string>().HasMaxLength(40);
            b.Property(f => f.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
            b.Property(f => f.FiledBy).HasMaxLength(100);
            b.HasIndex(f => new { f.Year, f.VendorId }).IsUnique();
            b.HasOne<Vendor>().WithMany().HasForeignKey(f => f.VendorId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Prior1099Payment>(b =>
        {
            b.ToTable("Prior1099Payments");
            b.HasKey(p => p.Id);
            b.Property(p => p.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
            b.Property(p => p.Note).HasMaxLength(200);
            b.Property(p => p.EnteredBy).HasMaxLength(100);
            b.HasIndex(p => new { p.Year, p.VendorId }).IsUnique();
            b.HasOne<Vendor>().WithMany().HasForeignKey(p => p.VendorId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PositivePaySettings>(b =>
        {
            b.ToTable("PositivePaySettings");
            b.HasKey(s => s.AccountId);
            b.Property(s => s.BankAccountNumber).HasMaxLength(34);
            b.Property(s => s.DateFormat).HasConversion<string>().HasMaxLength(30);
            b.HasOne<Account>().WithMany().HasForeignKey(s => s.AccountId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<BankCsvLayout>(b =>
        {
            b.ToTable("BankCsvLayouts");
            b.HasKey(l => l.AccountId);
            b.Property(l => l.Shape).HasMaxLength(BankCsvLayout.MaxShape);
            b.Property(l => l.DateOrder).HasMaxLength(20);
            b.Ignore(l => l.Columns);
            b.HasOne<Account>().WithMany().HasForeignKey(l => l.AccountId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Segment>(b =>
        {
            b.ToTable("Segments");
            b.HasKey(s => s.Id);
            b.Property(s => s.Kind).HasConversion<string>().HasMaxLength(20);
            b.Property(s => s.Name).HasMaxLength(100);
            b.Property(s => s.FunctionalArea).HasConversion<string>().HasMaxLength(30);
            b.HasIndex(s => new { s.Kind, s.ParentId, s.Name });
            b.HasOne<Segment>().WithMany().HasForeignKey(s => s.ParentId).OnDelete(DeleteBehavior.Restrict);
        });

        // Beside the ledger, not in it: posted lines stay immutable while segments can be reclassified.
        modelBuilder.Entity<LineSegment>(b =>
        {
            b.ToTable("LineSegments");
            b.HasKey(s => s.JournalLineId);
            b.Ignore(s => s.IsEmpty);
            b.HasIndex(s => s.JournalEntryId);
            b.HasIndex(s => s.ClassId);
            b.HasIndex(s => s.LocationId);
            b.HasOne<JournalLine>().WithOne().HasForeignKey<LineSegment>(s => s.JournalLineId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(s => s.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Segment>().WithMany().HasForeignKey(s => s.ClassId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Segment>().WithMany().HasForeignKey(s => s.LocationId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<EntryTag>(b =>
        {
            b.ToTable("EntryTags");
            b.HasKey(t => new { t.JournalEntryId, t.TagId });
            b.HasIndex(t => t.TagId);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(t => t.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Segment>().WithMany().HasForeignKey(t => t.TagId).OnDelete(DeleteBehavior.Restrict);
        });

        foreach (var document in new[] { typeof(Invoice), typeof(SalesReceipt), typeof(CreditMemo), typeof(Estimate), typeof(Bill), typeof(VendorCredit), typeof(BankTransaction) })
            modelBuilder.Entity(document).HasOne(typeof(Segment)).WithMany().HasForeignKey("LocationId").OnDelete(DeleteBehavior.Restrict);

        foreach (var document in new[] { typeof(Invoice), typeof(SalesReceipt), typeof(CreditMemo), typeof(Bill) })
            modelBuilder.Entity(document).HasOne(typeof(Warehouse)).WithMany().HasForeignKey("WarehouseId").OnDelete(DeleteBehavior.Restrict);

        foreach (var document in new[] { typeof(Invoice), typeof(SalesReceipt), typeof(CreditMemo) })
            modelBuilder.Entity(document).HasOne(typeof(OpenBook.Domain.Projects.Worker)).WithMany().HasForeignKey(nameof(Invoice.SalesRepId)).OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Budget>(b =>
        {
            b.ToTable("Budgets");
            b.HasKey(x => x.Id);
            b.Property(x => x.Name).HasMaxLength(100);
            b.HasIndex(x => x.Name).IsUnique();
            b.HasOne<Segment>().WithMany().HasForeignKey(x => x.ClassId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Segment>().WithMany().HasForeignKey(x => x.LocationId).OnDelete(DeleteBehavior.Restrict);
            b.Ignore(x => x.FiscalYearEnd);
            b.OwnsMany(x => x.Lines, l =>
            {
                l.ToTable("BudgetLines");
                l.WithOwner().HasForeignKey("BudgetId");
                l.HasKey("BudgetId", nameof(BudgetLine.AccountId), nameof(BudgetLine.Period));
                l.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
                l.HasIndex(x => x.AccountId);
                l.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(x => x.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<SavedReport>(b =>
        {
            b.ToTable("SavedReports");
            b.HasKey(x => x.Id);
            b.Property(x => x.Name).HasMaxLength(100);
            b.HasIndex(x => x.Name).IsUnique();
            b.Property(x => x.ReportKey).HasMaxLength(40);
            b.Property(x => x.Query).HasMaxLength(SavedReport.MaxQueryLength);
            b.Property(x => x.CreatedBy).HasMaxLength(100);
        });

        modelBuilder.Entity<TaxAgency>(b =>
        {
            b.ToTable("TaxAgencies");
            b.HasKey(a => a.Id);
            b.Property(a => a.Name).HasMaxLength(100);
            b.HasIndex(a => a.Name).IsUnique();
            b.Property(a => a.RegistrationNumber).HasMaxLength(50);
            b.Property(a => a.FilingFrequency).HasConversion<string>().HasMaxLength(20);
            b.HasIndex(a => a.LiabilityAccountId).IsUnique();
            b.HasOne<Account>().WithMany().HasForeignKey(a => a.LiabilityAccountId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<TaxRate>(b =>
        {
            b.ToTable("TaxRates");
            b.HasKey(r => r.Id);
            b.Property(r => r.Name).HasMaxLength(100);
            b.Property(r => r.AreaKey).HasMaxLength(20);
            b.HasIndex(r => r.Name).IsUnique();
            b.Property(r => r.Percent).HasColumnName("PercentTenThousandths").HasConversion(TenThousandths);
            b.HasOne<TaxAgency>().WithMany().HasForeignKey(r => r.AgencyId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(r => r.Changes, c =>
            {
                c.ToTable("TaxRateChanges");
                c.WithOwner().HasForeignKey("TaxRateId");
                c.HasKey("TaxRateId", nameof(TaxRateChange.EffectiveFrom));
                c.Property(x => x.Percent).HasColumnName("PercentTenThousandths").HasConversion(TenThousandths);
            });
            b.Navigation(r => r.Changes).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<TaxCode>(b =>
        {
            b.ToTable("TaxCodes");
            b.HasKey(c => c.Id);
            b.Property(c => c.Name).HasMaxLength(100);
            b.HasIndex(c => c.Name).IsUnique();
            b.Property(c => c.Description).HasMaxLength(500);
            b.Ignore(c => c.RateIds);
            b.Ignore(c => c.IsCombined);
            b.OwnsMany(c => c.Rates, r =>
            {
                r.ToTable("TaxCodeRates");
                r.WithOwner().HasForeignKey("TaxCodeId");
                r.HasKey("TaxCodeId", nameof(TaxCodeRate.Position));
                r.HasIndex(x => x.TaxRateId);
                r.HasOne<TaxRate>().WithMany().HasForeignKey(x => x.TaxRateId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(c => c.Rates).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<SalesTaxFiling>(b =>
        {
            b.ToTable("SalesTaxFilings");
            b.HasKey(f => f.Id);
            b.Property(f => f.Id).ValueGeneratedNever();
            b.Property(f => f.AmountReported).HasColumnName("AmountReportedMinor").HasConversion(MinorUnits);
            b.Property(f => f.Reference).HasMaxLength(SalesTaxFiling.MaxReferenceLength);
            b.Property(f => f.FiledBy).HasMaxLength(100);
            b.HasIndex(f => new { f.AgencyId, f.PeriodTo }).IsUnique();
            b.HasOne<TaxAgency>().WithMany().HasForeignKey(f => f.AgencyId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<UseTax>(b =>
        {
            b.ToTable("UseTaxes");
            b.HasKey(u => u.Id);
            b.Property(u => u.Id).ValueGeneratedNever();
            b.Property(u => u.Kind).HasConversion<string>().HasMaxLength(20);
            b.Property(u => u.Taxable).HasColumnName("TaxableMinor").HasConversion(MinorUnits);
            b.HasIndex(u => u.DocumentId).IsUnique();
            b.HasIndex(u => u.Date);
            b.HasOne<TaxCode>().WithMany().HasForeignKey(u => u.TaxCodeId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(u => u.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(u => u.Lines, l =>
            {
                l.ToTable("UseTaxLines");
                l.WithOwner().HasForeignKey("UseTaxId");
                l.HasKey("UseTaxId", nameof(UseTaxLine.Position));
                l.Property(x => x.RateName).HasMaxLength(100);
                l.Property(x => x.Percent).HasColumnName("PercentTenThousandths").HasConversion(TenThousandths);
                l.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
                l.HasOne<TaxRate>().WithMany().HasForeignKey(x => x.TaxRateId).OnDelete(DeleteBehavior.Restrict);
                l.HasOne<Account>().WithMany().HasForeignKey(x => x.LiabilityAccountId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(u => u.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<SalesTaxPayment>(b =>
        {
            b.ToTable("SalesTaxPayments");
            b.HasKey(p => p.Id);
            b.Property(p => p.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
            b.Property(p => p.Adjustment).HasColumnName("AdjustmentMinor").HasConversion(MinorUnits);
            b.Property(p => p.Reference).HasMaxLength(30);
            b.Property(p => p.Memo).HasMaxLength(1000);
            b.Property(p => p.Status).HasConversion<string>().HasMaxLength(20);
            b.Ignore(p => p.LiabilitySettled);
            b.HasIndex(p => new { p.AgencyId, p.Date });
            b.HasIndex(p => p.JournalEntryId).IsUnique();
            b.HasOne<TaxAgency>().WithMany().HasForeignKey(p => p.AgencyId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(p => p.PaymentAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(p => p.LiabilityAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(p => p.AdjustmentAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(p => p.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<BankRule>(b =>
        {
            b.ToTable("BankRules");
            b.HasKey(r => r.Id);
            b.Property(r => r.Name).HasMaxLength(100);
            b.Property(r => r.Contains).HasMaxLength(200);
            b.Property(r => r.Payee).HasMaxLength(200);
            b.Property(r => r.Direction).HasConversion<string>().HasMaxLength(20);
            b.Property(r => r.MinAmount).HasColumnName("MinAmountMinor").HasConversion(NullableMinorUnits);
            b.Property(r => r.MaxAmount).HasColumnName("MaxAmountMinor").HasConversion(NullableMinorUnits);
            b.HasOne<Account>().WithMany().HasForeignKey(r => r.AccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(r => r.CategoryAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Vendor>().WithMany().HasForeignKey(r => r.VendorId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(r => r.Splits, x =>
            {
                x.ToTable("BankRuleSplits");
                x.WithOwner().HasForeignKey("BankRuleId");
                x.HasKey("BankRuleId", nameof(BankRuleSplit.Position));
                x.Property(s => s.Position).ValueGeneratedNever();
                x.Property(s => s.Percent).HasColumnName("PercentTenThousandths").HasConversion(TenThousandths);
                x.HasOne<Account>().WithMany().HasForeignKey(s => s.AccountId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(r => r.Splits).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<Reconciliation>(b =>
        {
            b.ToTable("Reconciliations");
            b.HasKey(r => r.Id);
            b.Property(r => r.StatementEndingBalance).HasColumnName("StatementEndingBalanceMinor").HasConversion(MinorUnits);
            b.Property(r => r.BeginningBalance).HasColumnName("BeginningBalanceMinor").HasConversion(MinorUnits);
            b.Property(r => r.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(r => r.StartedBy).HasMaxLength(200);
            b.Property(r => r.CompletedBy).HasMaxLength(200);
            b.HasIndex(r => new { r.AccountId, r.StatementDate });
            b.HasIndex(r => r.AccountId).IsUnique().HasFilter("\"Status\" = 'InProgress'").HasDatabaseName("IX_Reconciliations_OneInProgress");
            b.HasOne<Account>().WithMany().HasForeignKey(r => r.AccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasMany(r => r.Lines).WithOne().HasForeignKey("ReconciliationId").OnDelete(DeleteBehavior.Cascade);
            b.Navigation(r => r.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<ReconciliationLine>(b =>
        {
            b.ToTable("ReconciliationLines");
            b.Property<Guid>("ReconciliationId");
            b.HasKey("ReconciliationId", nameof(ReconciliationLine.JournalLineId));
            // A ledger line is ticked in at most one reconciliation.
            b.HasIndex(l => l.JournalLineId).IsUnique();
            b.HasOne<JournalLine>().WithMany().HasForeignKey(l => l.JournalLineId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<RecurringEntry>(b =>
        {
            b.ToTable("RecurringEntries");
            b.Property(r => r.Tags).HasMaxLength(800);
            b.Ignore(r => r.TagIds);
            b.HasOne<Segment>().WithMany().HasForeignKey(r => r.LocationId).OnDelete(DeleteBehavior.Restrict);
            b.HasKey(r => r.Id);
            b.Property(r => r.Name).HasMaxLength(100);
            b.Property(r => r.Memo).HasMaxLength(1000);
            b.Property(r => r.Basis).HasConversion<string>().HasMaxLength(20);
            b.Property(r => r.Frequency).HasConversion<string>().HasMaxLength(20);
            b.Ignore(r => r.NextDate);
            b.OwnsMany(r => r.Lines, l =>
            {
                l.ToTable("RecurringEntryLines");
                l.HasOne<Segment>().WithMany().HasForeignKey(x => x.ClassId).OnDelete(DeleteBehavior.Restrict);
                l.WithOwner().HasForeignKey("RecurringEntryId");
                l.HasKey("RecurringEntryId", nameof(RecurringEntryLine.LineNumber));
                l.Property(x => x.Debit).HasColumnName("DebitMinor").HasConversion(MinorUnits);
                l.Property(x => x.Credit).HasColumnName("CreditMinor").HasConversion(MinorUnits);
                l.Property(x => x.Memo).HasMaxLength(1000);
                l.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(r => r.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        ConfigureSales(modelBuilder);
        ConfigurePurchases(modelBuilder);

        modelBuilder.Entity<User>(b =>
        {
            b.ToTable("Users");
            b.HasKey(u => u.Id);
            b.Property(u => u.Username).HasMaxLength(64);
            b.HasIndex(u => u.Username).IsUnique();
            b.Property(u => u.PasswordHash).HasMaxLength(500);
            b.Property(u => u.SecurityStamp).HasMaxLength(64);
            b.Property(u => u.Role).HasConversion<string>().HasMaxLength(20);
            b.Property(u => u.ProtectedTwoFactorSecret).HasMaxLength(2000);
            b.Property(u => u.RecoveryCodeHashes).HasMaxLength(1000);
            b.Property(u => u.Email).HasMaxLength(320);
            b.HasIndex(u => u.Email).IsUnique();
            b.Property(u => u.ExternalLogin).HasMaxLength(User.MaxExternalLoginLength);
            b.HasIndex(u => u.ExternalLogin).IsUnique();
            // No foreign key: adding one would have EF rebuild the table on SQLite. An employee is never deleted once paid.
            b.HasIndex(u => u.EmployeeId).IsUnique();
            b.HasOne<PermissionSet>().WithMany().HasForeignKey(u => u.PermissionSetId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PermissionSet>(b =>
        {
            b.ToTable("PermissionSets");
            b.HasKey(s => s.Id);
            b.Property(s => s.Name).HasMaxLength(PermissionSet.MaxNameLength);
            b.Property(s => s.Description).HasMaxLength(200);
            b.Property(s => s.Levels).HasMaxLength(500);
            b.Ignore(s => s.LevelMap);
            b.Ignore(s => s.Highest);
            b.Property(s => s.MaxDiscountPercent).HasColumnName("MaxDiscountPercentTenThousandths").HasConversion(NullableTenThousandths);
        });

        modelBuilder.Entity<UserInvite>(b =>
        {
            b.ToTable("UserInvites");
            b.HasKey(i => i.Id);
            b.Property(i => i.Email).HasMaxLength(320);
            b.HasIndex(i => i.Email);
            b.Property(i => i.Name).HasMaxLength(100);
            b.Property(i => i.Role).HasConversion<string>().HasMaxLength(20);
            b.Property(i => i.TokenHash).HasMaxLength(64);
            b.HasIndex(i => i.TokenHash).IsUnique();
            b.Property(i => i.InvitedBy).HasMaxLength(100);
            b.Property(i => i.Status).HasConversion<string>().HasMaxLength(20);
            b.HasOne<User>().WithMany().HasForeignKey(i => i.UserId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<PermissionSet>().WithMany().HasForeignKey(i => i.PermissionSetId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SignInSettings>(b =>
        {
            b.ToTable("SignInSettings");
            b.HasKey(s => s.Id);
            b.Property(s => s.TwoFactorRequiredFrom).HasConversion<string>().HasMaxLength(20);
            b.Property(s => s.SsoProvider).HasConversion<string>().HasMaxLength(20);
            b.Property(s => s.SsoTenant).HasMaxLength(100);
            b.Property(s => s.SsoAuthority).HasMaxLength(300);
            b.Property(s => s.SsoClientId).HasMaxLength(200);
            b.Property(s => s.ProtectedSsoClientSecret).HasMaxLength(2000);
            b.Property(s => s.SsoButtonLabel).HasMaxLength(60);
            b.Property(s => s.DeviceRule).HasConversion<string>().HasMaxLength(30);
            b.Property(s => s.TrustedNetworks).HasMaxLength(NetworkList.MaxLength);
            b.Ignore(s => s.TrustedNetworkList);
            b.Ignore(s => s.Authority);
            b.Ignore(s => s.ButtonText);
            b.Ignore(s => s.IsSsoReady);
        });

        modelBuilder.Entity<Note>(b =>
        {
            b.ToTable("Notes");
            b.HasKey(n => n.Id);
            b.Property(n => n.EntityType).HasMaxLength(40);
            b.Property(n => n.Text).HasMaxLength(Note.MaxLength);
            b.Property(n => n.CreatedBy).HasMaxLength(100);
            b.HasIndex(n => new { n.EntityType, n.EntityId });
        });

        modelBuilder.Entity<UserPasskey>(b =>
        {
            b.ToTable("UserPasskeys");
            b.HasKey(p => p.Id);
            b.Property(p => p.CredentialId).HasMaxLength(UserPasskey.MaxCredentialIdLength);
            b.HasIndex(p => p.CredentialId).IsUnique();
            b.Property(p => p.Name).HasMaxLength(60);
            b.Property(p => p.Site).HasMaxLength(255);
            b.Property(p => p.ApprovedBy).HasMaxLength(100);
            b.Ignore(p => p.IsApproved);
            b.HasIndex(p => p.UserId);
            b.HasOne<User>().WithMany().HasForeignKey(p => p.UserId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<UserSession>(b =>
        {
            b.ToTable("UserSessions");
            b.HasKey(s => s.Id);
            b.Property(s => s.SecurityStamp).HasMaxLength(64);
            b.Property(s => s.Device).HasMaxLength(200);
            b.Property(s => s.Address).HasMaxLength(45);
            b.HasIndex(s => s.UserId);
            b.HasOne<User>().WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Restrict);
            // Removing a passkey leaves its sessions without one, so they no longer count as an approved device.
            b.HasIndex(s => s.PasskeyId);
            b.HasOne<UserPasskey>().WithMany().HasForeignKey(s => s.PasskeyId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<ApiKey>(b =>
        {
            b.ToTable("ApiKeys");
            b.HasKey(k => k.Id);
            b.Property(k => k.Name).HasMaxLength(100);
            b.Property(k => k.TokenHash).HasMaxLength(64);
            b.HasIndex(k => k.TokenHash).IsUnique();
            b.Property(k => k.Hint).HasMaxLength(20);
            b.HasIndex(k => k.UserId);
            b.HasOne<User>().WithMany().HasForeignKey(k => k.UserId).OnDelete(DeleteBehavior.Restrict);
            b.Property(k => k.Scopes).HasMaxLength(500);
            b.Ignore(k => k.ScopeList);
            b.Property(k => k.AllowedNetworks).HasMaxLength(NetworkList.MaxLength);
            b.Property(k => k.LastUsedAddress).HasMaxLength(45);
        });

        modelBuilder.Entity<WebhookSubscription>(b =>
        {
            b.ToTable("WebhookSubscriptions");
            b.HasKey(s => s.Id);
            b.Property(s => s.Url).HasMaxLength(500);
            b.Property(s => s.Description).HasMaxLength(200);
            b.Property(s => s.Events).HasMaxLength(2000);
            b.Property(s => s.ProtectedSecret).HasMaxLength(2000);
        });

        modelBuilder.Entity<WebhookDelivery>(b =>
        {
            b.ToTable("WebhookDeliveries");
            b.HasKey(d => d.Id);
            b.Property(d => d.EventType).HasMaxLength(100);
            b.Property(d => d.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(d => d.LastError).HasMaxLength(500);
            b.HasIndex(d => new { d.Status, d.NextAttemptAt });
            b.HasIndex(d => new { d.SubscriptionId, d.CreatedAt });
            b.HasOne<WebhookSubscription>().WithMany().HasForeignKey(d => d.SubscriptionId).OnDelete(DeleteBehavior.Cascade);
        });

        foreach (var type in Versioned)
            modelBuilder.Entity(type).Property<int>(VersionProperty).IsConcurrencyToken();

        FilterByCustomer(modelBuilder);
    }

    /// <summary>
    /// Customers, and the sales records made out to one, that someone limited to their own customers can't reach are
    /// left out of every query, as if they didn't exist (<c>docs/dev/security.md</c>, Customer scope). Numbers shared by
    /// everyone's documents and names that must be unique read past it (<c>IgnoreQueryFilters([CustomerFilter])</c>).
    /// </summary>
    private void FilterByCustomer(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Customer>().HasQueryFilter(CustomerFilter, Detached<Customer>(c => !_customersLimited || _reachableCustomers.Contains(c.Id)));
        modelBuilder.Entity<Invoice>().HasQueryFilter(CustomerFilter, Detached<Invoice>(d => !_customersLimited || _reachableCustomers.Contains(d.CustomerId)));
        modelBuilder.Entity<SalesReceipt>().HasQueryFilter(CustomerFilter, Detached<SalesReceipt>(d => !_customersLimited || d.CustomerId == null || _reachableCustomers.Contains(d.CustomerId.Value)));
        modelBuilder.Entity<CustomerPayment>().HasQueryFilter(CustomerFilter, Detached<CustomerPayment>(d => !_customersLimited || _reachableCustomers.Contains(d.CustomerId)));
        modelBuilder.Entity<Estimate>().HasQueryFilter(CustomerFilter, Detached<Estimate>(d => !_customersLimited || _reachableCustomers.Contains(d.CustomerId)));
        modelBuilder.Entity<CreditMemo>().HasQueryFilter(CustomerFilter, Detached<CreditMemo>(d => !_customersLimited || _reachableCustomers.Contains(d.CustomerId)));
        modelBuilder.Entity<CustomerRefund>().HasQueryFilter(CustomerFilter, Detached<CustomerRefund>(d => !_customersLimited || _reachableCustomers.Contains(d.CustomerId)));
        modelBuilder.Entity<BadDebtWriteOff>().HasQueryFilter(CustomerFilter, Detached<BadDebtWriteOff>(d => !_customersLimited || _reachableCustomers.Contains(d.CustomerId)));
        modelBuilder.Entity<SalesOrder>().HasQueryFilter(CustomerFilter, Detached<SalesOrder>(d => !_customersLimited || _reachableCustomers.Contains(d.CustomerId)));
        modelBuilder.Entity<ReturnAuthorization>().HasQueryFilter(CustomerFilter, Detached<ReturnAuthorization>(d => !_customersLimited || _reachableCustomers.Contains(d.CustomerId)));
        modelBuilder.Entity<CustomerItem>().HasQueryFilter(CustomerFilter, Detached<CustomerItem>(d => !_customersLimited || _reachableCustomers.Contains(d.CustomerId)));
        modelBuilder.Entity<Retainer>().HasQueryFilter(CustomerFilter, Detached<Retainer>(d => !_customersLimited || _reachableCustomers.Contains(d.CustomerId)));
        modelBuilder.Entity<RecurringInvoice>().HasQueryFilter(CustomerFilter, Detached<RecurringInvoice>(d => !_customersLimited || _reachableCustomers.Contains(d.CustomerId)));
        modelBuilder.Entity<BillableExpense>().HasQueryFilter(CustomerFilter, Detached<BillableExpense>(d => !_customersLimited || _reachableCustomers.Contains(d.CustomerId)));
        modelBuilder.Entity<PortalAccess>().HasQueryFilter(CustomerFilter, Detached<PortalAccess>(d => !_customersLimited || _reachableCustomers.Contains(d.CustomerId)));
        modelBuilder.Entity<DocumentLink>().HasQueryFilter(CustomerFilter, Detached<DocumentLink>(d => !_customersLimited || _reachableCustomers.Contains(d.CustomerId)));
        modelBuilder.Entity<SavedCard>().HasQueryFilter(CustomerFilter, Detached<SavedCard>(d => !_customersLimited || _reachableCustomers.Contains(d.CustomerId)));
        modelBuilder.Entity<CardCharge>().HasQueryFilter(CustomerFilter, Detached<CardCharge>(d => !_customersLimited || _reachableCustomers.Contains(d.CustomerId)));
        modelBuilder.Entity<OpenBook.Domain.Documents.CheckPayerLink>().HasQueryFilter(CustomerFilter, Detached<OpenBook.Domain.Documents.CheckPayerLink>(d => !_customersLimited || _reachableCustomers.Contains(d.CustomerId)));
    }

    /// <summary>
    /// A customer filter without this context in it. A filter reads this context's fields, so the lambda holds the context
    /// that built the model, and EF keeps the model for the life of the process: that context, and through its options the
    /// whole web app it came from, stayed in memory after the app was disposed (<c>HostLeakTests</c>). EF puts the context
    /// running each query in place of anything of the context's type in a filter (by type, not by value), so a typed null
    /// works the same and holds nothing.
    /// </summary>
    private Expression<Func<T, bool>> Detached<T>(Expression<Func<T, bool>> filter) =>
        (Expression<Func<T, bool>>)new DetachContext(this).Visit(filter);

    private sealed class DetachContext(DbContext context) : ExpressionVisitor
    {
        protected override Expression VisitConstant(ConstantExpression node) =>
            ReferenceEquals(node.Value, context) ? Expression.Constant(null, node.Type) : node;
    }

    private static void ConfigureAssets(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<OpenBook.Domain.Assets.FixedAsset>(b =>
        {
            b.ToTable("FixedAssets");
            b.HasKey(a => a.Id);
            b.Property(a => a.Name).HasMaxLength(200);
            b.Property(a => a.Number).HasMaxLength(30);
            b.Property(a => a.Description).HasMaxLength(1000);
            b.Property(a => a.Cost).HasColumnName("CostMinor").HasConversion(MinorUnits);
            b.Property(a => a.Salvage).HasColumnName("SalvageMinor").HasConversion(MinorUnits);
            b.Property(a => a.PriorDepreciation).HasColumnName("PriorDepreciationMinor").HasConversion(MinorUnits);
            b.Property(a => a.FirstYearAmount).HasColumnName("FirstYearAmountMinor").HasConversion(MinorUnits);
            b.Property(a => a.Proceeds).HasColumnName("ProceedsMinor").HasConversion(MinorUnits);
            b.Property(a => a.DisposalDepreciation).HasColumnName("DisposalDepreciationMinor").HasConversion(MinorUnits);
            b.Property(a => a.DecliningPercent).HasColumnName("DecliningPercentTenThousandths").HasConversion(TenThousandths);
            b.Property(a => a.Method).HasConversion<string>().HasMaxLength(20);
            b.Property(a => a.MacrsClass).HasConversion<string>().HasMaxLength(20);
            b.Property(a => a.Status).HasConversion<string>().HasMaxLength(20);
            b.Ignore(a => a.IsDisposed);
            b.Ignore(a => a.Base);
            b.HasOne<Account>().WithMany().HasForeignKey(a => a.AssetAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(a => a.AccumulatedAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(a => a.ExpenseAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(a => a.ProceedsAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(a => a.DisposalEntryId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OpenBook.Domain.Assets.DepreciationRun>(b =>
        {
            b.ToTable("DepreciationRuns");
            b.HasKey(r => r.Id);
            b.HasIndex(r => r.JournalEntryId).IsUnique();
            b.Property(r => r.Status).HasConversion<string>().HasMaxLength(20);
            b.Ignore(r => r.Total);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(r => r.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(r => r.Lines, l =>
            {
                l.ToTable("DepreciationRunLines");
                l.WithOwner().HasForeignKey("DepreciationRunId");
                l.HasKey("DepreciationRunId", nameof(OpenBook.Domain.Assets.DepreciationRunLine.LineNumber));
                l.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
                l.HasIndex(x => x.AssetId);
                l.HasOne<OpenBook.Domain.Assets.FixedAsset>().WithMany().HasForeignKey(x => x.AssetId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(r => r.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<OpenBook.Domain.Assets.Loan>(b =>
        {
            b.ToTable("Loans");
            b.HasKey(l => l.Id);
            b.Property(l => l.Name).HasMaxLength(200);
            b.Property(l => l.Notes).HasMaxLength(1000);
            b.Property(l => l.Principal).HasColumnName("PrincipalMinor").HasConversion(MinorUnits);
            b.Property(l => l.PaymentAmount).HasColumnName("PaymentAmountMinor").HasConversion(MinorUnits);
            b.Property(l => l.AnnualRatePercent).HasColumnName("AnnualRatePercentTenThousandths").HasConversion(TenThousandths);
            b.Ignore(l => l.MonthlyRate);
            b.Ignore(l => l.Balance);
            b.Ignore(l => l.IsPaidOff);
            b.Ignore(l => l.IsVoided);
            b.Ignore(l => l.NextPayment);
            b.Ignore(l => l.FeeLeft);
            b.Ignore(l => l.Owed);
            b.Ignore(l => l.LatestPayment);
            b.Ignore(l => l.Drawn);
            b.Ignore(l => l.FeePaid);
            b.Property(l => l.CreditLimit).HasColumnName("CreditLimitMinor").HasConversion(NullableMinorUnits);
            b.Property(l => l.FactorFee).HasColumnName("FactorFeeMinor").HasConversion(NullableMinorUnits);
            b.OwnsMany(l => l.Draws, w =>
            {
                w.ToTable("LoanDraws");
                w.WithOwner().HasForeignKey("LoanId");
                w.HasKey(x => x.Id);
                w.Property(x => x.Id).ValueGeneratedNever();
                w.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
                w.HasOne<Account>().WithMany().HasForeignKey(x => x.BankAccountId).OnDelete(DeleteBehavior.Restrict);
                w.HasOne<JournalEntry>().WithMany().HasForeignKey(x => x.EntryId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(l => l.Draws).UsePropertyAccessMode(PropertyAccessMode.Field);
            b.OwnsMany(l => l.RateChanges, r =>
            {
                r.ToTable("LoanRateChanges");
                r.WithOwner().HasForeignKey("LoanId");
                r.HasKey("LoanId", nameof(OpenBook.Domain.Assets.LoanRateChange.EffectiveFrom));
                r.Property(x => x.RatePercent).HasColumnName("RatePercentTenThousandths").HasConversion(TenThousandths);
                r.Property(x => x.PaymentAmount).HasColumnName("PaymentAmountMinor").HasConversion(NullableMinorUnits);
            });
            b.Navigation(l => l.RateChanges).UsePropertyAccessMode(PropertyAccessMode.Field);
            b.HasOne<Account>().WithMany().HasForeignKey(l => l.LiabilityAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(l => l.InterestAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(l => l.ProceedsAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Vendor>().WithMany().HasForeignKey(l => l.LenderVendorId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(l => l.ProceedsEntryId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(l => l.PaymentsMade, p =>
            {
                p.ToTable("LoanPayments");
                p.WithOwner().HasForeignKey("LoanId");
                p.HasKey(x => x.Id);
                p.Property(x => x.Id).ValueGeneratedNever();
                p.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
                p.Property(x => x.Interest).HasColumnName("InterestMinor").HasConversion(MinorUnits);
                p.Property(x => x.Principal).HasColumnName("PrincipalMinor").HasConversion(MinorUnits);
                p.HasIndex(x => x.JournalEntryId).IsUnique();
                p.HasOne<Account>().WithMany().HasForeignKey(x => x.PaymentAccountId).OnDelete(DeleteBehavior.Restrict);
                p.HasOne<JournalEntry>().WithMany().HasForeignKey(x => x.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(l => l.PaymentsMade).HasField("_payments").UsePropertyAccessMode(PropertyAccessMode.Field);
        });
    }

    private static void ConfigureProjects(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<OpenBook.Domain.Projects.Project>(b =>
        {
            b.ToTable("Projects");
            b.HasKey(p => p.Id);
            b.HasIndex(p => p.CustomerId).IsUnique();
            b.Property(p => p.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(p => p.BudgetRevenue).HasColumnName("BudgetRevenueMinor").HasConversion(NullableMinorUnits);
            b.Property(p => p.BudgetCost).HasColumnName("BudgetCostMinor").HasConversion(NullableMinorUnits);
            b.Property(p => p.BudgetHours).HasColumnName("BudgetHoursTenThousandths").HasConversion(NullableTenThousandths);
            b.Property(p => p.Arrangement).HasConversion<string>().HasMaxLength(20);
            b.Property(p => p.Fee).HasColumnName("FeeMinor").HasConversion(NullableMinorUnits);
            b.Property(p => p.Description).HasMaxLength(2000);
            b.Ignore(p => p.IsOpen);
            b.HasOne<Customer>().WithMany().HasForeignKey(p => p.CustomerId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(p => p.Milestones, m =>
            {
                m.ToTable("ProjectMilestones");
                m.WithOwner().HasForeignKey("ProjectId");
                m.HasKey("ProjectId", nameof(OpenBook.Domain.Projects.ProjectMilestone.LineNumber));
                m.Property(x => x.Name).HasMaxLength(200);
                m.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
                m.HasOne<Invoice>().WithMany().HasForeignKey(x => x.InvoiceId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(p => p.Milestones).UsePropertyAccessMode(PropertyAccessMode.Field);
            b.OwnsMany(p => p.BudgetLines, l =>
            {
                l.ToTable("ProjectBudgetLines");
                l.WithOwner().HasForeignKey("ProjectId");
                l.HasKey("ProjectId", nameof(OpenBook.Domain.Projects.ProjectBudgetLine.LineNumber));
                l.Property(x => x.LineNumber).ValueGeneratedNever();
                l.Property(x => x.Role).HasMaxLength(OpenBook.Domain.Projects.Worker.MaxRoleLength);
                l.Property(x => x.Hours).HasColumnName("HoursTenThousandths").HasConversion(NullableTenThousandths);
                l.Property(x => x.Cost).HasColumnName("CostMinor").HasConversion(NullableMinorUnits);
                l.HasOne<Item>().WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(p => p.BudgetLines).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<OpenBook.Domain.Projects.Worker>(b =>
        {
            b.ToTable("Workers");
            b.HasKey(w => w.Id);
            b.Property(w => w.Name).HasMaxLength(100);
            b.Property(w => w.Username).HasMaxLength(100);
            b.Property(w => w.CostRate).HasColumnName("CostRateTenThousandths").HasConversion(TenThousandths);
            b.Property(w => w.BillRate).HasColumnName("BillRateTenThousandths").HasConversion(NullableTenThousandths);
            b.Property(w => w.Role).HasMaxLength(OpenBook.Domain.Projects.Worker.MaxRoleLength);
            b.Property(w => w.WeeklyHours).HasColumnName("WeeklyHoursTenThousandths").HasConversion(NullableTenThousandths);
            b.HasOne<Vendor>().WithMany().HasForeignKey(w => w.VendorId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OpenBook.Domain.Channels.SalesChannel>(b =>
        {
            b.ToTable("SalesChannels");
            b.HasKey(c => c.Id);
            b.Property(c => c.Name).HasMaxLength(100);
            b.Property(c => c.Kind).HasConversion<string>().HasMaxLength(20);
            b.HasOne<Account>().WithMany().HasForeignKey(c => c.DepositAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(c => c.SalesAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(c => c.ShippingAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(c => c.RefundsAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(c => c.FeesAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(c => c.TaxAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(c => c.AdjustmentsAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(c => c.ClearingAccountId).OnDelete(DeleteBehavior.Restrict);
            b.Property(c => c.ShopDomain).HasMaxLength(200);
            b.Property(c => c.ProtectedCredential).HasMaxLength(2000);
            b.Property(c => c.LastError).HasMaxLength(500);
            b.Ignore(c => c.IsConnected);
            b.OwnsMany(c => c.Rules, r =>
            {
                r.ToTable("SalesChannelRules");
                r.WithOwner().HasForeignKey("SalesChannelId");
                r.HasKey("SalesChannelId", nameof(OpenBook.Domain.Channels.ChannelAccountRule.Position));
                r.Property(x => x.Position).ValueGeneratedNever();
                r.Property(x => x.Text).HasMaxLength(100);
                r.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
                r.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(c => c.Rules).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<OpenBook.Domain.Settlements.Carrier>(b =>
        {
            b.ToTable("Carriers");
            b.HasKey(c => c.Id);
            b.Property(c => c.Name).HasMaxLength(100);
            b.Property(c => c.Unit).HasMaxLength(40);
            b.HasOne<Account>().WithMany().HasForeignKey(c => c.DepositAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(c => c.DueAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Vendor>().WithMany().HasForeignKey(c => c.VendorId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(c => c.Codes, x =>
            {
                x.ToTable("CarrierCodes");
                x.WithOwner().HasForeignKey("CarrierId");
                x.HasKey("CarrierId", nameof(OpenBook.Domain.Settlements.CarrierCode.Section), nameof(OpenBook.Domain.Settlements.CarrierCode.Code));
                x.Property(c => c.Section).HasConversion<string>().HasMaxLength(20);
                x.Property(c => c.Code).HasMaxLength(OpenBook.Domain.Settlements.CarrierCode.MaxCodeLength);
                x.Property(c => c.Name).HasMaxLength(100);
                x.HasOne<Account>().WithMany().HasForeignKey(c => c.AccountId).OnDelete(DeleteBehavior.Restrict);
                x.Property(c => c.Charge).HasConversion<string>().HasMaxLength(20);
            });
            b.OwnsMany(c => c.Shares, x =>
            {
                x.ToTable("CarrierShares");
                x.WithOwner().HasForeignKey("CarrierId");
                x.HasKey("CarrierId", nameof(OpenBook.Domain.Settlements.CarrierShare.Charge));
                x.Property(s => s.Charge).HasConversion<string>().HasMaxLength(20);
                x.Property(s => s.Percent).HasColumnName("PercentTenThousandths").HasConversion(TenThousandths);
            });
            b.Navigation(c => c.Shares).UsePropertyAccessMode(PropertyAccessMode.Field);
            b.Navigation(c => c.Codes).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<OpenBook.Domain.Settlements.Settlement>(b =>
        {
            b.ToTable("Settlements");
            b.HasKey(s => s.Id);
            b.Property(s => s.Number).HasMaxLength(60);
            // A statement issued again keeps its number: the first one is dismissed.
            b.HasIndex(s => new { s.CarrierId, s.Number }).IsUnique().HasFilter("\"Status\" <> 'Dismissed'");
            b.Property(s => s.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(s => s.NetPaid).HasColumnName("NetPaidMinor").HasConversion(MinorUnits);
            b.Property(s => s.CarriedForward).HasColumnName("CarriedForwardMinor").HasConversion(MinorUnits);
            b.Property(s => s.Memo).HasMaxLength(1000);
            b.Property(s => s.CreatedBy).HasMaxLength(100);
            b.Ignore(s => s.Total);
            b.Ignore(s => s.Difference);
            b.Ignore(s => s.LoadedMiles);
            b.Ignore(s => s.EmptyMiles);
            b.Ignore(s => s.Gallons);
            b.HasOne<OpenBook.Domain.Settlements.Carrier>().WithMany().HasForeignKey(s => s.CarrierId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(s => s.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(s => s.Lines, l =>
            {
                l.ToTable("SettlementLines");
                l.WithOwner().HasForeignKey("SettlementId");
                l.HasKey("SettlementId", nameof(OpenBook.Domain.Settlements.SettlementLine.LineNumber));
                l.Property(x => x.LineNumber).ValueGeneratedNever();
                l.Property(x => x.Section).HasConversion<string>().HasMaxLength(20);
                l.Property(x => x.Code).HasMaxLength(OpenBook.Domain.Settlements.CarrierCode.MaxCodeLength);
                l.Property(x => x.Load).HasMaxLength(40);
                l.Property(x => x.Dispatch).HasMaxLength(20);
                l.Property(x => x.Description).HasMaxLength(300);
                l.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
                l.Property(x => x.LoadedMiles).HasColumnName("LoadedMilesTenThousandths").HasConversion(NullableTenThousandths);
                l.Property(x => x.EmptyMiles).HasColumnName("EmptyMilesTenThousandths").HasConversion(NullableTenThousandths);
                l.Property(x => x.Gallons).HasColumnName("GallonsTenThousandths").HasConversion(NullableTenThousandths);
                l.Ignore(x => x.Miles);
                l.Property(x => x.Doubt).HasMaxLength(200);
                l.Ignore(x => x.NeedsChecking);
                l.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
                l.HasOne<Account>().WithMany().HasForeignKey(x => x.PostedAccountId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(s => s.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
            b.OwnsMany(s => s.Deposits, d =>
            {
                d.ToTable("SettlementDeposits");
                d.WithOwner().HasForeignKey("SettlementId");
                d.HasKey("SettlementId", nameof(OpenBook.Domain.Settlements.SettlementDeposit.LineNumber));
                d.Property(x => x.LineNumber).ValueGeneratedNever();
                d.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
                d.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(s => s.Deposits).UsePropertyAccessMode(PropertyAccessMode.Field);
            b.Property(s => s.FileHash).HasMaxLength(64);
            b.Property(s => s.ReadMethod).HasMaxLength(20);
            b.Property(s => s.ReadNote).HasMaxLength(1000);
            b.Property(s => s.CheckedBy).HasMaxLength(100);
            b.Ignore(s => s.IsScanned);
            b.OwnsMany(s => s.StatedTotals, t =>
            {
                t.ToTable("SettlementStatedTotals");
                t.WithOwner().HasForeignKey("SettlementId");
                t.HasKey("SettlementId", nameof(OpenBook.Domain.Settlements.SettlementStatedTotal.Section));
                t.Property(x => x.Section).HasConversion<string>().HasMaxLength(20);
                t.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
            });
            b.Navigation(s => s.StatedTotals).UsePropertyAccessMode(PropertyAccessMode.Field);
            b.OwnsMany(s => s.StatedBalances, x =>
            {
                x.ToTable("SettlementStatedBalances");
                x.WithOwner().HasForeignKey("SettlementId");
                x.HasKey("SettlementId", nameof(OpenBook.Domain.Settlements.SettlementStatedBalance.LineNumber));
                x.Property(y => y.LineNumber).ValueGeneratedNever();
                x.Property(y => y.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
                x.HasOne<Account>().WithMany().HasForeignKey(y => y.AccountId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(s => s.StatedBalances).UsePropertyAccessMode(PropertyAccessMode.Field);
            b.OwnsMany(s => s.Billed, x =>
            {
                x.ToTable("SettlementBilled");
                x.WithOwner().HasForeignKey("SettlementId");
                x.HasKey("SettlementId", nameof(OpenBook.Domain.Settlements.SettlementBilled.LineNumber));
                x.Property(y => y.LineNumber).ValueGeneratedNever();
                x.Property(y => y.Load).HasMaxLength(40);
                x.Property(y => y.Charge).HasConversion<string>().HasMaxLength(20);
                x.Property(y => y.Miles).HasColumnName("MilesTenThousandths").HasConversion(NullableTenThousandths);
                x.Property(y => y.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
            });
            b.Navigation(s => s.Billed).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<OpenBook.Domain.Settlements.OwnerOperator>(b =>
        {
            b.ToTable("OwnerOperators");
            b.HasKey(o => o.Id);
            b.HasIndex(o => o.VendorId).IsUnique();
            b.HasOne<Vendor>().WithMany().HasForeignKey(o => o.VendorId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(o => o.PayAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(o => o.ReceivableAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(o => o.ReserveAccountId).OnDelete(DeleteBehavior.Restrict);
            b.Property(o => o.Memo).HasMaxLength(1000);
            b.OwnsMany(o => o.Reserves, r =>
            {
                r.ToTable("OwnerReserves");
                r.WithOwner().HasForeignKey("OwnerId");
                r.HasKey("OwnerId", nameof(OpenBook.Domain.Settlements.OwnerReserve.Number));
                r.Property(x => x.Number).ValueGeneratedNever();
                r.Property(x => x.Name).HasMaxLength(60);
                r.Property(x => x.Method).HasConversion<string>().HasMaxLength(20);
                r.Property(x => x.Rate).HasColumnName("RateTenThousandths").HasConversion(TenThousandths);
                r.Property(x => x.Target).HasColumnName("TargetMinor").HasConversion(NullableMinorUnits);
                r.Property(x => x.Opening).HasColumnName("OpeningMinor").HasConversion(MinorUnits);
                r.Property(x => x.InterestPercent).HasColumnName("InterestTenThousandths").HasConversion(NullableTenThousandths);
            });
            b.Navigation(o => o.Reserves).UsePropertyAccessMode(PropertyAccessMode.Field);
            b.OwnsMany(o => o.Deductions, d =>
            {
                d.ToTable("OwnerDeductions");
                d.WithOwner().HasForeignKey("OwnerId");
                d.HasKey("OwnerId", nameof(OpenBook.Domain.Settlements.OwnerDeduction.Number));
                d.Property(x => x.Number).ValueGeneratedNever();
                d.Property(x => x.Name).HasMaxLength(60);
                d.Property(x => x.Method).HasConversion<string>().HasMaxLength(20);
                d.Property(x => x.Rate).HasColumnName("RateTenThousandths").HasConversion(TenThousandths);
                d.Property(x => x.UpTo).HasColumnName("UpToMinor").HasConversion(NullableMinorUnits);
                d.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(o => o.Deductions).UsePropertyAccessMode(PropertyAccessMode.Field);
            b.Property(o => o.PayBasis).HasConversion<string>().HasMaxLength(20);
            b.Property(o => o.PayRate).HasColumnName("PayRateTenThousandths").HasConversion(TenThousandths);
            b.OwnsMany(o => o.PassThroughs, p =>
            {
                p.ToTable("OwnerPassThroughs");
                p.WithOwner().HasForeignKey("OwnerId");
                p.HasKey("OwnerId", nameof(OpenBook.Domain.Settlements.OwnerPassThrough.Charge));
                p.Property(x => x.Charge).HasConversion<string>().HasMaxLength(20);
                p.Property(x => x.Percent).HasColumnName("PercentTenThousandths").HasConversion(TenThousandths);
            });
            b.Navigation(o => o.PassThroughs).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<OpenBook.Domain.Settlements.Load>(b =>
        {
            b.ToTable("Loads");
            b.HasKey(l => l.Id);
            b.HasIndex(l => l.Number).IsUnique();
            b.HasIndex(l => l.CustomerId);
            b.Property(l => l.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(l => l.Reference).HasMaxLength(60);
            b.Property(l => l.Commodity).HasMaxLength(100);
            b.Property(l => l.Memo).HasMaxLength(1000);
            b.Property(l => l.CreatedBy).HasMaxLength(100);
            b.Property(l => l.Miles).HasColumnName("MilesTenThousandths").HasConversion(NullableTenThousandths);
            b.Property(l => l.Weight).HasColumnName("WeightTenThousandths").HasConversion(NullableTenThousandths);
            b.Ignore(l => l.Total);
            b.Ignore(l => l.FirstPickup);
            b.Ignore(l => l.LastDelivery);
            b.Ignore(l => l.DeliveredAt);
            b.HasOne<Customer>().WithMany().HasForeignKey(l => l.CustomerId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(l => l.Stops, s =>
            {
                s.ToTable("LoadStops");
                s.WithOwner().HasForeignKey("LoadId");
                s.HasKey("LoadId", nameof(OpenBook.Domain.Settlements.LoadStop.Sequence));
                s.Property(x => x.Sequence).ValueGeneratedNever();
                s.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
                s.Property(x => x.Place).HasMaxLength(200);
                s.Property(x => x.Reference).HasMaxLength(60);
                s.Ignore(x => x.Stayed);
            });
            b.Navigation(l => l.Stops).UsePropertyAccessMode(PropertyAccessMode.Field);
            b.OwnsMany(l => l.Charges, c =>
            {
                c.ToTable("LoadCharges");
                c.WithOwner().HasForeignKey("LoadId");
                c.HasKey("LoadId", nameof(OpenBook.Domain.Settlements.LoadChargeLine.LineNumber));
                c.Property(x => x.LineNumber).ValueGeneratedNever();
                c.Property(x => x.Charge).HasConversion<string>().HasMaxLength(20);
                c.Property(x => x.Description).HasMaxLength(200);
                c.Property(x => x.Quantity).HasColumnName("QuantityTenThousandths").HasConversion(TenThousandths);
                c.Property(x => x.Rate).HasColumnName("RateTenThousandths").HasConversion(TenThousandths);
                c.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
                c.HasOne<Item>().WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(l => l.Charges).UsePropertyAccessMode(PropertyAccessMode.Field);
            b.OwnsMany(l => l.Dispatches, d =>
            {
                d.ToTable("Dispatches");
                d.WithOwner().HasForeignKey("LoadId");
                d.HasKey("LoadId", nameof(OpenBook.Domain.Settlements.Dispatch.Number));
                d.Property(x => x.Number).ValueGeneratedNever();
                d.Property(x => x.Driver).HasMaxLength(100);
                d.Property(x => x.LoadedMiles).HasColumnName("LoadedMilesTenThousandths").HasConversion(NullableTenThousandths);
                d.Property(x => x.EmptyMiles).HasColumnName("EmptyMilesTenThousandths").HasConversion(NullableTenThousandths);
                d.Property(x => x.SharePercent).HasColumnName("ShareTenThousandths").HasConversion(TenThousandths);
                d.HasOne<OpenBook.Domain.Settlements.Truck>().WithMany().HasForeignKey(x => x.TruckId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(l => l.Dispatches).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<OpenBook.Domain.Settlements.ReserveInterestRun>(b =>
        {
            b.ToTable("ReserveInterestRuns");
            b.HasKey(r => r.Id);
            b.HasIndex(r => r.Date);
            b.Property(r => r.CreatedBy).HasMaxLength(100);
            b.Ignore(r => r.Total);
            b.HasOne<Account>().WithMany().HasForeignKey(r => r.ExpenseAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(r => r.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(r => r.Lines, l =>
            {
                l.ToTable("ReserveInterestLines");
                l.WithOwner().HasForeignKey("RunId");
                l.HasKey("RunId", nameof(OpenBook.Domain.Settlements.ReserveInterestLine.LineNumber));
                l.Property(x => x.LineNumber).ValueGeneratedNever();
                l.Property(x => x.Balance).HasColumnName("BalanceMinor").HasConversion(MinorUnits);
                l.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
                l.HasOne<OpenBook.Domain.Settlements.OwnerOperator>().WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(r => r.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<OpenBook.Domain.Settlements.Truck>(b =>
        {
            b.ToTable("Trucks");
            b.HasKey(t => t.Id);
            b.Property(t => t.Unit).HasMaxLength(20);
            b.Property(t => t.Vin).HasMaxLength(17);
            b.Property(t => t.Plate).HasMaxLength(20);
            b.Property(t => t.Make).HasMaxLength(60);
            b.HasOne<OpenBook.Domain.Settlements.OwnerOperator>().WithMany().HasForeignKey(t => t.OwnerId).OnDelete(DeleteBehavior.Restrict);
        });

        // Never changed once made (the expense is changed or voided instead), so not Versioned.
        modelBuilder.Entity<OpenBook.Domain.Settlements.TruckReceipt>(b =>
        {
            b.ToTable("TruckReceipts");
            b.HasKey(r => r.Id);
            b.HasIndex(r => r.BankTransactionId).IsUnique();
            b.Property(r => r.Kind).HasConversion<string>().HasMaxLength(20);
            b.Property(r => r.Gallons).HasColumnName("GallonsTenThousandths").HasConversion(NullableTenThousandths);
            b.Property(r => r.Jurisdiction).HasMaxLength(2);
            b.Property(r => r.City).HasMaxLength(60);
            b.Property(r => r.Number).HasMaxLength(40);
            b.Property(r => r.CreatedBy).HasMaxLength(100);
            b.HasOne<BankTransaction>().WithMany().HasForeignKey(r => r.BankTransactionId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OpenBook.Domain.Settlements.OwnerCharge>(b =>
        {
            b.ToTable("OwnerCharges");
            b.HasKey(c => c.Id);
            b.HasIndex(c => new { c.OwnerId, c.Date });
            b.Property(c => c.Kind).HasConversion<string>().HasMaxLength(20);
            b.Property(c => c.Description).HasMaxLength(200);
            b.Property(c => c.Reference).HasMaxLength(60);
            b.Property(c => c.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
            b.Property(c => c.Recovered).HasColumnName("RecoveredMinor").HasConversion(MinorUnits);
            b.Property(c => c.Gallons).HasColumnName("GallonsTenThousandths").HasConversion(NullableTenThousandths);
            b.Property(c => c.ImportHash).HasMaxLength(64);
            b.Property(c => c.CreatedBy).HasMaxLength(100);
            b.Ignore(c => c.Balance);
            b.Ignore(c => c.IsOpen);
            b.Ignore(c => c.PostedHere);
            b.HasOne<OpenBook.Domain.Settlements.OwnerOperator>().WithMany().HasForeignKey(c => c.OwnerId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<OpenBook.Domain.Settlements.Truck>().WithMany().HasForeignKey(c => c.TruckId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(c => c.PaidFromAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(c => c.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
        });

        // Payroll (L10 P1): employees are ended, never deleted; paychecks are voided, never deleted.
        modelBuilder.Entity<OpenBook.Domain.Payroll.Employee>(b =>
        {
            b.ToTable("Employees");
            b.HasKey(e => e.Id);
            b.Property(e => e.FirstName).HasMaxLength(OpenBook.Domain.Payroll.Employee.MaxNameLength);
            b.Property(e => e.LastName).HasMaxLength(OpenBook.Domain.Payroll.Employee.MaxNameLength);
            b.Property(e => e.Address).HasMaxLength(300);
            b.Property(e => e.Memo).HasMaxLength(500);
            b.Property(e => e.ProtectedSsn).HasMaxLength(1000);
            b.Property(e => e.SsnLast4).HasMaxLength(4);
            b.Property(e => e.WorkState).HasMaxLength(2);
            b.Property(e => e.PayType).HasConversion<string>().HasMaxLength(20);
            b.Property(e => e.Frequency).HasConversion<string>().HasMaxLength(20);
            b.Property(e => e.Rate).HasColumnName("RateTenThousandths").HasConversion(TenThousandths);
            b.Property(e => e.DefaultHours).HasColumnName("DefaultHoursTenThousandths").HasConversion(NullableTenThousandths);
            b.Property(e => e.W4Version).HasConversion<string>().HasMaxLength(20);
            b.Property(e => e.FederalStatus).HasConversion<string>().HasMaxLength(30);
            b.Property(e => e.W4Step3Credits).HasColumnName("W4Step3CreditsMinor").HasConversion(MinorUnits);
            b.Property(e => e.W4Step4aOtherIncome).HasColumnName("W4Step4aOtherIncomeMinor").HasConversion(MinorUnits);
            b.Property(e => e.W4Step4bDeductions).HasColumnName("W4Step4bDeductionsMinor").HasConversion(MinorUnits);
            b.Property(e => e.W4ExtraPerPeriod).HasColumnName("W4ExtraPerPeriodMinor").HasConversion(MinorUnits);
            b.Property(e => e.GeorgiaStatus).HasConversion<string>().HasMaxLength(30);
            b.Property(e => e.GeorgiaExtraPerPeriod).HasColumnName("GeorgiaExtraPerPeriodMinor").HasConversion(MinorUnits);
            b.Ignore(e => e.Name);
            b.Ignore(e => e.SortName);
            b.Ignore(e => e.IsActive);
            b.Ignore(e => e.WorksInGeorgia);
            b.Ignore(e => e.Federal);
            b.Ignore(e => e.Georgia);
            b.Ignore(e => e.SalaryPerPeriod);
            b.Ignore(e => e.HourlyRate);
            b.Ignore(e => e.NewHireDue);
            b.Property(e => e.Email).HasMaxLength(320);
            b.Property(e => e.TipOccupationCode).HasMaxLength(3);
            b.Property(e => e.JobTitle).HasMaxLength(60);
            b.Ignore(e => e.NewHireDays);
            b.Ignore(e => e.WorksInNoIncomeTaxState);
            // L10 P9: a work state with income tax other than Georgia's certificate (NC-4).
            b.Property(e => e.StateW4Status).HasConversion<string>().HasMaxLength(30);
            b.Property(e => e.StateW4ExtraPerPeriod).HasColumnName("StateW4ExtraPerPeriodMinor").HasConversion(MinorUnits);
            b.Property(e => e.StateW4Percent).HasColumnName("StateW4PercentTenThousandths").HasConversion(NullableTenThousandths);
            b.Ignore(e => e.StateIncome);
            // Changes of pay with the rate each replaced (rates in ten-thousandths, as the employee's).
            b.OwnsMany(e => e.RateChanges, r =>
            {
                r.ToTable("EmployeeRateChanges");
                r.WithOwner().HasForeignKey("EmployeeId");
                r.HasKey("EmployeeId", nameof(OpenBook.Domain.Payroll.EmployeeRateChange.EffectiveFrom));
                r.Property(x => x.PreviousRate).HasColumnName("PreviousRateTenThousandths").HasConversion(TenThousandths);
                r.Property(x => x.NewRate).HasColumnName("NewRateTenThousandths").HasConversion(TenThousandths);
            });
            b.Navigation(e => e.RateChanges).UsePropertyAccessMode(PropertyAccessMode.Field);
            b.HasOne<OpenBook.Domain.Segments.Segment>().WithMany().HasForeignKey(e => e.ClassId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<OpenBook.Domain.Projects.Worker>().WithMany().HasForeignKey(e => e.WorkerId).OnDelete(DeleteBehavior.Restrict);
        });

        // Payroll (L10 P3): a payday for one pay schedule; its paychecks point at it.
        modelBuilder.Entity<OpenBook.Domain.Payroll.PayRun>(b =>
        {
            b.ToTable("PayRuns");
            b.HasKey(r => r.Id);
            b.Property(r => r.Id).ValueGeneratedNever();
            b.Property(r => r.Frequency).HasConversion<string>().HasMaxLength(20);
            b.Property(r => r.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(r => r.Notes).HasMaxLength(OpenBook.Domain.Payroll.PayRun.MaxNotesLength);
            b.Property(r => r.Memo).HasMaxLength(OpenBook.Domain.Payroll.Paycheck.MaxMemoLength);
            b.Property(r => r.CreatedBy).HasMaxLength(100);
            b.Property(r => r.ApprovedBy).HasMaxLength(100);
            b.HasIndex(r => new { r.Frequency, r.PeriodEnd });
            b.HasOne<Account>().WithMany().HasForeignKey(r => r.BankAccountId).OnDelete(DeleteBehavior.Restrict);
        });

        // Payroll: a pay register brought in from an earlier service (audit milestone 2); its paychecks point at it.
        modelBuilder.Entity<OpenBook.Domain.Payroll.PayRegisterImport>(b =>
        {
            b.ToTable("PayRegisterImports");
            b.HasKey(i => i.Id);
            b.Property(i => i.Id).ValueGeneratedNever();
            b.Property(i => i.FileName).HasMaxLength(OpenBook.Domain.Payroll.PayRegisterImport.MaxFileNameLength);
            b.Property(i => i.Choices).HasMaxLength(OpenBook.Domain.Payroll.PayRegisterImport.MaxChoicesLength);
            b.Property(i => i.ImportedBy).HasMaxLength(100);
        });

        modelBuilder.Entity<OpenBook.Domain.Payroll.Paycheck>(b =>
        {
            b.ToTable("Paychecks");
            b.HasKey(p => p.Id);
            // Drafts are all 0 until approved, so the number is unique only once given.
            b.HasIndex(p => p.Number);
            b.HasIndex(p => new { p.EmployeeId, p.PayDate });
            b.Property(p => p.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(p => p.Memo).HasMaxLength(OpenBook.Domain.Payroll.Paycheck.MaxMemoLength);
            b.Property(p => p.VoidReason).HasMaxLength(200);
            b.Property(p => p.CheckNumber).HasMaxLength(20);
            b.Property(p => p.TimeSheetIds).HasMaxLength(2000);
            b.Ignore(p => p.TimeSheets);
            b.Property(p => p.LateDays).HasMaxLength(1000);
            b.Ignore(p => p.Late);
            b.HasIndex(p => p.PayRegisterImportId);
            b.HasOne<OpenBook.Domain.Payroll.PayRegisterImport>().WithMany().HasForeignKey(p => p.PayRegisterImportId).OnDelete(DeleteBehavior.Restrict);
            b.Property(p => p.PaidBy).HasConversion<string>().HasMaxLength(20);
            b.Property(p => p.DepositList).HasMaxLength(2000);
            b.Ignore(p => p.Deposits);
            b.Ignore(p => p.ByDirectDeposit);
            b.HasIndex(p => p.AchBatchId);
            b.HasOne<AchBatch>().WithMany().HasForeignKey(p => p.AchBatchId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(p => p.PayRunId);
            b.HasOne<OpenBook.Domain.Payroll.PayRun>().WithMany().HasForeignKey(p => p.PayRunId).OnDelete(DeleteBehavior.Restrict);
            b.Property(p => p.TablesUsed).HasMaxLength(300);
            b.Property(p => p.Warnings).HasMaxLength(4000);
            b.Property(p => p.CreatedBy).HasMaxLength(100);
            b.Property(p => p.ApprovedBy).HasMaxLength(100);
            b.Property(p => p.FederalIncomeWages).HasColumnName("FederalIncomeWagesMinor").HasConversion(MinorUnits);
            b.Property(p => p.SocialSecurityWages).HasColumnName("SocialSecurityWagesMinor").HasConversion(MinorUnits);
            b.Property(p => p.MedicareWages).HasColumnName("MedicareWagesMinor").HasConversion(MinorUnits);
            b.Property(p => p.FutaWages).HasColumnName("FutaWagesMinor").HasConversion(MinorUnits);
            b.Property(p => p.GeorgiaIncomeWages).HasColumnName("GeorgiaIncomeWagesMinor").HasConversion(MinorUnits);
            b.Property(p => p.GeorgiaSutaWages).HasColumnName("GeorgiaSutaWagesMinor").HasConversion(MinorUnits);
            b.Property(p => p.SocialSecurityTips).HasColumnName("SocialSecurityTipsMinor").HasConversion(MinorUnits);
            b.Property(p => p.QualifiedOvertime).HasColumnName("QualifiedOvertimeMinor").HasConversion(MinorUnits);
            b.Property(p => p.UncollectedSocialSecurity).HasColumnName("UncollectedSocialSecurityMinor").HasConversion(MinorUnits);
            b.Property(p => p.UncollectedMedicare).HasColumnName("UncollectedMedicareMinor").HasConversion(MinorUnits);
            b.Property(p => p.WorkState).HasMaxLength(2);
            b.Property(p => p.StateUnemploymentWages).HasColumnName("StateUnemploymentWagesMinor").HasConversion(MinorUnits);
            b.Property(p => p.PaidLeaveWages).HasColumnName("PaidLeaveWagesMinor").HasConversion(MinorUnits);
            b.Property(p => p.StateIncomeWages).HasColumnName("StateIncomeWagesMinor").HasConversion(MinorUnits);
            b.Property(p => p.SickEarnedHours).HasColumnName("SickEarnedHoursTenThousandths").HasConversion(TenThousandths);
            b.Property(p => p.VacationEarnedHours).HasColumnName("VacationEarnedHoursTenThousandths").HasConversion(TenThousandths);
            b.Ignore(p => p.TimeOff);
            b.Ignore(p => p.TimeOffTaken);
            b.Ignore(p => p.Gross);
            b.Ignore(p => p.EmployeeTaxes);
            b.Ignore(p => p.EmployerTaxes);
            b.Ignore(p => p.Deductions);
            b.Ignore(p => p.EmployerContributions);
            b.Ignore(p => p.CashTips);
            b.Ignore(p => p.Tips);
            b.Ignore(p => p.Net);
            b.Ignore(p => p.Counts);
            b.Ignore(p => p.AnyOverridden);
            b.HasOne<OpenBook.Domain.Payroll.Employee>().WithMany().HasForeignKey(p => p.EmployeeId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(p => p.BankAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(p => p.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(p => p.Lines, l =>
            {
                l.ToTable("PaycheckLines");
                l.WithOwner().HasForeignKey("PaycheckId");
                l.HasKey(x => x.Id);
                l.Property(x => x.Id).ValueGeneratedNever();
                l.Property(x => x.Kind).HasConversion<string>().HasMaxLength(30);
                l.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
                l.Property(x => x.Calculated).HasColumnName("CalculatedMinor").HasConversion(NullableMinorUnits);
                l.Property(x => x.Hours).HasColumnName("HoursTenThousandths").HasConversion(NullableTenThousandths);
                l.Property(x => x.Rate).HasColumnName("RateTenThousandths").HasConversion(NullableTenThousandths);
                l.Ignore(x => x.Overridden);
            });
            b.Navigation(p => p.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<OpenBook.Domain.Payroll.PayrollSettings>(b =>
        {
            b.ToTable("PayrollSettings");
            b.HasKey(s => s.Id);
            b.Property(s => s.SutaPercent).HasColumnName("SutaPercentTenThousandths").HasConversion(TenThousandths);
            b.Property(s => s.WorkweekStart).HasConversion<string>().HasMaxLength(10);
            b.Property(s => s.FederalSchedule).HasConversion<string>().HasMaxLength(20);
            b.Property(s => s.GeorgiaPayer).HasConversion<string>().HasMaxLength(20);
            b.Property(s => s.GeorgiaWithholdingId).HasMaxLength(20);
            b.Property(s => s.GeorgiaDolAccount).HasMaxLength(20);
            b.Property(s => s.W2ContactName).HasMaxLength(27);
            b.Property(s => s.W2ContactPhone).HasMaxLength(15);
            b.Property(s => s.W2ContactEmail).HasMaxLength(40);
            b.Property(s => s.BsoUserId).HasMaxLength(8);
            b.Property(s => s.EfileNameControl).HasMaxLength(4);
            b.Property(s => s.ComparedBy).HasMaxLength(100);
            b.Property(s => s.EfileSoftwareId).HasMaxLength(8);
            b.Property(s => s.EfileEfin).HasMaxLength(6);
            b.Property(s => s.EfileEtin).HasMaxLength(5);
            b.Property(s => s.EfileSignerName).HasMaxLength(35);
            b.Property(s => s.EfileSignerTitle).HasMaxLength(35);
            b.Property(s => s.EfileSignerPhone).HasMaxLength(10);
            b.Property(s => s.KindOfEmployer).HasConversion(v => v.ToString(), v => string.IsNullOrEmpty(v) ? 'N' : v[0]).HasMaxLength(1);
            b.Ignore(s => s.HasAccounts);
            b.HasOne<Account>().WithMany().HasForeignKey(s => s.WagesAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(s => s.EmployerTaxesAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(s => s.FederalWithholdingAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(s => s.FicaAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(s => s.FutaAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(s => s.GeorgiaWithholdingAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(s => s.GeorgiaSutaAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(s => s.NetPayClearingAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(s => s.BenefitsExpenseAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(s => s.RetirementPayableAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(s => s.HealthPayableAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(s => s.HsaPayableAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(s => s.GarnishmentsPayableAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(s => s.OtherDeductionsPayableAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(s => s.TipsOwedAccountId).OnDelete(DeleteBehavior.Restrict);
        });

        // Payroll (L10 P7, P9): the company's own figures for each other state it pays wages in.
        modelBuilder.Entity<OpenBook.Domain.Payroll.StatePayrollSetup>(b =>
        {
            b.ToTable("StatePayrollSetups");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.State).HasMaxLength(2);
            b.HasIndex(x => x.State).IsUnique();
            b.Property(x => x.RatePercent).HasColumnName("RatePercentTenThousandths").HasConversion(NullableTenThousandths);
            b.Property(x => x.AssessmentPercent).HasColumnName("AssessmentPercentTenThousandths").HasConversion(NullableTenThousandths);
            b.Property(x => x.AccountNumber).HasMaxLength(30);
            b.HasOne<Account>().WithMany().HasForeignKey(x => x.UnemploymentAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(x => x.PaidLeaveAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(x => x.CaresAccountId).OnDelete(DeleteBehavior.Restrict);
            // L10 P9: a state with income tax's withholding.
            b.Property(x => x.WithholdingPayer).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.WithholdingNumber).HasMaxLength(20);
            b.HasOne<Account>().WithMany().HasForeignKey(x => x.WithholdingAccountId).OnDelete(DeleteBehavior.Restrict);
        });

        // Payroll (L10 P6): an employee's deductions and the employer's contributions beside the pay.
        modelBuilder.Entity<OpenBook.Domain.Payroll.EmployeeBenefit>(b =>
        {
            b.ToTable("EmployeeBenefits");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.HasIndex(x => x.EmployeeId);
            b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(30);
            b.Property(x => x.Method).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Value).HasColumnName("ValueTenThousandths").HasConversion(TenThousandths);
            b.Property(x => x.MatchUpToPercent).HasColumnName("MatchUpToPercentTenThousandths").HasConversion(NullableTenThousandths);
            b.Property(x => x.Description).HasMaxLength(OpenBook.Domain.Payroll.EmployeeBenefit.MaxDescriptionLength);
            b.Ignore(x => x.IsEmployerContribution);
            b.HasOne<OpenBook.Domain.Payroll.Employee>().WithMany().HasForeignKey(x => x.EmployeeId).OnDelete(DeleteBehavior.Restrict);
        });

        // Payroll: time off (2026-12-26). Policies are retired, never deleted; a recorded day off points at the paycheck that paid it.
        modelBuilder.Entity<OpenBook.Domain.Payroll.TimeOffPolicy>(b =>
        {
            b.ToTable("TimeOffPolicies");
            b.HasKey(p => p.Id);
            b.Property(p => p.Id).ValueGeneratedNever();
            b.Property(p => p.Name).HasMaxLength(OpenBook.Domain.Payroll.TimeOffPolicy.MaxNameLength);
            b.HasIndex(p => p.Name).IsUnique();
            b.Property(p => p.Kind).HasConversion<string>().HasMaxLength(20);
            b.Property(p => p.Earning).HasConversion<string>().HasMaxLength(20);
            b.Property(p => p.HoursWorkedFor).HasColumnName("HoursWorkedForTenThousandths").HasConversion(NullableTenThousandths);
            b.Property(p => p.HoursGiven).HasColumnName("HoursGivenTenThousandths").HasConversion(NullableTenThousandths);
            b.Property(p => p.YearlyMax).HasColumnName("YearlyMaxTenThousandths").HasConversion(NullableTenThousandths);
            b.Property(p => p.CarryoverMax).HasColumnName("CarryoverMaxTenThousandths").HasConversion(NullableTenThousandths);
            b.Property(p => p.BalanceMax).HasColumnName("BalanceMaxTenThousandths").HasConversion(NullableTenThousandths);
        });
        modelBuilder.Entity<OpenBook.Domain.Payroll.EmployeeTimeOff>(b =>
        {
            b.ToTable("EmployeeTimeOff");
            b.HasKey(p => p.Id);
            b.Property(p => p.Id).ValueGeneratedNever();
            b.Property(p => p.Kind).HasConversion<string>().HasMaxLength(20);
            b.HasIndex(p => new { p.EmployeeId, p.Kind }).IsUnique();
            b.Property(p => p.OpeningHours).HasColumnName("OpeningHoursTenThousandths").HasConversion(TenThousandths);
            b.HasOne<OpenBook.Domain.Payroll.Employee>().WithMany().HasForeignKey(p => p.EmployeeId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<OpenBook.Domain.Payroll.TimeOffPolicy>().WithMany().HasForeignKey(p => p.PolicyId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<OpenBook.Domain.Payroll.TimeOffEntry>(b =>
        {
            b.ToTable("TimeOffEntries");
            b.HasKey(e => e.Id);
            b.Property(e => e.Id).ValueGeneratedNever();
            b.Property(e => e.Kind).HasConversion<string>().HasMaxLength(20);
            b.HasIndex(e => e.EmployeeId);
            b.Property(e => e.Hours).HasColumnName("HoursTenThousandths").HasConversion(TenThousandths);
            b.Property(e => e.Lost).HasColumnName("LostTenThousandths").HasConversion(TenThousandths);
            b.Property(e => e.Note).HasMaxLength(OpenBook.Domain.Payroll.TimeOffEntry.MaxNoteLength);
            b.Property(e => e.CreatedBy).HasMaxLength(100);
            b.HasOne<OpenBook.Domain.Payroll.Employee>().WithMany().HasForeignKey(e => e.EmployeeId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<OpenBook.Domain.Payroll.TimeOffTaken>(b =>
        {
            b.ToTable("TimeOffTaken");
            b.HasKey(t => t.Id);
            b.Property(t => t.Id).ValueGeneratedNever();
            b.Property(t => t.Kind).HasConversion<string>().HasMaxLength(20);
            b.HasIndex(t => new { t.EmployeeId, t.Date });
            b.HasIndex(t => t.PaycheckId);
            b.Property(t => t.Hours).HasColumnName("HoursTenThousandths").HasConversion(TenThousandths);
            b.Property(t => t.Note).HasMaxLength(OpenBook.Domain.Payroll.TimeOffEntry.MaxNoteLength);
            b.Property(t => t.CreatedBy).HasMaxLength(100);
            b.HasOne<OpenBook.Domain.Payroll.Employee>().WithMany().HasForeignKey(t => t.EmployeeId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<OpenBook.Domain.Payroll.Paycheck>().WithMany().HasForeignKey(t => t.PaycheckId).OnDelete(DeleteBehavior.Restrict);
        });

        // Payroll (L10 P5): an employee's direct deposit accounts; the account number is encrypted (Protected…).
        modelBuilder.Entity<OpenBook.Domain.Payroll.EmployeeBankAccount>(b =>
        {
            b.ToTable("EmployeeBankAccounts");
            b.HasKey(a => a.Id);
            b.Property(a => a.Id).ValueGeneratedNever();
            b.HasIndex(a => a.EmployeeId);
            b.Property(a => a.RoutingNumber).HasMaxLength(9);
            b.Property(a => a.ProtectedAccountNumber).HasMaxLength(1000);
            b.Property(a => a.AccountLast4).HasMaxLength(4);
            b.Property(a => a.Kind).HasConversion<string>().HasMaxLength(20);
            b.Property(a => a.Split).HasConversion<string>().HasMaxLength(20);
            b.Property(a => a.SplitValue).HasColumnName("SplitValueHundredths").HasConversion(NullableMinorUnits);
            b.Property(a => a.StopReason).HasMaxLength(100);
            b.Ignore(a => a.Masked);
            b.Ignore(a => a.AwaitsPrenote);
            b.Ignore(a => a.ReadyOn);
            b.HasOne<OpenBook.Domain.Payroll.Employee>().WithMany().HasForeignKey(a => a.EmployeeId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<AchBatch>().WithMany().HasForeignKey(a => a.PrenoteBatchId).OnDelete(DeleteBehavior.Restrict);
        });

        // Payroll (L10 P4a): taxes paid to an agency for a deposit period (voided, never deleted), and notes that a quarter's
        // return was filed (removable, like sales tax filings).
        modelBuilder.Entity<OpenBook.Domain.Payroll.PayrollPayment>(b =>
        {
            b.ToTable("PayrollPayments");
            b.HasKey(p => p.Id);
            b.Property(p => p.Id).ValueGeneratedNever();
            b.Property(p => p.Agency).HasConversion<string>().HasMaxLength(20);
            b.Property(p => p.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(p => p.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
            b.Property(p => p.Reference).HasMaxLength(OpenBook.Domain.Payroll.PayrollPayment.MaxReferenceLength);
            b.Property(p => p.Memo).HasMaxLength(500);
            b.Property(p => p.VoidReason).HasMaxLength(200);
            b.Property(p => p.CreatedBy).HasMaxLength(100);
            b.Ignore(p => p.Counts);
            b.HasIndex(p => new { p.Agency, p.PeriodEnd });
            b.HasOne<Account>().WithMany().HasForeignKey(p => p.BankAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(p => p.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OpenBook.Domain.Payroll.PayrollFiling>(b =>
        {
            b.ToTable("PayrollFilings");
            b.HasKey(f => f.Id);
            b.Property(f => f.Id).ValueGeneratedNever();
            b.Property(f => f.Form).HasConversion<string>().HasMaxLength(20);
            b.Property(f => f.AmountReported).HasColumnName("AmountReportedMinor").HasConversion(MinorUnits);
            b.Property(f => f.Reference).HasMaxLength(100);
            b.Property(f => f.FiledBy).HasMaxLength(100);
            b.Ignore(f => f.Label);
            b.HasIndex(f => new { f.Year, f.Quarter, f.Form }).IsUnique();
        });

        modelBuilder.Entity<OpenBook.Domain.Settlements.OwnerSettlement>(b =>
        {
            b.ToTable("OwnerSettlements");
            b.HasKey(s => s.Id);
            b.HasIndex(s => s.Number).IsUnique();
            b.HasIndex(s => new { s.OwnerId, s.Number });
            b.Property(s => s.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(s => s.Memo).HasMaxLength(500);
            b.Property(s => s.VoidReason).HasMaxLength(200);
            b.Property(s => s.CreatedBy).HasMaxLength(100);
            b.Ignore(s => s.Stands);
            b.Ignore(s => s.Net);
            b.Ignore(s => s.Earned);
            b.Ignore(s => s.ReportableGross);
            b.Ignore(s => s.Withheld);
            b.Ignore(s => s.LoadedMiles);
            b.Ignore(s => s.EmptyMiles);
            b.HasOne<OpenBook.Domain.Settlements.OwnerOperator>().WithMany().HasForeignKey(s => s.OwnerId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Bill>().WithMany().HasForeignKey(s => s.BillId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(s => s.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(s => s.Lines, l =>
            {
                l.ToTable("OwnerSettlementLines");
                l.WithOwner().HasForeignKey("SettlementId");
                l.HasKey("SettlementId", nameof(OpenBook.Domain.Settlements.OwnerSettlementLine.LineNumber));
                l.Property(x => x.LineNumber).ValueGeneratedNever();
                l.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
                l.Property(x => x.Description).HasMaxLength(200);
                l.Property(x => x.Load).HasMaxLength(40);
                l.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
                l.Property(x => x.LoadedMiles).HasColumnName("LoadedMilesTenThousandths").HasConversion(NullableTenThousandths);
                l.Property(x => x.EmptyMiles).HasColumnName("EmptyMilesTenThousandths").HasConversion(NullableTenThousandths);
                l.Property(x => x.Quantity).HasColumnName("QuantityTenThousandths").HasConversion(NullableTenThousandths);
                l.Property(x => x.Rate).HasColumnName("RateTenThousandths").HasConversion(NullableTenThousandths);
                l.Ignore(x => x.Miles);
                l.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
                l.HasIndex(x => x.ChargeId);
            });
            b.Navigation(s => s.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<OpenBook.Domain.Channels.ChannelPayout>(b =>
        {
            b.ToTable("ChannelPayouts");
            b.HasKey(p => p.Id);
            b.Property(p => p.ExternalId).HasMaxLength(200);
            b.HasIndex(p => new { p.ChannelId, p.ExternalId }).IsUnique();
            b.Property(p => p.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(p => p.ReportedNet).HasColumnName("ReportedNetMinor").HasConversion(NullableMinorUnits);
            b.Ignore(p => p.Net);
            b.Ignore(p => p.Difference);
            b.HasOne<OpenBook.Domain.Channels.SalesChannel>().WithMany().HasForeignKey(p => p.ChannelId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(p => p.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(p => p.Lines, l =>
            {
                l.ToTable("ChannelPayoutLines");
                l.WithOwner().HasForeignKey("ChannelPayoutId");
                l.HasKey("ChannelPayoutId", nameof(OpenBook.Domain.Channels.ChannelPayoutLine.LineNumber));
                l.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
                l.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
                l.Property(x => x.Reference).HasMaxLength(100);
                l.Property(x => x.Description).HasMaxLength(300);
                l.Property(x => x.Region).HasMaxLength(50);
            });
            b.Navigation(p => p.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<OpenBook.Domain.Channels.ChannelOrderBatch>(b =>
        {
            b.ToTable("ChannelOrderBatches");
            b.HasKey(x => x.Id);
            b.HasIndex(x => new { x.ChannelId, x.Date });
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            b.Ignore(x => x.Orders);
            b.HasOne<OpenBook.Domain.Channels.SalesChannel>().WithMany().HasForeignKey(x => x.ChannelId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(x => x.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(x => x.Lines, l =>
            {
                l.ToTable("ChannelOrderLines");
                l.WithOwner().HasForeignKey("ChannelOrderBatchId");
                l.HasKey("ChannelOrderBatchId", nameof(OpenBook.Domain.Channels.ChannelOrderLine.LineNumber));
                l.HasIndex(x => x.OrderId);
                l.Property(x => x.OrderId).HasMaxLength(100);
                l.Property(x => x.Sku).HasMaxLength(100);
                l.Property(x => x.Title).HasMaxLength(300);
                l.Property(x => x.Region).HasMaxLength(50);
                l.Property(x => x.Quantity).HasColumnName("QuantityTenThousandths").HasConversion(TenThousandths);
                l.Property(x => x.Sales).HasColumnName("SalesMinor").HasConversion(MinorUnits);
                l.Property(x => x.Shipping).HasColumnName("ShippingMinor").HasConversion(MinorUnits);
                l.Property(x => x.Tax).HasColumnName("TaxMinor").HasConversion(MinorUnits);
            });
            b.Navigation(x => x.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<OpenBook.Domain.Nonprofit.RestrictionRelease>(b =>
        {
            b.ToTable("RestrictionReleases");
            b.HasKey(r => r.Id);
            b.HasIndex(r => r.JournalEntryId).IsUnique();
            b.Property(r => r.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
            b.Property(r => r.Memo).HasMaxLength(OpenBook.Domain.Nonprofit.RestrictionRelease.MaxMemoLength);
            b.Property(r => r.Status).HasConversion<string>().HasMaxLength(20);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(r => r.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Segment>().WithMany().HasForeignKey(r => r.ClassId).OnDelete(DeleteBehavior.Restrict);
        });

        // A state's sales tax rate and boundary files (2026-12-26), packed into one value: up to a million rows otherwise.
        modelBuilder.Entity<TaxAreaFile>(b =>
        {
            b.ToTable("TaxAreaFiles");
            b.HasKey(f => f.Id);
            b.Property(f => f.Id).ValueGeneratedNever();
            b.Property(f => f.State).HasMaxLength(2);
            b.HasIndex(f => f.State).IsUnique();
            b.Property(f => f.RateFileName).HasMaxLength(TaxAreaFile.MaxFileNameLength);
            b.Property(f => f.BoundaryFileName).HasMaxLength(TaxAreaFile.MaxFileNameLength);
            b.Property(f => f.ImportedBy).HasMaxLength(100);
        });
        modelBuilder.Entity<NexusThreshold>(b =>
        {
            b.ToTable("NexusThresholds");
            b.HasKey(t => t.Id);
            b.HasIndex(t => t.Region).IsUnique();
            b.Property(t => t.Region).HasMaxLength(10);
            b.Property(t => t.SalesAmount).HasColumnName("SalesAmountMinor").HasConversion(MinorUnits);
        });

        modelBuilder.Entity<OpenBook.Domain.Nonprofit.Donation>(b =>
        {
            b.ToTable("Donations");
            b.HasKey(d => d.Id);
            b.HasIndex(d => d.Number).IsUnique();
            b.HasIndex(d => d.DonorId);
            b.HasIndex(d => d.PledgeId);
            b.HasIndex(d => d.JournalEntryId).IsUnique();
            b.Property(d => d.Kind).HasConversion<string>().HasMaxLength(20);
            b.Property(d => d.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(d => d.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
            b.Property(d => d.GoodsValue).HasColumnName("GoodsValueMinor").HasConversion(MinorUnits);
            b.Property(d => d.Reference).HasMaxLength(OpenBook.Domain.Nonprofit.Donation.MaxReferenceLength);
            b.Property(d => d.Campaign).HasMaxLength(OpenBook.Domain.Nonprofit.Donation.MaxCampaignLength);
            b.Property(d => d.Method).HasConversion<string>().HasMaxLength(20);
            b.Property(d => d.Memo).HasMaxLength(OpenBook.Domain.Nonprofit.Donation.MaxTextLength);
            b.Property(d => d.Description).HasMaxLength(OpenBook.Domain.Nonprofit.Donation.MaxTextLength);
            b.Property(d => d.GoodsDescription).HasMaxLength(OpenBook.Domain.Nonprofit.Donation.MaxTextLength);
            b.Ignore(d => d.Deductible);
            b.Ignore(d => d.Counts);
            b.Property(d => d.ReturnFee).HasColumnName("ReturnFeeMinor").HasConversion(MinorUnits);
            b.Property(d => d.ReturnReason).HasMaxLength(OpenBook.Domain.Nonprofit.Donation.MaxTextLength);
            b.HasOne<Account>().WithMany().HasForeignKey(d => d.ReturnAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(d => d.ReturnEntryId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(d => d.ReturnCashEntryId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Customer>().WithMany().HasForeignKey(d => d.DonorId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(d => d.DebitAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(d => d.IncomeAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<OpenBook.Domain.Nonprofit.Pledge>().WithMany().HasForeignKey(d => d.PledgeId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Segment>().WithMany().HasForeignKey(d => d.ClassId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(d => d.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(d => d.CashEntryId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OpenBook.Domain.Nonprofit.Pledge>(b =>
        {
            b.ToTable("Pledges");
            b.HasKey(p => p.Id);
            b.HasIndex(p => p.Number).IsUnique();
            b.HasIndex(p => p.DonorId);
            b.HasIndex(p => p.JournalEntryId).IsUnique();
            b.Property(p => p.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(p => p.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
            b.Property(p => p.CancelledAmount).HasColumnName("CancelledMinor").HasConversion(MinorUnits);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(p => p.CancelEntryId).OnDelete(DeleteBehavior.Restrict);
            b.Property(p => p.Memo).HasMaxLength(OpenBook.Domain.Nonprofit.Donation.MaxTextLength);
            b.HasOne<Customer>().WithMany().HasForeignKey(p => p.DonorId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(p => p.ReceivableAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(p => p.IncomeAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Segment>().WithMany().HasForeignKey(p => p.ClassId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(p => p.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(p => p.Installments, i =>
            {
                i.ToTable("PledgeInstallments");
                i.WithOwner().HasForeignKey("PledgeId");
                i.HasKey("PledgeId", nameof(OpenBook.Domain.Nonprofit.PledgeInstallment.Position));
                i.Property(x => x.Position).ValueGeneratedNever();
                i.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
            });
            b.Navigation(p => p.Installments).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<OpenBook.Domain.Nonprofit.Grant>(b =>
        {
            b.Property(g => g.FundingSharePercent).HasColumnName("FundingShareTenThousandths").HasConversion(TenThousandths);
            b.Property(g => g.IndirectRatePercent).HasColumnName("IndirectRateTenThousandths").HasConversion(TenThousandths);
            b.Property(g => g.AssistanceListing).HasMaxLength(20);
            b.Property(g => g.FederalAgency).HasMaxLength(200);
            b.Property(g => g.PassThroughEntity).HasMaxLength(200);
            b.Ignore(g => g.Federal);
            b.ToTable("Grants");
            b.HasKey(g => g.Id);
            b.Property(g => g.Name).HasMaxLength(OpenBook.Domain.Nonprofit.Grant.MaxNameLength);
            b.Property(g => g.Reference).HasMaxLength(50);
            b.Property(g => g.Terms).HasMaxLength(OpenBook.Domain.Nonprofit.Grant.MaxTextLength);
            b.Property(g => g.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
            b.Property(g => g.Status).HasConversion<string>().HasMaxLength(20);
            b.Ignore(g => g.Received);
            b.Ignore(g => g.Recognized);
            b.Ignore(g => g.Due);
            b.Ignore(g => g.Advance);
            b.Ignore(g => g.Receivable);
            b.HasOne<Account>().WithMany().HasForeignKey(g => g.AdvanceAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(g => g.FunderId);
            b.HasOne<Customer>().WithMany().HasForeignKey(g => g.FunderId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Segment>().WithMany().HasForeignKey(g => g.ClassId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(g => g.IncomeAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(g => g.ReceivableAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(g => g.AwardEntryId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(g => g.Budget, l =>
            {
                l.ToTable("GrantBudgetLines");
                l.WithOwner().HasForeignKey("GrantId");
                l.HasKey("GrantId", nameof(OpenBook.Domain.Nonprofit.GrantBudgetLine.LineNumber));
                l.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
                l.Property(x => x.Category).HasMaxLength(OpenBook.Domain.Nonprofit.GrantBudgetLine.MaxCategoryLength);
                l.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
            });
            b.OwnsMany(g => g.Receipts, l =>
            {
                l.ToTable("GrantReceipts");
                l.WithOwner().HasForeignKey("GrantId");
                l.HasKey("GrantId", nameof(OpenBook.Domain.Nonprofit.GrantReceipt.LineNumber));
                l.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
                l.Property(x => x.AdvancePart).HasColumnName("AdvancePartMinor").HasConversion(MinorUnits);
                l.HasOne<Account>().WithMany().HasForeignKey(x => x.BankAccountId).OnDelete(DeleteBehavior.Restrict);
                l.HasOne<JournalEntry>().WithMany().HasForeignKey(x => x.EntryId).OnDelete(DeleteBehavior.Restrict);
                l.HasOne<BankDeposit>().WithMany().HasForeignKey(x => x.DepositId).OnDelete(DeleteBehavior.Restrict);
            });
            b.OwnsMany(g => g.Requests, l =>
            {
                l.ToTable("GrantRequests");
                l.WithOwner().HasForeignKey("GrantId");
                l.HasKey("GrantId", nameof(OpenBook.Domain.Nonprofit.GrantRequest.LineNumber));
                l.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
            });
            b.Navigation(g => g.Requests).UsePropertyAccessMode(PropertyAccessMode.Field);
            b.OwnsMany(g => g.Recognitions, l =>
            {
                l.ToTable("GrantRecognitions");
                l.WithOwner().HasForeignKey("GrantId");
                l.HasKey("GrantId", nameof(OpenBook.Domain.Nonprofit.GrantRecognition.LineNumber));
                l.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
                l.Property(x => x.AdvancePart).HasColumnName("AdvancePartMinor").HasConversion(MinorUnits);
                l.HasOne<JournalEntry>().WithMany().HasForeignKey(x => x.EntryId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(g => g.Budget).UsePropertyAccessMode(PropertyAccessMode.Field);
            b.Navigation(g => g.Receipts).UsePropertyAccessMode(PropertyAccessMode.Field);
            b.Navigation(g => g.Recognitions).UsePropertyAccessMode(PropertyAccessMode.Field);
            b.OwnsMany(g => g.Adjustments, l =>
            {
                l.ToTable("GrantAdjustments");
                l.WithOwner().HasForeignKey("GrantId");
                l.HasKey("GrantId", nameof(OpenBook.Domain.Nonprofit.GrantAdjustment.LineNumber));
                l.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
                l.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
                l.Property(x => x.Reason).HasMaxLength(500);
                l.HasOne<Account>().WithMany().HasForeignKey(x => x.BankAccountId).OnDelete(DeleteBehavior.Restrict);
                l.HasOne<JournalEntry>().WithMany().HasForeignKey(x => x.EntryId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(g => g.Adjustments).UsePropertyAccessMode(PropertyAccessMode.Field);
            b.OwnsMany(g => g.ReportsDue, l =>
            {
                l.ToTable("GrantReportsDue");
                l.WithOwner().HasForeignKey("GrantId");
                l.HasKey("GrantId", nameof(OpenBook.Domain.Nonprofit.GrantReportDue.LineNumber));
                l.Property(x => x.Title).HasMaxLength(200);
            });
            b.Navigation(g => g.ReportsDue).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<OpenBook.Domain.Nonprofit.RecurringGift>(b =>
        {
            b.ToTable("RecurringGifts");
            b.HasKey(t => t.Id);
            b.Property(t => t.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
            b.Property(t => t.Frequency).HasConversion<string>().HasMaxLength(20);
            b.Property(t => t.Memo).HasMaxLength(OpenBook.Domain.Nonprofit.Donation.MaxTextLength);
            b.Ignore(t => t.NextDate);
            b.HasIndex(t => t.DonorId);
            b.HasOne<Customer>().WithMany().HasForeignKey(t => t.DonorId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(t => t.DepositAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(t => t.IncomeAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Segment>().WithMany().HasForeignKey(t => t.ClassId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<OpenBook.Domain.Nonprofit.Pledge>().WithMany().HasForeignKey(t => t.PledgeId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OpenBook.Domain.Nonprofit.GiftSettings>(b =>
        {
            b.ToTable("GiftSettings");
            b.HasKey(s => s.Id);
            b.Property(s => s.Ein).HasMaxLength(10);
            b.Property(s => s.SignerName).HasMaxLength(100);
            b.Property(s => s.SignerTitle).HasMaxLength(100);
            b.Property(s => s.Intro).HasMaxLength(OpenBook.Domain.Nonprofit.GiftSettings.MaxTextLength);
        });

        modelBuilder.Entity<OpenBook.Domain.Channels.ChannelReturn>(b =>
        {
            b.ToTable("ChannelReturns");
            b.HasKey(r => r.Id);
            b.HasIndex(r => r.BatchId);
            b.Property(r => r.Memo).HasMaxLength(OpenBook.Domain.Channels.ChannelReturn.MaxMemoLength);
            b.Property(r => r.Status).HasConversion<string>().HasMaxLength(20);
            b.HasOne<OpenBook.Domain.Channels.SalesChannel>().WithMany().HasForeignKey(r => r.ChannelId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<OpenBook.Domain.Channels.ChannelOrderBatch>().WithMany().HasForeignKey(r => r.BatchId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(r => r.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(r => r.Lines, l =>
            {
                l.ToTable("ChannelReturnLines");
                l.WithOwner().HasForeignKey("ChannelReturnId");
                l.HasKey("ChannelReturnId", nameof(OpenBook.Domain.Channels.ChannelReturnLine.LineNumber));
                l.Property(x => x.Quantity).HasColumnName("QuantityTenThousandths").HasConversion(TenThousandths);
            });
            b.Navigation(r => r.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<OpenBook.Domain.Channels.ChannelSku>(b =>
        {
            b.ToTable("ChannelSkus");
            b.HasKey(x => x.Id);
            b.Property(x => x.Sku).HasMaxLength(100);
            b.HasIndex(x => new { x.ChannelId, x.Sku }).IsUnique();
            b.HasOne<OpenBook.Domain.Channels.SalesChannel>().WithMany().HasForeignKey(x => x.ChannelId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Item>().WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OpenBook.Domain.Projects.BillingRate>(b =>
        {
            b.ToTable("BillingRates");
            b.HasKey(r => r.Id);
            b.Property(r => r.Role).HasMaxLength(OpenBook.Domain.Projects.Worker.MaxRoleLength);
            b.Property(r => r.Rate).HasColumnName("RateTenThousandths").HasConversion(TenThousandths);
            b.HasIndex(r => r.CustomerId);
            b.HasOne<Customer>().WithMany().HasForeignKey(r => r.CustomerId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<OpenBook.Domain.Projects.Worker>().WithMany().HasForeignKey(r => r.WorkerId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Item>().WithMany().HasForeignKey(r => r.ItemId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OpenBook.Domain.Nonprofit.AllocationRule>(b =>
        {
            b.ToTable("AllocationRules");
            b.HasKey(r => r.Id);
            b.Property(r => r.Name).HasMaxLength(OpenBook.Domain.Nonprofit.AllocationRule.MaxNameLength);
            b.HasOne<Account>().WithMany().HasForeignKey(r => r.AccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Segment>().WithMany().HasForeignKey(r => r.PoolClassId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(r => r.Shares, s =>
            {
                s.ToTable("AllocationShares");
                s.WithOwner().HasForeignKey("RuleId");
                s.HasKey("RuleId", nameof(OpenBook.Domain.Nonprofit.AllocationShare.LineNumber));
                s.Property(x => x.Percent).HasColumnName("PercentTenThousandths").HasConversion(TenThousandths);
                s.HasOne<Segment>().WithMany().HasForeignKey(x => x.ClassId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(r => r.Shares).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<OpenBook.Domain.Nonprofit.AllocationRun>(b =>
        {
            b.ToTable("AllocationRuns");
            b.HasKey(r => r.Id);
            b.Property(r => r.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
            b.Property(r => r.Status).HasConversion<string>().HasMaxLength(20);
            b.HasOne<OpenBook.Domain.Nonprofit.AllocationRule>().WithMany().HasForeignKey(r => r.RuleId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(r => r.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OpenBook.Domain.Projects.TimeSheet>(b =>
        {
            b.ToTable("TimeSheets");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Hours).HasColumnName("HoursTenThousandths").HasConversion(TenThousandths);
            b.Property(x => x.SubmittedBy).HasMaxLength(100);
            b.Property(x => x.ReviewedBy).HasMaxLength(100);
            b.Property(x => x.Note).HasMaxLength(OpenBook.Domain.Projects.TimeSheet.MaxNoteLength);
            b.Ignore(x => x.Locks);
            b.HasIndex(x => new { x.WorkerId, x.WeekStart }).IsUnique();
            b.HasIndex(x => x.Status);
            b.HasOne<OpenBook.Domain.Projects.Worker>().WithMany().HasForeignKey(x => x.WorkerId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OpenBook.Domain.Nonprofit.DonationCheckout>(b =>
        {
            b.ToTable("DonationCheckouts");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.SessionId).HasMaxLength(200);
            b.HasIndex(x => x.SessionId).IsUnique();
            b.Property(x => x.Provider).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.ProviderLinkId).HasMaxLength(100);
            b.Property(x => x.Url).HasMaxLength(2000);
            b.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
            b.Property(x => x.Name).HasMaxLength(OpenBook.Domain.Nonprofit.DonationCheckout.MaxNameLength);
            b.Property(x => x.Email).HasMaxLength(OpenBook.Domain.Nonprofit.DonationCheckout.MaxEmailLength);
            b.Property(x => x.Note).HasMaxLength(OpenBook.Domain.Nonprofit.DonationCheckout.MaxNoteLength);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            b.HasOne<OpenBook.Domain.Nonprofit.Donation>().WithMany().HasForeignKey(x => x.DonationId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OpenBook.Domain.Nonprofit.Household>(b =>
        {
            b.ToTable("Households");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Name).HasMaxLength(OpenBook.Domain.Nonprofit.Household.MaxNameLength);
            b.Property(x => x.Salutation).HasMaxLength(OpenBook.Domain.Nonprofit.Household.MaxNameLength);
            b.Ignore(x => x.AddressedTo);
            b.HasOne<Customer>().WithMany().HasForeignKey(x => x.PrimaryDonorId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(x => x.Members, m =>
            {
                m.ToTable("HouseholdMembers");
                m.WithOwner().HasForeignKey(x => x.HouseholdId);
                m.HasKey(x => x.Id);
                m.Property(x => x.Id).ValueGeneratedNever();
                // A donor is in one household at most.
                m.HasIndex(x => x.DonorId).IsUnique();
                m.HasOne<Customer>().WithMany().HasForeignKey(x => x.DonorId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(x => x.Members).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<OpenBook.Domain.Nonprofit.SoftCredit>(b =>
        {
            b.ToTable("SoftCredits");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
            b.Property(x => x.Note).HasMaxLength(OpenBook.Domain.Nonprofit.SoftCredit.MaxNoteLength);
            b.HasIndex(x => new { x.DonationId, x.DonorId }).IsUnique();
            b.HasIndex(x => x.DonorId);
            b.HasOne<OpenBook.Domain.Nonprofit.Donation>().WithMany().HasForeignKey(x => x.DonationId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Customer>().WithMany().HasForeignKey(x => x.DonorId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OpenBook.Domain.Nonprofit.GiftHistory>(b =>
        {
            b.ToTable("GiftHistory");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
            b.Property(x => x.GoodsValue).HasColumnName("GoodsValueMinor").HasConversion(MinorUnits);
            b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Description).HasMaxLength(OpenBook.Domain.Nonprofit.GiftHistory.MaxTextLength);
            b.Property(x => x.GoodsDescription).HasMaxLength(OpenBook.Domain.Nonprofit.GiftHistory.MaxTextLength);
            b.Property(x => x.Reference).HasMaxLength(OpenBook.Domain.Nonprofit.Donation.MaxReferenceLength);
            b.Ignore(x => x.Deductible);
            b.HasIndex(x => new { x.DonorId, x.Date });
            b.HasOne<Customer>().WithMany().HasForeignKey(x => x.DonorId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OpenBook.Domain.Projects.ExpenseClaim>(b =>
        {
            b.ToTable("ExpenseClaims");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.HasIndex(x => x.Number).IsUnique();
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Memo).HasMaxLength(OpenBook.Domain.Projects.ExpenseClaim.MaxNoteLength);
            b.Property(x => x.SubmittedBy).HasMaxLength(200);
            b.Property(x => x.ReviewedBy).HasMaxLength(200);
            b.Property(x => x.Note).HasMaxLength(OpenBook.Domain.Projects.ExpenseClaim.MaxNoteLength);
            b.Ignore(x => x.Total);
            b.HasIndex(x => x.WorkerId);
            b.HasIndex(x => x.Status);
            b.HasOne<OpenBook.Domain.Projects.Worker>().WithMany().HasForeignKey(x => x.WorkerId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Bill>().WithMany().HasForeignKey(x => x.BillId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(x => x.Lines, l =>
            {
                l.ToTable("ExpenseClaimLines");
                l.WithOwner().HasForeignKey("ExpenseClaimId");
                l.HasKey("ExpenseClaimId", nameof(OpenBook.Domain.Projects.ExpenseClaimLine.LineNumber));
                l.Property(x => x.LineNumber).ValueGeneratedNever();
                l.Property(x => x.Description).HasMaxLength(OpenBook.Domain.Projects.ExpenseClaimLine.MaxDescriptionLength);
                l.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
                l.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
                l.HasOne<Customer>().WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(x => x.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<OpenBook.Domain.Projects.PreBill>(b =>
        {
            b.ToTable("PreBills");
            b.HasKey(x => x.Id);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Memo).HasMaxLength(OpenBook.Domain.Projects.PreBill.MaxMemoLength);
            b.Property(x => x.CreatedBy).HasMaxLength(100);
            b.Ignore(x => x.Worked);
            b.Ignore(x => x.Billed);
            b.HasIndex(x => x.Status);
            b.HasOne<Customer>().WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Invoice>().WithMany().HasForeignKey(x => x.InvoiceId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(x => x.Lines, l =>
            {
                l.ToTable("PreBillLines");
                l.WithOwner().HasForeignKey("PreBillId");
                l.HasKey("PreBillId", nameof(OpenBook.Domain.Projects.PreBillLine.LineNumber));
                l.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
                l.Property(x => x.Description).HasMaxLength(500);
                l.Property(x => x.Hours).HasColumnName("HoursTenThousandths").HasConversion(TenThousandths);
                l.Property(x => x.Worked).HasColumnName("WorkedMinor").HasConversion(MinorUnits);
                l.Property(x => x.Billed).HasColumnName("BilledMinor").HasConversion(MinorUnits);
                l.Property(x => x.Reason).HasMaxLength(OpenBook.Domain.Projects.PreBillLine.MaxReasonLength);
            });
            b.Navigation(x => x.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<OpenBook.Domain.Projects.TimeEntry>(b =>
        {
            b.ToTable("TimeEntries");
            b.HasKey(t => t.Id);
            b.HasIndex(t => new { t.WorkerId, t.Date });
            b.HasIndex(t => t.CustomerId);
            b.HasIndex(t => t.InvoiceId);
            b.Property(t => t.Hours).HasColumnName("HoursTenThousandths").HasConversion(TenThousandths);
            b.Property(t => t.BillRate).HasColumnName("BillRateTenThousandths").HasConversion(TenThousandths);
            b.Property(t => t.CostRate).HasColumnName("CostRateTenThousandths").HasConversion(TenThousandths);
            b.Property(t => t.Notes).HasMaxLength(1000);
            b.Property(t => t.RateSource).HasMaxLength(100);
            b.Ignore(t => t.IsRunning);
            b.Ignore(t => t.Amount);
            b.Ignore(t => t.Cost);
            b.Ignore(t => t.Worked);
            b.Ignore(t => t.WrittenOff);
            b.Ignore(t => t.RateBilled);
            b.Property(t => t.BilledAmount).HasColumnName("BilledAmountMinor").HasConversion(NullableMinorUnits);
            b.Property(t => t.TakenBackAmount).HasColumnName("TakenBackAmountMinor").HasConversion(NullableMinorUnits);
            b.Property(t => t.WriteDownReason).HasMaxLength(200);
            b.Property(t => t.WrittenDownBy).HasMaxLength(100);
            b.HasOne<OpenBook.Domain.Projects.Worker>().WithMany().HasForeignKey(t => t.WorkerId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Customer>().WithMany().HasForeignKey(t => t.CustomerId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Item>().WithMany().HasForeignKey(t => t.ItemId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Invoice>().WithMany().HasForeignKey(t => t.InvoiceId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OpenBook.Domain.Projects.MileageTrip>(b =>
        {
            b.ToTable("MileageTrips");
            b.HasKey(t => t.Id);
            b.Property(t => t.BilledAmount).HasColumnName("BilledAmountMinor").HasConversion(NullableMinorUnits);
            b.Property(t => t.WriteDownReason).HasMaxLength(200);
            b.Property(t => t.WrittenDownBy).HasMaxLength(100);
            b.Ignore(t => t.Worked);
            b.Ignore(t => t.RateBilled);
            b.HasIndex(t => t.Date);
            b.HasIndex(t => t.CustomerId);
            b.HasIndex(t => t.InvoiceId);
            b.Property(t => t.Miles).HasColumnName("MilesTenThousandths").HasConversion(TenThousandths);
            b.Property(t => t.BillRate).HasColumnName("BillRateTenThousandths").HasConversion(TenThousandths);
            b.Property(t => t.Purpose).HasMaxLength(500);
            b.Property(t => t.Vehicle).HasMaxLength(100);
            b.Property(t => t.FromPlace).HasMaxLength(200);
            b.Property(t => t.ToPlace).HasMaxLength(200);
            b.Ignore(t => t.Amount);
            b.HasOne<OpenBook.Domain.Projects.Worker>().WithMany().HasForeignKey(t => t.WorkerId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Customer>().WithMany().HasForeignKey(t => t.CustomerId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Invoice>().WithMany().HasForeignKey(t => t.InvoiceId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OpenBook.Domain.Projects.MileageRate>(b =>
        {
            b.ToTable("MileageRates");
            b.HasKey(r => r.Year);
            b.Property(r => r.Year).ValueGeneratedNever();
            b.Property(r => r.Rate).HasColumnName("RateTenThousandths").HasConversion(TenThousandths);
        });
    }

    private static void ConfigureSales(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Customer>(b =>
        {
            b.ToTable("Customers");
            b.HasKey(c => c.Id);
            b.Property(c => c.CreditLimit).HasColumnName("CreditLimitMinor").HasConversion(NullableMinorUnits);
            b.Property(c => c.DisplayName).HasMaxLength(200);
            b.HasIndex(c => c.DisplayName).IsUnique();
            b.Property(c => c.CompanyName).HasMaxLength(200);
            b.Property(c => c.Email).HasMaxLength(320);
            b.Property(c => c.Phone).HasMaxLength(50);
            b.Property(c => c.BillingAddress).HasMaxLength(500);
            b.Property(c => c.ShippingAddress).HasMaxLength(500);
            b.Property(c => c.Notes).HasMaxLength(2000);
            b.Property(c => c.EarlyPaymentDiscountPercent).HasColumnName("EarlyPaymentDiscountPercentTenThousandths").HasConversion(TenThousandths);
            b.Ignore(c => c.Terms);
            b.HasOne<TaxCode>().WithMany().HasForeignKey(c => c.TaxCodeId).OnDelete(DeleteBehavior.Restrict);
            b.Property(c => c.ExemptionCertificate).HasMaxLength(50);
            b.Property(c => c.ExemptionReason).HasConversion<string>().HasMaxLength(20);
            b.Property(c => c.ExemptionRegions).HasMaxLength(100);
            b.HasOne<PriceLevel>().WithMany().HasForeignKey(c => c.PriceLevelId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<FormDesign>().WithMany().HasForeignKey(c => c.FormDesignId).OnDelete(DeleteBehavior.Restrict);
            b.Property(c => c.EmailCc).HasMaxLength(1000);
            b.Property(c => c.EmailPdf).HasConversion<string>().HasMaxLength(10);
            b.Property(c => c.TextNumber).HasMaxLength(PhoneNumbers.MaxLength);
            b.Ignore(c => c.CanBeTexted);
            b.Property(c => c.TimeBillingFormat).HasConversion<string>().HasMaxLength(20);
            b.Property(c => c.DefaultMarkupPercent).HasColumnName("DefaultMarkupTenThousandths").HasConversion(TenThousandths);
            b.HasOne<Customer>().WithMany().HasForeignKey(c => c.ParentId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Territory>().WithMany().HasForeignKey(c => c.TerritoryId).OnDelete(DeleteBehavior.Restrict);
        });

        // Sales territories (L22 S7): never deleted, so a customer's or a cover's territory always exists.
        modelBuilder.Entity<Territory>(b =>
        {
            b.ToTable("Territories");
            b.HasKey(t => t.Id);
            b.Property(t => t.Name).HasMaxLength(Territory.MaxNameLength);
            b.HasIndex(t => t.Name).IsUnique();
        });

        modelBuilder.Entity<TerritoryCover>(b =>
        {
            b.ToTable("TerritoryCovers");
            b.HasKey(c => new { c.WorkerId, c.TerritoryId });
            b.HasIndex(c => c.TerritoryId);
            b.HasOne<OpenBook.Domain.Projects.Worker>().WithMany().HasForeignKey(c => c.WorkerId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Territory>().WithMany().HasForeignKey(c => c.TerritoryId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PriceLevel>(b =>
        {
            b.ToTable("PriceLevels");
            b.HasKey(l => l.Id);
            b.Property(l => l.Name).HasMaxLength(100);
            b.HasIndex(l => l.Name).IsUnique();
            b.Property(l => l.Kind).HasConversion<string>().HasMaxLength(20);
            b.Property(l => l.Percent).HasColumnName("PercentTenThousandths").HasConversion(TenThousandths);
            b.HasOne<PriceLevel>().WithMany().HasForeignKey(l => l.BasedOnId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(l => l.Items, i =>
            {
                i.ToTable("PriceLevelItems");
                i.WithOwner().HasForeignKey("PriceLevelId");
                i.HasKey("PriceLevelId", nameof(PriceLevelItem.ItemId));
                // The column kept its name when lines learned to take a percent or amount off (L20 E8): Kind says which.
                i.Property(x => x.Value).HasColumnName("PriceTenThousandths").HasConversion(TenThousandths);
                i.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
                i.Ignore(x => x.Price);
                // L20 E9: the line's item field values, as JSON (labels only; read back whole with the level).
                i.Property(x => x.Fields).HasColumnName("FieldValues").HasConversion(FieldValuesJson, FieldValuesComparer).HasMaxLength(4000);
                i.HasOne<Item>().WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(l => l.Items).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<PriceRule>(b =>
        {
            b.ToTable("PriceRules");
            b.HasKey(r => r.Id);
            b.Property(r => r.Name).HasMaxLength(100);
            b.HasIndex(r => r.Name).IsUnique();
            b.Property(r => r.Customers).HasConversion<string>().HasMaxLength(20);
            b.Property(r => r.Adjustment).HasConversion<string>().HasMaxLength(20);
            b.Property(r => r.Rounding).HasConversion<string>().HasMaxLength(20);
            b.Property(r => r.Value).HasColumnName("ValueTenThousandths").HasConversion(TenThousandths);
            b.Property(r => r.MinQuantity).HasColumnName("MinQuantityTenThousandths").HasConversion(NullableTenThousandths);
            b.Property(r => r.MaxQuantity).HasColumnName("MaxQuantityTenThousandths").HasConversion(NullableTenThousandths);
            b.Ignore(r => r.AllItems);
            b.OwnsMany(r => r.Targets, t =>
            {
                t.ToTable("PriceRuleTargets");
                t.WithOwner().HasForeignKey("PriceRuleId");
                t.HasKey("PriceRuleId", nameof(PriceRuleTarget.Kind), nameof(PriceRuleTarget.TargetId));
                t.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
            });
            b.Navigation(r => r.Targets).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<Item>(b =>
        {
            b.ToTable("Items");
            b.HasKey(i => i.Id);
            b.Property(i => i.Name).HasMaxLength(100);
            b.HasIndex(i => i.Name).IsUnique();
            b.Property(i => i.Type).HasConversion<string>().HasMaxLength(20);
            b.Property(i => i.Description).HasMaxLength(1000);
            b.Property(i => i.Rate).HasColumnName("RateTenThousandths").HasConversion(TenThousandths);
            b.Property(i => i.PurchaseCost).HasColumnName("PurchaseCostTenThousandths").HasConversion(TenThousandths);
            b.Property(i => i.ReorderPoint).HasColumnName("ReorderPointTenThousandths").HasConversion(NullableTenThousandths);
            b.Property(i => i.ReorderQuantity).HasColumnName("ReorderQuantityTenThousandths").HasConversion(NullableTenThousandths);
            b.Ignore(i => i.IsInventory);
            b.OwnsMany(i => i.QuantityBreaks, q =>
            {
                q.ToTable("ItemQuantityBreaks");
                q.WithOwner().HasForeignKey("ItemId");
                q.HasKey("ItemId", nameof(QuantityBreak.FromQuantity));
                q.Property(x => x.FromQuantity).HasColumnName("FromQuantityTenThousandths").HasConversion(TenThousandths);
                q.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
                q.Property(x => x.Value).HasColumnName("ValueTenThousandths").HasConversion(TenThousandths);
            });
            b.Navigation(i => i.QuantityBreaks).UsePropertyAccessMode(PropertyAccessMode.Field);
            b.Property(i => i.CostMethod).HasConversion<string>().HasMaxLength(20);
            b.Property(i => i.Tracking).HasConversion<string>().HasMaxLength(20);
            b.Property(i => i.SellShort).HasConversion<string>().HasMaxLength(20);
            b.Property(i => i.Barcode).HasMaxLength(50);
            b.Property(i => i.Category).HasMaxLength(50);
            b.Property(i => i.Weight).HasColumnName("WeightTenThousandths").HasConversion(NullableTenThousandths);
            b.Property(i => i.Unit).HasMaxLength(Item.MaxUnitLength);
            b.Property(i => i.PackUnit).HasMaxLength(Item.MaxUnitLength);
            b.Property(i => i.PackSize).HasColumnName("PackSizeTenThousandths").HasConversion(NullableTenThousandths);
            b.Property(i => i.MinimumOrder).HasColumnName("MinimumOrderTenThousandths").HasConversion(NullableTenThousandths);
            b.Property(i => i.VariantOptions).HasMaxLength(Item.MaxVariantOptionsLength);
            b.HasIndex(i => i.VariantOfId); // no foreign key: SQLite would rebuild Items for one to itself; merging refuses a style
            b.Property(i => i.Volume).HasColumnName("VolumeTenThousandths").HasConversion(NullableTenThousandths);
            b.HasIndex(i => i.Barcode).IsUnique();
            b.Ignore(i => i.IsBundle);
            b.Ignore(i => i.IsAssembly);
            b.OwnsMany(i => i.Components, c =>
            {
                c.ToTable("ItemComponents");
                c.WithOwner().HasForeignKey("ItemId");
                c.HasKey("ItemId", nameof(ItemComponent.ComponentItemId));
                c.Property(x => x.Quantity).HasColumnName("QuantityTenThousandths").HasConversion(TenThousandths);
                c.HasIndex(x => x.ComponentItemId);
                c.HasOne<Item>().WithMany().HasForeignKey(x => x.ComponentItemId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(i => i.Components).UsePropertyAccessMode(PropertyAccessMode.Field);
            b.OwnsMany(i => i.Units, u =>
            {
                u.ToTable("ItemUnits");
                u.WithOwner().HasForeignKey("ItemId");
                u.HasKey("ItemId", nameof(ItemUnit.Name));
                u.Property(x => x.Name).HasMaxLength(Item.MaxUnitLength);
                u.Property(x => x.Factor).HasColumnName("FactorTenThousandths").HasConversion(TenThousandths);
                u.Property(x => x.Price).HasColumnName("PriceTenThousandths").HasConversion(NullableTenThousandths);
                u.Property(x => x.Barcode).HasMaxLength(50);
                u.HasIndex(x => x.Barcode).IsUnique();
            });
            b.Navigation(i => i.Units).UsePropertyAccessMode(PropertyAccessMode.Field);
            b.Ignore(i => i.Codes);
            b.OwnsMany(i => i.OtherBarcodes, c =>
            {
                c.ToTable("ItemBarcodes");
                c.WithOwner().HasForeignKey("ItemId");
                c.HasKey("ItemId", nameof(ItemBarcode.Code));
                c.Property(x => x.Code).HasMaxLength(50);
                c.Property(x => x.Unit).HasMaxLength(Item.MaxUnitLength);
                c.HasIndex(x => x.Code).IsUnique();
            });
            b.Navigation(i => i.OtherBarcodes).UsePropertyAccessMode(PropertyAccessMode.Field);
            b.HasOne<Account>().WithMany().HasForeignKey(i => i.IncomeAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(i => i.InventoryAssetAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(i => i.CostAccountId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Warehouse>(b =>
        {
            b.ToTable("Warehouses");
            b.HasKey(x => x.Id);
            b.Property(x => x.Name).HasMaxLength(Warehouse.MaxNameLength);
            b.HasIndex(x => x.Name).IsUnique();
            b.Property(x => x.Address).HasMaxLength(500);
            b.Ignore(x => x.Key);
        });

        modelBuilder.Entity<PendingBuild>(b =>
        {
            b.ToTable("PendingBuilds");
            b.HasKey(x => x.Id);
            b.Property(x => x.Quantity).HasColumnName("QuantityTenThousandths").HasConversion(TenThousandths);
            b.Property(x => x.Reference).HasMaxLength(30);
            b.Property(x => x.Memo).HasMaxLength(1000);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.CreatedBy).HasMaxLength(100);
            b.HasIndex(x => x.Status);
            b.HasOne<Item>().WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<AssemblyBuild>().WithMany().HasForeignKey(x => x.BuildId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<LotDetail>(b =>
        {
            b.ToTable("LotDetails");
            b.HasKey(x => new { x.ItemId, x.Lot });
            b.Property(x => x.Lot).HasMaxLength(LotText.MaxLotLength);
            b.HasIndex(x => x.ExpiresOn);
            b.HasOne<Item>().WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Bin>(b =>
        {
            b.ToTable("Bins");
            b.HasKey(x => x.Id);
            b.Property(x => x.Name).HasMaxLength(Bin.MaxNameLength);
            b.HasIndex(x => new { x.WarehouseId, x.Name }).IsUnique();
            b.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<StockTransfer>(b =>
        {
            b.ToTable("StockTransfers");
            b.HasKey(x => x.Id);
            b.Property(x => x.Reference).HasMaxLength(30);
            b.Property(x => x.Memo).HasMaxLength(1000);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            b.OwnsMany(x => x.Lines, l =>
            {
                l.ToTable("StockTransferLines");
                l.WithOwner().HasForeignKey("StockTransferId");
                l.HasKey("StockTransferId", nameof(StockTransferLine.LineNumber));
                l.Property(x => x.Quantity).HasColumnName("QuantityTenThousandths").HasConversion(TenThousandths);
                l.Property(x => x.Lots).HasMaxLength(1000);
                l.Ignore(x => x.From);
                l.Ignore(x => x.To);
                l.HasOne<Item>().WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Restrict);
                l.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.FromWarehouseId).OnDelete(DeleteBehavior.Restrict);
                l.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.ToWarehouseId).OnDelete(DeleteBehavior.Restrict);
                l.HasOne<Bin>().WithMany().HasForeignKey(x => x.FromBinId).OnDelete(DeleteBehavior.Restrict);
                l.HasOne<Bin>().WithMany().HasForeignKey(x => x.ToBinId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(x => x.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<AssemblyBuild>(b =>
        {
            b.ToTable("AssemblyBuilds");
            b.HasKey(x => x.Id);
            b.Property(x => x.Quantity).HasColumnName("QuantityTenThousandths").HasConversion(TenThousandths);
            b.Property(x => x.Reference).HasMaxLength(30);
            b.Property(x => x.Memo).HasMaxLength(1000);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            b.Ignore(x => x.Cost);
            b.Property(x => x.Lots).HasMaxLength(1000);
            b.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => x.ItemId);
            b.HasOne<Item>().WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(x => x.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(x => x.Lines, l =>
            {
                l.ToTable("AssemblyBuildLines");
                l.Property(x => x.Lots).HasMaxLength(1000);
                l.WithOwner().HasForeignKey("AssemblyBuildId");
                l.HasKey("AssemblyBuildId", nameof(AssemblyBuildLine.LineNumber));
                l.Property(x => x.Quantity).HasColumnName("QuantityTenThousandths").HasConversion(TenThousandths);
                l.Property(x => x.Cost).HasColumnName("CostMinor").HasConversion(MinorUnits);
                l.HasOne<Item>().WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(x => x.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<LandedCost>(b =>
        {
            b.ToTable("LandedCosts");
            b.HasKey(x => x.Id);
            b.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
            b.Property(x => x.Method).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Memo).HasMaxLength(1000);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            b.Ignore(x => x.BillIds);
            b.HasOne<Account>().WithMany().HasForeignKey(x => x.FromAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(x => x.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(x => x.Lines, l =>
            {
                l.ToTable("LandedCostLines");
                l.WithOwner().HasForeignKey("LandedCostId");
                l.HasKey("LandedCostId", nameof(LandedCostLine.LineNumber));
                l.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
                l.Property(x => x.ToStock).HasColumnName("ToStockMinor").HasConversion(MinorUnits);
                l.Ignore(x => x.ToCostOfSales);
                l.HasIndex(x => x.BillId);
                l.HasOne<Bill>().WithMany().HasForeignKey(x => x.BillId).OnDelete(DeleteBehavior.Restrict);
                l.HasOne<InventoryMovement>().WithMany().HasForeignKey(x => x.LayerId).OnDelete(DeleteBehavior.Restrict);
                l.HasOne<Item>().WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(x => x.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<InventoryMovement>(b =>
        {
            b.ToTable("InventoryMovements");
            b.HasKey(m => m.Id);
            b.Property(m => m.SourceType).HasMaxLength(40);
            b.Property(m => m.Quantity).HasColumnName("QuantityTenThousandths").HasConversion(TenThousandths);
            b.Property(m => m.Cost).HasColumnName("CostMinor").HasConversion(MinorUnits);
            b.Ignore(m => m.IsReceipt);
            b.Ignore(m => m.Place);
            b.Property(m => m.Lot).HasMaxLength(50);
            b.HasIndex(m => new { m.ItemId, m.Lot });
            b.HasOne<Warehouse>().WithMany().HasForeignKey(m => m.WarehouseId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Bin>().WithMany().HasForeignKey(m => m.BinId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(m => new { m.ItemId, m.Date });
            b.HasIndex(m => m.LayerId);
            b.HasIndex(m => new { m.SourceType, m.SourceId });
            b.HasOne<Item>().WithMany().HasForeignKey(m => m.ItemId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<InventoryAdjustment>(b =>
        {
            b.ToTable("InventoryAdjustments");
            b.HasKey(a => a.Id);
            b.Property(a => a.Reference).HasMaxLength(30);
            b.Property(a => a.Memo).HasMaxLength(1000);
            b.Property(a => a.Status).HasConversion<string>().HasMaxLength(20);
            b.Ignore(a => a.ValueChange);
            b.HasIndex(a => a.JournalEntryId).IsUnique();
            b.HasOne<Account>().WithMany().HasForeignKey(a => a.AdjustmentAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(a => a.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(a => a.Lines, l =>
            {
                l.ToTable("InventoryAdjustmentLines");
                l.WithOwner().HasForeignKey("InventoryAdjustmentId");
                l.HasKey("InventoryAdjustmentId", nameof(InventoryAdjustmentLine.LineNumber));
                l.Property(x => x.QuantityChange).HasColumnName("QuantityChangeTenThousandths").HasConversion(TenThousandths);
                l.Property(x => x.ValueChange).HasColumnName("ValueChangeMinor").HasConversion(MinorUnits);
                l.Property(x => x.Lots).HasMaxLength(1000);
                l.HasOne<Item>().WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Restrict);
                l.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Restrict);
                l.HasOne<Bin>().WithMany().HasForeignKey(x => x.BinId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(a => a.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        void SalesLines<TOwner>(OwnedNavigationBuilder<TOwner, SalesLine> l, string table, string ownerKey)
            where TOwner : class
        {
            // Written-off returns (L17 W5) are a credit memo's only.
            if (table == "CreditMemoLines")
                l.Property(x => x.WriteOff);
            else
                l.Ignore(x => x.WriteOff);
            l.ToTable(table);
            l.WithOwner().HasForeignKey(ownerKey);
            l.HasKey(ownerKey, nameof(SalesLine.LineNumber));
            l.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
            l.Property(x => x.Description).HasMaxLength(1000);
            l.Property(x => x.Quantity).HasColumnName("QuantityTenThousandths").HasConversion(TenThousandths);
            l.Property(x => x.Rate).HasColumnName("RateTenThousandths").HasConversion(TenThousandths);
            l.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
            l.Property(x => x.ListRate).HasColumnName("ListRateTenThousandths").HasConversion(NullableTenThousandths);
            l.Property(x => x.PriceSource).HasMaxLength(200);
            l.Property(x => x.Lots).HasMaxLength(1000);
            l.Property(x => x.Group).HasMaxLength(100);
            l.Property(x => x.Person).HasMaxLength(100);
            l.Property(x => x.UnitName).HasMaxLength(Item.MaxUnitLength);
            l.Property(x => x.UnitFactor).HasColumnName("UnitFactorTenThousandths").HasConversion(TenThousandths);
            l.Property(x => x.DropShip);
            l.Ignore(x => x.BaseQuantity);
            l.Ignore(x => x.Saved);
            l.HasOne<Item>().WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Restrict);
            l.HasOne<Account>().WithMany().HasForeignKey(x => x.IncomeAccountId).OnDelete(DeleteBehavior.Restrict);
            l.HasOne<TaxRate>().WithMany().HasForeignKey(x => x.TaxRateId).OnDelete(DeleteBehavior.Restrict);
            l.HasOne<Segment>().WithMany().HasForeignKey(x => x.ClassId).OnDelete(DeleteBehavior.Restrict);
        }

        // Quotes and sales orders waiting for approval of their prices (L22 S6).
        void PriceApproved<TDocument>(EntityTypeBuilder<TDocument> b)
            where TDocument : class
        {
            b.Property<PriceApproval>("Approval").HasConversion<string>().HasMaxLength(20);
            b.Property<string?>("ApprovalReason").HasMaxLength(PriceApprovals.MaxReasonLength);
            b.Property<string?>("ApprovalAskedBy").HasMaxLength(200);
            b.Property<string?>("ApprovalDecidedBy").HasMaxLength(200);
            b.Property<string?>("ApprovalNote").HasMaxLength(500);
            b.Ignore("CanGoOut");
        }

        void TaxedDocument<TDocument>(EntityTypeBuilder<TDocument> b)
            where TDocument : class
        {
            b.HasOne<TaxCode>().WithMany().HasForeignKey("TaxCodeId").OnDelete(DeleteBehavior.Restrict);
            b.Property<string?>("TaxExemption").HasMaxLength(200);
            b.Ignore("TaxTotal");
            b.Ignore("Subtotal");
        }

        modelBuilder.Entity<Invoice>(b =>
        {
            b.ToTable("Invoices");
            TaxedDocument(b);
            b.HasKey(i => i.Id);
            b.Property(i => i.Number).HasMaxLength(20);
            b.HasIndex(i => i.Number).IsUnique();
            b.HasIndex(i => new { i.CustomerId, i.Date });
            b.Property(i => i.Memo).HasMaxLength(1000);
            b.Property(i => i.Total).HasColumnName("TotalMinor").HasConversion(MinorUnits);
            b.Property(i => i.AmountPaid).HasColumnName("AmountPaidMinor").HasConversion(MinorUnits);
            b.Property(i => i.WrittenOff).HasColumnName("WrittenOffMinor").HasConversion(MinorUnits);
            b.Property(i => i.Status).HasConversion<string>().HasMaxLength(20);
            b.Ignore(i => i.Balance);
            b.Ignore(i => i.IsOpen);
            b.Property(i => i.EarlyPaymentDiscountPercent).HasColumnName("EarlyPaymentDiscountPercentTenThousandths").HasConversion(TenThousandths);
            b.HasOne<Estimate>().WithMany().HasForeignKey(i => i.EstimateId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<RecurringInvoice>().WithMany().HasForeignKey(i => i.RecurringInvoiceId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Invoice>().WithMany().HasForeignKey(i => i.LateFeeForInvoiceId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(i => new { i.LateFeeForInvoiceId, i.LateFeeOn }).IsUnique();
            b.HasOne<SalesOrder>().WithMany().HasForeignKey(i => i.SalesOrderId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(i => i.SourceLines, l =>
            {
                l.ToTable("InvoiceSourceLines");
                l.WithOwner().HasForeignKey("InvoiceId");
                l.HasKey("InvoiceId", nameof(InvoiceSourceLine.LineNumber));
                l.Property(x => x.Quantity).HasColumnName("QuantityTenThousandths").HasConversion(TenThousandths);
            });
            b.Navigation(i => i.SourceLines).UsePropertyAccessMode(PropertyAccessMode.Field);
            b.HasIndex(i => i.JournalEntryId).IsUnique();
            b.HasOne<Customer>().WithMany().HasForeignKey(i => i.CustomerId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(i => i.ReceivableAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(i => i.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(i => i.Lines, l => SalesLines(l, "InvoiceLines", "InvoiceId"));
            b.Navigation(i => i.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<SalesReceipt>(b =>
        {
            b.ToTable("SalesReceipts");
            TaxedDocument(b);
            b.HasKey(r => r.Id);
            b.Property(r => r.Method).HasConversion<string>().HasMaxLength(20);
            b.Property(r => r.Number).HasMaxLength(20);
            b.HasIndex(r => r.Number).IsUnique();
            b.Property(r => r.Reference).HasMaxLength(30);
            b.Property(r => r.Memo).HasMaxLength(1000);
            b.Property(r => r.Total).HasColumnName("TotalMinor").HasConversion(MinorUnits);
            b.Property(r => r.Status).HasConversion<string>().HasMaxLength(20);
            b.HasIndex(r => r.JournalEntryId).IsUnique();
            b.HasOne<Customer>().WithMany().HasForeignKey(r => r.CustomerId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(r => r.DepositAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<BankDeposit>().WithMany().HasForeignKey(r => r.DepositId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(r => r.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(r => r.Lines, l => SalesLines(l, "SalesReceiptLines", "SalesReceiptId"));
            b.Navigation(r => r.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<CustomerPayment>(b =>
        {
            b.ToTable("CustomerPayments");
            b.HasKey(p => p.Id);
            b.Property(p => p.Method).HasConversion<string>().HasMaxLength(20);
            b.Property(p => p.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
            b.Property(p => p.Reference).HasMaxLength(30);
            b.Property(p => p.Memo).HasMaxLength(1000);
            b.Property(p => p.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(p => p.AmountRefunded).HasColumnName("AmountRefundedMinor").HasConversion(MinorUnits);
            b.Property(p => p.ReturnFee).HasColumnName("ReturnFeeMinor").HasConversion(MinorUnits);
            b.Property(p => p.ReturnReason).HasMaxLength(500);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(p => p.ReturnEntryId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(p => p.ReturnAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(p => p.ReturnedOn);
            b.Ignore(p => p.AmountApplied);
            b.Ignore(p => p.DiscountTaken);
            b.Ignore(p => p.Unapplied);
            b.HasOne<BankDeposit>().WithMany().HasForeignKey(p => p.DepositId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(p => new { p.CustomerId, p.Date });
            b.HasIndex(p => p.JournalEntryId).IsUnique();
            b.HasOne<Customer>().WithMany().HasForeignKey(p => p.CustomerId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(p => p.DepositAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(p => p.ReceivableAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(p => p.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(p => p.Applications, a =>
            {
                a.ToTable("PaymentApplications");
                a.WithOwner().HasForeignKey("CustomerPaymentId");
                a.HasKey("CustomerPaymentId", nameof(PaymentApplication.InvoiceId));
                a.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
                a.Property(x => x.Discount).HasColumnName("DiscountMinor").HasConversion(MinorUnits);
                a.Ignore(x => x.Settled);
                a.HasIndex(x => x.InvoiceId);
                a.HasOne<Invoice>().WithMany().HasForeignKey(x => x.InvoiceId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(p => p.Applications).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<Estimate>(b =>
        {
            b.ToTable("Estimates");
            PriceApproved(b);
            TaxedDocument(b);
            b.HasKey(e => e.Id);
            b.Property(e => e.Number).HasMaxLength(20);
            b.HasIndex(e => e.Number).IsUnique();
            b.HasIndex(e => new { e.CustomerId, e.Date });
            b.Property(e => e.Memo).HasMaxLength(1000);
            b.Property(e => e.Total).HasColumnName("TotalMinor").HasConversion(MinorUnits);
            b.Property(e => e.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(e => e.RespondedBy).HasMaxLength(100);
            b.Property(e => e.ResponseNote).HasMaxLength(500);
            b.HasOne<Customer>().WithMany().HasForeignKey(e => e.CustomerId).OnDelete(DeleteBehavior.Restrict);
            // No FK to Invoices: invoices already reference their estimate, and the two would form a cycle.
            b.OwnsMany(e => e.Lines, l => SalesLines(l, "EstimateLines", "EstimateId"));
            b.Navigation(e => e.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<CreditMemo>(b =>
        {
            b.ToTable("CreditMemos");
            TaxedDocument(b);
            b.HasKey(c => c.Id);
            b.Property(c => c.Number).HasMaxLength(20);
            b.HasIndex(c => c.Number).IsUnique();
            b.HasIndex(c => new { c.CustomerId, c.Date });
            b.Property(c => c.Memo).HasMaxLength(1000);
            b.Property(c => c.Total).HasColumnName("TotalMinor").HasConversion(MinorUnits);
            b.Property(c => c.AmountRefunded).HasColumnName("AmountRefundedMinor").HasConversion(MinorUnits);
            b.Property(c => c.Status).HasConversion<string>().HasMaxLength(20);
            b.Ignore(c => c.AmountApplied);
            b.Ignore(c => c.Balance);
            b.HasIndex(c => c.JournalEntryId).IsUnique();
            b.HasOne<Customer>().WithMany().HasForeignKey(c => c.CustomerId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(c => c.ReceivableAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(c => c.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(c => c.Lines, l => SalesLines(l, "CreditMemoLines", "CreditMemoId"));
            b.Navigation(c => c.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
            // No foreign key (SQLite would rebuild the table for it); a return authorization is never deleted.
            b.HasIndex(c => c.ReturnAuthorizationId);
            b.OwnsMany(c => c.ReturnLines, l =>
            {
                l.ToTable("CreditMemoReturnLines");
                l.WithOwner().HasForeignKey("CreditMemoId");
                l.HasKey("CreditMemoId", nameof(ReturnSourceLine.LineNumber));
                l.Property(x => x.Quantity).HasColumnName("QuantityTenThousandths").HasConversion(TenThousandths);
            });
            b.Navigation(c => c.ReturnLines).UsePropertyAccessMode(PropertyAccessMode.Field);
            b.OwnsMany(c => c.Applications, a =>
            {
                a.ToTable("CreditApplications");
                a.WithOwner().HasForeignKey("CreditMemoId");
                a.HasKey("CreditMemoId", nameof(CreditApplication.InvoiceId));
                a.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
                a.HasIndex(x => x.InvoiceId);
                a.HasOne<Invoice>().WithMany().HasForeignKey(x => x.InvoiceId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(c => c.Applications).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<CustomerRefund>(b =>
        {
            b.ToTable("CustomerRefunds");
            b.HasKey(r => r.Id);
            b.Property(r => r.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
            b.Property(r => r.Reference).HasMaxLength(30);
            b.Property(r => r.Memo).HasMaxLength(1000);
            b.Property(r => r.Status).HasConversion<string>().HasMaxLength(20);
            b.HasIndex(r => new { r.CustomerId, r.Date });
            b.HasIndex(r => r.JournalEntryId).IsUnique();
            b.HasOne<Customer>().WithMany().HasForeignKey(r => r.CustomerId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(r => r.PaymentAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(r => r.ReceivableAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<CreditMemo>().WithMany().HasForeignKey(r => r.CreditMemoId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<CustomerPayment>().WithMany().HasForeignKey(r => r.CustomerPaymentId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(r => r.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<BadDebtWriteOff>(b =>
        {
            b.ToTable("BadDebtWriteOffs");
            b.HasKey(w => w.Id);
            b.Property(w => w.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
            b.Property(w => w.Memo).HasMaxLength(1000);
            b.Property(w => w.Status).HasConversion<string>().HasMaxLength(20);
            b.HasIndex(w => new { w.CustomerId, w.Date });
            b.HasIndex(w => w.InvoiceId);
            b.HasIndex(w => w.JournalEntryId).IsUnique();
            b.HasOne<Customer>().WithMany().HasForeignKey(w => w.CustomerId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Invoice>().WithMany().HasForeignKey(w => w.InvoiceId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(w => w.ExpenseAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(w => w.ReceivableAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(w => w.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OnlinePaymentSettings>(b =>
        {
            b.ToTable("OnlinePaymentSettings");
            b.HasKey(s => s.Id);
            b.Property(s => s.Provider).HasConversion<string>().HasMaxLength(20);
            b.Property(s => s.ProtectedSecretKey).HasMaxLength(2000);
            b.Property(s => s.ProtectedWebhookSecret).HasMaxLength(2000);
            b.Property(s => s.PublicUrl).HasMaxLength(200);
            b.Property(s => s.ClientId).HasMaxLength(OpenBook.Domain.Sales.OnlinePaymentSettings.MaxClientIdLength);
            b.Property(s => s.WebhookId).HasMaxLength(OpenBook.Domain.Sales.OnlinePaymentSettings.MaxWebhookIdLength);
            b.Ignore(s => s.IsReady);
            b.Ignore(s => s.HasKeys);
            b.HasOne<Account>().WithMany().HasForeignKey(s => s.DepositAccountId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OnlinePaymentNotice>(b =>
        {
            b.ToTable("OnlinePaymentNotices");
            b.HasKey(n => n.Id);
            b.Property(n => n.EventId).HasMaxLength(200);
            b.HasIndex(n => n.EventId).IsUnique();
            b.Property(n => n.Kind).HasConversion<string>().HasMaxLength(20);
            b.Property(n => n.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
            b.Property(n => n.Reason).HasMaxLength(200);
            b.Property(n => n.ResolvedBy).HasMaxLength(100);
            b.HasIndex(n => n.InvoiceId);
            b.HasOne<PaymentLink>().WithMany().HasForeignKey(n => n.PaymentLinkId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<CardCharge>().WithMany().HasForeignKey(n => n.CardChargeId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Invoice>().WithMany().HasForeignKey(n => n.InvoiceId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OnlineRefund>(b =>
        {
            b.ToTable("OnlineRefunds");
            b.HasKey(r => r.Id);
            b.Property(r => r.Provider).HasConversion<string>().HasMaxLength(20);
            b.Property(r => r.PaymentReference).HasMaxLength(200);
            b.Property(r => r.CheckoutId).HasMaxLength(200);
            b.Property(r => r.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
            b.Property(r => r.Reason).HasMaxLength(OnlineRefund.MaxReasonLength);
            b.Property(r => r.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(r => r.ProviderRefundId).HasMaxLength(200);
            b.Property(r => r.Failure).HasMaxLength(500);
            b.Property(r => r.CreatedBy).HasMaxLength(200);
            b.Ignore(r => r.IdempotencyKey);
            b.HasIndex(r => new { r.CustomerPaymentId, r.Number }).IsUnique();
            b.HasIndex(r => r.PaymentReference);
            b.HasIndex(r => r.ProviderRefundId);
            b.HasIndex(r => r.Status);
            b.HasOne<CustomerPayment>().WithMany().HasForeignKey(r => r.CustomerPaymentId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<CustomerRefund>().WithMany().HasForeignKey(r => r.CustomerRefundId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(r => r.PaymentAccountId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SavedCard>(b =>
        {
            b.ToTable("SavedCards");
            b.HasKey(c => c.Id);
            b.Property(c => c.Provider).HasConversion<string>().HasMaxLength(20);
            b.Property(c => c.SessionId).HasMaxLength(200);
            b.Property(c => c.How).HasConversion<string>().HasMaxLength(20);
            b.Property(c => c.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(c => c.ProviderCustomerId).HasMaxLength(200);
            b.Property(c => c.PaymentMethodId).HasMaxLength(200);
            b.Property(c => c.Brand).HasMaxLength(40);
            b.Property(c => c.LastFour).HasMaxLength(4);
            b.Property(c => c.RemovedReason).HasMaxLength(200);
            b.Ignore(c => c.Label);
            b.HasIndex(c => c.SessionId).IsUnique();
            b.HasIndex(c => c.CustomerId);
            b.HasIndex(c => c.Status);
            b.HasOne<Customer>().WithMany().HasForeignKey(c => c.CustomerId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<CardCharge>(b =>
        {
            b.ToTable("CardCharges");
            b.HasKey(c => c.Id);
            b.Property(c => c.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
            b.Property(c => c.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(c => c.IntentId).HasMaxLength(200);
            b.Property(c => c.Failure).HasMaxLength(500);
            b.Property(c => c.CreatedBy).HasMaxLength(200);
            b.Ignore(c => c.IdempotencyKey);
            b.HasIndex(c => new { c.InvoiceId, c.Attempt }).IsUnique();
            b.HasIndex(c => c.IntentId);
            b.HasIndex(c => c.Status);
            b.HasIndex(c => c.SavedCardId);
            b.HasIndex(c => c.CustomerPaymentId);
            b.HasOne<Invoice>().WithMany().HasForeignKey(c => c.InvoiceId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Customer>().WithMany().HasForeignKey(c => c.CustomerId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<SavedCard>().WithMany().HasForeignKey(c => c.SavedCardId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<CustomerPayment>().WithMany().HasForeignKey(c => c.CustomerPaymentId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PaymentLink>(b =>
        {
            b.Property(l => l.ProviderLinkId).HasMaxLength(100);
            b.ToTable("PaymentLinks");
            b.HasKey(l => l.Id);
            b.Property(l => l.Provider).HasConversion<string>().HasMaxLength(20);
            b.Property(l => l.SessionId).HasMaxLength(200);
            b.HasIndex(l => l.SessionId).IsUnique();
            b.Property(l => l.Url).HasMaxLength(2000);
            b.Property(l => l.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
            b.Property(l => l.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(l => l.PaymentReference).HasMaxLength(200);
            b.HasIndex(l => l.InvoiceId);
            b.HasOne<Invoice>().WithMany().HasForeignKey(l => l.InvoiceId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<CustomerPayment>().WithMany().HasForeignKey(l => l.CustomerPaymentId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PortalAccess>(b =>
        {
            b.ToTable("PortalAccess");
            b.HasKey(a => a.Id);
            b.Property(a => a.TokenHash).HasMaxLength(64);
            b.HasIndex(a => a.TokenHash).IsUnique();
            b.Property(a => a.Hint).HasMaxLength(10);
            b.Property(a => a.CreatedBy).HasMaxLength(200);
            b.Ignore(a => a.IsActive);
            b.HasIndex(a => a.CustomerId);
            b.HasOne<Customer>().WithMany().HasForeignKey(a => a.CustomerId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ReceiptCapture>(b =>
        {
            b.ToTable("ReceiptCaptures");
            b.HasKey(r => r.Id);
            b.Property(r => r.FileHash).HasMaxLength(64);
            b.HasIndex(r => r.FileHash);
            b.Property(r => r.FileName).HasMaxLength(255);
            b.Property(r => r.CreatedBy).HasMaxLength(200);
            b.Property(r => r.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(r => r.Text).HasMaxLength(ReceiptCapture.MaxTextLength);
            b.Property(r => r.VendorName).HasMaxLength(200);
            b.Property(r => r.Total).HasColumnName("TotalMinor").HasConversion(NullableMinorUnits);
            b.Property(r => r.Tax).HasColumnName("TaxMinor").HasConversion(NullableMinorUnits);
            b.HasOne<Vendor>().WithMany().HasForeignKey(r => r.VendorId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<BankTransaction>().WithMany().HasForeignKey(r => r.BankTransactionId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OpenBook.Domain.Documents.BillsMailbox>(b =>
        {
            b.ToTable("BillsMailboxes");
            b.HasKey(m => m.Id);
            b.Property(m => m.Id).ValueGeneratedNever();
            b.Property(m => m.SignIn).HasConversion<string>().HasMaxLength(20);
            b.Property(m => m.Host).HasMaxLength(255);
            b.Property(m => m.Username).HasMaxLength(320);
            b.Property(m => m.ProtectedPassword).HasMaxLength(2000);
            b.Property(m => m.Folder).HasMaxLength(200);
        });

        // Not Versioned: the job writes it every few minutes.
        modelBuilder.Entity<OpenBook.Domain.Documents.BillsMailboxProgress>(b =>
        {
            b.ToTable("BillsMailboxProgress");
            b.HasKey(p => p.Id);
            b.Property(p => p.Id).ValueGeneratedNever();
            b.Property(p => p.Source).HasMaxLength(900);
            b.Property(p => p.LastError).HasMaxLength(1000);
        });

        modelBuilder.Entity<OpenBook.Domain.Documents.CapturedDocument>(b =>
        {
            b.Property(d => d.ReceivedFrom).HasMaxLength(OpenBook.Domain.Documents.CapturedDocument.MaxReceivedFrom);
            b.ToTable("CapturedDocuments");
            b.HasKey(d => d.Id);
            b.Property(d => d.FileHash).HasMaxLength(64);
            b.HasIndex(d => d.FileHash);
            b.HasIndex(d => d.Status);
            b.Property(d => d.Kind).HasConversion<string>().HasMaxLength(20);
            b.Property(d => d.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(d => d.FileName).HasMaxLength(255);
            b.Property(d => d.CreatedBy).HasMaxLength(200);
            b.Property(d => d.Text).HasMaxLength(OpenBook.Domain.Documents.CapturedDocument.MaxTextLength);
            b.Property(d => d.ReadBy).HasMaxLength(20);
            b.Property(d => d.ReadNote).HasMaxLength(1000);
            b.Property(d => d.Party).HasMaxLength(200);
            b.Property(d => d.Number).HasMaxLength(50);
            b.Property(d => d.OrderReference).HasMaxLength(50);
            b.Property(d => d.Subtotal).HasColumnName("SubtotalMinor").HasConversion(NullableMinorUnits);
            b.Property(d => d.Tax).HasColumnName("TaxMinor").HasConversion(NullableMinorUnits);
            b.Property(d => d.Shipping).HasColumnName("ShippingMinor").HasConversion(NullableMinorUnits);
            b.Property(d => d.Total).HasColumnName("TotalMinor").HasConversion(NullableMinorUnits);
            b.Property(d => d.ResultType).HasMaxLength(50);
            b.Property(d => d.PayerAddress).HasMaxLength(OpenBook.Domain.Documents.CapturedDocument.MaxPayerAddress);
            b.Property(d => d.AmountInFigures).HasColumnName("AmountInFiguresMinor").HasConversion(NullableMinorUnits);
            b.Property(d => d.AmountInWords).HasMaxLength(OpenBook.Domain.Documents.CapturedDocument.MaxAmountInWords);
            b.Property(d => d.Memo).HasMaxLength(OpenBook.Domain.Documents.CapturedDocument.MaxMemo);
            b.Property(d => d.BankName).HasMaxLength(OpenBook.Domain.Documents.CapturedDocument.MaxBankName);
            b.Property(d => d.RoutingNumber).HasMaxLength(9);
            b.Property(d => d.PayerAccountLast4).HasMaxLength(4);
            b.Property(d => d.PayerAccountHash).HasMaxLength(64);
            b.HasIndex(d => d.PayerAccountHash);
            // A stack of checks (L21 K4): the upload, the check's place in it, its page and where on the page.
            b.HasIndex(d => d.StackId);
            b.Ignore(d => d.Crop);
            b.Property(d => d.RecordedAmount).HasColumnName("RecordedAmountMinor").HasConversion(NullableMinorUnits);
            b.HasOne<Vendor>().WithMany().HasForeignKey(d => d.VendorId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Customer>().WithMany().HasForeignKey(d => d.CustomerId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<PurchaseOrder>().WithMany().HasForeignKey(d => d.PurchaseOrderId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(d => d.Lines, l =>
            {
                l.ToTable("CapturedDocumentLines");
                l.WithOwner().HasForeignKey("CapturedDocumentId");
                l.HasKey("CapturedDocumentId", nameof(OpenBook.Domain.Documents.CapturedDocumentLine.LineNumber));
                l.Property(x => x.LineNumber).ValueGeneratedNever();
                l.Property(x => x.Description).HasMaxLength(500);
                l.Property(x => x.Sku).HasMaxLength(50);
                l.Property(x => x.Quantity).HasColumnName("QuantityTenThousandths").HasConversion(NullableTenThousandths);
                l.Property(x => x.UnitPrice).HasColumnName("UnitPriceTenThousandths").HasConversion(NullableTenThousandths);
                l.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(NullableMinorUnits);
                l.Property(x => x.Unit).HasMaxLength(Item.MaxUnitLength);
                l.Property(x => x.Barcode).HasMaxLength(50);
                l.HasOne<Item>().WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(d => d.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<OpenBook.Domain.Documents.VendorFileLayout>(b =>
        {
            b.ToTable("VendorFileLayouts");
            b.HasKey(l => l.Id);
            b.Property(l => l.Shape).HasMaxLength(OpenBook.Domain.Documents.VendorFileLayout.MaxShape);
            b.Ignore(l => l.Columns);
            b.HasOne<Vendor>().WithMany().HasForeignKey(l => l.VendorId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<CustomerItem>(b =>
        {
            b.ToTable("CustomerItems");
            b.HasKey(c => c.Id);
            b.Property(c => c.Number).HasMaxLength(CustomerItem.MaxNumberLength);
            b.Property(c => c.Description).HasMaxLength(CustomerItem.MaxDescriptionLength);
            b.HasIndex(c => new { c.CustomerId, c.ItemId }).IsUnique();
            b.HasIndex(c => c.ItemId);
            b.HasOne<Customer>().WithMany().HasForeignKey(c => c.CustomerId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Item>().WithMany().HasForeignKey(c => c.ItemId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OpenBook.Domain.Documents.DocumentItemCode>(b =>
        {
            b.ToTable("DocumentItemCodes");
            b.HasKey(c => c.Id);
            b.Property(c => c.Code).HasMaxLength(50);
            b.HasIndex(c => new { c.PartyId, c.Code }).IsUnique();
            b.HasOne<Item>().WithMany().HasForeignKey(c => c.ItemId).OnDelete(DeleteBehavior.Restrict);
        });

        // A payer's account confirmed as a customer's (L21 K2): one row per account and customer.
        modelBuilder.Entity<OpenBook.Domain.Documents.CheckPayerLink>(b =>
        {
            b.ToTable("CheckPayerLinks");
            b.HasKey(l => l.Id);
            b.Property(l => l.Id).ValueGeneratedNever();
            b.Property(l => l.AccountHash).HasMaxLength(64);
            b.Property(l => l.AccountLast4).HasMaxLength(4);
            b.Property(l => l.ConfirmedBy).HasMaxLength(200);
            b.HasIndex(l => new { l.AccountHash, l.CustomerId }).IsUnique();
            b.HasIndex(l => l.CustomerId);
            b.HasOne<Customer>().WithMany().HasForeignKey(l => l.CustomerId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OpenBook.Domain.Common.HashKey>(b =>
        {
            b.ToTable("HashKeys");
            b.HasKey(k => k.Purpose);
            b.Property(k => k.Purpose).HasMaxLength(50);
            b.Property(k => k.ProtectedKey).HasMaxLength(2000);
        });

        modelBuilder.Entity<OpenBook.Domain.Documents.DocumentReadingSettings>(b =>
        {
            b.ToTable("DocumentReadingSettings");
            b.HasKey(s => s.Id);
            b.Property(s => s.ProtectedApiKey).HasMaxLength(2000);
            b.Property(s => s.Model).HasMaxLength(100);
            b.Ignore(s => s.IsReady);
        });

        modelBuilder.Entity<EmailTemplate>(b =>
        {
            b.ToTable("EmailTemplates");
            b.HasKey(t => t.Kind);
            b.Property(t => t.Kind).HasConversion<string>().HasMaxLength(30);
            b.Property(t => t.Subject).HasMaxLength(Domain.Email.EmailTemplates.MaxSubject);
            b.Property(t => t.Body).HasMaxLength(Domain.Email.EmailTemplates.MaxBody);
            b.Property(t => t.UpdatedBy).HasMaxLength(200);
        });

        modelBuilder.Entity<SentEmail>(b =>
        {
            b.ToTable("SentEmails");
            b.HasKey(e => e.Id);
            b.Property(e => e.Kind).HasConversion<string>().HasMaxLength(30);
            b.Property(e => e.EntityType).HasMaxLength(50);
            b.HasIndex(e => new { e.EntityType, e.EntityId });
            b.Property(e => e.SentBy).HasMaxLength(200);
            b.Property(e => e.To).HasMaxLength(SentEmail.MaxAddresses);
            b.Property(e => e.Cc).HasMaxLength(SentEmail.MaxAddresses);
            b.Property(e => e.Bcc).HasMaxLength(SentEmail.MaxAddresses);
            b.Property(e => e.Subject).HasMaxLength(Domain.Email.EmailTemplates.MaxSubject);
            b.Property(e => e.Body).HasMaxLength(Domain.Email.EmailTemplates.MaxBody);
            b.Property(e => e.Attachment).HasMaxLength(255);
            b.HasOne<DocumentLink>().WithMany().HasForeignKey(e => e.DocumentLinkId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<FormDesign>().WithMany().HasForeignKey(e => e.DesignId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SentText>(b =>
        {
            b.ToTable("SentTexts");
            b.HasKey(t => t.Id);
            b.Property(t => t.Kind).HasConversion<string>().HasMaxLength(30);
            b.Property(t => t.EntityType).HasMaxLength(50);
            b.HasIndex(t => new { t.EntityType, t.EntityId });
            b.Property(t => t.SentBy).HasMaxLength(200);
            b.Property(t => t.To).HasMaxLength(PhoneNumbers.MaxLength);
            b.Property(t => t.Body).HasMaxLength(TextTemplates.MaxBody);
            b.Property(t => t.ProviderId).HasMaxLength(64);
            b.HasOne<DocumentLink>().WithMany().HasForeignKey(t => t.DocumentLinkId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<TextSettings>(b =>
        {
            b.ToTable("TextSettings");
            b.HasKey(s => s.Id);
            b.Property(s => s.AccountSid).HasMaxLength(OpenBook.Domain.Email.TextSettings.MaxSidLength);
            b.Property(s => s.ProtectedAuthToken).HasMaxLength(2000);
            b.Property(s => s.Sender).HasMaxLength(OpenBook.Domain.Email.TextSettings.MaxSidLength);
            b.Ignore(s => s.IsReady);
            b.Ignore(s => s.SendsThroughService);
        });

        modelBuilder.Entity<DocumentLink>(b =>
        {
            b.ToTable("DocumentLinks");
            b.HasKey(l => l.Id);
            b.Property(l => l.Kind).HasConversion<string>().HasMaxLength(30);
            b.Property(l => l.TokenHash).HasMaxLength(64);
            b.HasIndex(l => l.TokenHash).IsUnique();
            b.Property(l => l.CreatedBy).HasMaxLength(200);
            b.Ignore(l => l.IsActive);
            b.HasIndex(l => l.DocumentId);
            b.HasOne<Customer>().WithMany().HasForeignKey(l => l.CustomerId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PrintQueueItem>(b =>
        {
            b.ToTable("PrintQueue");
            b.HasKey(i => i.Id);
            b.Property(i => i.Document).HasConversion<string>().HasMaxLength(20);
            b.Property(i => i.AddedBy).HasMaxLength(100);
            b.Property(i => i.PrintedBy).HasMaxLength(100);
            b.HasIndex(i => new { i.Document, i.DocumentId });
            b.Ignore(i => i.IsWaiting);
        });

        modelBuilder.Entity<FormFont>(b =>
        {
            b.ToTable("FormFonts");
            b.HasKey(f => f.Id);
            b.Property(f => f.Key).HasMaxLength(FormDesign.MaxFontKeyLength);
            b.HasIndex(f => f.Key).IsUnique();
            b.Property(f => f.Family).HasMaxLength(FormFont.MaxFamilyLength);
            b.Property(f => f.Origin).HasConversion<string>().HasMaxLength(20);
        });

        modelBuilder.Entity<FormDesign>(b =>
        {
            b.ToTable("FormDesigns");
            b.HasKey(d => d.Id);
            b.Property(d => d.Name).HasMaxLength(FormDesign.MaxNameLength);
            b.HasIndex(d => d.Name).IsUnique();
            b.Property(d => d.Template).HasConversion<string>().HasMaxLength(20);
            b.Property(d => d.AccentColor).HasMaxLength(7);
            b.Property(d => d.Footer).HasMaxLength(1000);
            b.Property(d => d.FontKey).HasMaxLength(FormDesign.MaxFontKeyLength);
            b.Property(d => d.CompanyFontKey).HasMaxLength(FormDesign.MaxFontKeyLength);
            b.Property(d => d.PaperSize).HasConversion<string>().HasMaxLength(10);
            b.Property(d => d.LogoContentType).HasMaxLength(20);
            b.Property(d => d.LogoPosition).HasConversion<string>().HasMaxLength(10);
            b.Property(d => d.LogoSize).HasConversion<string>().HasMaxLength(10);
            b.Property(d => d.Margins).HasConversion<string>().HasMaxLength(10);
            b.Property(d => d.TextSize).HasConversion<string>().HasMaxLength(10);
            b.Property(d => d.EmailStyle).HasConversion<string>().HasMaxLength(10);
            b.Ignore(d => d.ColumnLabels);
            b.Ignore(d => d.ShowShipTo);
            b.Ignore(d => d.ShowTerms);
            b.Ignore(d => d.ShowQuantityAndRate);
            b.OwnsMany(d => d.Columns, c =>
            {
                c.ToTable("FormDesignColumns");
                c.WithOwner().HasForeignKey("FormDesignId");
                c.HasKey("FormDesignId", nameof(FormColumn.Key));
                c.Property(x => x.Key).HasMaxLength(FormColumns.MaxKeyLength);
                c.Property(x => x.Label).HasMaxLength(FormColumns.MaxLabelLength);
                c.Property(x => x.Align).HasConversion<string>().HasMaxLength(10);
            });
            b.Navigation(d => d.Columns).UsePropertyAccessMode(PropertyAccessMode.Field);
            b.OwnsMany(d => d.Texts, t =>
            {
                t.ToTable("FormDesignTexts");
                t.WithOwner().HasForeignKey("FormDesignId");
                t.Property(x => x.Document).HasConversion<string>().HasMaxLength(20);
                t.HasKey("FormDesignId", nameof(FormDesignText.Document));
                t.Property(x => x.Title).HasMaxLength(FormDesignText.MaxTitleLength);
                t.Property(x => x.Message).HasMaxLength(FormDesignText.MaxMessageLength);
            });
            b.Navigation(d => d.Texts).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<OpenBook.Domain.CustomFields.CustomField>(b =>
        {
            b.ToTable("CustomFields");
            b.HasKey(f => f.Id);
            b.Property(f => f.Target).HasConversion<string>().HasMaxLength(20);
            b.Property(f => f.Type).HasConversion<string>().HasMaxLength(20);
            b.Property(f => f.Placement).HasConversion<string>().HasMaxLength(20);
            b.Property(f => f.Name).HasMaxLength(OpenBook.Domain.CustomFields.CustomField.MaxNameLength);
            b.Property(f => f.HelpText).HasMaxLength(OpenBook.Domain.CustomFields.CustomField.MaxHelpLength);
            b.Property(f => f.Options).HasMaxLength(4000);
            b.Property(f => f.DefaultValue).HasMaxLength(OpenBook.Domain.CustomFields.CustomField.MaxValueLength);
            b.Property(f => f.Minimum).HasColumnName("MinimumTenThousandths").HasConversion(NullableTenThousandths);
            b.Property(f => f.Maximum).HasColumnName("MaximumTenThousandths").HasConversion(NullableTenThousandths);
            b.Property(f => f.PresetKey).HasMaxLength(50);
            b.Ignore(f => f.OptionList);
            b.Ignore(f => f.Limit);
        });

        modelBuilder.Entity<OpenBook.Domain.CustomFields.CustomFieldValue>(b =>
        {
            b.ToTable("CustomFieldValues");
            b.HasKey(v => v.Id);
            b.Property(v => v.EntityType).HasMaxLength(40);
            b.Property(v => v.Value).HasMaxLength(OpenBook.Domain.CustomFields.CustomField.MaxValueLength);
            b.HasIndex(v => new { v.EntityId, v.FieldId, v.LineNumber }).IsUnique();
            b.HasIndex(v => new { v.EntityType, v.LineNumber });
            b.HasIndex(v => v.FieldId);
            b.HasOne<OpenBook.Domain.CustomFields.CustomField>().WithMany().HasForeignKey(v => v.FieldId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PurchaseOrder>(b =>
        {
            b.ToTable("PurchaseOrders");
            b.HasKey(o => o.Id);
            b.Property(o => o.VendorAddress).HasMaxLength(2000);
            b.Property(o => o.Number).HasMaxLength(20);
            b.HasIndex(o => o.Number).IsUnique();
            b.HasIndex(o => new { o.VendorId, o.Date });
            b.Property(o => o.Memo).HasMaxLength(1000);
            b.Property(o => o.Total).HasColumnName("TotalMinor").HasConversion(MinorUnits);
            b.Property(o => o.Status).HasConversion<string>().HasMaxLength(20);
            b.Ignore(o => o.Received);
            // No foreign keys (SQLite would rebuild the table for them): the merger knows DropShipCustomerId by name.
            b.Property(o => o.DropShipAddress).HasMaxLength(1000);
            b.HasIndex(o => o.SalesOrderId);
            b.Ignore(o => o.IsDropShip);
            b.HasOne<Vendor>().WithMany().HasForeignKey(o => o.VendorId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(o => o.Lines, l =>
            {
                l.ToTable("PurchaseOrderLines");
                l.WithOwner().HasForeignKey("PurchaseOrderId");
                l.HasKey("PurchaseOrderId", nameof(PurchaseOrderLine.LineNumber));
                l.Property(x => x.Description).HasMaxLength(1000);
                l.Property(x => x.Quantity).HasColumnName("QuantityTenThousandths").HasConversion(TenThousandths);
                l.Property(x => x.UnitCost).HasColumnName("UnitCostTenThousandths").HasConversion(TenThousandths);
                l.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
                l.Property(x => x.UnitName).HasMaxLength(Item.MaxUnitLength);
                l.Property(x => x.UnitFactor).HasColumnName("UnitFactorTenThousandths").HasConversion(TenThousandths);
                l.Ignore(x => x.UnitLabel);
                l.Ignore(x => x.IsItem);
                l.HasOne<Item>().WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Restrict);
                l.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(o => o.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
            b.OwnsMany(o => o.Receipts, r =>
            {
                r.ToTable("PurchaseOrderReceipts");
                r.WithOwner().HasForeignKey("PurchaseOrderId");
                r.HasKey(x => x.Id);
                r.Property(x => x.Id).ValueGeneratedNever();
                r.Property(x => x.Quantity).HasColumnName("QuantityTenThousandths").HasConversion(TenThousandths);
                r.Property(x => x.WaitsForBill).HasColumnName("WaitsForBillTenThousandths").HasConversion(TenThousandths);
                r.Property(x => x.Note).HasMaxLength(500);
                r.Property(x => x.Value).HasColumnName("ValueMinor").HasConversion(MinorUnits);
                r.HasOne<JournalEntry>().WithMany().HasForeignKey(x => x.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(o => o.Receipts).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        // Scanning sessions (L25 I2): not books. Entries are rows of their own, so two phones adding at once don't conflict.
        modelBuilder.Entity<ScanSession>(b =>
        {
            b.ToTable("ScanSessions");
            b.HasKey(s => s.Id);
            b.Property(s => s.Id).ValueGeneratedNever();
            b.Property(s => s.Purpose).HasConversion<string>().HasMaxLength(20);
            b.Property(s => s.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(s => s.StartedBy).HasMaxLength(100);
            b.Property(s => s.EndedBy).HasMaxLength(100);
            b.Property(s => s.Category).HasMaxLength(100);
            b.Ignore(s => s.From);
            b.Ignore(s => s.To);
            b.HasIndex(s => s.Status);
            b.HasOne<Vendor>().WithMany().HasForeignKey(s => s.VendorId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<PurchaseOrder>().WithMany().HasForeignKey(s => s.PurchaseOrderId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<PurchaseOrder>().WithMany().HasForeignKey(s => s.MadeOrderId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ScanEntry>(b =>
        {
            b.ToTable("ScanEntries");
            b.HasKey(e => e.Id);
            b.Property(e => e.Id).ValueGeneratedNever();
            b.Property(e => e.Code).HasMaxLength(50);
            b.Property(e => e.Unit).HasMaxLength(Item.MaxUnitLength);
            b.Property(e => e.Factor).HasColumnName("FactorTenThousandths").HasConversion(TenThousandths);
            b.Property(e => e.Quantity).HasColumnName("QuantityTenThousandths").HasConversion(TenThousandths);
            b.Property(e => e.By).HasMaxLength(100);
            b.Property(e => e.Lot).HasMaxLength(LotText.MaxLotLength);
            b.Property(e => e.Serial).HasMaxLength(LotText.MaxLotLength);
            b.HasIndex(e => e.SessionId);
            b.HasOne<ScanSession>().WithMany().HasForeignKey(e => e.SessionId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne<Item>().WithMany().HasForeignKey(e => e.ItemId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PurchasingSettings>(b =>
        {
            b.ToTable("PurchasingSettings");
            b.HasKey(s => s.Id);
            b.Property(s => s.ApprovalThreshold).HasColumnName("ApprovalThresholdMinor").HasConversion(NullableMinorUnits);
            b.Property(s => s.PriceTolerancePercent).HasColumnName("PriceTolerancePercentTenThousandths").HasConversion(TenThousandths);
            b.HasOne<Account>().WithMany().HasForeignKey(s => s.BackupWithholdingAccountId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<VendorBankAccount>(b =>
        {
            b.ToTable("VendorBankAccounts");
            b.HasKey(a => a.VendorId);
            b.Property(a => a.RoutingNumber).HasMaxLength(9);
            b.Property(a => a.ProtectedAccountNumber).HasMaxLength(2000);
            b.Property(a => a.AccountLast4).HasMaxLength(4);
            b.Property(a => a.Kind).HasConversion<string>().HasMaxLength(20);
            b.Ignore(a => a.Masked);
            b.HasOne<Vendor>().WithMany().HasForeignKey(a => a.VendorId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<AchSettings>(b =>
        {
            b.ToTable("AchSettings");
            b.HasKey(a => a.AccountId);
            b.Property(a => a.DestinationRouting).HasMaxLength(9);
            b.Property(a => a.DestinationName).HasMaxLength(23);
            b.Property(a => a.OriginId).HasMaxLength(10);
            b.Property(a => a.OriginName).HasMaxLength(23);
            b.Property(a => a.CompanyId).HasMaxLength(10);
            b.Property(a => a.CompanyName).HasMaxLength(16);
            b.Property(a => a.EntryDescription).HasMaxLength(10);
            b.HasOne<Account>().WithMany().HasForeignKey(a => a.AccountId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<AchBatch>(b =>
        {
            b.ToTable("AchBatches");
            b.HasKey(a => a.Id);
            b.HasIndex(a => a.AccountId);
            b.Property(a => a.Total).HasColumnName("TotalMinor").HasConversion(MinorUnits);
            b.Property(a => a.FileIdModifier).HasConversion(c => c.ToString(), s => s[0]).HasMaxLength(1);
            b.Property(a => a.UnprotectedContent).HasColumnName("Content");
            b.Property(a => a.Purpose).HasConversion<string>().HasMaxLength(20);
            b.HasOne<Account>().WithMany().HasForeignKey(a => a.AccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(a => a.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SalesOrder>(b =>
        {
            b.ToTable("SalesOrders");
            PriceApproved(b);
            TaxedDocument(b);
            b.HasKey(o => o.Id);
            b.Property(o => o.Number).HasMaxLength(20);
            b.HasIndex(o => o.Number).IsUnique();
            b.HasIndex(o => new { o.CustomerId, o.Date });
            b.Property(o => o.CustomerReference).HasMaxLength(30);
            b.Property(o => o.Memo).HasMaxLength(1000);
            b.Property(o => o.Total).HasColumnName("TotalMinor").HasConversion(MinorUnits);
            b.Property(o => o.Status).HasConversion<string>().HasMaxLength(20);
            b.HasOne<Customer>().WithMany().HasForeignKey(o => o.CustomerId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(o => o.Lines, l => SalesLines(l, "SalesOrderLines", "SalesOrderId"));
            b.Navigation(o => o.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<ReturnAuthorization>(b =>
        {
            b.ToTable("ReturnAuthorizations");
            b.HasKey(r => r.Id);
            b.Property(r => r.Number).HasMaxLength(20);
            b.HasIndex(r => r.Number).IsUnique();
            b.HasIndex(r => new { r.CustomerId, r.Date });
            b.HasIndex(r => r.InvoiceId);
            b.Property(r => r.CustomerReference).HasMaxLength(30);
            b.Property(r => r.Reason).HasMaxLength(500);
            b.Property(r => r.Memo).HasMaxLength(1000);
            b.Property(r => r.RestockingFeePercent).HasColumnName("RestockingFeePercentTenThousandths").HasConversion(TenThousandths);
            b.Property(r => r.Total).HasColumnName("TotalMinor").HasConversion(MinorUnits);
            b.Property(r => r.Status).HasConversion<string>().HasMaxLength(20);
            b.HasOne<Customer>().WithMany().HasForeignKey(r => r.CustomerId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Invoice>().WithMany().HasForeignKey(r => r.InvoiceId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<TaxCode>().WithMany().HasForeignKey(r => r.TaxCodeId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Warehouse>().WithMany().HasForeignKey(r => r.WarehouseId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(r => r.Lines, l => SalesLines(l, "ReturnAuthorizationLines", "ReturnAuthorizationId"));
            b.Navigation(r => r.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<VendorReturn>(b =>
        {
            b.ToTable("VendorReturns");
            b.HasKey(r => r.Id);
            b.Property(r => r.Number).HasMaxLength(20);
            b.HasIndex(r => r.Number).IsUnique();
            b.HasIndex(r => new { r.VendorId, r.Date });
            b.HasIndex(r => r.BillId);
            b.Property(r => r.VendorReference).HasMaxLength(30);
            b.Property(r => r.Reason).HasMaxLength(500);
            b.Property(r => r.Memo).HasMaxLength(1000);
            b.Property(r => r.RestockingFeePercent).HasColumnName("RestockingFeePercentTenThousandths").HasConversion(TenThousandths);
            b.Property(r => r.Total).HasColumnName("TotalMinor").HasConversion(MinorUnits);
            b.Property(r => r.Status).HasConversion<string>().HasMaxLength(20);
            b.HasOne<Vendor>().WithMany().HasForeignKey(r => r.VendorId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Bill>().WithMany().HasForeignKey(r => r.BillId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Warehouse>().WithMany().HasForeignKey(r => r.WarehouseId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(r => r.Lines, l =>
            {
                l.ToTable("VendorReturnLines");
                l.WithOwner().HasForeignKey("VendorReturnId");
                l.HasKey("VendorReturnId", nameof(VendorReturnLine.LineNumber));
                l.Property(x => x.Description).HasMaxLength(1000);
                l.Property(x => x.Quantity).HasColumnName("QuantityTenThousandths").HasConversion(TenThousandths);
                l.Property(x => x.Cost).HasColumnName("CostTenThousandths").HasConversion(TenThousandths);
                l.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
                l.Property(x => x.UnitName).HasMaxLength(Item.MaxUnitLength);
                l.Property(x => x.UnitFactor).HasColumnName("UnitFactorTenThousandths").HasConversion(TenThousandths);
                l.Ignore(x => x.BaseQuantity);
                l.HasOne<Item>().WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(r => r.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<Retainer>(b =>
        {
            b.ToTable("Retainers");
            b.HasKey(r => r.Id);
            b.Property(r => r.Method).HasConversion<string>().HasMaxLength(20);
            b.Property(r => r.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
            b.Property(r => r.Reference).HasMaxLength(30);
            b.Property(r => r.Memo).HasMaxLength(1000);
            b.Property(r => r.Status).HasConversion<string>().HasMaxLength(20);
            b.Ignore(r => r.AmountApplied);
            b.Ignore(r => r.AmountRefunded);
            b.Ignore(r => r.Balance);
            b.HasIndex(r => new { r.CustomerId, r.Date });
            b.HasIndex(r => r.JournalEntryId).IsUnique();
            b.HasOne<Customer>().WithMany().HasForeignKey(r => r.CustomerId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(r => r.DepositAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(r => r.LiabilityAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(r => r.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(r => r.Applications, a =>
            {
                a.ToTable("RetainerApplications");
                a.WithOwner().HasForeignKey("RetainerId");
                a.HasKey(x => x.Id);
                a.Property(x => x.Id).ValueGeneratedNever();
                a.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
                a.HasIndex(x => x.InvoiceId);
                a.HasIndex(x => x.JournalEntryId).IsUnique();
                a.HasOne<Invoice>().WithMany().HasForeignKey(x => x.InvoiceId).OnDelete(DeleteBehavior.Restrict);
                a.HasOne<JournalEntry>().WithMany().HasForeignKey(x => x.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(r => r.Applications).UsePropertyAccessMode(PropertyAccessMode.Field);
            b.OwnsMany(r => r.Refunds, f =>
            {
                f.ToTable("RetainerRefunds");
                f.WithOwner().HasForeignKey("RetainerId");
                f.HasKey(x => x.Id);
                f.Property(x => x.Id).ValueGeneratedNever();
                f.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
                f.Property(x => x.Reference).HasMaxLength(30);
                f.HasIndex(x => x.JournalEntryId).IsUnique();
                f.HasOne<Account>().WithMany().HasForeignKey(x => x.PaymentAccountId).OnDelete(DeleteBehavior.Restrict);
                f.HasOne<JournalEntry>().WithMany().HasForeignKey(x => x.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(r => r.Refunds).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<BillableExpense>(b =>
        {
            b.ToTable("BillableExpenses");
            b.HasKey(x => x.Id);
            b.Property(x => x.BilledAmount).HasColumnName("BilledAmountMinor").HasConversion(NullableMinorUnits);
            b.Property(x => x.WriteDownReason).HasMaxLength(200);
            b.Property(x => x.WrittenDownBy).HasMaxLength(100);
            b.Ignore(x => x.Worked);
            b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
            b.HasIndex(x => new { x.Kind, x.DocumentId, x.LineNumber }).IsUnique();
            b.HasIndex(x => x.CustomerId);
            b.HasIndex(x => x.InvoiceId);
            b.Property(x => x.Description).HasMaxLength(1000);
            b.Property(x => x.Cost).HasColumnName("CostMinor").HasConversion(MinorUnits);
            b.Property(x => x.MarkupPercent).HasColumnName("MarkupPercentTenThousandths").HasConversion(TenThousandths);
            b.Ignore(x => x.Amount);
            b.HasOne<Customer>().WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Invoice>().WithMany().HasForeignKey(x => x.InvoiceId).OnDelete(DeleteBehavior.Restrict);
        });

        ConfigureProjects(modelBuilder);
        ConfigureAssets(modelBuilder);

        modelBuilder.Entity<ReportSubscription>(b =>
        {
            b.ToTable("ReportSubscriptions");
            b.HasKey(s => s.Id);
            b.Property(s => s.Recipients).HasMaxLength(4000);
            b.Property(s => s.Frequency).HasConversion<string>().HasMaxLength(20);
            b.Property(s => s.Format).HasConversion<string>().HasMaxLength(20);
            b.Property(s => s.LastError).HasMaxLength(500);
            b.Property(s => s.CreatedBy).HasMaxLength(100);
            b.Ignore(s => s.RecipientList);
            b.HasOne<SavedReport>().WithMany().HasForeignKey(s => s.SavedReportId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ForecastScenario>(b =>
        {
            b.ToTable("ForecastScenarios");
            b.HasKey(s => s.Id);
            b.Property(s => s.Name).HasMaxLength(100);
            b.Property(s => s.Notes).HasMaxLength(1000);
            b.OwnsMany(s => s.Items, i =>
            {
                i.ToTable("ForecastScenarioItems");
                i.WithOwner().HasForeignKey("ForecastScenarioId");
                i.HasKey(x => x.Id);
                i.Property(x => x.Id).ValueGeneratedNever();
                i.Property(x => x.Description).HasMaxLength(200);
                i.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
                i.Property(x => x.Recurrence).HasConversion<string>().HasMaxLength(20);
            });
            b.Navigation(s => s.Items).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<OpenBook.Domain.Capture.CaptureDevice>(b =>
        {
            b.ToTable("CaptureDevices");
            b.HasKey(d => d.Id);
            b.HasIndex(d => d.UserId);
            b.Property(d => d.Name).HasMaxLength(100);
            b.Ignore(d => d.IsActive);
            b.HasOne<User>().WithMany().HasForeignKey(d => d.UserId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OpenBook.Domain.Capture.CaptureDraft>(b =>
        {
            b.ToTable("CaptureDrafts");
            b.HasKey(d => d.Id);
            b.Property(d => d.Id).ValueGeneratedNever();
            b.HasIndex(d => new { d.DeviceId, d.Status });
            b.Property(d => d.Kind).HasConversion<string>().HasMaxLength(20);
            b.Property(d => d.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(d => d.Error).HasMaxLength(500);
            b.Property(d => d.ResultType).HasMaxLength(50);
            b.HasOne<OpenBook.Domain.Capture.CaptureDevice>().WithMany().HasForeignKey(d => d.DeviceId).OnDelete(DeleteBehavior.Restrict);
        });

        // Saved drafts of documents (L20 E6): not books, so no triggers; Versioned, since two pages may keep one at once.
        modelBuilder.Entity<OpenBook.Domain.Drafts.DocumentDraft>(b =>
        {
            b.ToTable("DocumentDrafts");
            b.HasKey(d => d.Id);
            b.Property(d => d.Id).ValueGeneratedNever();
            b.HasIndex(d => new { d.Owner, d.FormKey });
            b.HasIndex(d => d.PartyId);
            b.Property(d => d.FormKey).HasMaxLength(OpenBook.Domain.Drafts.DocumentDraft.MaxFormKey);
            b.Property(d => d.Href).HasMaxLength(OpenBook.Domain.Drafts.DocumentDraft.MaxHref);
            b.Property(d => d.Owner).HasMaxLength(OpenBook.Domain.Drafts.DocumentDraft.MaxName);
            b.Property(d => d.StartedBy).HasMaxLength(OpenBook.Domain.Drafts.DocumentDraft.MaxName);
            b.Property(d => d.ChangedBy).HasMaxLength(OpenBook.Domain.Drafts.DocumentDraft.MaxName);
            b.Property(d => d.DiscardedBy).HasMaxLength(OpenBook.Domain.Drafts.DocumentDraft.MaxName);
            b.Property(d => d.HolderName).HasMaxLength(OpenBook.Domain.Drafts.DocumentDraft.MaxName);
            b.Property(d => d.Became).HasMaxLength(OpenBook.Domain.Drafts.DocumentDraft.MaxName);
            b.Property(d => d.Total).HasColumnName("TotalMinor").HasConversion(NullableMinorUnits);
        });

        modelBuilder.Entity<AdjustingEntry>(b =>
        {
            b.ToTable("AdjustingEntries");
            b.HasKey(a => a.JournalEntryId);
            b.Property(a => a.MarkedBy).HasMaxLength(100);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(a => a.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<AuditRequest>(b =>
        {
            b.ToTable("AuditRequests");
            b.HasKey(r => r.Id);
            b.Property(r => r.Item).HasMaxLength(200);
            b.Property(r => r.Owner).HasMaxLength(100);
            b.Property(r => r.Notes).HasMaxLength(1000);
            b.Property(r => r.Status).HasConversion<string>().HasMaxLength(20);
            b.HasIndex(r => r.Year);
        });

        modelBuilder.Entity<JobLease>(b =>
        {
            b.ToTable("JobLeases");
            b.HasKey(l => l.Name);
            b.Property(l => l.Name).HasMaxLength(JobLease.MaxNameLength);
            b.Property(l => l.Holder).HasMaxLength(JobLease.MaxHolderLength);
        });

        modelBuilder.Entity<IdempotentRequest>(b =>
        {
            b.ToTable("IdempotentRequests");
            b.HasKey(r => r.Id);
            b.Property(r => r.Key).HasMaxLength(IdempotentRequest.MaxKeyLength);
            b.Property(r => r.Caller).HasMaxLength(200);
            b.Property(r => r.RequestHash).HasMaxLength(64);
            b.Property(r => r.ContentType).HasMaxLength(200);
            b.Property(r => r.Location).HasMaxLength(2000);
            b.Property(r => r.ContentDisposition).HasMaxLength(500);
            b.HasIndex(r => new { r.Caller, r.Key }).IsUnique();
            b.HasIndex(r => r.CreatedUnixMs);
            b.Ignore(r => r.IsDone);
        });

        modelBuilder.Entity<DashboardPreference>(b =>
        {
            b.ToTable("DashboardPreferences");
            b.HasKey(p => p.Username);
            b.Property(p => p.Username).HasMaxLength(100);
            b.Property(p => p.HiddenPanels).HasMaxLength(1000);
            b.Ignore(p => p.Hidden);
        });

        modelBuilder.Entity<ViewPreference>(b =>
        {
            b.ToTable("ViewPreferences");
            b.HasKey(p => p.Username);
            b.Property(p => p.Username).HasMaxLength(100);
            b.Property(p => p.Mode).HasConversion<string>().HasMaxLength(20);
            b.Property(p => p.Menu).HasConversion<string>().HasMaxLength(20);
            // How many rows of links their bar may take (2026-12-21); the migration fills 2 for everyone.
            b.Property(p => p.BarRows);
            // Reports they starred for the Reports front page (2026-12-21): keys, comma-separated (at most 20 of 60).
            b.Property(p => p.StarredReports).HasMaxLength(1300);
            b.Ignore(p => p.Starred);
            // A person's own top bar (2026-12-13): their pages between Home and Settings.
            b.OwnsMany(p => p.Pins, pin =>
            {
                pin.ToTable("PinnedPages");
                pin.WithOwner().HasForeignKey("Username");
                pin.HasKey(x => x.Id);
                pin.Property(x => x.Id).ValueGeneratedNever();
                pin.Property(x => x.Path).HasMaxLength(TopBar.MaxPathLength);
                pin.Property(x => x.Name).HasMaxLength(TopBar.MaxNameLength);
                pin.HasIndex("Username", nameof(PinnedPage.Position));
            });
            b.Navigation(p => p.Pins).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<CollectionSettings>(b =>
        {
            b.ToTable("CollectionSettings");
            b.HasKey(c => c.Id);
            b.Property(c => c.LateFeePercent).HasColumnName("LateFeePercentTenThousandths").HasConversion(TenThousandths);
            b.Property(c => c.LateFeeAmount).HasColumnName("LateFeeAmountMinor").HasConversion(MinorUnits);
            b.HasOne<Item>().WithMany().HasForeignKey(c => c.LateFeeItemId).OnDelete(DeleteBehavior.Restrict);
            b.Property(c => c.ReminderSchedule).HasMaxLength(100);
            b.Property(c => c.ReminderSubject).HasMaxLength(300);
            b.Property(c => c.ReminderBody).HasMaxLength(4000);
            b.Ignore(c => c.ReminderSteps);
        });

        modelBuilder.Entity<CommissionSettings>(b =>
        {
            b.ToTable("CommissionSettings");
            b.HasKey(c => c.Id);
            b.Property(c => c.Id).ValueGeneratedNever();
            b.Property(c => c.Basis).HasConversion<string>().HasMaxLength(20);
            b.HasOne<Account>().WithMany().HasForeignKey(c => c.ExpenseAccountId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<CommissionRate>(b =>
        {
            b.ToTable("CommissionRates");
            b.HasKey(r => r.Id);
            b.Property(r => r.Id).ValueGeneratedNever();
            b.Property(r => r.Category).HasMaxLength(50);
            b.Property(r => r.Percent).HasColumnName("PercentTenThousandths").HasConversion(TenThousandths);
            b.HasOne<OpenBook.Domain.Projects.Worker>().WithMany().HasForeignKey(r => r.WorkerId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<CommissionRun>(b =>
        {
            b.ToTable("CommissionRuns");
            b.HasKey(r => r.Id);
            b.Property(r => r.Id).ValueGeneratedNever();
            // Two runs made at once clash here, so nothing is paid twice.
            b.HasIndex(r => r.Number).IsUnique();
            b.Ignore(r => r.Total);
            b.HasOne<OpenBook.Domain.Projects.Worker>().WithMany().HasForeignKey(r => r.WorkerId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Bill>().WithMany().HasForeignKey(r => r.BillId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(r => r.Lines, l =>
            {
                l.ToTable("CommissionRunLines");
                l.WithOwner().HasForeignKey("CommissionRunId");
                l.HasKey("CommissionRunId", nameof(CommissionRunLine.LineNumber));
                l.Property(x => x.LineNumber).ValueGeneratedNever();
                l.Property(x => x.Source).HasConversion<string>().HasMaxLength(20);
                l.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
                l.Property(x => x.Document).HasMaxLength(CommissionRunLine.MaxDocumentLength);
                l.Property(x => x.Counted).HasColumnName("CountedMinor").HasConversion(MinorUnits);
                l.Property(x => x.Percent).HasColumnName("PercentTenThousandths").HasConversion(NullableTenThousandths);
                l.Property(x => x.Commission).HasColumnName("CommissionMinor").HasConversion(MinorUnits);
            });
            b.Navigation(r => r.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<InvoiceReminder>(b =>
        {
            b.ToTable("InvoiceReminders");
            b.HasKey(r => r.Id);
            b.HasIndex(r => new { r.InvoiceId, r.Step }).IsUnique();
            b.Property(r => r.To).HasMaxLength(320);
            b.HasOne<Invoice>().WithMany().HasForeignKey(r => r.InvoiceId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ScheduledEmail>(b =>
        {
            b.ToTable("ScheduledEmails");
            b.HasKey(e => e.Id);
            b.Property(e => e.Pdf).HasConversion<string>().HasMaxLength(10);
            b.HasIndex(e => e.InvoiceId);
            b.HasIndex(e => e.Status);
            b.Property(e => e.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(e => e.To).HasMaxLength(SentEmail.MaxAddresses);
            b.Property(e => e.Cc).HasMaxLength(SentEmail.MaxAddresses);
            b.Property(e => e.Bcc).HasMaxLength(SentEmail.MaxAddresses);
            b.Property(e => e.Subject).HasMaxLength(ScheduledEmail.MaxSubject);
            b.Property(e => e.Body).HasMaxLength(ScheduledEmail.MaxBody);
            b.Property(e => e.ScheduledBy).HasMaxLength(200);
            b.Property(e => e.Error).HasMaxLength(1000);
            b.Ignore(e => e.IsPending);
            b.HasOne<Invoice>().WithMany().HasForeignKey(e => e.InvoiceId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<RecurringInvoice>(b =>
        {
            b.ToTable("RecurringInvoices");
            b.Property(r => r.Tags).HasMaxLength(800);
            b.Ignore(r => r.TagIds);
            b.HasOne<Segment>().WithMany().HasForeignKey(r => r.LocationId).OnDelete(DeleteBehavior.Restrict);
            b.HasKey(r => r.Id);
            b.Property(r => r.Name).HasMaxLength(100);
            b.Property(r => r.Memo).HasMaxLength(1000);
            b.Property(r => r.Frequency).HasConversion<string>().HasMaxLength(20);
            b.Ignore(r => r.NextDate);
            b.HasOne<Customer>().WithMany().HasForeignKey(r => r.CustomerId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(r => r.Lines, l =>
            {
                l.ToTable("RecurringInvoiceLines");
                l.HasOne<Segment>().WithMany().HasForeignKey(x => x.ClassId).OnDelete(DeleteBehavior.Restrict);
                l.WithOwner().HasForeignKey("RecurringInvoiceId");
                l.HasKey("RecurringInvoiceId", nameof(RecurringInvoiceLine.LineNumber));
                l.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
                l.Property(x => x.Description).HasMaxLength(1000);
                l.Property(x => x.Quantity).HasColumnName("QuantityTenThousandths").HasConversion(TenThousandths);
                l.Property(x => x.Rate).HasColumnName("RateTenThousandths").HasConversion(TenThousandths);
                l.HasOne<Item>().WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(r => r.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<BankDeposit>(b =>
        {
            b.ToTable("BankDeposits");
            b.HasKey(d => d.Id);
            b.Property(d => d.Memo).HasMaxLength(1000);
            b.Property(d => d.Total).HasColumnName("TotalMinor").HasConversion(MinorUnits);
            b.Property(d => d.Status).HasConversion<string>().HasMaxLength(20);
            b.HasIndex(d => d.JournalEntryId).IsUnique();
            b.HasOne<Account>().WithMany().HasForeignKey(d => d.BankAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(d => d.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(d => d.Lines, l =>
            {
                l.ToTable("BankDepositLines");
                l.WithOwner().HasForeignKey("BankDepositId");
                l.HasKey("BankDepositId", nameof(DepositLine.LineNumber));
                l.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
                l.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
                l.HasIndex(x => x.SourceId);
                l.HasOne<Account>().WithMany().HasForeignKey(x => x.FromAccountId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(d => d.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
            b.OwnsMany(d => d.Extras, l =>
            {
                l.ToTable("BankDepositExtras");
                l.WithOwner().HasForeignKey("BankDepositId");
                l.HasKey("BankDepositId", nameof(DepositExtra.LineNumber));
                l.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
                l.Property(x => x.Memo).HasMaxLength(200);
                l.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(d => d.Extras).UsePropertyAccessMode(PropertyAccessMode.Field);
        });
    }

    private static void ConfigurePurchases(ModelBuilder modelBuilder)
    {
        void BillLines<TOwner>(OwnedNavigationBuilder<TOwner, BillLine> l, string table, string ownerKey)
            where TOwner : class
        {
            l.ToTable(table);
            l.WithOwner().HasForeignKey(ownerKey);
            l.HasKey(ownerKey, nameof(BillLine.LineNumber));
            l.Property(x => x.Description).HasMaxLength(1000);
            l.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
            l.Property(x => x.Quantity).HasColumnName("QuantityTenThousandths").HasConversion(NullableTenThousandths);
            l.Property(x => x.Lots).HasMaxLength(1000);
            l.Property(x => x.UnitName).HasMaxLength(Item.MaxUnitLength);
            l.Property(x => x.UnitFactor).HasColumnName("UnitFactorTenThousandths").HasConversion(TenThousandths);
            l.Ignore(x => x.UnitLabel);
            l.Ignore(x => x.QuantityInUnit);
            l.Property(x => x.DropShip);
            l.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
            l.HasOne<Item>().WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Restrict);
            l.HasOne<Segment>().WithMany().HasForeignKey(x => x.ClassId).OnDelete(DeleteBehavior.Restrict);
        }

        modelBuilder.Entity<Vendor>(b =>
        {
            b.ToTable("Vendors");
            b.HasKey(v => v.Id);
            b.Property(v => v.DisplayName).HasMaxLength(200);
            b.HasIndex(v => v.DisplayName).IsUnique();
            b.Property(v => v.CompanyName).HasMaxLength(200);
            b.Property(v => v.Email).HasMaxLength(320);
            b.Property(v => v.Phone).HasMaxLength(50);
            b.Property(v => v.Address).HasMaxLength(500);
            b.Property(v => v.AccountNumber).HasMaxLength(50);
            b.Property(v => v.Notes).HasMaxLength(2000);
            b.Property(v => v.TaxId).HasMaxLength(20);
            b.Property(v => v.Form1099Box).HasConversion<string>().HasMaxLength(40);
            b.Ignore(v => v.MaskedTaxId);
            b.Property(v => v.BackupWithholdingNote).HasMaxLength(500);
            b.HasOne<Account>().WithMany().HasForeignKey(v => v.DefaultExpenseAccountId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Bill>(b =>
        {
            b.ToTable("Bills");
            b.HasKey(x => x.Id);
            b.Property(x => x.Reference).HasMaxLength(30);
            b.HasIndex(x => new { x.VendorId, x.Date });
            b.Property(x => x.Memo).HasMaxLength(1000);
            b.Property(x => x.Total).HasColumnName("TotalMinor").HasConversion(MinorUnits);
            b.Property(x => x.AmountPaid).HasColumnName("AmountPaidMinor").HasConversion(MinorUnits);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            b.Ignore(x => x.Balance);
            b.Ignore(x => x.IsOpen);
            b.HasIndex(x => x.JournalEntryId).IsUnique();
            b.HasOne<Vendor>().WithMany().HasForeignKey(x => x.VendorId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(x => x.PayableAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(x => x.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<RecurringBill>().WithMany().HasForeignKey(x => x.RecurringBillId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(x => x.Lines, l => BillLines(l, "BillLines", "BillId"));
            b.Navigation(x => x.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
            b.Property(x => x.Approval).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.HoldReason).HasMaxLength(2000);
            b.Property(x => x.EnteredBy).HasMaxLength(200);
            b.Property(x => x.ApprovedBy).HasMaxLength(200);
            b.Property(x => x.ApprovalNote).HasMaxLength(500);
            b.Ignore(x => x.CanBePaid);
            b.HasOne<PurchaseOrder>().WithMany().HasForeignKey(x => x.PurchaseOrderId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(x => x.SourceLines, l =>
            {
                l.ToTable("BillSourceLines");
                l.WithOwner().HasForeignKey("BillId");
                l.HasKey("BillId", nameof(BillSourceLine.LineNumber));
                l.Property(x => x.Quantity).HasColumnName("QuantityTenThousandths").HasConversion(TenThousandths);
                l.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
                l.Property(x => x.AccruedQuantity).HasColumnName("AccruedQuantityTenThousandths").HasConversion(TenThousandths);
                l.Property(x => x.AccruedAmount).HasColumnName("AccruedAmountMinor").HasConversion(MinorUnits);
            });
            b.Navigation(x => x.SourceLines).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<OpenBook.Domain.Accounts.Partner>(b =>
        {
            b.ToTable("Partners");
            b.HasKey(p => p.Id);
            b.Property(p => p.Name).HasMaxLength(100);
            b.Property(p => p.SharePercent).HasColumnName("ShareTenThousandths").HasConversion(TenThousandths);
            b.HasOne<Account>().WithMany().HasForeignKey(p => p.CapitalAccountId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OpenBook.Domain.Accounts.PartnerAllocation>(b =>
        {
            b.ToTable("PartnerAllocations");
            b.HasKey(a => a.Id);
            b.Property(a => a.NetIncome).HasColumnName("NetIncomeMinor").HasConversion(MinorUnits);
            b.HasIndex(a => a.JournalEntryId).IsUnique();
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(a => a.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<VendorDeposit>(b =>
        {
            b.ToTable("VendorDeposits");
            b.HasKey(d => d.Id);
            b.HasIndex(d => d.VendorId);
            b.HasIndex(d => d.JournalEntryId).IsUnique();
            b.Property(d => d.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
            b.Property(d => d.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(d => d.Reference).HasMaxLength(50);
            b.Property(d => d.Memo).HasMaxLength(VendorDeposit.MaxTextLength);
            b.HasOne<Vendor>().WithMany().HasForeignKey(d => d.VendorId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<PurchaseOrder>().WithMany().HasForeignKey(d => d.PurchaseOrderId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(d => d.PaidFromAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(d => d.DepositAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(d => d.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
            b.Ignore(d => d.Refunded);
            b.OwnsMany(d => d.Refunds, r =>
            {
                r.ToTable("VendorDepositRefunds");
                r.WithOwner().HasForeignKey("VendorDepositId");
                r.HasKey(x => x.Id);
                r.Property(x => x.Id).ValueGeneratedNever();
                r.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
                r.Property(x => x.Reference).HasMaxLength(50);
                r.HasIndex(x => x.JournalEntryId).IsUnique();
                r.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
                r.HasOne<JournalEntry>().WithMany().HasForeignKey(x => x.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(d => d.Refunds).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<VendorCredit>(b =>
        {
            b.ToTable("VendorCredits");
            b.HasKey(x => x.Id);
            b.Property(x => x.Reference).HasMaxLength(30);
            b.HasIndex(x => new { x.VendorId, x.Date });
            b.Property(x => x.Memo).HasMaxLength(1000);
            b.Property(x => x.Total).HasColumnName("TotalMinor").HasConversion(MinorUnits);
            b.Property(x => x.AmountRefunded).HasColumnName("AmountRefundedMinor").HasConversion(MinorUnits);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            b.Ignore(x => x.AmountApplied);
            b.Ignore(x => x.Balance);
            b.HasIndex(x => x.JournalEntryId).IsUnique();
            b.HasOne<Vendor>().WithMany().HasForeignKey(x => x.VendorId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(x => x.PayableAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(x => x.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(x => x.Lines, l => BillLines(l, "VendorCreditLines", "VendorCreditId"));
            b.Navigation(x => x.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
            // No foreign key (SQLite would rebuild the table for it); a vendor return is never deleted.
            b.HasIndex(x => x.VendorReturnId);
            b.OwnsMany(x => x.ReturnLines, l =>
            {
                l.ToTable("VendorCreditReturnLines");
                l.WithOwner().HasForeignKey("VendorCreditId");
                l.HasKey("VendorCreditId", nameof(ReturnSourceLine.LineNumber));
                l.Property(x => x.Quantity).HasColumnName("QuantityTenThousandths").HasConversion(TenThousandths);
            });
            b.Navigation(x => x.ReturnLines).UsePropertyAccessMode(PropertyAccessMode.Field);
            b.OwnsMany(x => x.Applications, a =>
            {
                a.ToTable("VendorCreditApplications");
                a.WithOwner().HasForeignKey("VendorCreditId");
                a.HasKey("VendorCreditId", nameof(VendorCreditApplication.BillId));
                a.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
                a.HasIndex(x => x.BillId);
                a.HasOne<Bill>().WithMany().HasForeignKey(x => x.BillId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(x => x.Applications).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<VendorRefund>(b =>
        {
            b.ToTable("VendorRefunds");
            b.HasKey(x => x.Id);
            b.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
            b.Property(x => x.Reference).HasMaxLength(30);
            b.Property(x => x.Memo).HasMaxLength(1000);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            b.HasIndex(x => new { x.VendorId, x.Date });
            b.HasIndex(x => x.JournalEntryId).IsUnique();
            b.HasOne<Vendor>().WithMany().HasForeignKey(x => x.VendorId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<VendorCredit>().WithMany().HasForeignKey(x => x.VendorCreditId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(x => x.DepositAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(x => x.PayableAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(x => x.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<RecurringBill>(b =>
        {
            b.ToTable("RecurringBills");
            b.Property(x => x.Tags).HasMaxLength(800);
            b.Ignore(x => x.TagIds);
            b.HasOne<Segment>().WithMany().HasForeignKey(x => x.LocationId).OnDelete(DeleteBehavior.Restrict);
            b.HasKey(x => x.Id);
            b.Property(x => x.Name).HasMaxLength(100);
            b.Property(x => x.Memo).HasMaxLength(1000);
            b.Property(x => x.Frequency).HasConversion<string>().HasMaxLength(20);
            b.Ignore(x => x.NextDate);
            b.HasOne<Vendor>().WithMany().HasForeignKey(x => x.VendorId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(x => x.Lines, l =>
            {
                l.ToTable("RecurringBillLines");
                l.HasOne<Segment>().WithMany().HasForeignKey(x => x.ClassId).OnDelete(DeleteBehavior.Restrict);
                l.WithOwner().HasForeignKey("RecurringBillId");
                l.HasKey("RecurringBillId", nameof(RecurringBillLine.LineNumber));
                l.Property(x => x.Description).HasMaxLength(1000);
                l.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
                l.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(x => x.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<RecurringExpense>(b =>
        {
            b.ToTable("RecurringExpenses");
            b.HasKey(x => x.Id);
            b.Property(x => x.Name).HasMaxLength(100);
            b.Property(x => x.Payee).HasMaxLength(100);
            b.Property(x => x.Memo).HasMaxLength(1000);
            b.Property(x => x.Tags).HasMaxLength(800);
            b.Ignore(x => x.TagIds);
            b.Ignore(x => x.NextDate);
            b.Ignore(x => x.Total);
            b.Property(x => x.Frequency).HasConversion<string>().HasMaxLength(20);
            b.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Vendor>().WithMany().HasForeignKey(x => x.VendorId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Segment>().WithMany().HasForeignKey(x => x.LocationId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(x => x.Lines, l =>
            {
                l.ToTable("RecurringExpenseLines");
                l.WithOwner().HasForeignKey("RecurringExpenseId");
                l.HasKey("RecurringExpenseId", nameof(RecurringExpenseLine.LineNumber));
                l.Property(x => x.Description).HasMaxLength(1000);
                l.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
                l.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
                l.HasOne<Segment>().WithMany().HasForeignKey(x => x.ClassId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(x => x.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<Attachment>(b =>
        {
            b.ToTable("Attachments");
            b.HasKey(x => x.Id);
            b.Property(x => x.EntityType).HasMaxLength(30);
            b.HasIndex(x => new { x.EntityType, x.EntityId });
            b.Property(x => x.FileName).HasMaxLength(255);
            b.Property(x => x.ContentType).HasMaxLength(100);
            b.Property(x => x.AddedBy).HasMaxLength(100);
            b.Ignore(x => x.ShowsInline);
        });

        modelBuilder.Entity<AttachmentContent>(b =>
        {
            b.ToTable("AttachmentContents");
            b.HasKey(x => x.AttachmentId);
            b.HasOne<Attachment>().WithOne().HasForeignKey<AttachmentContent>(x => x.AttachmentId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<BillPayment>(b =>
        {
            b.ToTable("BillPayments");
            b.HasKey(p => p.Id);
            b.HasOne<AchBatch>().WithMany().HasForeignKey(p => p.AchBatchId).OnDelete(DeleteBehavior.Restrict);
            b.Property(p => p.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
            b.Property(p => p.Withheld).HasColumnName("WithheldMinor").HasConversion(MinorUnits);
            b.Ignore(p => p.NetPaid);
            b.Property(p => p.Reference).HasMaxLength(30);
            b.Property(p => p.Memo).HasMaxLength(1000);
            b.Property(p => p.Status).HasConversion<string>().HasMaxLength(20);
            b.HasIndex(p => new { p.VendorId, p.Date });
            b.HasIndex(p => new { p.PaymentAccountId, p.Reference });
            b.HasIndex(p => p.JournalEntryId).IsUnique();
            b.HasOne<Vendor>().WithMany().HasForeignKey(p => p.VendorId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(p => p.PaymentAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Account>().WithMany().HasForeignKey(p => p.PayableAccountId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JournalEntry>().WithMany().HasForeignKey(p => p.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
            b.OwnsMany(p => p.Applications, a =>
            {
                a.ToTable("BillPaymentApplications");
                a.WithOwner().HasForeignKey("BillPaymentId");
                a.HasKey("BillPaymentId", nameof(BillPaymentApplication.BillId));
                a.Property(x => x.Amount).HasColumnName("AmountMinor").HasConversion(MinorUnits);
                a.HasIndex(x => x.BillId);
                a.HasOne<Bill>().WithMany().HasForeignKey(x => x.BillId).OnDelete(DeleteBehavior.Restrict);
            });
            b.Navigation(p => p.Applications).UsePropertyAccessMode(PropertyAccessMode.Field);
        });
    }
}
