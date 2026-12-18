using System.Reflection;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application;
using OpenBook.Application.Accounts;
using OpenBook.Application.Banking;
using OpenBook.Application.Inventory;
using OpenBook.Application.Ledger;
using OpenBook.Application.Pricing;
using OpenBook.Application.Purchases;
using OpenBook.Application.Reporting;
using OpenBook.Application.Sales;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Banking;
using OpenBook.Domain.Ledger;
using OpenBook.Domain.Purchases;
using OpenBook.Domain.Reporting;
using OpenBook.Domain.Sales;
using static OpenBook.Domain.Ledger.JournalLineDraft;

namespace OpenBook.Integration.Tests;

/// <summary>
/// Reports of a period read the period, not the whole history (speed audit S1-1, S1-2): the same books in 2025, 2026
/// and 2027, the 2026 figures checked, and the stores watched for a call that lists every document ever.
/// </summary>
public sealed class PeriodReportsTests : IAsyncLifetime
{
    private static readonly DateOnly Jan1 = new(2026, 1, 1);
    private static readonly DateOnly Dec31 = new(2026, 12, 31);

    // Store calls that read every document ever recorded, whatever the period.
    private static readonly string[] WholeHistorySales =
    [
        nameof(ISalesStore.ListInvoicesAsync), nameof(ISalesStore.ListReceiptsAsync), nameof(ISalesStore.ListCreditMemosAsync),
        nameof(ISalesStore.ListPaymentsAsync), nameof(ISalesStore.ListRefundsAsync), nameof(ISalesStore.ListRetainersAsync),
        nameof(ISalesStore.ListWriteOffsAsync), nameof(ISalesStore.ListSalesOrdersAsync),
    ];

    private static readonly string[] WholeHistoryPurchases =
    [
        nameof(IPurchasesStore.ListBillsAsync), nameof(IPurchasesStore.ListVendorCreditsAsync), nameof(IPurchasesStore.ListPaymentsAsync),
        nameof(IPurchasesStore.ListVendorRefundsAsync), nameof(IPurchasesStore.ListExpensesAsync), nameof(IPurchasesStore.ListVendorDepositsAsync),
    ];

    private static readonly int[] Years = [2027, 2026, 2025, 2024];

    private readonly LedgerDatabase _db = new();
    private Account _checking = null!;
    private Account _rent = null!;
    private Customer _acme = null!;
    private Customer _bolt = null!;
    private Vendor _landlord = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _checking = await _db.CreateAccount("Checking", AccountType.Bank, "1000");
        var equity = await _db.CreateAccount("Owner's Equity", AccountType.Equity, "3000");
        var giftCards = await _db.CreateAccount("Gift cards outstanding", AccountType.OtherCurrentLiability, "2400");
        var design = await _db.CreateAccount("Design Revenue", AccountType.Income, "4000");
        _rent = await _db.CreateAccount("Rent", AccountType.Expense, "6500");
        await _db.InScope(sp => sp.GetRequiredService<PostingEngine>().PostAsync(new PostJournalEntryCommand(
            new DateOnly(2024, 12, 31), [Dr(_checking.Id, 5000m), Cr(equity.Id, 5000m)], "Opening")));

        var designItem = await In<ItemService, Item>(s => s.CreateAsync(new ItemDetails("Design", ItemType.Service, design.Id, 100m)));
        var card = await In<ItemService, Item>(s => s.CreateAsync(new ItemDetails("Gift card", ItemType.Service, giftCards.Id, 50m)));
        var widget = await In<ItemService, Item>(s => s.CreateAsync(new ItemDetails("Widget", ItemType.Inventory, design.Id, 10m, PurchaseCost: 4m)));
        await _db.InScope(sp => sp.GetRequiredService<InventoryAdjustmentService>().CreateAsync(
            new CreateInventoryAdjustmentCommand(new DateOnly(2025, 1, 2), [new(widget.Id, 20m, 4m)])));
        _acme = await In<CustomerService, Customer>(s => s.CreateAsync(new CustomerDetails("Acme")));
        _bolt = await In<CustomerService, Customer>(s => s.CreateAsync(new CustomerDetails("Bolt")));
        _landlord = await In<VendorService, Vendor>(s => s.CreateAsync(new VendorDetails("Landlord")));

