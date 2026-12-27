using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Inventory;
using OpenBook.Application.Lists;
using OpenBook.Application.Sales;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Common;
using OpenBook.Domain.Inventory;
using OpenBook.Domain.Sales;
using OpenBook.Infrastructure.Persistence;
using OpenBook.Web.Components.Search;

namespace OpenBook.Integration.Tests;

/// <summary>Finding items by a scanned code, and their other barcodes, through the database (L25 I1).</summary>
public sealed class ItemBarcodeTests : IAsyncLifetime
{
    private const string Upc = "036000291452";
    private const string Ean = "0036000291452";

    private readonly LedgerDatabase _db = new();
    private Guid _sales;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _sales = (await _db.CreateAccount("Sales", AccountType.Income, "4000")).Id;
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> In<TService, T>(Func<TService, Task<T>> work) where TService : notnull =>
        _db.InScope(sp => work(sp.GetRequiredService<TService>()));

    private Task<Item> Create(string name, string? barcode = null, IReadOnlyList<ItemUnit>? units = null, IReadOnlyList<ItemBarcode>? others = null, ItemType type = ItemType.NonInventory) =>
        In<ItemService, Item>(s => s.CreateAsync(new ItemDetails(name, type, _sales, 5m, Barcode: barcode, Units: units, OtherBarcodes: others)));

    private Task<IReadOnlyList<CodeMatch>> Find(string code) => In<ItemService, IReadOnlyList<CodeMatch>>(s => s.FindCodeAsync(code));

    private static async Task<string> Code(Func<Task> action) => (await Assert.ThrowsAsync<DomainException>(action)).Code;

    [Fact]
    public async Task A_scan_finds_the_item_and_the_unit_the_code_is_on()
    {
        var mug = await Create("Mug", Upc, [new("case", 12m, null, "Case-1")], [new("old-1"), new("CASE-2", "case")]);
        await Create("Bowl", "BOWL-1");

        foreach (var (code, unit, factor) in new[] { (Upc, null, 1m), (Ean, null, 1m), ("0" + Ean, null, 1m), ("OLD-1", (string?)null, 1m), ("case-1", "case", 12m), (" case-2 ", "case", 12m) })
        {
            var match = Assert.Single(await Find(code));
            Assert.Equal((mug.Id, unit, factor), (match.Item.Id, match.Unit, match.Factor));
        }

        Assert.Empty(await Find("nothing"));
        Assert.Empty(await Find(""));
        Assert.Empty(await Find(new string('9', 60)));
        Assert.Equal(mug.Id, (await In<ItemService, Item?>(s => s.FindByBarcodeAsync(Ean)))!.Id);
    }

    [Fact]
    public async Task A_code_another_item_has_is_refused_however_its_written()
    {
        await Create("Mug", Upc, others: [new("X-1")]);
        Assert.Equal("item.barcode_taken", await Code(() => Create("Cup", Ean)));
        Assert.Equal("item.barcode_taken", await Code(() => Create("Cup", others: [new(Ean)])));
        Assert.Equal("item.barcode_taken", await Code(() => Create("Cup", "x-1")));
        Assert.Equal("item.barcode_taken", await Code(() => Create("Cup", units: [new("case", 12m, null, "x-1")])));

        var cup = await Create("Cup");
        Assert.Equal("item.barcode_taken", await Code(() => In<ItemService, Item>(s => s.AddCodeAsync(cup.Id, Ean))));
    }

    [Fact]
    public async Task Items_that_already_shared_a_code_are_both_offered_and_can_still_be_changed()
    {
        // From before L25: the same retail code written two ways on two items, which only the database can hold now.
        var mug = await Create("Mug", Upc);
        var cup = await Create("Cup");
        await _db.InScope(async sp =>
            await sp.GetRequiredService<OpenBookDbContext>().Items.Where(i => i.Id == cup.Id).ExecuteUpdateAsync(u => u.SetProperty(i => i.Barcode, Ean)));

        Assert.Equal(mug.Id, Assert.Single(await Find(Upc)).Item.Id);   // the very same code wins
        Assert.Equal(cup.Id, Assert.Single(await Find(Ean)).Item.Id);
        Assert.Equal(["Cup", "Mug"], (await Find("0" + Ean)).Select(m => m.Item.Name));

        var changed = await In<ItemService, Item>(async s => await s.UpdateAsync(cup.Id, (await s.GetAsync(cup.Id))!.Details() with { Name = "Teacup" }));
        Assert.Equal(("Teacup", Ean), (changed.Name, changed.Barcode));
    }

    [Fact]
    public async Task A_scanned_code_goes_where_theres_room_and_the_change_is_recorded()
    {
        var mug = await Create("Mug", units: [new("case", 12m)]);
        foreach (var (code, unit) in new[] { ("A-1", null), ("A-2", (string?)null), ("C-1", "case"), ("C-2", "case") })
            await In<ItemService, Item>(s => s.AddCodeAsync(mug.Id, code, unit));

        var after = (await In<ItemService, Item?>(s => s.GetAsync(mug.Id)))!;
        Assert.Equal(("A-1", "C-1"), (after.Barcode, after.Units.Single().Barcode));
        Assert.Equal([new ItemBarcode("A-2"), new ItemBarcode("C-2", "case")], after.OtherBarcodes);
        Assert.Equal("item.barcode_taken", await Code(() => In<ItemService, Item>(s => s.AddCodeAsync(mug.Id, "a-2"))));
        Assert.Contains("C-2", await _db.InScope(async sp =>
            (await sp.GetRequiredService<OpenBookDbContext>().AuditRecords.AsNoTracking().Where(a => a.EntityId == mug.Id).ToListAsync()).MaxBy(a => a.Id)!.After!));

        // Swapping a code's unit, dropping one and adding one in the same save.
        await In<ItemService, Item>(s => s.SetOtherBarcodesAsync(mug.Id, [new("A-2", "case"), new("A-3")]));
        after = (await In<ItemService, Item?>(s => s.GetAsync(mug.Id)))!;
        Assert.Equal([new ItemBarcode("A-2", "case"), new ItemBarcode("A-3")], after.OtherBarcodes);
    }

