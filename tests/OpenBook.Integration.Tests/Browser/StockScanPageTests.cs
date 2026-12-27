using Deque.AxeCore.Commons;
using Deque.AxeCore.Playwright;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using OpenBook.Application.Accounts;
using OpenBook.Application.Inventory;
using OpenBook.Application.Sales;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Inventory;
using OpenBook.Domain.Sales;

namespace OpenBook.Integration.Tests.Browser;

/// <summary>Counting, moving and taking out by scanning in the browser (L25 I4).</summary>
[Collection(BrowserGroup.Name)]
public sealed class StockScanPageTests(BrowserApp app)
{
    private Task<Item> Stocked(string name, string barcode, decimal quantity, string? category = null) => app.InScope(async sp =>
    {
        var accounts = sp.GetRequiredService<AccountService>();
        var income = (await accounts.GetChartAsync()).Ordered(includeInactive: false).Select(a => a.Account).FirstOrDefault(a => a.Type == AccountType.Income)
            ?? await accounts.CreateUsualAsync(new CreateAccountCommand("Sales", AccountType.Income));
        var item = await sp.GetRequiredService<ItemService>().CreateAsync(new ItemDetails(name, ItemType.Inventory, income.Id, 5m, PurchaseCost: 7.31m, Barcode: barcode, Category: category));
        await sp.GetRequiredService<InventoryAdjustmentService>().CreateAsync(new CreateInventoryAdjustmentCommand(new DateOnly(2026, 3, 1), [new InventoryAdjustmentLineDraft(item.Id, quantity, 7.31m)]));
        return item;
    });

    private Task<decimal> OnHand(Item item) => app.InScope(async sp => (await sp.GetRequiredService<InventoryService>().StockForAsync(item.Id))!.Quantity);

    private static async Task ScanAsync(IPage p, string code)
    {
        // Before scan.js is in, the form is sent as a page of its own.
        await p.WaitForLoadStateAsync(LoadState.Load);
        await p.Locator("#scan-code").FillAsync(code);
        await p.Keyboard.PressAsync("Enter");
    }