        // The same business in each year; only 2026 belongs on the reports.
        foreach (var (year, quantity, rent) in new[] { (2025, 1m, 500m), (2026, 2m, 900m), (2027, 4m, 700m) })
        {
            var invoice = await _db.InScope(sp => sp.GetRequiredService<InvoiceService>().CreateAsync(new CreateInvoiceCommand(
                _acme.Id, new DateOnly(year, 3, 1), [new SalesLineDraft(designItem.Id, null, quantity, 100m), new SalesLineDraft(widget.Id, null, quantity, 10m)])));
            await _db.InScope(sp => sp.GetRequiredService<PaymentService>().ReceiveAsync(new ReceivePaymentCommand(
                _acme.Id, new DateOnly(year, 4, 15), _checking.Id, [new ApplyToInvoice(invoice.Id, invoice.Total)])));
            await _db.InScope(sp => sp.GetRequiredService<SalesReceiptService>().CreateAsync(new CreateSalesReceiptCommand(
                _bolt.Id, new DateOnly(year, 5, 1), _checking.Id, [new SalesLineDraft(card.Id, $"Gift card {year}", 1m, 50m)])));
            await _db.InScope(sp => sp.GetRequiredService<BillService>().CreateAsync(new CreateBillCommand(_landlord.Id, new DateOnly(year, 3, 1), [new BillLineDraft(_rent.Id, rent)])));
            await _db.InScope(sp => sp.GetRequiredService<BankingService>().RecordAsync(new RecordBankTransactionCommand(
                BankTransactionKind.Spend, _checking.Id, new DateOnly(year, 5, 10), [new BankSplit(_rent.Id, 100m)], VendorId: _landlord.Id)));
        }

        // An order of December 2026 shipped in January 2027 still counts for 2026's fill rate.
        var order = await _db.InScope(sp => sp.GetRequiredService<SalesOrderService>().CreateAsync(new SaveSalesOrderCommand(_bolt.Id, new DateOnly(2026, 12, 20), [new SalesLineDraft(widget.Id, null, 3m, 10m)])));
        await _db.InScope(sp => sp.GetRequiredService<SalesOrderService>().InvoiceAsync(order.Id, new InvoiceFromSourceCommand(new DateOnly(2027, 1, 5))));
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> In<TService, T>(Func<TService, Task<T>> work) where TService : notnull =>
        _db.InScope(sp => work(sp.GetRequiredService<TService>()));

    private static List<object?> Row(ReportTable table, string first) =>
        table.Rows.Single(r => Equals(r.Cells[0]?.Value, first)).Cells.Select(c => c?.Value).ToList();

    /// <summary>Runs a report built over watched sales, purchases and inventory stores; returns the store calls it made.</summary>
    private Task<(T Result, List<string> Sales, List<string> Purchases, List<string> Inventory)> Watched<TReport, T>(Func<TReport, Task<T>> run)
        where TReport : class =>
        _db.InScope(async sp =>
        {
            var (sales, salesCalls) = Recording.Wrap(sp.GetRequiredService<ISalesStore>());
            var (purchases, purchaseCalls) = Recording.Wrap(sp.GetRequiredService<IPurchasesStore>());
            var (inventory, inventoryCalls) = Recording.Wrap(sp.GetRequiredService<IInventoryStore>());
            var wanted = typeof(TReport).GetConstructors().Single().GetParameters().Select(p => p.ParameterType).ToHashSet();
            object[] given = [.. new object[] { sales, purchases, inventory }.Where(o => wanted.Any(t => t.IsInstanceOfType(o)))];
            var report = ActivatorUtilities.CreateInstance<TReport>(sp, given);
            return (await run(report), salesCalls, purchaseCalls, inventoryCalls);
        });

    [Theory]
    [InlineData(ReportBasis.Accrual)]
    [InlineData(ReportBasis.Cash)]
    public async Task Sales_by_customer_names_the_period_s_documents_only(ReportBasis basis)
    {
        var (table, sales, _, _) = await Watched<ActivityReports, ReportTable>(r => r.SalesByCustomerAsync(Jan1, Dec31, basis));

        Assert.Equal(220m, table.Find("Acme"));
        Assert.Null(table.Find("Income not from sales forms"));
        Assert.Equal(220m, table.Find("Total"));
        var pl = await _db.InScope(sp => sp.GetRequiredService<FinancialReports>().ProfitAndLossAsync(Jan1, Dec31, basis));
        Assert.Equal(pl.Income.Total, table.Find("Total"));
        Assert.Empty(sales.Intersect(WholeHistorySales));
    }