    [Fact]
    public async Task Merging_moves_the_codes_to_the_item_kept()
    {
        var kept = await Create("Glaze", "G-1");
        var dup = await Create("Glaze old", "G-2", others: [new("G-3")]);
        await In<MergeService, MergeResult>(s => s.MergeItemsAsync(dup.Id, kept.Id));

        foreach (var code in new[] { "G-1", "G-2", "G-3" })
            Assert.Equal(kept.Id, Assert.Single(await Find(code)).Item.Id);
        Assert.Empty((await In<ItemService, Item?>(s => s.GetAsync(dup.Id)))!.Codes);
    }

    [Fact]
    public async Task The_spreadsheet_carries_other_barcodes_there_and_back()
    {
        var mug = await Create("Mug", "M-1", [new("case", 12m)], [new("M-2"), new("C-1", "case")]);
        await Create("Bowl", "B-1");
        var options = new ItemFileOptions(new DateOnly(2026, 3, 20));
        var csv = await In<ItemFileService, string>(s => s.ExportAsync());
        Assert.Contains("C-1 = case; M-2", csv);
        Assert.Equal((0, 0), await Counts(csv));

        var changed = csv.Replace("C-1 = case; M-2", "C-1 = case; M-4", StringComparison.Ordinal);
        Assert.Equal((1, 0), await Counts(changed));
        await In<ItemFileService, ItemFilePlan>(s => s.ImportAsync(changed, options));
        Assert.Equal([new ItemBarcode("C-1", "case"), new ItemBarcode("M-4")], (await In<ItemService, Item?>(s => s.GetAsync(mug.Id)))!.OtherBarcodes);

        // Another item's code, and a unit the item doesn't have: said in the preview, not halfway through.
        Assert.Equal(1, (await Counts(changed.Replace("M-4", "B-1", StringComparison.Ordinal))).Errors);
        Assert.Equal(1, (await Counts(changed.Replace("= case", "= crate", StringComparison.Ordinal))).Errors);

        async Task<(int Changed, int Errors)> Counts(string file)
        {
            var plan = await In<ItemFileService, ItemFilePlan>(s => s.PreviewAsync(file, options));
            return (plan.ChangedCount, plan.ErrorCount);
        }
    }

    [Fact]
    public async Task What_is_on_order_for_one_item_agrees_with_the_reorder_list()
    {
        var mug = await Create("Mug", type: ItemType.Inventory);
        var bowl = await Create("Bowl", type: ItemType.Inventory);
        var clay = await In<OpenBook.Application.Purchases.VendorService, OpenBook.Domain.Purchases.Vendor>(s => s.CreateAsync(new("Clay Co")));
        await In<ReorderService, IReadOnlyList<OpenBook.Domain.Purchases.PurchaseOrder>>(s => s.CreateOrdersAsync(
            [new(mug.Id, clay.Id, 7m, 2m), new(bowl.Id, clay.Id, 3m, 2m)], new DateOnly(2026, 3, 1)));
        Assert.Equal((7m, 3m), (await In<ReorderService, decimal>(s => s.OnOrderAsync(mug.Id)), await In<ReorderService, decimal>(s => s.OnOrderAsync(bowl.Id))));
        Assert.Equal(7m, (await In<ReorderService, IReadOnlyList<StockOutlook>>(s => s.OutlookAsync())).Single(o => o.Item.Id == mug.Id).OnPurchaseOrders);
    }

    [Fact]
    public async Task The_api_leaves_out_a_units_price_too_when_list_prices_are_hidden()
    {
        var mug = await Create("Mug", units: [new("case", 12m, 55m, "C-1")], others: [new("C-2", "case")]);
        var hidden = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity([new(OpenBook.Application.Companies.AuthClaims.HideListPrice, "1")], "test"));
        var response = OpenBook.Api.ItemResponse.From(mug, hidden);
        Assert.Null(response.Rate);
        Assert.Equal(new ItemUnit("case", 12m, null, "C-1"), Assert.Single(response.Units));
        Assert.Equal(new ItemBarcode("C-2", "case"), Assert.Single(response.OtherBarcodes));
        Assert.Equal(55m, OpenBook.Api.ItemResponse.From(mug).Units.Single().Price);
    }

    [Fact]
    public async Task A_picker_puts_the_scanned_item_first_and_knows_its_unit()
    {
        var mug = await Create("Zebra mug", Upc, [new("case", 12m, null, "CASE-1")]);
        await Create("CASE-1 lookalike");
        var options = PickerOptions.Items(await In<ItemService, IReadOnlyList<Item>>(s => s.ListAsync()));

        Assert.Equal("Zebra mug", PickerOptions.Filter(options, "case-1")[0].Label);
        Assert.Equal("case", options.Single(o => o.Id == mug.Id).CodeFor("case-1")!.Unit);
        Assert.Equal("Zebra mug", Assert.Single(PickerOptions.Filter(options, Ean)).Label);
        Assert.Equal("Zebra mug", Assert.Single(PickerOptions.Filter(options, "0" + Ean)).Label);
    }
}
