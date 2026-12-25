using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Inventory;
using OpenBook.Application.Ledger;
using OpenBook.Application.Purchases;
using OpenBook.Application.Sales;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Common;
using OpenBook.Domain.CustomFields;
using OpenBook.Domain.Inventory;
using OpenBook.Domain.Ledger;
using OpenBook.Domain.Purchases;
using OpenBook.Domain.Sales;

namespace OpenBook.Integration.Tests;

/// <summary>
/// Money that came out wrong between two dates (2026-12-18 audit, B1-1, B1-2, B1-3, B1-6): an invoice moved past a
/// write-off or retainer, cost added to stock after a sale's date, a back-dated landed cost, and a decimal comma.
/// </summary>
public sealed class DatedMoneyFixesTests : IAsyncLifetime
{
    private readonly LedgerDatabase _db = new();
    private Account _checking = null!;
    private Account _supplies = null!;
    private Account _freight = null!;
    private Item _consulting = null!;
    private Item _widget = null!;
    private Customer _acme = null!;
    private Vendor _staples = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _checking = await _db.CreateAccount("Checking", AccountType.Bank, "1000");
        _supplies = await _db.CreateAccount("Supplies", AccountType.Expense, "6100");
        _freight = await _db.CreateAccount("Freight In", AccountType.Expense, "6200");
        var services = await _db.CreateAccount("Service Revenue", AccountType.Income, "4000");
        var products = await _db.CreateAccount("Product Sales", AccountType.Income, "4100");
        _consulting = await In<ItemService, Item>(s => s.CreateAsync(new ItemDetails("Consulting", ItemType.Service, services.Id, 100m)));
        _widget = await In<ItemService, Item>(s => s.CreateAsync(new ItemDetails("Widget", ItemType.Inventory, products.Id, 25m, PurchaseCost: 10m)));
        _acme = await In<CustomerService, Customer>(s => s.CreateAsync(new CustomerDetails("Acme")));
        _staples = await In<VendorService, Vendor>(s => s.CreateAsync(new VendorDetails("Staples", DefaultExpenseAccountId: _supplies.Id)));
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> In<TService, T>(Func<TService, Task<T>> work) where TService : notnull =>
        _db.InScope(sp => work(sp.GetRequiredService<TService>()));

    private async Task<decimal> Balance(DateOnly asOf, Func<TrialBalanceLine, bool> which)
    {
        var tb = await In<TrialBalanceQuery, TrialBalance>(s => s.RunAsync(asOf, ReportBasis.Accrual));
        return tb.Lines.Where(which).Sum(l => l.Debit.Amount - l.Credit.Amount);
    }

    private static DateOnly D(int month, int day) => new(2026, month, day);

    [Fact]
    public async Task An_invoice_cant_move_past_its_write_off()
    {
        var invoice = await In<InvoiceService, Invoice>(s => s.CreateAsync(new CreateInvoiceCommand(_acme.Id, D(1, 10), [new SalesLineDraft(_consulting.Id, null, 5m, 100m)])));
        await In<WriteOffService, IReadOnlyList<BadDebtWriteOff>>(s => s.WriteOffAsync(new WriteOffCommand(D(1, 20), [new WriteOffLine(invoice.Id)])));

        var refused = await Assert.ThrowsAsync<DomainException>(() => In<InvoiceService, Invoice>(s =>
            s.ChangeAsync(invoice.Id, new ChangeInvoiceCommand(D(2, 1), [new SalesLineDraft(_consulting.Id, null, 5m, 100m)], "Redate"))));
        Assert.Equal("invoice.after_settlement", refused.Code);

        // Up to the write-off's own date is fine, and aging still matches the books.
        await In<InvoiceService, Invoice>(s => s.ChangeAsync(invoice.Id, new ChangeInvoiceCommand(D(1, 20), [new SalesLineDraft(_consulting.Id, null, 5m, 100m)], "Redate")));
        var aging = (await In<ReceivablesService, AgingReport>(s => s.AgingAsync(D(1, 25)))).Totals.Total;
        Assert.Equal(await Balance(D(1, 25), l => l.Type == AccountType.AccountsReceivable), aging);
    }