    [Theory]
    [InlineData(ReportBasis.Accrual, 1000)]
    [InlineData(ReportBasis.Cash, 100)]
    public async Task Expenses_by_vendor_names_the_period_s_documents_only(ReportBasis basis, int landlord)
    {
        var (table, _, purchases, _) = await Watched<ActivityReports, ReportTable>(r => r.ExpensesByVendorAsync(Jan1, Dec31, basis));

        Assert.Equal((decimal)landlord, table.Find("Landlord"));
        var pl = await _db.InScope(sp => sp.GetRequiredService<FinancialReports>().ProfitAndLossAsync(Jan1, Dec31, basis));
        Assert.Equal(pl.CostOfGoodsSold.Total + pl.Expenses.Total + pl.OtherExpenses.Total, table.Find("Total"));
        Assert.Empty(purchases.Intersect(WholeHistoryPurchases));
    }

    [Fact]
    public async Task Report_builder_names_the_period_s_lines_only()
    {
        var options = new BuilderOptions([BuilderColumn.Date, BuilderColumn.Name, BuilderColumn.Amount], BuilderGrouping.Name, AccountClass: AccountClass.Expense);
        var (table, sales, purchases, _) = await Watched<ReportBuilder, ReportTable>(r => r.RunAsync(Jan1, Dec31, ReportBasis.Accrual, null, options));

        Assert.Equal(1000m, Row(table, "Total for Landlord")[2]);
        Assert.Equal(2, table.Rows.Count(r => Equals(r.Cells[1]?.Value, "Landlord")));
        var acme = await Watched<ReportBuilder, ReportTable>(r => r.RunAsync(Jan1, Dec31, ReportBasis.Accrual, null,
            new BuilderOptions([BuilderColumn.Date, BuilderColumn.Name, BuilderColumn.Amount], AccountClass: AccountClass.Income, NameContains: "Acme")));
        Assert.Equal(-220m, acme.Result.Rows[^1].Cells[2]?.Value);
        Assert.Empty(sales.Concat(acme.Sales).Intersect(WholeHistorySales));
        Assert.Empty(purchases.Concat(acme.Purchases).Intersect(WholeHistoryPurchases));
    }

    [Fact]
    public async Task Item_reports_read_the_period_s_documents_once()
    {
        var (byItem, salesCalls, _, inventoryCalls) = await Watched<ActivityReports, ReportTable>(r => r.SalesByItemAsync(Jan1, Dec31));
        Assert.Equal(new object?[] { "Design", 2m, 200m }, Row(byItem, "Design").Take(3));
        Assert.Equal(new object?[] { "Widget", 2m, 20m }, Row(byItem, "Widget").Take(3));
        // The gift card's own account isn't the company's gift card account, so it counts as sold here (as before).
        Assert.Equal(new object?[] { "Gift card", 1m, 50m }, Row(byItem, "Gift card").Take(3));
        Assert.Equal(270m, Row(byItem, "Total")[2]);
        Assert.Empty(salesCalls.Intersect(WholeHistorySales));

        var (profit, profitSales, _, profitInventory) = await Watched<ActivityReports, ReportTable>(r => r.ProfitByProductAsync(Jan1, Dec31));
        Assert.Equal(new object?[] { "Widget", 2m, 20m, 8m, 12m, 60m }, Row(profit, "Widget"));
        Assert.Equal(new object?[] { "Total", null, 270m, 8m, 262m }, Row(profit, "Total").Take(5));
        Assert.Empty(profitSales.Intersect(WholeHistorySales));
        Assert.Single(profitSales, nameof(ISalesStore.ListInvoicesDatedAsync));
        Assert.DoesNotContain(nameof(IInventoryStore.ListMovementsAsync), inventoryCalls.Concat(profitInventory));

        var (style, styleSales, _, _) = await Watched<ActivityReports, ReportTable>(r => r.SalesByStyleAsync(Jan1, Dec31));
        Assert.Equal(270m, Row(style, "Total")[2]);
        Assert.Empty(styleSales.Intersect(WholeHistorySales));
    }

