using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Inventory;
using OpenBook.Application.Ledger;
using OpenBook.Application.Purchases;
using OpenBook.Application.Sales;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Common;
using OpenBook.Domain.Inventory;
using OpenBook.Domain.Ledger;
using OpenBook.Domain.Purchases;
using OpenBook.Domain.Sales;

namespace OpenBook.Integration.Tests;

/// <summary>
/// A FIFO item sold short, filled by stock dated before the sale but entered after it (2026-12-18 audit, B1-7): the
/// cost correction posts on the sale's date in an entry of its own, so the inventory account and the stock's value agree
/// on every date, and nothing reaches cost of goods sold before the sale.
/// </summary>
public sealed class ShortSaleFillTests : IAsyncLifetime
{
    private readonly LedgerDatabase _db = new();
    private Account _supplies = null!;
    private Item _part = null!;
    private Customer _acme = null!;
    private Vendor _staples = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _supplies = await _db.CreateAccount("Supplies", AccountType.Expense, "6100");
        var products = await _db.CreateAccount("Product Sales", AccountType.Income, "4100");
        _part = await In<ItemService, Item>(s => s.CreateAsync(new ItemDetails("Part", ItemType.Inventory, products.Id, 13m,
            PurchaseCost: 3.33m, SellShort: ShortStock.Allow)));
        _part = await _db.InDb(db => db.Items.AsNoTracking().SingleAsync(i => i.Id == _part.Id));
        _acme = await In<CustomerService, Customer>(s => s.CreateAsync(new CustomerDetails("Acme")));
        _staples = await In<VendorService, Vendor>(s => s.CreateAsync(new VendorDetails("Staples", DefaultExpenseAccountId: _supplies.Id)));
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> In<TService, T>(Func<TService, Task<T>> work) where TService : notnull =>
        _db.InScope(sp => work(sp.GetRequiredService<TService>()));

    private async Task<decimal> Balance(DateOnly asOf, Guid accountId)
    {
        var tb = await In<TrialBalanceQuery, TrialBalance>(s => s.RunAsync(asOf, ReportBasis.Accrual));
        return tb.Lines.Where(l => l.AccountId == accountId).Sum(l => l.Debit.Amount - l.Credit.Amount);
    }

    private static DateOnly D(int month, int day) => new(2026, month, day);

    private Task<Invoice> Sell(DateOnly date, decimal quantity) =>
        In<InvoiceService, Invoice>(s => s.CreateAsync(new CreateInvoiceCommand(_acme.Id, date, [new SalesLineDraft(_part.Id, null, quantity, 13m)])));

    private Task<Bill> Buy(DateOnly date, decimal quantity, decimal amount) =>
        In<BillService, Bill>(s => s.CreateAsync(new CreateBillCommand(_staples.Id, date, [new BillLineDraft(_supplies.Id, amount, ItemId: _part.Id, Quantity: quantity)])));

    /// <summary>Stock value against the inventory account on each date; cost of goods sold must be zero before <paramref name="soldOn"/>.</summary>
    private async Task AgreesOnEveryDate(DateOnly soldOn, params DateOnly[] dates)
    {
        var wrong = new List<string>();
        foreach (var asOf in dates.Append(new DateOnly(2030, 1, 1)))
        {
            var level = (await In<InventoryService, IReadOnlyList<StockLevel>>(s => s.StockAsync(asOf))).SingleOrDefault(l => l.Item.Id == _part.Id);
            var account = await Balance(asOf, _part.InventoryAssetAccountId!.Value);
            var cost = await Balance(asOf, _part.CostAccountId!.Value);
            if ((level?.Value ?? 0m) != account)
                wrong.Add($"on {asOf}: {level?.Quantity} on hand valued {level?.Value}, inventory account {account}");
            if (asOf < soldOn && cost != 0m)
                wrong.Add($"on {asOf}: cost of goods sold {cost} before the sale");
        }

        var report = await In<BooksCheckService, BooksCheckReport>(s => s.RunAsync());
        wrong.AddRange(report.Results.Where(r => r.Outcome == CheckOutcome.Problem)
            .SelectMany(r => r.Findings.Select(f => $"{r.Title}: {f.Text}").DefaultIfEmpty($"{r.Title}: {r.Summary}")));
        Assert.True(wrong.Count == 0, string.Join("; ", wrong));
    }

    private Task<IReadOnlyList<JournalEntry>> Corrections() =>
        _db.InDb<IReadOnlyList<JournalEntry>>(async db => await db.JournalEntries.AsNoTracking()
            .Where(e => e.Source == InventoryService.ShortfallSource && e.Kind == JournalEntryKind.Standard)
            .OrderBy(e => e.Number).ToListAsync());