    [Fact]
    public async Task An_invoice_cant_move_past_a_retainer_applied_to_it()
    {
        var invoice = await In<InvoiceService, Invoice>(s => s.CreateAsync(new CreateInvoiceCommand(_acme.Id, D(1, 10), [new SalesLineDraft(_consulting.Id, null, 5m, 100m)])));
        var retainer = await In<RetainerService, Retainer>(s => s.ReceiveAsync(new ReceiveRetainerCommand(_acme.Id, D(1, 1), _checking.Id, 200m)));
        await In<RetainerService, RetainerApplication>(s => s.ApplyAsync(retainer.Id, new ApplyRetainerCommand(invoice.Id, D(1, 20), 200m)));

        var refused = await Assert.ThrowsAsync<DomainException>(() => In<InvoiceService, Invoice>(s =>
            s.ChangeAsync(invoice.Id, new ChangeInvoiceCommand(D(2, 1), [new SalesLineDraft(_consulting.Id, null, 5m, 100m)], "Redate"))));
        Assert.Equal("invoice.after_settlement", refused.Code);

        // An earlier date is fine.
        await In<InvoiceService, Invoice>(s => s.ChangeAsync(invoice.Id, new ChangeInvoiceCommand(D(1, 5), [new SalesLineDraft(_consulting.Id, null, 5m, 100m)], "Redate")));
    }

    private async Task<(Bill Bill, Item Widget)> ReceiveTenAtTen(DateOnly date)
    {
        var bill = await In<BillService, Bill>(s => s.CreateAsync(new CreateBillCommand(_staples.Id, date,
            [new BillLineDraft(_supplies.Id, 100m, ItemId: _widget.Id, Quantity: 10m)])));
        var widget = await _db.InDb(db => db.Items.AsNoTracking().SingleAsync(i => i.Id == _widget.Id));
        return (bill, widget);
    }

    [Fact]
    public async Task A_fifo_sale_isnt_costed_with_cost_added_after_its_date()
    {
        var (bill, widget) = await ReceiveTenAtTen(D(3, 1));
        await In<LandedCostService, LandedCost>(s => s.CreateAsync(new CreateLandedCostCommand(D(3, 20), 40m, [bill.Id], FromAccountId: _freight.Id)));
        await In<InvoiceService, Invoice>(s => s.CreateAsync(new CreateInvoiceCommand(_acme.Id, D(3, 5), [new SalesLineDraft(_widget.Id, null, 5m, 25m)])));

        // On Mar 10 the sale of 5 can only have cost 5 × 10.00: the freight came on Mar 20.
        Assert.Equal(50m, await Balance(D(3, 10), l => l.AccountId == widget.CostAccountId));
        Assert.Equal(50m, await Balance(D(3, 10), l => l.AccountId == widget.InventoryAssetAccountId));
        // The 5 left carry the whole 40.00, and selling them uses it up.
        await In<InvoiceService, Invoice>(s => s.CreateAsync(new CreateInvoiceCommand(_acme.Id, D(3, 25), [new SalesLineDraft(_widget.Id, null, 5m, 25m)])));
        Assert.Equal(140m, await Balance(D(3, 31), l => l.AccountId == widget.CostAccountId));
        Assert.Equal(0m, await Balance(D(3, 31), l => l.AccountId == widget.InventoryAssetAccountId));
    }

