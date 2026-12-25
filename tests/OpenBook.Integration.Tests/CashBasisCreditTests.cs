using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application;
using OpenBook.Application.Purchases;
using OpenBook.Application.Reporting;
using OpenBook.Application.Sales;
using OpenBook.Application.SalesTax;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Ledger;
using OpenBook.Domain.Purchases;
using OpenBook.Domain.Sales;
using OpenBook.Domain.SalesTax;

namespace OpenBook.Integration.Tests;

/// <summary>
/// Cash basis and credit that comes after a payment: a payment counts for what the document was on its date, so a date's
/// figures stay as they were and still balance, and what the credit changes is dated the day it's applied.
/// </summary>
public sealed class CashBasisCreditTests : IAsyncLifetime
{
    private static readonly DateOnly Jan31 = new(2026, 1, 31), Dec31 = new(2026, 12, 31);

    private readonly LedgerDatabase _db = new();
    private Account _checking = null!, _income = null!, _paper = null!, _postage = null!;
    private Item _repair = null!;
    private Customer _acme = null!;
    private Vendor _supplier = null!;
    private TaxAgency _state = null!;
    private Guid _taxed;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _checking = await _db.CreateAccount("Checking", AccountType.Bank, "1000");
        _income = await _db.CreateAccount("Service Revenue", AccountType.Income, "4000");
        _paper = await _db.CreateAccount("Paper", AccountType.Expense, "6100");
        _postage = await _db.CreateAccount("Postage", AccountType.Expense, "6200");
        _repair = await In<ItemService, Item>(s => s.CreateAsync(new ItemDetails("Repair", ItemType.Service, _income.Id, 100m)));
        _acme = await In<CustomerService, Customer>(s => s.CreateAsync(new CustomerDetails("Acme")));
        _supplier = await In<VendorService, Vendor>(s => s.CreateAsync(new VendorDetails("Supplier")));
        _state = await In<SalesTaxService, TaxAgency>(s => s.CreateAgencyAsync(new TaxAgencyDetails("State")));
        var rate = await In<SalesTaxService, TaxRate>(s => s.CreateRateAsync(new TaxRateDetails("State tax", _state.Id, 7m), createCode: false));
        _taxed = (await In<SalesTaxService, TaxCode>(s => s.CreateCodeAsync(new TaxCodeDetails("Taxed", [rate.Id], null)))).Id;
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> In<TService, T>(Func<TService, Task<T>> work) where TService : notnull =>
        _db.InScope(sp => work(sp.GetRequiredService<TService>()));

    private static DateOnly D(int month, int day) => new(2026, month, day);

    /// <summary>100.00 of work, taxed at 7% (107.00 in all), on Jan 5.</summary>
    private Task<Invoice> Invoice() => In<InvoiceService, Invoice>(s => s.CreateAsync(new CreateInvoiceCommand(_acme.Id, D(1, 5), [new SalesLineDraft(_repair.Id, null, 1m, 100m)], TaxCodeId: _taxed)));

    private Task<CustomerPayment> Pay(Invoice invoice, DateOnly date, decimal amount) =>
        In<PaymentService, CustomerPayment>(s => s.ReceiveAsync(new ReceivePaymentCommand(_acme.Id, date, _checking.Id, [new ApplyToInvoice(invoice.Id, amount)])));

    private async Task Credit(Invoice invoice, DateOnly date, decimal amount, Guid? taxCode)
    {
        var memo = await In<CreditService, CreditMemo>(s => s.CreateCreditMemoAsync(new CreateCreditMemoCommand(_acme.Id, date, [new SalesLineDraft(_repair.Id, null, 1m, amount)], TaxCodeId: taxCode ?? Guid.Empty)));
        await _db.InScope(sp => sp.GetRequiredService<CreditService>().ApplyAsync(_acme.Id, date, [new ApplyCredit(CreditKind.CreditMemo, memo.Id, invoice.Id, memo.Total)]));
    }

    /// <summary>Income and tax collected so far, after checking that the balance sheet balances and the tax report agrees with the account.</summary>
    private async Task<(decimal Income, decimal Tax)> CollectedBy(DateOnly date)
    {
        var sheet = await In<FinancialReports, BalanceSheet>(s => s.BalanceSheetAsync(date, ReportBasis.Cash));
        Assert.True(sheet.IsBalanced, $"{date}: assets {sheet.TotalAssets}, liabilities and equity {sheet.TotalLiabilitiesAndEquity}");
        var tax = (await In<SalesTaxReports, TaxLiabilityReport>(s => s.LiabilityAsync(D(1, 1), date, ReportBasis.Cash))).Agencies.Single();
        Assert.Equal(tax.OwedAtEnd, tax.Tax);
        return ((await In<FinancialReports, ProfitAndLoss>(s => s.ProfitAndLossAsync(D(1, 1), date, ReportBasis.Cash))).NetIncome, tax.Tax);
    }

    [Theory]
    [InlineData(100)] // The whole invoice credited: nothing is left of it.
    [InlineData(90)]
    public async Task A_payment_that_came_back_before_the_invoice_was_credited_still_counts_until_it_did(decimal credited)
    {
        var invoice = await Invoice();
        var payment = await Pay(invoice, D(1, 10), 107m);
        await In<PaymentService, CustomerPayment>(s => s.ReturnAsync(payment.Id, D(2, 10), 0m, null, "NSF"));
        await Credit(invoice, D(3, 10), credited, _taxed);

        Assert.Equal((100m, 7m), await CollectedBy(Jan31));
        Assert.Equal((0m, 0m), await CollectedBy(D(2, 10)));
        Assert.Equal((0m, 0m), await CollectedBy(Dec31));

        // And what's paid after it is for what the credit left.
        if (credited < 100m)
        {
            await Pay(invoice, D(4, 1), 10.70m);
            Assert.Equal((10m, 0.70m), await CollectedBy(Dec31));
        }
    }

