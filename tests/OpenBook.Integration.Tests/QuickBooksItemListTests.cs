using System.Security.Claims;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Accounts;
using OpenBook.Application.CustomFields;
using OpenBook.Application.Inventory;
using OpenBook.Application.Purchases;
using OpenBook.Application.Sales;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.CustomFields;
using OpenBook.Domain.Purchases;
using OpenBook.Domain.Sales;

namespace OpenBook.Integration.Tests;

/// <summary>
/// A QuickBooks Desktop item list (Export all items) through the items spreadsheet, as QuickBooks writes it: a blank first
/// column, "Not-active", Tax/Non, types QuickBooks has and OpenBook doesn't, stock below zero, vendors and accounts the
/// company doesn't have yet, and columns (Pack Size, MPN) that become custom fields. The rows are made up, in the shape of a
/// real export.
/// </summary>
public sealed class QuickBooksItemListTests : IAsyncLifetime
{
    private const string File = """
        ,"Active Status","Type","Item","Description","Sales Tax Code","Account","COGS Account","Asset Account","Accumulated Depreciation","Purchase Description","Quantity On Hand","Cost","Preferred Vendor","Tax Agency","Price","Reorder Pt (Min)","MPN","Pack Size"
        ,"Active","Inventory Part","Cup Paper 12oz","Cup Paper 12oz Hot","Tax","Sales","Cost of Goods Sold","Inventory Asset",0.00,"Cup Paper 12oz Hot",4,21.50,"Acme Paper",,32.99,2,"CP-12","20/50CT"
        ,"Active","Inventory Part","Bag Kraft 6#","Bag Kraft 6#","Non","Sales","Cost of Goods Sold","Inventory Asset",0.00,"Kraft bag 6 lb",-3,9.10,"Acme Paper",,12.49,"",,"500ct"
        ,"Not-active","Inventory Part","Lid Dome 16oz","Lid Dome 16oz","Tax","Sales","Cost of Goods Sold","Inventory Asset",0.00,"Lid Dome 16oz",5,14.00,"Bolt Supply",,19.99,"",,"1000CT"
        ,"Not-active","Inventory Part","Degreaser Pink","Degreaser Pink","Tax","Sales","Cost of Goods Sold","Inventory Asset",0.00,"Degreaser Pink",-1.25,30.00,"Clay Co",,44.00,"",,"4/1 GAL"
        ,"Active","Inventory Part","Napkin Dinner","Napkin Dinner","Tax","Sales","Cost of Goods Sold","Sales",0.00,"Napkin Dinner",0,11.00,,,15.00,1,,"3000ct"
        ,"Active","Non-inventory Part","Miscellaneous","","Tax","Sales",,,0.00,,,0.00,,,0.00,"",,
        ,"Not-active","Other Charge","Delivery Charge","Delivery Charge","Non","Sales",,,0.00,,,0.00,,,30.00,"",,
        ,"Active","Sales Tax Item","STATE SALES TAX","Sales Tax",,"Sales Tax Payable",,"Sales",0.00,,,0.00,,"STATE REVENUE",6%,"",,
        ,"Active","Sales Tax Group","County sales taxes","Sales Tax",,,,,0.00,,,0.00,,,6%,"",,

        """;

    private static readonly DateOnly Jan1 = new(2026, 1, 1);
    private readonly LedgerDatabase _db = new();
    private Guid _productSales;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _db.Clock.UtcNow = new DateTimeOffset(2026, 1, 2, 12, 0, 0, TimeSpan.Zero);
        // A new company's chart: no "Sales" or "Inventory Asset" yet.
        await _db.CreateAccount(ChartTemplates.ServiceRevenueName, AccountType.Income, "4000");
        _productSales = (await _db.CreateAccount(ChartTemplates.ProductSalesName, AccountType.Income, "4100")).Id;
        await _db.CreateAccount(InventoryAccounts.CostName, AccountType.CostOfGoodsSold, "5000");
        await In<VendorService, Vendor>(s => s.CreateAsync(new VendorDetails("Clay Co")));
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> In<TService, T>(Func<TService, Task<T>> work) where TService : notnull =>
        _db.InScope(sp => work(sp.GetRequiredService<TService>()));

