using Deque.AxeCore.Commons;
using Deque.AxeCore.Playwright;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using OpenBook.Application.Accounts;
using OpenBook.Application.Inventory;
using OpenBook.Application.Purchases;
using OpenBook.Application.Sales;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Inventory;
using OpenBook.Domain.Purchases;
using OpenBook.Domain.Sales;

namespace OpenBook.Integration.Tests.Browser;

/// <summary>Lot numbers while scanning, and going on without a connection, in the browser (L25 I6).</summary>
[Collection(BrowserGroup.Name)]
public sealed class ScanLotPageTests(BrowserApp app)
{
    private Task<(PurchaseOrder Order, Item Paint, Item Lid)> Order(string prefix) => app.InScope(async sp =>
    {
        var accounts = sp.GetRequiredService<AccountService>();
        var income = (await accounts.GetChartAsync()).Ordered(includeInactive: false).Select(a => a.Account).FirstOrDefault(a => a.Type == AccountType.Income)
            ?? await accounts.CreateUsualAsync(new CreateAccountCommand("Sales", AccountType.Income));
        var items = sp.GetRequiredService<ItemService>();
        var paint = await items.CreateAsync(new ItemDetails($"{prefix} paint", ItemType.Inventory, income.Id, 5m, Barcode: $"{prefix}-PAINT", Tracking: ItemTracking.Lot));
        var lid = await items.CreateAsync(new ItemDetails($"{prefix} lid", ItemType.Inventory, income.Id, 5m, Barcode: $"{prefix}-LID"));
        var vendor = await sp.GetRequiredService<VendorService>().CreateAsync(new VendorDetails($"{prefix} Supply"));
        return (await sp.GetRequiredService<PurchaseOrderService>().CreateAsync(new SavePurchaseOrderCommand(vendor.Id, new DateOnly(2026, 3, 1),
            [new PurchaseOrderLineDraft(paint.Id, null, null, 9m, 77.31m), new PurchaseOrderLineDraft(lid.Id, null, null, 40m, 77.32m)])), paint, lid);
    });

    private static async Task ScanAsync(IPage p, string code)
    {
        // Before scan.js is in, the form is sent as a page of its own.
        await p.WaitForLoadStateAsync(LoadState.Load);
        await p.Locator("#scan-code").FillAsync(code);
        await p.Keyboard.PressAsync("Enter");
    }

    private Task<ScanSession> Start(PurchaseOrder order) => app.InScope(sp => sp.GetRequiredService<ScanReceivingService>().StartAsync(new StartReceivingCommand(order.Id)));

    private Task<ReceivingView?> View(ScanSession session) => app.InScope(sp => sp.GetRequiredService<ScanReceivingService>().GetAsync(session.Id));

