using System.IO.Compression;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Accounts;
using OpenBook.Application.Import;
using OpenBook.Application.Import.Migration;
using OpenBook.Application.Ledger;
using OpenBook.Application.Purchases;
using OpenBook.Application.Reporting;
using OpenBook.Application.Sales;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Common;
using OpenBook.Domain.Ledger;
using OpenBook.Domain.Sales;

namespace OpenBook.Integration.Tests;

/// <summary>
/// Moving in from QuickBooks with what it exports by itself (Online's zip and Excel reports), and what was unpaid there
/// becoming invoices and bills here without a balance changing (B1 and B2 of the 0.33 audit).
/// </summary>
public sealed class MoveInFromQuickBooksTests : IAsyncLifetime
{
    private readonly LedgerDatabase _db = new();

    public Task InitializeAsync() => _db.InitializeAsync();

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> In<TService, T>(Func<TService, Task<T>> work) where TService : notnull => _db.InScope(sp => work(sp.GetRequiredService<TService>()));

    private static byte[] Zip(params (string Name, string Text)[] files)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, text) in files)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(text);
            }
        }

        return buffer.ToArray();
    }

    private const string BalanceSheet = """
        Pine Hardware
        Balance Sheet
        "As of December 31, 2025"

        ,Total
        ASSETS,
           Current Assets,
              Bank Accounts,
                 1000 Checking,"1,350.00"
              Total Bank Accounts,"$1,350.00"
              Accounts Receivable,
                 1200 Accounts Receivable (A/R),150.00
              Total Accounts Receivable,$150.00
           Total Current Assets,"$1,500.00"
        TOTAL ASSETS,"$1,500.00"
        LIABILITIES AND EQUITY,
           Liabilities,
              Current Liabilities,
                 Accounts Payable,
                    2000 Accounts Payable (A/P),80.00
                 Total Accounts Payable,$80.00
              Total Current Liabilities,$80.00
           Total Liabilities,$80.00
           Equity,
              3000 Opening Balance Equity,"1,000.00"
              Retained Earnings,
              Net Income,420.00
           Total Equity,"$1,420.00"
        TOTAL LIABILITIES AND EQUITY,"$1,500.00"
        """;

    private const string ProfitAndLoss = """
        Pine Hardware
        Profit and Loss
        January - December 2025

        ,Total
        Income,
           4000 Sales,500.00
        Total Income,$500.00
        GROSS PROFIT,$500.00
        Expenses,
           6000 Utilities,
              6010 Phone,80.00
           Total 6000 Utilities,80.00
        Total Expenses,$80.00
        NET OPERATING INCOME,$420.00
        NET INCOME,$420.00
        """;

    private const string Customers = """
        Pine Hardware
        Customer Contact List

        Customer full name,Phone numbers,Email,Full name,Bill address,Ship address
        Acme,Phone: (404) 555-0100,ap@acme.test,Ann Acme,"1 Main St, Atlanta, GA 30303",
        Acme:Kitchen,,,,,
        """;

    private const string Vendors = "Pine Hardware\nVendor Contact List\n\nVendor,Phone numbers,Email,Full name,Address,Account #\nPhone Co,,bills@phone.test,,\"PO Box 1, Macon, GA\",77-1\n";

    private const string Journal = """
        Pine Hardware
        Journal
        All Dates

        Date,Transaction Type,Num,Name,Memo/Description,Account,Debit,Credit
        01/05/2025,Deposit,,,Opening,1000 Checking,"$1,000.00",
        ,,,,,3000 Opening Balance Equity,,"$1,000.00"
        ,,,,,,"$1,000.00","$1,000.00"

        02/10/2025,Invoice,1001,Acme,Shelving,1200 Accounts Receivable (A/R),350.00,
        ,,,,Shelving,4000 Sales,,350.00
        ,,,,,,$350.00,$350.00

        03/01/2025,Payment,,Acme,,1000 Checking,350.00,
        ,,,Acme,,1200 Accounts Receivable (A/R),,350.00
        ,,,,,,$350.00,$350.00

        11/20/2025,Invoice,1002,Acme:Kitchen,Counter,1200 Accounts Receivable (A/R),150.00,
        ,,,,Counter,4000 Sales,,150.00
        ,,,,,,$150.00,$150.00

        12/02/2025,Bill,INV-9,Phone Co,December,2000 Accounts Payable (A/P),,80.00
        ,,,,December,6000 Utilities:6010 Phone,80.00,
        ,,,,,,$80.00,$80.00

        TOTAL,,,,,,"$1,930.00","$1,930.00"
        """;

    private const string TrialBalance = "Pine Hardware\nTrial Balance\n\n,Debit,Credit\n1000 Checking,\"1,350.00\",\n1200 Accounts Receivable (A/R),150.00,\n2000 Accounts Payable (A/P),,80.00\n3000 Opening Balance Equity,,\"1,000.00\"\n4000 Sales,,500.00\n6000 Utilities:6010 Phone,80.00,\nTOTAL,\"$1,580.00\",\"$1,580.00\"\n";

    private Task<MigrationResult> Import(byte[] file) => In<MigrationImportService, MigrationResult>(s => s.ImportAsync(MigrationSource.QuickBooksOnline, file));

    private Task<MigrationResult> Preview(byte[] file) => In<MigrationImportService, MigrationResult>(s => s.PreviewAsync(MigrationSource.QuickBooksOnline, file));

    private async Task<decimal> Balance(string account, DateOnly on)
    {
        var chart = await In<AccountService, ChartOfAccounts>(s => s.GetChartAsync());
        return (await In<TrialBalanceQuery, TrialBalance>(s => s.RunAsync(on, ReportBasis.Accrual))).Lines
            .Where(l => l.AccountId == chart.FindByFullName(account)!.Id).Sum(l => l.Debit.Amount - l.Credit.Amount);
    }

    private static readonly DateOnly YearEnd = new(2025, 12, 31);

    [Fact]
    public async Task Quickbooks_online_comes_over_from_its_own_export_and_the_journal()
    {
        var export = Zip(("Balance_sheet.csv", BalanceSheet), ("Profit_and_loss.csv", ProfitAndLoss), ("Customers.csv", Customers), ("Vendors.csv", Vendors),
            ("Journal.csv", Journal), ("Trial_balance.csv", TrialBalance), ("Employees.csv", "Employee Contact List\n\nName,Phone,Email\nPat,,\n"));

        var preview = await Preview(export);
        Assert.Equal(0, preview.ErrorCount);
        Assert.DoesNotContain(preview.Warnings, w => w.Contains("Trial Balance", StringComparison.Ordinal) || w.Contains("left out", StringComparison.Ordinal));
        await Import(export);

        var chart = await In<AccountService, ChartOfAccounts>(s => s.GetChartAsync());
        Assert.Equal((AccountType.Bank, "1000"), (chart.FindByFullName("Checking")!.Type, chart.FindByFullName("Checking")!.Number));
        Assert.Equal((AccountType.Expense, "6010"), (chart.FindByFullName("Utilities:Phone")!.Type, chart.FindByFullName("Utilities:Phone")!.Number));
        Assert.Equal(AccountType.Equity, chart.FindByFullName("Opening Balance Equity")!.Type);
        Assert.Null(chart.FindByFullName("Net Income"));
        Assert.Equal((1350m, 150m, -80m, -500m), (await Balance("Checking", YearEnd), await Balance("Accounts Receivable (A/R)", YearEnd), await Balance("Accounts Payable (A/P)", YearEnd), await Balance("Sales", YearEnd)));

        var customers = await _db.InDb(d => d.Customers.AsNoTracking().ToListAsync());
        var acme = customers.Single(c => c.DisplayName == "Acme");
        Assert.Equal(("ap@acme.test", "(404) 555-0100"), (acme.Email, acme.Phone));
        Assert.Equal(acme.Id, customers.Single(c => c.DisplayName == "Kitchen").ParentId);
        Assert.Equal("77-1", (await _db.InDb(d => d.Vendors.AsNoTracking().SingleAsync())).AccountNumber);
        Assert.Contains(await _db.InDb(d => d.JournalEntries.AsNoTracking().Select(e => e.Memo).ToListAsync()), m => m == "Invoice 1002 · Acme:Kitchen · Counter");

        // Again, it adds nothing.
        Assert.Equal(0, (await Preview(export)).NewCount);
    }

    [Fact]
    public async Task The_account_list_gives_the_types_and_the_journal_can_come_after_it()
    {
        const string accounts = "Pine Hardware\nAccount List\n\nFull name,Type,Detail type,Description,Total balance\n"
            + "Utilities:Phone,Expenses,Utilities,,\nChecking,Bank,Checking,Main,\"1,350.00\"\nAccounts Receivable (A/R),Accounts receivable (A/R),Accounts Receivable (A/R),,150.00\n"
            + "Accounts Payable (A/P),Accounts payable (A/P),Accounts Payable (A/P),,80.00\nOpening Balance Equity,Equity,Opening Balance Equity,,\nSales,Income,Sales of Product Income,,\nUtilities,Expenses,Utilities,,\nStore Card,Credit Card,Credit Card,,\nTruck Loan,Long Term Liabilities,Notes Payable,,\n";
        await Import(Encoding.UTF8.GetBytes(accounts));
        var chart = await In<AccountService, ChartOfAccounts>(s => s.GetChartAsync());
        Assert.Equal((AccountType.AccountsReceivable, AccountType.CreditCard, AccountType.LongTermLiability, AccountType.Expense),
            (chart.FindByFullName("Accounts Receivable (A/R)")!.Type, chart.FindByFullName("Store Card")!.Type, chart.FindByFullName("Truck Loan")!.Type, chart.FindByFullName("Utilities:Phone")!.Type));

        var journal = await Import(Encoding.UTF8.GetBytes(Journal));
        Assert.Equal(5, journal.Count(MigrationKind.Transaction, MigrationRowStatus.New));
        Assert.Equal(80m, await Balance("Utilities:Phone", YearEnd));
    }

    /// <summary>The newer reports repeat the date, type and number on every line and have no totals.</summary>
    [Fact]
    public async Task A_journal_that_repeats_its_first_columns_on_every_line_is_told_apart()
    {
        await _db.CreateAccount("Checking", AccountType.Bank, "1000");
        await _db.CreateAccount("Meals", AccountType.Expense, "6400");
        const string journal = "Transaction date,Transaction type,#,Name,Description,Account,Debit,Credit\n"
            + "03/14/2025,Expense,,Cafe,Lunch,Meals,12.50,\n03/14/2025,Expense,,Cafe,Lunch,Checking,,12.50\n"
            + "03/14/2025,Expense,,Cafe,Lunch,Meals,12.50,\n03/14/2025,Expense,,Cafe,Lunch,Checking,,12.50\n"
            + "03/14/2025,Expense,,Diner,,Meals,8.00,\n03/14/2025,Expense,,Diner,,Checking,,8.00\n";
        var preview = await Import(Encoding.UTF8.GetBytes(journal));
        Assert.Equal(3, preview.Count(MigrationKind.Transaction, MigrationRowStatus.New));
        Assert.Equal(33m, await Balance("Meals", YearEnd));
    }

    [Fact]
    public async Task An_export_that_falls_short_says_what_to_add()
    {
        var ledger = Zip(("Balance_sheet.csv", BalanceSheet), ("General_ledger.csv", "General Ledger\n\n,Date,Transaction Type,Num,Name,Memo/Description,Split,Amount,Balance\nChecking,,,,,,,,\n,01/05/2025,Deposit,,,,Equity,10.00,10.00\n"));
        Assert.Contains((await Preview(ledger)).Warnings, w => w.Contains("export the Journal", StringComparison.Ordinal));

        // An account with no balance is on neither statement; a trial balance that differs is named with both amounts.
        var gaps = Zip(("Balance_sheet.csv", BalanceSheet), ("Journal.csv", Journal), ("Trial_balance.csv", TrialBalance.Replace("1000 Checking,\"1,350.00\"", "1000 Checking,\"1,400.00\"", StringComparison.Ordinal)));
        var warnings = (await Preview(gaps)).Warnings;
        Assert.Contains(warnings, w => w.Contains("'Sales'", StringComparison.Ordinal) && w.Contains("Account List", StringComparison.Ordinal));
        Assert.Contains(warnings, w => w.Contains("Checking (1,350.00 here, 1,400.00 there)", StringComparison.Ordinal));

        Assert.Equal("import.not_qbo", (await Assert.ThrowsAsync<DomainException>(() => Preview(Encoding.UTF8.GetBytes("a,b\n1,2\n")))).Code);
        Assert.Equal("import.not_qbo", (await Assert.ThrowsAsync<DomainException>(() => Preview(Zip(("notes.txt", "hello"))))).Code);
    }

    private async Task WithHistory()
    {
        await Import(Zip(("Balance_sheet.csv", BalanceSheet), ("Profit_and_loss.csv", ProfitAndLoss), ("Customers.csv", Customers), ("Vendors.csv", Vendors), ("Journal.csv", Journal)));
    }

    // As QuickBooks Online writes it: each customer on a line of its own, a payment on account among the invoices.
    private const string OpenInvoices = "Pine Hardware\nOpen Invoices\n\"As of December 31, 2025\"\n\n,Date,Transaction Type,Num,Terms,Due Date,Open Balance\nAcme (1),,,,,,\n,12/20/2025,Payment,,,12/20/2025,-25.00\nTotal for Acme,,,,,,$-25.00\nAcme:Kitchen (1),,,,,,\n,11/20/2025,Invoice,1002,Net 30,12/20/2025,150.00\nTotal for Acme:Kitchen,,,,,,$150.00\nTOTAL,,,,,,$125.00\n";

    [Fact]
    public async Task What_was_unpaid_becomes_documents_and_no_balance_changes_on_any_day()
    {
        await WithHistory();
        var sales = (await In<AccountService, ChartOfAccounts>(s => s.GetChartAsync())).FindByFullName("Sales")!;
        var days = new[] { new DateOnly(2025, 11, 19), new DateOnly(2025, 11, 20), new DateOnly(2025, 12, 1), new DateOnly(2025, 12, 2), YearEnd };
        async Task<List<(DateOnly, string, decimal)>> Everything()
        {
            var all = new List<(DateOnly, string, decimal)>();
            foreach (var day in days)
                foreach (var l in (await In<TrialBalanceQuery, TrialBalance>(s => s.RunAsync(day, ReportBasis.Accrual))).Lines.Where(l => l.Debit.Amount != l.Credit.Amount))
                    all.Add((day, l.AccountId.ToString(), l.Debit.Amount - l.Credit.Amount));
            return [.. all.Order()];
        }

        var before = await Everything();
        var plan = await In<OpenDocumentImportService, OpenDocumentPlan>(s => s.PreviewAsync(OpenDocumentKind.Invoices, OpenInvoices, inHistory: true));
        Assert.Equal((1, 0, 150m, 0), (plan.NewCount, plan.ErrorCount, plan.Total, plan.NewParties));
        Assert.Contains(plan.Warnings, w => w.Contains("1 line isn't an invoice", StringComparison.Ordinal));
        await In<OpenDocumentImportService, OpenDocumentPlan>(s => s.ImportAsync(OpenDocumentKind.Invoices, OpenInvoices, sales.Id, inHistory: true));
        await In<OpenDocumentImportService, OpenDocumentPlan>(s => s.ImportAsync(OpenDocumentKind.Bills, "Vendor,Number,Date,Open balance\nPhone Co,INV-9,2025-12-02,80.00\n", sales.Id, inHistory: true));

        Assert.Equal(before, await Everything());
        Assert.Equal(150m, (await In<ReceivablesService, AgingReport>(s => s.AgingAsync(YearEnd))).Totals.Total);
        Assert.Equal(80m, (await In<PayablesService, PayablesAgingReport>(s => s.AgingAsync(YearEnd))).Totals.Total);
        var invoice = await _db.InDb(d => d.Invoices.AsNoTracking().Include(i => i.Lines).SingleAsync());
        Assert.Equal(("1002", new DateOnly(2025, 11, 20), new DateOnly(2025, 12, 20)), (invoice.Number, invoice.Date, invoice.DueDate));
        // The bill went to the account its entry in the history used, not the one chosen for the file.
        var phone = (await In<AccountService, ChartOfAccounts>(s => s.GetChartAsync())).FindByFullName("Utilities:Phone")!.Id;
        Assert.Equal(phone, (await _db.InDb(d => d.Bills.AsNoTracking().Include(b => b.Lines).SingleAsync())).Lines.Single().AccountId);

        // Paid now like any other, and the books agree.
        await In<PaymentService, CustomerPayment>(s => s.ReceiveAsync(new ReceivePaymentCommand(invoice.CustomerId, new DateOnly(2026, 1, 5),
            _db.InScope(sp => sp.GetRequiredService<AccountService>().GetChartAsync()).Result.FindByFullName("Checking")!.Id, [new ApplyToInvoice(invoice.Id, 150m)])));
        Assert.Equal(0m, await Balance("Accounts Receivable (A/R)", new DateOnly(2026, 1, 31)) + await OtherReceivables());
        Assert.Equal(0, (await In<OpenDocumentImportService, OpenDocumentPlan>(s => s.PreviewAsync(OpenDocumentKind.Invoices, OpenInvoices, inHistory: true))).NewCount);

        async Task<decimal> OtherReceivables()
        {
            var chart = await In<AccountService, ChartOfAccounts>(s => s.GetChartAsync());
            var others = chart.All.Where(a => a.Type == AccountType.AccountsReceivable && a.Name != "Accounts Receivable (A/R)").Select(a => a.Id).ToHashSet();
            return (await In<TrialBalanceQuery, TrialBalance>(s => s.RunAsync(new DateOnly(2026, 1, 31), ReportBasis.Accrual))).Lines.Where(l => others.Contains(l.AccountId)).Sum(l => l.Debit.Amount - l.Credit.Amount);
        }
    }

    [Fact]
    public async Task More_than_the_history_holds_is_refused()
    {
        await WithHistory();
        var sales = (await In<AccountService, ChartOfAccounts>(s => s.GetChartAsync())).FindByFullName("Sales")!;
        const string csv = "Customer,Number,Date,Open balance\nAcme,2001,2025-12-01,150.01\n";
        Assert.Equal("opendocs.not_in_history", (await Assert.ThrowsAsync<DomainException>(() =>
            In<OpenDocumentImportService, OpenDocumentPlan>(s => s.ImportAsync(OpenDocumentKind.Invoices, csv, sales.Id, inHistory: true)))).Code);
        Assert.Equal(0, await _db.InDb(d => d.Invoices.CountAsync()));
    }

    /// <summary>QuickBooks Desktop's Open Invoices as CSV: jobs a column further in, totals after each.</summary>
    [Fact]
    public void Desktops_report_with_jobs_becomes_a_plain_list()
    {
        const string csv = ",,,Type,Date,Num,P. O. #,Terms,Due Date,Class,Aging,Open Balance\nAcme,,,,,,,,,,,\n,,,Invoice,01/05/2026,31,,Net 30,02/04/2026,,3,\"1,200.00\"\n,Kitchen,,,,,,,,,,\n,,,Invoice,01/09/2026,32,,Net 30,02/08/2026,,,80.00\n,Total Kitchen,,,,,,,,,,80.00\nTotal Acme,,,,,,,,,,,\"1,280.00\"\nBolt Bros,,,,,,,,,,,\n,,,Credit Memo,01/10/2026,7,,,,,,-15.00\nTotal Bolt Bros,,,,,,,,,,,-15.00\nTOTAL,,,,,,,,,,,\"1,265.00\"\n";
        var rows = GroupedReport.Flatten(csv, "Customer", out var leftOut)!;
        Assert.Equal([["Acme", "31", "01/05/2026", "02/04/2026", "1,200.00"], ["Acme:Kitchen", "32", "01/09/2026", "02/08/2026", "80.00"]], rows.Skip(1).Select(r => r.Fields.ToArray()));
        Assert.Equal((1, -15m), leftOut);
        Assert.Null(GroupedReport.Flatten("Customer,Date,Type,Open balance\nAcme,2026-01-05,Invoice,5\n", "Customer", out _));
    }
}