    [Fact]
    public async Task A_bill_dated_before_the_sale_it_fills_corrects_the_cost_on_the_sale_date()
    {
        await Sell(D(3, 10), 5m);
        var bill = await Buy(D(3, 1), 5m, 20m);

        var correction = Assert.Single(await Corrections());
        Assert.Equal(D(3, 10), correction.Date);
        Assert.Equal(bill.Id, correction.SourceId);
        Assert.Equal(JournalEntryStatus.Posted, correction.Status);
        await AgreesOnEveryDate(D(3, 10), D(3, 1), D(3, 5), D(3, 10), D(3, 15));
        Assert.Equal(20m, await Balance(D(3, 10), _part.CostAccountId!.Value));
    }

    [Fact]
    public async Task A_bill_dated_after_the_sale_keeps_the_correction_in_its_own_entry()
    {
        await Sell(D(3, 10), 5m);
        await Buy(D(3, 20), 5m, 20m);

        Assert.Empty(await Corrections());
        await AgreesOnEveryDate(D(3, 10), D(3, 5), D(3, 15), D(3, 20));
    }

    [Fact]
    public async Task One_bill_filling_two_later_sales_posts_a_correction_on_each_date()
    {
        await Sell(D(3, 10), 3m);
        await Sell(D(3, 20), 2m);
        await Buy(D(3, 1), 5m, 25m);

        var corrections = await Corrections();
        Assert.Equal([D(3, 10), D(3, 20)], corrections.Select(e => e.Date).Order().ToList());
        await AgreesOnEveryDate(D(3, 10), D(3, 5), D(3, 15), D(3, 25));
    }

    [Fact]
    public async Task Voiding_the_bill_voids_its_correction()
    {
        await Sell(D(3, 10), 5m);
        var bill = await Buy(D(3, 1), 5m, 20m);
        await In<BillService, Bill>(s => s.VoidAsync(bill.Id, "Wrong vendor"));

        var correction = Assert.Single(await Corrections());
        Assert.Equal(JournalEntryStatus.Voided, correction.Status);
        await AgreesOnEveryDate(D(3, 10), D(3, 5), D(3, 15));
    }

    [Fact]
    public async Task Changing_the_bill_replaces_its_correction()
    {
        await Sell(D(3, 10), 5m);
        var bill = await Buy(D(3, 1), 5m, 20m);
        await In<BillService, Bill>(s => s.ChangeAsync(bill.Id, new ChangeBillCommand(D(3, 2), [new BillLineDraft(_supplies.Id, 22.5m, ItemId: _part.Id, Quantity: 5m)], "Price")));

        var corrections = await Corrections();
        Assert.Equal(2, corrections.Count);
        Assert.Single(corrections, e => e.Status == JournalEntryStatus.Posted);
        await AgreesOnEveryDate(D(3, 10), D(3, 1), D(3, 5), D(3, 15));
        Assert.Equal(22.5m, await Balance(D(3, 10), _part.CostAccountId!.Value));
    }

    [Fact]
    public async Task Stock_found_before_the_sale_corrects_the_cost_on_the_sale_date()
    {
        await Sell(D(3, 10), 5m);
        var found = await In<InventoryAdjustmentService, InventoryAdjustment>(s => s.CreateAsync(new CreateInventoryAdjustmentCommand(D(3, 1),
            [new InventoryAdjustmentLineDraft(_part.Id, 5m, UnitCost: 4m)])));

        Assert.Equal(D(3, 10), Assert.Single(await Corrections()).Date);
        await AgreesOnEveryDate(D(3, 10), D(3, 1), D(3, 5), D(3, 15));

        await In<InventoryAdjustmentService, InventoryAdjustment>(s => s.VoidAsync(found.Id, "Miscounted"));
        Assert.Equal(JournalEntryStatus.Voided, Assert.Single(await Corrections()).Status);
        await AgreesOnEveryDate(D(3, 10), D(3, 5), D(3, 15));
    }

    [Fact]
    public async Task The_books_check_finds_a_correction_left_standing()
    {
        await Sell(D(3, 10), 5m);
        var bill = await Buy(D(3, 1), 5m, 20m);
        Assert.Single(await Corrections());

        // The bill's stock undone by hand, its correction left behind.
        await _db.InDb(async db =>
        {
            var cover = await db.Set<InventoryMovement>().SingleAsync(m => m.SourceId == bill.Id && m.LayerId != m.Id && m.Quantity > 0m);
            db.Add(cover.Reverse(cover.Date, DateTimeOffset.UtcNow));
            await db.SaveChangesAsync();
            return true;
        });

        var report = await In<BooksCheckService, BooksCheckReport>(s => s.RunAsync());
        var documents = report.Results.Single(r => r.Key == "documents-entries");
        Assert.Equal(CheckOutcome.Problem, documents.Outcome);
        Assert.Contains(documents.Findings, f => f.EntityId == bill.Id && f.Text.StartsWith("Cost correction", StringComparison.Ordinal));
    }
}