    private static ItemFileOptions Chosen(ItemFilePlan first) => new(Jan1, AdjustmentAccountId: Guid.Empty)
    {
        NewFields = [.. first.NewFields.Select(f => f.Column)],
        AddMissingVendors = true,
        Accounts = first.MissingAccounts.ToDictionary(m => m.Key, m => m.Suggested!.Value),
    };

    [Fact]
    public async Task The_first_look_lists_what_the_file_needs()
    {
        var plan = await In<ItemFileService, ItemFilePlan>(s => s.PreviewAsync(File, new ItemFileOptions(Jan1)));

        Assert.True(plan.QuickBooks);
        Assert.Equal(["Purchase Description", "MPN", "Pack Size"], plan.NewFields.Select(f => f.Name));
        Assert.All(plan.NewFields, f => Assert.False(f.Chosen));
        Assert.Equal((5, "20/50CT"), (plan.NewFields.Single(f => f.Name == "Pack Size").Filled, plan.NewFields.Single(f => f.Name == "Pack Size").Sample));
        Assert.Equal(["Acme Paper", "Bolt Supply"], plan.MissingVendors);
        // The income account the company calls something else, and an income account QuickBooks had as one item's asset account.
        Assert.Equal(["income:Sales", "inventory asset:Sales"], plan.MissingAccounts.Select(m => m.Key));
        Assert.Equal(_productSales, plan.MissingAccounts[0].Suggested);
        Assert.Equal(Guid.Empty, plan.MissingAccounts[1].Suggested);
        Assert.Contains(plan.IgnoredColumns, c => c.StartsWith("Tax Agency", StringComparison.Ordinal));
        Assert.Contains(plan.IgnoredColumns, c => c.StartsWith("Accumulated Depreciation", StringComparison.Ordinal));
        Assert.Equal(2, plan.SkippedCount);
        Assert.Equal(7, plan.ErrorCount);
        Assert.False(plan.CanImport);
    }