    [Fact]
    public async Task A_sale_dated_before_freight_that_later_sales_carried_out_costs_what_the_stock_cost_then()
    {
        var (bill, widget) = await ReceiveTenAtTen(D(3, 1));
        await In<LandedCostService, LandedCost>(s => s.CreateAsync(new CreateLandedCostCommand(D(3, 10), 40m, [bill.Id], FromAccountId: _freight.Id)));
        await In<InvoiceService, Invoice>(s => s.CreateAsync(new CreateInvoiceCommand(_acme.Id, D(3, 20), [new SalesLineDraft(_widget.Id, null, 8m, 25m)])));

        // Eight took 32.00 of the freight with them. One more, sold before the freight came, cost 10.00 like the rest of the delivery then.
        await In<InvoiceService, Invoice>(s => s.CreateAsync(new CreateInvoiceCommand(_acme.Id, D(3, 5), [new SalesLineDraft(_widget.Id, null, 1m, 25m)])));

        Assert.Equal(10m, await Balance(D(3, 9), l => l.AccountId == widget.CostAccountId));
        Assert.Equal(18m, await Balance(D(3, 31), l => l.AccountId == widget.InventoryAssetAccountId));
    }

    [Fact]
    public async Task A_back_dated_landed_cost_goes_on_the_stock_held_on_its_date()
    {
        var (bill, widget) = await ReceiveTenAtTen(D(3, 1));
        await In<InvoiceService, Invoice>(s => s.CreateAsync(new CreateInvoiceCommand(_acme.Id, D(3, 5), [new SalesLineDraft(_widget.Id, null, 5m, 25m)])));
        await In<LandedCostService, LandedCost>(s => s.CreateAsync(new CreateLandedCostCommand(D(3, 2), 40m, [bill.Id], FromAccountId: _freight.Id)));

        // Nothing was sold by Mar 3, so no cost of goods sold yet; all 10 were on hand when the freight landed.
        Assert.Equal(0m, await Balance(D(3, 3), l => l.AccountId == widget.CostAccountId));
        Assert.Equal(140m, await Balance(D(3, 3), l => l.AccountId == widget.InventoryAssetAccountId));
        // The 5 left carry the rest out when they sell.
        await In<InvoiceService, Invoice>(s => s.CreateAsync(new CreateInvoiceCommand(_acme.Id, D(3, 25), [new SalesLineDraft(_widget.Id, null, 5m, 25m)])));
        Assert.Equal(140m, await Balance(D(3, 31), l => l.AccountId == widget.CostAccountId));
        Assert.Equal(0m, await Balance(D(3, 31), l => l.AccountId == widget.InventoryAssetAccountId));
    }

    [Fact]
    public async Task A_landed_cost_on_stock_all_sold_since_goes_to_cost_of_goods_sold()
    {
        var (bill, widget) = await ReceiveTenAtTen(D(3, 1));
        await In<InvoiceService, Invoice>(s => s.CreateAsync(new CreateInvoiceCommand(_acme.Id, D(3, 5), [new SalesLineDraft(_widget.Id, null, 10m, 25m)])));
        await In<LandedCostService, LandedCost>(s => s.CreateAsync(new CreateLandedCostCommand(D(3, 2), 40m, [bill.Id], FromAccountId: _freight.Id)));

        // Nothing is left to carry it, so it can't sit in stock.
        Assert.Equal(0m, await Balance(D(3, 31), l => l.AccountId == widget.InventoryAssetAccountId));
        Assert.Equal(140m, await Balance(D(3, 31), l => l.AccountId == widget.CostAccountId));
    }

    [Theory]
    [InlineData("de-DE", "12,50", "12.50")]
    [InlineData("de-DE", "1.250,50", "1250.50")]
    [InlineData("de-DE", "12.50", "12.50")]
    [InlineData("fr-FR", "1 250,5", "1250.50")]
    [InlineData("en-US", "1,250.50", "1250.50")]
    [InlineData("en-US", "12.50", "12.50")]
    public void A_money_field_reads_a_decimal_comma_in_the_persons_region(string region, string typed, string stored)
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo(region);
            var field = CustomField.Create(CustomFieldTarget.Item, new CustomFieldDetails("Deposit", CustomFieldType.Money), DateTimeOffset.UtcNow);
            Assert.Equal(stored, field.Normalize(typed));
            // What a form shows comes back the same.
            Assert.Equal(stored, field.Normalize(field.Display(stored)));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }
}
