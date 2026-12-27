using System.Text.RegularExpressions;
using Deque.AxeCore.Commons;
using Deque.AxeCore.Playwright;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using OpenBook.Application.Accounts;
using OpenBook.Application.Purchases;
using OpenBook.Application.Sales;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Purchases;
using OpenBook.Domain.Sales;

namespace OpenBook.Integration.Tests.Browser;

/// <summary>Receiving by scanning in the browser (L25 I2): quick scans, one lost on the way, and finishing.</summary>
[Collection(BrowserGroup.Name)]
public sealed class ReceiveScanPageTests(BrowserApp app)
{
    private Task<PurchaseOrder> Order(string prefix) => app.InScope(async sp =>
    {
        var accounts = sp.GetRequiredService<AccountService>();
        var income = (await accounts.GetChartAsync()).Ordered(includeInactive: false).Select(a => a.Account).FirstOrDefault(a => a.Type == AccountType.Income)
            ?? await accounts.CreateUsualAsync(new CreateAccountCommand("Sales", AccountType.Income));
        var items = sp.GetRequiredService<ItemService>();
        var jar = await items.CreateAsync(new ItemDetails($"{prefix} jar", ItemType.Inventory, income.Id, 5m, Barcode: $"{prefix}-JAR", Units: [new ItemUnit("case", 6m, null, $"{prefix}-CASE")]));
        var lid = await items.CreateAsync(new ItemDetails($"{prefix} lid", ItemType.Inventory, income.Id, 5m, Barcode: $"{prefix}-LID"));
        await items.CreateAsync(new ItemDetails($"{prefix} spoon", ItemType.Inventory, income.Id, 5m, Barcode: $"{prefix}-SPOON"));
        var vendor = await sp.GetRequiredService<VendorService>().CreateAsync(new VendorDetails($"{prefix} Supply"));
        return await sp.GetRequiredService<PurchaseOrderService>().CreateAsync(new SavePurchaseOrderCommand(vendor.Id, new DateOnly(2026, 3, 1),
            [new PurchaseOrderLineDraft(jar.Id, null, null, 3m, 77.31m, "case"), new PurchaseOrderLineDraft(lid.Id, null, null, 40m, 77.32m)]));
    });

    private static async Task ScanAsync(IPage p, string code)
    {
        // Before scan.js is in, the form is sent as a page of its own.
        await p.WaitForLoadStateAsync(LoadState.Load);
        await p.Locator("#scan-code").FillAsync(code);
        await p.Keyboard.PressAsync("Enter");
    }