    [BrowserFact]
    public async Task A_lot_is_asked_for_and_what_was_scanned_meanwhile_waits_for_the_answer()
    {
        var (order, paint, lid) = await Order("SL1");
        var session = await Start(order);
        await using var page = await app.SignedInAsync();
        var p = page.Page;
        await p.SetViewportSizeAsync(375, 800);
        await p.GotoAsync($"/inventory/receive/{session.Id}", new() { WaitUntil = WaitUntilState.NetworkIdle });

        // The next product is scanned before the question shows: the first answer is held back until it has been.
        var scanned = new TaskCompletionSource();
        await p.RouteAsync("**/scan", async route => { await scanned.Task; await route.ContinueAsync(); });
        await ScanAsync(p, "SL1-PAINT");
        await ScanAsync(p, "SL1-LID");
        scanned.SetResult();
        var number = p.GetByLabel("Lot number");
        await Assertions.Expect(number).ToBeFocusedAsync();
        await Accessible(p);
        // A scanner types the lot's code, with what ends a field on the label as Ctrl+].
        await number.PressSequentiallyAsync("(10)A-1");
        await number.PressAsync("Control+]");
        await Assertions.Expect(number).ToHaveValueAsync("(10)A-1\u241d");
        await number.PressAsync("Backspace");
        await number.PressAsync("Enter");
        await Assertions.Expect(p.Locator("#scan-result")).ToContainTextAsync("SL1 lid");
        // A scanner only types: the next product goes in the barcode's box without anyone choosing it.
        await p.Keyboard.TypeAsync("SL1-PAINT");
        await p.Keyboard.PressAsync("Enter");
        await p.GetByRole(AriaRole.Button, new() { Name = "A-1", Exact = true }).ClickAsync();
        await Assertions.Expect(p.GetByLabel("How many SL1 paint A-1")).ToHaveValueAsync("2");
        await ScanAsync(p, "SL1-PAINT");
        await p.GetByRole(AriaRole.Button, new() { Name = "Add it without a number" }).ClickAsync();
        await Assertions.Expect(p.Locator("#scan-result")).ToContainTextAsync("No lot number");
        await Accessible(p);

        var view = (await View(session))!;
        Assert.Equal((3m, "A-1 x 2", 1m, 1m), (view.RowOf(paint.Id)!.Scanned, view.RowOf(paint.Id)!.LotText, view.RowOf(paint.Id)!.WithoutLot, view.RowOf(lid.Id)!.Scanned));
        await p.GotoAsync($"/purchases/scanned/{session.Id}", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await Accessible(p);
        await page.AssertCleanAsync();
    }

    [BrowserFact]
    public async Task Scans_go_on_without_a_connection_and_are_sent_when_its_back()
    {
        var (order, paint, lid) = await Order("SL2");
        var session = await Start(order);
        await using var page = await app.SignedInAsync();
        var p = page.Page;
        await p.SetViewportSizeAsync(375, 800);

        // Opened once with a connection, it keeps the products' names.
        await p.GotoAsync("/scan-offline.html", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await Assertions.Expect(p.Locator("#session")).ToContainTextAsync("Receiving: SL2 Supply");
        await Accessible(p);
        await p.WaitForFunctionAsync("() => navigator.serviceWorker.controller !== null");
        Assert.True(await p.EvaluateAsync<bool>("async () => !!(await caches.match('/scan-offline.html')) && !!(await caches.match('/scan-store.js'))"), "The page isn't kept for when there's no connection.");

        // The connection is lost while a delivery is being scanned: the scans go along to the page that keeps them.
        await p.GotoAsync($"/inventory/receive/{session.Id}", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await p.RouteAsync("**/scan", route => route.AbortAsync());
        await p.RouteAsync("**/api/inventory/scan/**", route => route.AbortAsync());
        await ScanAsync(p, "SL2-LID");
        await ScanAsync(p, "SL2-LID");
        await p.GetByRole(AriaRole.Button, new() { Name = "Go on without a connection" }).ClickAsync(new() { Timeout = 15_000 });
        await Assertions.Expect(p.GetByRole(AriaRole.Heading, new() { Name = "Scan without a connection" })).ToBeVisibleAsync();
        await Assertions.Expect(p.Locator("#session")).ToHaveValueAsync(session.Id.ToString());
        await Assertions.Expect(p.Locator("#waiting")).ToHaveTextAsync("2 waiting to send");

        await ScanAsync(p, "SL2-LID");
        await Assertions.Expect(p.Locator("#answer")).ToContainTextAsync("SL2 lid");
        await ScanAsync(p, "sl2-paint");
        var number = p.GetByLabel("Lot number");
        await Assertions.Expect(number).ToBeFocusedAsync();
        await number.FillAsync("B-2");
        await number.PressAsync("Enter");
        await Assertions.Expect(p.Locator("#waiting")).ToHaveTextAsync("4 waiting to send");
        await p.Keyboard.TypeAsync("SL2-OTHER");
        await p.Keyboard.PressAsync("Enter");
        await Assertions.Expect(p.Locator("#rows")).ToContainTextAsync("SL2-OTHER");
        await p.GetByRole(AriaRole.Button, new() { Name = "Take it off: SL2-OTHER" }).ClickAsync();
        await Assertions.Expect(p.Locator("#waiting")).ToHaveTextAsync("4 waiting to send");
        await Accessible(p);
        // Nothing readable is left in the browser's storage.
        Assert.False(await p.EvaluateAsync<bool>("""
            async () => {
                const db = await new Promise(done => { const r = indexedDB.open('openbook-scan'); r.onsuccess = () => done(r.result); });
                const rows = await new Promise(done => { const r = db.transaction('scans').objectStore('scans').getAll(); r.onsuccess = () => done(r.result); });
                db.close();
                return JSON.stringify(rows).includes('SL2');
            }
            """));
        Assert.Equal(0, (await View(session))!.Entries);

        // Still there after the page is closed and opened again; sent once the connection is back.
        await p.ReloadAsync();
        await Assertions.Expect(p.Locator("#waiting")).ToHaveTextAsync("4 waiting to send");
        await p.UnrouteAllAsync();
        await p.GetByRole(AriaRole.Button, new() { Name = "Send now" }).ClickAsync();
        await Assertions.Expect(p.Locator("#waiting")).ToHaveTextAsync("Nothing waiting", new() { Timeout = 15_000 });
        var view = (await View(session))!;
        Assert.Equal((3m, "B-2 x 1"), (view.RowOf(lid.Id)!.Scanned, view.RowOf(paint.Id)!.LotText));
        page.Finished = true;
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