    [Fact]
    public async Task Credit_applied_to_a_partly_paid_invoice_counts_from_the_day_its_applied()
    {
        var invoice = await Invoice();
        await Pay(invoice, D(1, 10), 53.50m);
        Assert.Equal((50m, 3.50m), await CollectedBy(Jan31));

        // 50.00 off the work alone: 50.00 of work and the 7.00 of tax are left, and 53.50 of those 57.00 is paid.
        await Credit(invoice, D(3, 10), 50m, null);
        Assert.Equal((50m, 3.50m), await CollectedBy(Jan31));
        Assert.Equal((50m, 3.50m), await CollectedBy(D(3, 9)));
        Assert.Equal((46.93m, 6.57m), await CollectedBy(D(3, 10)));
        var march = await In<SalesTaxReports, TaxLiabilityReport>(s => s.LiabilityAsync(D(3, 1), D(3, 31), ReportBasis.Cash));
        Assert.Equal(3.07m, march.Agencies.Single().Tax);

        // The move is the credit memo's, on its journal entry, though the memo itself settles nothing.
        var moved = (await In<ReportLedger, IReadOnlyList<LedgerLine>>(s => s.LinesAsync(ReportBasis.Cash, D(3, 1), D(3, 31)))).Where(l => l.Source == CreditMemo.Source).ToList();
        Assert.Equal([-3.07m, 3.07m], moved.Select(l => l.Amount).Order());
        Assert.All(moved, l => Assert.True(l.EntryNumber > 0 && l.Date == D(3, 10)));

        // Paid off, it ends on the document's own figures less the credit's.
        await Pay(invoice, D(5, 1), 3.50m);
        Assert.Equal((50m, 7m), await CollectedBy(Dec31));
    }

    [Fact]
    public async Task Vendor_credit_applied_to_a_partly_paid_bill_counts_from_the_day_its_applied()
    {
        var bill = await In<BillService, Bill>(s => s.CreateAsync(new CreateBillCommand(_supplier.Id, D(1, 5), [new BillLineDraft(_paper.Id, 100m), new BillLineDraft(_postage.Id, 100m)])));
        Task PayBill(DateOnly date, decimal amount) => In<BillPaymentService, IReadOnlyList<BillPayment>>(s => s.PayAsync(new PayBillsCommand(date, _checking.Id, [new ApplyToBill(bill.Id, amount)])));
        async Task<(decimal Paper, decimal Postage)> SpentBy(DateOnly? from, DateOnly to)
        {
            var lines = await In<ReportLedger, IReadOnlyList<LedgerLine>>(s => s.LinesAsync(ReportBasis.Cash, from, to));
            Assert.Equal(0m, lines.Sum(l => l.Amount));
            return (lines.Where(l => l.AccountId == _paper.Id).Sum(l => l.Amount), lines.Where(l => l.AccountId == _postage.Id).Sum(l => l.Amount));
        }

        await PayBill(D(1, 10), 100m);
        // Dated before it's used: applied in March, the credit's own entry is outside March's range.
        var credit = await In<VendorCreditService, VendorCredit>(s => s.CreateAsync(new CreateVendorCreditCommand(_supplier.Id, D(2, 10), [new BillLineDraft(_paper.Id, 60m)])));
        await _db.InScope(sp => sp.GetRequiredService<VendorCreditService>().ApplyAsync(_supplier.Id, D(3, 10), [new ApplyVendorCredit(credit.Id, bill.Id, 60m)]));

        Assert.Equal((50m, 50m), await SpentBy(null, D(3, 9)));
        Assert.Equal((-21.43m, 21.43m), await SpentBy(D(3, 1), D(3, 31)));
        await PayBill(D(4, 1), 40m);
        Assert.Equal((40m, 100m), await SpentBy(null, Dec31));
    }

    [Fact]
    public async Task Stock_sent_back_for_less_than_it_cost_leaves_the_rest_at_its_cost_on_either_basis()
    {
        var widget = await In<ItemService, Item>(s => s.CreateAsync(new ItemDetails("Widget", ItemType.Inventory, _income.Id, 25m, PurchaseCost: 10m)));
        var bill = await In<BillService, Bill>(s => s.CreateAsync(new CreateBillCommand(_supplier.Id, D(3, 1), [new BillLineDraft(_paper.Id, 100m, ItemId: widget.Id, Quantity: 10m)])));
        await In<BillPaymentService, IReadOnlyList<BillPayment>>(s => s.PayAsync(new PayBillsCommand(D(3, 2), _checking.Id, [new ApplyToBill(bill.Id, 100m)])));
        var credit = await In<VendorCreditService, VendorCredit>(s => s.CreateAsync(new CreateVendorCreditCommand(_supplier.Id, D(3, 5), [new BillLineDraft(_paper.Id, 15m, ItemId: widget.Id, Quantity: 2m)])));
        await In<VendorCreditService, VendorRefund>(s => s.RecordRefundAsync(new RecordVendorRefundCommand(credit.Id, D(3, 6), _checking.Id, 15m)));

        // Eight are left at 10.00, and the 5.00 the vendor kept is a cost.
        foreach (var basis in new[] { ReportBasis.Accrual, ReportBasis.Cash })
        {
            var sheet = await In<FinancialReports, BalanceSheet>(s => s.BalanceSheetAsync(D(3, 31), basis));
            Assert.Equal((-5m, true), (sheet.TotalAssets, sheet.IsBalanced));
            Assert.Equal(-5m, (await In<FinancialReports, ProfitAndLoss>(s => s.ProfitAndLossAsync(D(3, 1), D(3, 31), basis))).NetIncome);
        }
    }
}
