using Deque.AxeCore.Commons;
using Deque.AxeCore.Playwright;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using OpenBook.Application.Accounts;
using OpenBook.Application.Companies;
using OpenBook.Application.Inventory;
using OpenBook.Application.Pricing;
using OpenBook.Application.Sales;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Companies;
using OpenBook.Domain.Inventory;
using OpenBook.Domain.Pricing;
using OpenBook.Domain.Sales;
using OpenBook.Infrastructure.Persistence;

namespace OpenBook.Integration.Tests.Browser;

/// <summary>Picking orders and selling by scanning in the browser (L25 I5).</summary>
[Collection(BrowserGroup.Name)]
public sealed class PickScanPageTests(BrowserApp app)
{
    private Task<Item> Stocked(string name, string barcode, decimal quantity, params ItemUnit[] units) => app.InScope(async sp =>
    {
        var accounts = sp.GetRequiredService<AccountService>();
        var income = (await accounts.GetChartAsync()).Ordered(includeInactive: false).Select(a => a.Account).FirstOrDefault(a => a.Type == AccountType.Income)
            ?? await accounts.CreateUsualAsync(new CreateAccountCommand("Sales", AccountType.Income));
        var item = await sp.GetRequiredService<ItemService>().CreateAsync(new ItemDetails(name, ItemType.Inventory, income.Id, 5m, PurchaseCost: 7.31m, Barcode: barcode, Units: units));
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
    public async Task An_order_is_picked_on_a_phone_and_invoiced_as_picked()
    {
        var (jar, lid) = (await Stocked("PK1 jar", "PK1-JAR", 9m), await Stocked("PK1 lid", "PK1-LID", 9m));
        await Stocked("PK1 other", "PK1-OTHER", 9m);
        var order = await app.InScope(async sp =>
        {
            var customer = await sp.GetRequiredService<CustomerService>().CreateAsync(new CustomerDetails("PK1 Stores"));
            return await sp.GetRequiredService<SalesOrderService>().CreateAsync(new SaveSalesOrderCommand(customer.Id, new DateOnly(2026, 3, 2),
                [new SalesLineDraft(jar.Id, "PK1 jar", 2m, 5m), new SalesLineDraft(lid.Id, "PK1 lid", 3m, 5m)]));
        });
        await using var page = await app.SignedInAsync();
        var p = page.Page;
        await p.SetViewportSizeAsync(375, 800);
        await p.GotoAsync("/inventory/picking", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await Accessible(p);
        await ShotAsync(p, "pick-start");
        await p.GetByRole(AriaRole.Combobox, new() { Name = "Sales order" }).FillAsync("PK1");
        await p.GetByRole(AriaRole.Option, new() { Name = "PK1 Stores" }).ClickAsync();
        await p.GetByRole(AriaRole.Button, new() { Name = "Start picking" }).ClickAsync();
        await Assertions.Expect(p.Locator("h1")).ToHaveTextAsync($"Picking order {order.Number}");

        // Loaded, scripts and all: until then a scan is posted as an ordinary form, which opens the page again.
        await p.WaitForLoadStateAsync(LoadState.Load);
        await p.EvaluateAsync("() => { window.stayed = true; }");
        foreach (var code in new[] { "PK1-JAR", "PK1-JAR", "PK1-LID" })
            await ScanAsync(p, code);
        await Assertions.Expect(p.Locator("#scan-result .scan-name")).ToHaveTextAsync("PK1 lid");
        await Assertions.Expect(p.Locator("#scan-result .scan-count")).ToHaveTextAsync("1 of 3");
        await ScanAsync(p, "PK1-OTHER");
        await Assertions.Expect(p.Locator("#scan-result .alert.error")).ToContainTextAsync("PK1 other isn't on sales order");
        await Accessible(p);
        await ShotAsync(p, "pick-wrong");
        await ScanAsync(p, "PK1-JAR");
        await Assertions.Expect(p.Locator("#scan-result .alert.error")).ToContainTextAsync("All 2 of PK1 jar on this order are picked");
        await Assertions.Expect(p.GetByLabel("How many PK1 jar")).ToHaveValueAsync("2");
        Assert.True(await p.EvaluateAsync<bool>("() => window.stayed === true"), "The page was reloaded.");

        await p.GetByRole(AriaRole.Link, new() { Name = "Invoice what's picked" }).ClickAsync();
        await Assertions.Expect(p.Locator("#invoice")).ToContainTextAsync("The quantities picked by scanning are filled in");
        await Assertions.Expect(p.Locator("[name='qty:1']")).ToHaveValueAsync("2");
        await Assertions.Expect(p.Locator("[name='qty:2']")).ToHaveValueAsync("1");
        await Accessible(p);
        await ShotAsync(p, "pick-invoice");
        await p.GetByRole(AriaRole.Button, new() { Name = "Create invoice" }).ClickAsync();
        await p.WaitForURLAsync(u => u.Contains("/sales/invoices/", StringComparison.Ordinal));
        await page.AssertCleanAsync();
        Assert.Equal((7m, 8m), (await OnHand(jar), await OnHand(lid)));

        // What's left is offered again, from the order itself.
        await p.GotoAsync($"/sales/orders/{order.Id}", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await p.GetByRole(AriaRole.Button, new() { Name = "Pick by scanning" }).ClickAsync();
        await Assertions.Expect(p.Locator("#scan-result")).ToContainTextAsync("of 2");
        await page.AssertCleanAsync();
    }

    [BrowserFact]
    public async Task Products_are_scanned_onto_a_sale()
    {
        await Stocked("PK2 tile", "PK2-TILE", 50m, new ItemUnit("case", 12m, null, "PK2-CASE"));
        await Stocked("PK2 glue", "PK2-GLUE", 50m);
        await using var page = await app.SignedInAsync();
        var p = page.Page;
        await p.SetViewportSizeAsync(375, 800);
        foreach (var path in new[] { "/sales/invoices/new", "/sales/receipts/new", "/sales/estimates/new" })
        {
            await p.GotoAsync(path, new() { WaitUntil = WaitUntilState.NetworkIdle });
            // Tried until the page's connection answers: what's tapped before that only opens the box.
            await p.Locator(".scan-lines summary").ClickAsync();
            var said = p.Locator(".scan-lines [role=status]");
            for (var tries = 0; tries < 20 && !await p.Locator(".scan-lines > [role=alert] .alert.error").IsVisibleAsync(); tries++)
            {
                await ScanAsync(p, "PK2-NOBODY");
                await p.WaitForTimeoutAsync(500);
            }

            await Assertions.Expect(p.Locator(".scan-lines > [role=alert] .alert.error")).ToContainTextAsync("PK2-NOBODY");

            // As fast as a scanner types them.
            foreach (var code in new[] { "PK2-TILE", "PK2-TILE", "PK2-GLUE", "PK2-TILE", "PK2-CASE" })
                await ScanAsync(p, code);
            await Assertions.Expect(said).ToContainTextAsync("PK2 tile × 1 case");
            await Assertions.Expect(p.Locator("input[aria-label='Quantity']")).ToHaveCountAsync(4);
            Assert.Equal(["3", "1", "1"], (await p.Locator("input[aria-label='Quantity']").EvaluateAllAsync<string[]>("boxes => boxes.map(b => b.value)")).Take(3).ToArray());
            await Assertions.Expect(p.Locator("select.unit").Nth(1)).ToHaveValueAsync("case");
            await Assertions.Expect(p.Locator("tfoot")).ToContainTextAsync("80.00");
            await Assertions.Expect(p.Locator("#scan-code")).ToBeFocusedAsync();
            Assert.EndsWith(path, new Uri(p.Url).AbsolutePath, StringComparison.Ordinal);
            await Accessible(p);
            await ShotAsync(p, "sell-" + path.Split('/')[2]);
        }

        await page.AssertCleanAsync();
    }

    [BrowserFact]
    public async Task A_code_two_products_have_is_asked_about_and_later_scans_wait()
    {
        await Stocked("PK4 red", "012345678905", 50m);
        var blue = await Stocked("PK4 blue", "PK4-BLUE", 50m);
        // The same number written as an EAN: refused today, but companies have such pairs from before it was.
        await app.InScope(sp => sp.GetRequiredService<OpenBookDbContext>().Items.Where(i => i.Id == blue.Id).ExecuteUpdateAsync(u => u.SetProperty(i => i.Barcode, "0012345678905")));
        await Stocked("PK4 cup", "PK4-CUP", 50m);
        await using var page = await app.SignedInAsync();
        var p = page.Page;
        await p.GotoAsync("/sales/receipts/new", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await p.Locator(".scan-lines summary").ClickAsync();
        var choices = p.Locator(".scan-lines > .actions button", new() { HasText = "PK4" });
        for (var tries = 0; tries < 20 && !await p.Locator(".scan-lines > [role=alert] .alert.error").IsVisibleAsync(); tries++)
        {
            await ScanAsync(p, "PK4-NOBODY");
            await p.WaitForTimeoutAsync(500);
        }

        // Neither is written this way, so neither wins.
        await ScanAsync(p, "00012345678905");
        await ScanAsync(p, "PK4-CUP");
        await Assertions.Expect(choices).ToHaveCountAsync(2);
        await p.GetByRole(AriaRole.Button, new() { Name = "PK4 blue", Exact = true }).ClickAsync();
        await Assertions.Expect(p.Locator(".scan-lines > [role=status]")).ToContainTextAsync("PK4 cup × 1");
        await Assertions.Expect(p.Locator("input[aria-label='Quantity']")).ToHaveCountAsync(3);
        await page.AssertCleanAsync();
    }

    [BrowserFact]
    public async Task Someone_who_doesnt_see_list_prices_isnt_told_them_by_scanning()
    {
        var tile = await Stocked("PK3 tile", "PK3-TILE", 50m);
        await app.InScope(async sp =>
        {
            // A rule for everyone, so the line has an automatic price and with it a note that names the list price to others.
            await sp.GetRequiredService<PricingService>().CreateRuleAsync(new PriceRuleDetails("PK3 offer", PriceAdjustment.Percent, -20m, [tile.Id]));
            var set = await sp.GetRequiredService<PermissionSetService>().CreateAsync("PK3 prices hidden", null,
                new Dictionary<string, UserRole> { ["sales"] = UserRole.Standard }, hideListPrice: true);
            var user = await sp.GetRequiredService<UserService>().CreateAsync("pk3hider", BrowserApp.Password, UserRole.ViewOnly);
            return await sp.GetRequiredService<UserService>().AssignPermissionSetAsync(user.Id, set.Id);
        });
        foreach (var hidden in new[] { false, true })
        {
            await using var page = hidden ? await app.OpenAsync() : await app.SignedInAsync();
            var p = page.Page;
            if (hidden)
            {
                await p.GotoAsync("/login");
                await p.Locator("#username").FillAsync("pk3hider");
                await p.Locator("#password").FillAsync(BrowserApp.Password);
                await p.GetByRole(AriaRole.Button, new() { Name = "Sign in", Exact = true }).ClickAsync();
                await p.WaitForURLAsync(u => !u.Contains("/login", StringComparison.Ordinal));
            }

            await p.GotoAsync("/sales/invoices/new", new() { WaitUntil = WaitUntilState.NetworkIdle });
            await p.Locator(".scan-lines summary").ClickAsync();
            var said = p.Locator(".scan-lines > [role=status]");
            for (var tries = 0; tries < 20 && !(await said.InnerTextAsync()).Contains("PK3 tile", StringComparison.Ordinal); tries++)
            {
                await ScanAsync(p, "PK3-TILE");
                await p.WaitForTimeoutAsync(500);
            }

            var note = p.Locator(".price-note").First;
            await Assertions.Expect(note).ToContainTextAsync("PK3 offer");
            Assert.Equal(!hidden, (await note.InnerTextAsync()).Contains("List 5.00", StringComparison.Ordinal));
            Assert.DoesNotContain("5.00", await p.Locator(".scan-lines").InnerTextAsync(), StringComparison.Ordinal);
        }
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