    [Fact]
    public async Task Gift_card_balances_count_cards_sold_up_to_the_day()
    {
        var (table, sales, _, _) = await Watched<ActivityReports, ReportTable>(r => r.GiftCardBalancesAsync(Dec31, all: true));

        Assert.Equal(new object?[] { "2025", "Gift card", "Bolt", 50m, 0m, 50m }, Row(table, "2025"));
        Assert.Equal(new object?[] { "2026", "Gift card", "Bolt", 50m, 0m, 50m }, Row(table, "2026"));
        Assert.DoesNotContain(table.Rows, r => Equals(r.Cells[0]?.Value, "2027"));
        Assert.Equal(100m, Row(table, "Total")[5]);
        Assert.Empty(sales.Intersect(WholeHistorySales));
    }

    [Fact]
    public async Task Discounts_given_and_fill_rate_read_the_period()
    {
        var (discounts, discountSales, _, _) = await Watched<PricingReports, ReportTable>(r => r.DiscountsGivenAsync(Jan1, Dec31, detail: true));
        Assert.Empty(discountSales.Intersect(WholeHistorySales));
        Assert.NotNull(discounts);

        var (fill, fillSales, _, _) = await Watched<WholesaleReports, ReportTable>(r => r.FillRateAsync(Jan1, Dec31));
        Assert.Equal(new object?[] { "Bolt", 1, 3m, 3m, 3m, 100m, 1, 100m }, Row(fill, "Bolt"));
        Assert.Empty(fillSales.Intersect(WholeHistorySales));
    }

    /// <summary>The year's net income the long way: every line of the period, summed in memory.</summary>
    private Task<decimal> NetIncomeFromLines(DateOnly from, DateOnly to, ReportBasis basis) =>
        _db.InScope(async sp =>
        {
            var chart = await sp.GetRequiredService<AccountService>().GetChartAsync();
            var lines = await sp.GetRequiredService<ReportLedger>().LinesAsync(basis, from, to, CancellationToken.None);
            return -lines.Where(l => !chart.Get(l.AccountId).Type.IsBalanceSheet()).Sum(l => l.Amount);
        });

    [Theory]
    [InlineData(ReportBasis.Accrual)]
    [InlineData(ReportBasis.Cash)]
    public async Task Profit_and_loss_and_close_books_add_up_the_period_in_the_database_on_accrual(ReportBasis basis)
    {
        var (statement, table, years, calls) = await _db.InScope(async sp =>
        {
            var (store, calls) = Recording.Wrap(sp.GetRequiredService<ILedgerStore>());
            var ledger = ActivatorUtilities.CreateInstance<ReportLedger>(sp, store);
            var financial = ActivatorUtilities.CreateInstance<FinancialReports>(sp, ledger);
            var statement = await financial.ProfitAndLossAsync(Jan1, Dec31, basis);
            var table = await ActivatorUtilities.CreateInstance<StatementReports>(sp, ledger).ProfitAndLossAsync(Jan1, Dec31, basis);
            var years = basis == ReportBasis.Accrual
                ? await ActivatorUtilities.CreateInstance<OpenBook.Application.Ledger.CloseBooksService>(sp, financial, store).FiscalYearsAsync(new DateOnly(2027, 12, 31))
                : [];
            return (statement, table, years, calls);
        });

        var expected = await NetIncomeFromLines(Jan1, Dec31, basis);
        Assert.NotEqual(0m, expected);
        Assert.Equal(expected, statement.NetIncome);
        Assert.Equal(expected, table.Find("Net income"));
        Assert.Equal(220m, statement.Income.Total);
        foreach (var year in years)
            Assert.Equal(await NetIncomeFromLines(year.Start, year.End, ReportBasis.Accrual), year.NetIncome);
        if (basis == ReportBasis.Accrual)
        {
            Assert.Equal(Years, years.Select(y => y.Start.Year));
            Assert.DoesNotContain(nameof(ILedgerStore.GetLinesAsync), calls);
        }
    }
}

/// <summary>Wraps a store so that every call is passed on and its method's name noted.</summary>
public static class Recording
{
    public static (T Store, List<string> Calls) Wrap<T>(T inner) where T : class
    {
        var proxy = DispatchProxy.Create<T, RecordingProxy<T>>();
        var recording = (RecordingProxy<T>)(object)proxy;
        recording.Inner = inner;
        return (proxy, recording.Calls);
    }
}

public class RecordingProxy<T> : DispatchProxy where T : class
{
    internal T Inner { get; set; } = null!;
    internal List<string> Calls { get; } = [];

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        Calls.Add(targetMethod!.Name);
        try
        {
            return targetMethod.Invoke(Inner, args);
        }
        catch (TargetInvocationException e) when (e.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(e.InnerException).Throw();
            throw;
        }
    }
}