    [BrowserFact]
    public async Task A_delivery_is_scanned_in_place_and_finished()
    {
        var order = await Order("RS1");
        await using var page = await app.SignedInAsync();
        var p = page.Page;
        await p.SetViewportSizeAsync(375, 800);
        await p.GotoAsync($"/purchases/orders/{order.Id}", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await p.GetByRole(AriaRole.Button, new() { Name = "Receive by scanning" }).ClickAsync();
        await Assertions.Expect(p.GetByRole(AriaRole.Heading, new() { Name = "Receiving from RS1 Supply" })).ToBeVisibleAsync();
        // Loaded, scripts and all: until then a scan is posted as an ordinary form, which opens the page again.
        await p.WaitForLoadStateAsync(LoadState.Load);
        await p.EvaluateAsync("() => { window.stayed = true; }");

        // One after the other, quicker than the server answers: all count, and the double-submit guard lets them by.
        foreach (var code in new[] { "RS1-CASE", "RS1-CASE", "RS1-LID", "RS1-LID", "RS1-LID" })
            await ScanAsync(p, code);
        var result = p.Locator("#scan-result");
        await Assertions.Expect(result.Locator(".scan-count")).ToHaveTextAsync("3 of 40");
        var jars = p.GetByLabel("How many RS1 jar (case)");
        await Assertions.Expect(jars).ToHaveValueAsync("2");

        // A count typed for a full box, then a code the order doesn't have and one no product has.
        await p.GetByLabel("How many RS1 lid").FillAsync("40");
        await p.GetByRole(AriaRole.Button, new() { Name = "Set the count of RS1 lid" }).ClickAsync();
        await Assertions.Expect(result.Locator(".scan-count")).ToHaveTextAsync("40 of 40");
        await ScanAsync(p, "RS1-SPOON");
        await Assertions.Expect(result.Locator(".alert.notice")).ToHaveTextAsync("Not on the order");
        await ScanAsync(p, "RS1-NOBODY");
        await Assertions.Expect(result.Locator("h2").First).ToHaveTextAsync("No product has this barcode");
        Assert.DoesNotContain("77.3", await p.Locator("main").InnerTextAsync(), StringComparison.Ordinal);
        await Accessible(p);
        await ShotAsync(p, "receive-scan");
        await p.GetByRole(AriaRole.Button, new() { Name = "Take it off: RS1-NOBODY" }).ClickAsync();
        await Assertions.Expect(result).Not.ToContainTextAsync("RS1-NOBODY");
        Assert.True(await p.EvaluateAsync<bool>("() => window.stayed === true"), "The page was reloaded.");

        await p.GetByRole(AriaRole.Link, new() { Name = "Check and finish" }).ClickAsync();
        await Assertions.Expect(p.GetByRole(AriaRole.Heading, new() { Name = "Check a delivery" })).ToBeVisibleAsync();
        await Assertions.Expect(p.Locator("main")).ToContainTextAsync("RS1 spoon: 1, not on the order");
        await Accessible(p);
        await ShotAsync(p, "receive-check");
        await p.GetByRole(AriaRole.Radio, new() { NameRegex = new Regex("Keep it") }).CheckAsync();
        await p.GetByLabel("What one RS1 spoon costs").FillAsync("1.25");
        await p.GetByRole(AriaRole.Button, new() { Name = "Receive these goods" }).ClickAsync();
        await Assertions.Expect(p.GetByRole(AriaRole.Status)).ToContainTextAsync("Received.");
        await p.GetByRole(AriaRole.Link, new() { Name = "purchase order" }).ClickAsync();
        await Assertions.Expect(p.Locator("main")).ToContainTextAsync("Made from scanning, check the costs.");
        await page.AssertCleanAsync();

        var after = await app.InScope(sp => sp.GetRequiredService<PurchaseOrderService>().GetAsync(order.Id));
        Assert.Equal((2m, 40m), (after!.Received[1], after.Received[2]));
    }

    [BrowserFact]
    public async Task A_scan_the_server_took_but_whose_answer_was_lost_counts_once()
    {
        var order = await Order("RS2");
        await using var page = await app.SignedInAsync();
        var p = page.Page;
        await p.GotoAsync("/inventory/receive", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await Accessible(p);
        await p.GetByRole(AriaRole.Combobox, new() { Name = "Purchase order" }).FillAsync("RS2");
        await p.GetByRole(AriaRole.Option, new() { Name = "RS2 Supply" }).ClickAsync();
        await p.GetByRole(AriaRole.Button, new() { Name = "Start scanning" }).First.ClickAsync();
        await Assertions.Expect(p.Locator("#scan-code")).ToBeVisibleAsync();

        // The first two tries reach the server, and the connection drops before the answer comes back.
        var lost = 0;
        await p.RouteAsync("**/scan", async route =>
        {
            if (lost++ < 2)
            {
                await route.FetchAsync(new() { MaxRedirects = 0 });
                await route.AbortAsync();
            }
            else
            {
                await route.ContinueAsync();
            }
        });
        await ScanAsync(p, "RS2-LID");
        var unsent = p.Locator("[data-scan-unsent]");
        await Assertions.Expect(unsent).ToBeVisibleAsync(new() { Timeout = 10_000 });
        await p.GetByRole(AriaRole.Button, new() { Name = "Try again" }).ClickAsync();
        await Assertions.Expect(p.Locator("#scan-result .scan-count")).ToHaveTextAsync("1 of 40");
        await Assertions.Expect(unsent).ToBeHiddenAsync();
        await ScanAsync(p, "RS2-LID");
        await Assertions.Expect(p.Locator("#scan-result .scan-count")).ToHaveTextAsync("2 of 40");
    }

    [BrowserFact]
    public async Task A_scan_on_its_way_is_saved_once_when_the_page_is_left_for_another_delivery()
    {
        var first = await Order("RS3");
        var second = await Order("RS4");
        await using var page = await app.SignedInAsync();
        var p = page.Page;
        async Task Open(PurchaseOrder order)
        {
            await p.GotoAsync($"/purchases/orders/{order.Id}", new() { WaitUntil = WaitUntilState.NetworkIdle });
            await p.GetByRole(AriaRole.Button, new() { Name = "Receive by scanning" }).ClickAsync();
            await Assertions.Expect(p.Locator("#scan-code")).ToBeVisibleAsync();
        }

        await Open(second);
        var secondPath = new Uri(p.Url).AbsolutePath;
        await Open(first);
        var sent = 0;
        var arrived = new TaskCompletionSource();
        var go = new TaskCompletionSource();
        await p.RouteAsync("**/scan", async route =>
        {
            sent++;
            arrived.TrySetResult();
            await go.Task;
            await route.ContinueAsync();
        });
        await ScanAsync(p, "RS3-LID");
        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // Through links, as people do: the script and what it's sending stay.
        await p.EvaluateAsync("path => { window.stayed = true; const a = document.createElement('a'); a.href = path; a.textContent = 'other'; document.querySelector('main').append(a); a.click(); }", secondPath);
        await Assertions.Expect(p.GetByRole(AriaRole.Heading, new() { Name = "Receiving from RS4 Supply" })).ToBeVisibleAsync();
        Assert.True(await p.EvaluateAsync<bool>("() => window.stayed === true"), "The page was reloaded, so this tests nothing.");
        go.SetResult();
        await ScanAsync(p, "RS4-LID");
        await Assertions.Expect(p.Locator("#scan-result .scan-count")).ToHaveTextAsync("1 of 40");
        await Assertions.Expect(p.Locator("#scan-result")).Not.ToContainTextAsync("RS3");
        await Assertions.Expect(p.Locator("[data-scan-unsent]")).ToBeHiddenAsync();
        Assert.Equal(2, sent);
        await Open(first);
        await Assertions.Expect(p.GetByLabel("How many RS3 lid")).ToHaveValueAsync("1");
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