    [BrowserFact]
    public async Task A_shelf_is_counted_checked_and_recorded()
    {
        var jar = await Stocked("SC1 jar", "SC1-JAR", 12m, "SC1 shelf");
        var lid = await Stocked("SC1 lid", "SC1-LID", 5m, "SC1 shelf");
        await using var page = await app.SignedInAsync();
        var p = page.Page;
        await p.SetViewportSizeAsync(375, 800);
        await p.GotoAsync("/inventory/scanning", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await Accessible(p);
        await ShotAsync(p, "stock-start");
        await p.Locator("#count-category").SelectOptionAsync("SC1 shelf", new() { Force = true });
        await p.GetByRole(AriaRole.Button, new() { Name = "Start counting" }).ClickAsync();
        await Assertions.Expect(p.Locator("h1")).ToContainTextAsync("only SC1 shelf");
        // Loaded, scripts and all: until then a scan is posted as an ordinary form, which opens the page again.
        await p.WaitForLoadStateAsync(LoadState.Load);
        await p.EvaluateAsync("() => { window.stayed = true; }");
        foreach (var code in new[] { "SC1-JAR", "SC1-JAR", "SC1-JAR", "SC1-NOBODY" })
            await ScanAsync(p, code);
        await Assertions.Expect(p.Locator("#scan-result h2").First).ToHaveTextAsync("No product has this barcode");
        await Assertions.Expect(p.GetByLabel("How many SC1 jar")).ToHaveValueAsync("3");
        await Accessible(p);
        await ShotAsync(p, "stock-count");
        await p.GetByRole(AriaRole.Button, new() { Name = "Take it off: SC1-NOBODY" }).ClickAsync();
        await Assertions.Expect(p.Locator("#scan-result")).Not.ToContainTextAsync("SC1-NOBODY");
        await p.GetByLabel("How many SC1 jar").FillAsync("10");
        await p.GetByRole(AriaRole.Button, new() { Name = "Set the count of SC1 jar" }).ClickAsync();
        await Assertions.Expect(p.Locator("#scan-result .scan-count")).ToHaveTextAsync("10");
        Assert.True(await p.EvaluateAsync<bool>("() => window.stayed === true"), "The page was reloaded.");

        await p.GetByRole(AriaRole.Link, new() { Name = "Check and finish" }).ClickAsync();
        await Assertions.Expect(p.Locator("main")).ToContainTextAsync("-2");
        await Accessible(p);
        await ShotAsync(p, "stock-count-check");
        await p.GetByLabel("None left of SC1 lid").CheckAsync();
        await p.GetByRole(AriaRole.Button, new() { Name = "Record this count" }).ClickAsync();
        await Assertions.Expect(p.Locator("#scan-result .alert.success")).ToContainTextAsync("Finished.");
        await ShotAsync(p, "stock-count-done");
        await p.GetByRole(AriaRole.Link, new() { Name = "See the adjustment" }).ClickAsync();
        await Assertions.Expect(p.Locator("main")).ToContainTextAsync("Scanned count");
        await page.AssertCleanAsync();
        Assert.Equal((10m, 0m), (await OnHand(jar), await OnHand(lid)));
    }

    [BrowserFact]
    public async Task Goods_are_moved_to_a_bin_and_broken_ones_taken_out()
    {
        var jar = await Stocked("SC2 jar", "SC2-JAR", 6m);
        var (main, bin) = await app.InScope(async sp =>
        {
            var warehouses = sp.GetRequiredService<WarehouseService>();
            var home = await warehouses.DefaultAsync();
            return (home, await warehouses.AddBinAsync(home.Id, "SC2 bin"));
        });
        await using var page = await app.SignedInAsync();
        var p = page.Page;
        await p.SetViewportSizeAsync(375, 800);
        await p.GotoAsync("/inventory/scanning", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await p.GetByRole(AriaRole.Button, new() { Name = "Start moving" }).ClickAsync();
        await Assertions.Expect(p.GetByRole(AriaRole.Heading, new() { Name = "Moving goods" })).ToBeVisibleAsync();
        var result = p.Locator("#scan-result");
        await ScanAsync(p, PlaceCodes.For(main.Id));
        await Assertions.Expect(result.Locator(".scan-name")).ToContainTextAsync("Taken from");
        await ScanAsync(p, "SC2-JAR");
        await Assertions.Expect(result.Locator(".scan-count")).ToHaveTextAsync("1");
        await ScanAsync(p, PlaceCodes.For(bin.Id));
        await Assertions.Expect(result.Locator(".scan-name")).ToContainTextAsync("SC2 bin");
        await Accessible(p);
        await ShotAsync(p, "stock-move");
        await p.GetByRole(AriaRole.Link, new() { Name = "Check and finish" }).ClickAsync();
        await Assertions.Expect(p.GetByRole(AriaRole.Heading, new() { Name = "Check the move" })).ToBeVisibleAsync();
        await Accessible(p);
        await ShotAsync(p, "stock-move-check");
        await p.GetByRole(AriaRole.Button, new() { Name = "Move these goods" }).ClickAsync();
        await Assertions.Expect(p.GetByRole(AriaRole.Link, new() { Name = "See the transfer" })).ToBeVisibleAsync();

        await p.GotoAsync("/inventory/scanning", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await p.GetByRole(AriaRole.Button, new() { Name = "Start scanning" }).ClickAsync();
        await Assertions.Expect(p.Locator("h1")).ToContainTextAsync("Damaged or used");
        await ScanAsync(p, "SC2-JAR");
        await Assertions.Expect(result.Locator(".scan-count")).ToHaveTextAsync("1");
        await p.GetByRole(AriaRole.Link, new() { Name = "Check and finish" }).ClickAsync();
        await p.GetByLabel("Reason").FillAsync("Dropped");
        await Accessible(p);
        await ShotAsync(p, "stock-takeout-check");
        await p.GetByRole(AriaRole.Button, new() { Name = "Take these out of stock" }).ClickAsync();
        await Assertions.Expect(p.GetByRole(AriaRole.Link, new() { Name = "See the adjustment" })).ToBeVisibleAsync();
        await page.AssertCleanAsync();
        Assert.Equal(5m, await OnHand(jar));
        Assert.Equal(1m, await app.InScope(async sp => (await sp.GetRequiredService<InventoryService>().StockByPlaceAsync(jar.Id)).Where(s => s.Place.BinId == bin.Id).Sum(s => s.Quantity)));

        var labels = await p.APIRequest.GetAsync(new Uri(new Uri(p.Url), "/inventory/warehouses/labels").ToString());
        Assert.Equal((200, "application/pdf"), (labels.Status, labels.Headers["content-type"]));
        if (Environment.GetEnvironmentVariable("OPENBOOK_TEST_SHOTS") is { Length: > 0 } folder)
            await File.WriteAllBytesAsync(Path.Combine(folder, "place-labels.pdf"), await labels.BodyAsync());
    }

    private static async Task ShotAsync(IPage p, string name)
    {
        if (Environment.GetEnvironmentVariable("OPENBOOK_TEST_SHOTS") is { Length: > 0 } folder)
            await p.ScreenshotAsync(new() { Path = Path.Combine(folder, name + ".png"), FullPage = true });
    }

    private static async Task Accessible(IPage p)
    {
        // A page just gone to shows its heading before its style sheet is in, and every link is then a line of plain text.
        await p.WaitForLoadStateAsync(LoadState.Load);
        var axe = await p.RunAxe(new AxeRunOptions { RunOnly = new RunOnlyOptions { Type = "tag", Values = ["wcag2a", "wcag2aa", "wcag21a", "wcag21aa", "wcag22aa", "best-practice"] } });
        Assert.True(axe.Violations.Length == 0, string.Join(Environment.NewLine, axe.Violations.Select(v => $"{v.Id}: {string.Join(" | ", v.Nodes.Select(n => n.Html))}")));
        Assert.True(await p.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= document.documentElement.clientWidth"), "The page scrolls sideways.");
    }
}