    [Fact]
    public async Task With_the_choices_made_it_comes_in_whole_and_a_second_import_changes_nothing()
    {
        var first = await In<ItemFileService, ItemFilePlan>(s => s.PreviewAsync(File, new ItemFileOptions(Jan1)));
        var options = Chosen(first);

        var preview = await In<ItemFileService, ItemFilePlan>(s => s.PreviewAsync(File, options));
        Assert.Equal((7, 0, 2, null), (preview.NewCount, preview.ErrorCount, preview.SkippedCount, preview.Problem));
        Assert.True(preview.CanImport);
        Assert.Equal([("Bag Kraft 6#", -3m), ("Degreaser Pink", -1.25m)], preview.BelowZero.Select(b => (b.Item!, b.Quantity)));
        Assert.Contains(preview.Rows.Single(r => r.Item == "Delivery Charge").Notes, n => n.Contains("service", StringComparison.Ordinal));
        Assert.All(preview.NewFields, f => Assert.True(f.Chosen));

        await In<ItemFileService, ItemFilePlan>(s => s.ImportAsync(File, options));

        var items = (await In<ItemService, IReadOnlyList<Item>>(s => s.ListAsync(includeInactive: true))).ToDictionary(i => i.Name);
        Assert.Equal(7, items.Count);
        var cup = items["Cup Paper 12oz"];
        Assert.Equal((ItemType.Inventory, true, true, 32.99m, 21.50m, 2m), (cup.Type, cup.Taxable, cup.IsActive, cup.Rate, cup.PurchaseCost, cup.ReorderPoint));
        Assert.Equal(_productSales, cup.IncomeAccountId);
        Assert.False(items["Bag Kraft 6#"].Taxable);
        Assert.False(items["Lid Dome 16oz"].IsActive);
        Assert.Equal((ItemType.Service, false), (items["Delivery Charge"].Type, items["Delivery Charge"].IsActive));
        Assert.Equal(ItemType.NonInventory, items["Miscellaneous"].Type);
        Assert.Equal(cup.InventoryAssetAccountId, items["Napkin Dinner"].InventoryAssetAccountId);
        Assert.DoesNotContain("STATE SALES TAX", items.Keys);

        var vendors = (await In<VendorService, IReadOnlyList<VendorSummary>>(s => s.ListAsync(Jan1, includeInactive: true))).ToDictionary(v => v.Vendor.DisplayName, v => v.Vendor.Id);
        Assert.Equal(vendors["Acme Paper"], cup.PreferredVendorId);
        Assert.Equal(vendors["Bolt Supply"], items["Lid Dome 16oz"].PreferredVendorId);
        Assert.Equal(vendors["Clay Co"], items["Degreaser Pink"].PreferredVendorId);

        var values = await In<CustomFieldService, IReadOnlyList<CustomFieldEntry>>(s => s.EntriesAsync("item", cup.Id));
        Assert.Equal("20/50CT", values.Single(e => e.Field.Name == "Pack Size").Value);
        Assert.Equal("CP-12", values.Single(e => e.Field.Name == "MPN").Value);
        Assert.Equal("Cup Paper 12oz Hot", values.Single(e => e.Field.Name == "Purchase Description").Value);
        var fields = await In<CustomFieldService, IReadOnlyList<CustomField>>(s => s.ListAsync(CustomFieldTarget.Item));
        Assert.All(fields, f => Assert.Equal(CustomFieldType.Text, f.Type));

        var stock = (await In<InventoryService, IReadOnlyList<StockAt>>(s => s.StockByPlaceAsync()))
            .GroupBy(s => s.Item.Name).ToDictionary(g => g.Key, g => g.Sum(s => s.Quantity));
        Assert.Equal(4m, stock["Cup Paper 12oz"]);
        // Inactive, and its starting stock still came in.
        Assert.Equal(5m, stock["Lid Dome 16oz"]);
        Assert.Equal(0m, stock.GetValueOrDefault("Bag Kraft 6#"));
        Assert.Equal(0m, stock.GetValueOrDefault("Degreaser Pink"));

        // The same file again: vendors and fields are there now, below-zero stock is still 0, and nothing changes.
        var again = await In<ItemFileService, ItemFilePlan>(s => s.PreviewAsync(File, options));
        Assert.Empty(again.MissingVendors);
        Assert.Empty(again.NewFields);
        Assert.Equal((0, 0, 0, 7), (again.NewCount, again.ChangedCount, again.ErrorCount, again.UnchangedCount));
    }

    [Fact]
    public async Task Without_the_vendors_added_their_rows_are_refused()
    {
        var first = await In<ItemFileService, ItemFilePlan>(s => s.PreviewAsync(File, new ItemFileOptions(Jan1)));
        var options = Chosen(first) with { AddMissingVendors = false };
        var plan = await In<ItemFileService, ItemFilePlan>(s => s.PreviewAsync(File, options));
        Assert.Equal(3, plan.ErrorCount);
        Assert.All(plan.Rows.Where(r => r.Status == ItemFileRowStatus.Error), r => Assert.Contains("vendor", r.Message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_column_left_unticked_is_left_out()
    {
        var first = await In<ItemFileService, ItemFilePlan>(s => s.PreviewAsync(File, new ItemFileOptions(Jan1)));
        var options = Chosen(first) with { NewFields = ["Pack Size"] };
        await In<ItemFileService, ItemFilePlan>(s => s.ImportAsync(File, options));
        var fields = await In<CustomFieldService, IReadOnlyList<CustomField>>(s => s.ListAsync(CustomFieldTarget.Item));
        Assert.Equal(["Pack Size"], fields.Select(f => f.Name));
    }

    [Fact]
    public void Only_accountants_make_custom_fields_from_an_import()
    {
        static ClaimsPrincipal As(string role) => new(new ClaimsIdentity([new Claim(ClaimTypes.Role, role)], "test"));
        Assert.False(ItemFiles.MayAddFields(As("Standard")));
        Assert.True(ItemFiles.MayAddFields(As("Accountant")));
        Assert.True(ItemFiles.MayAddVendors(As("Standard")));
        Assert.False(ItemFiles.MayAddVendors(As("ViewOnly")));
    }
}
