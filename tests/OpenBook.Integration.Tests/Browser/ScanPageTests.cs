using System.Globalization;
using System.Text;
using Deque.AxeCore.Commons;
using Deque.AxeCore.Playwright;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using OpenBook.Application.Accounts;
using OpenBook.Application.Inventory;
using OpenBook.Application.Sales;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Sales;

namespace OpenBook.Integration.Tests.Browser;

/// <summary>
/// The Scan page (L25 I1): looking codes up as a barcode scanner types them, putting an unknown one on a product, and the
/// camera, which the browser plays from a made-up video of one of our own labels.
/// </summary>
[Collection(BrowserGroup.Name)]
public sealed class ScanPageTests(BrowserApp app)
{
    private Task<Item> Create(string name, string? barcode = null, params ItemUnit[] units) => app.InScope(async sp =>
    {
        var accounts = sp.GetRequiredService<AccountService>();
        var income = (await accounts.GetChartAsync()).Ordered(includeInactive: false).Select(a => a.Account).FirstOrDefault(a => a.Type == AccountType.Income)
            ?? await accounts.CreateUsualAsync(new CreateAccountCommand("Sales", AccountType.Income));
        return await sp.GetRequiredService<ItemService>().CreateAsync(new ItemDetails(name, ItemType.Inventory, income.Id, 5m, PurchaseCost: 3.21m, Barcode: barcode, Units: units));
    });

    private static async Task ScanAsync(IPage p, string code)
    {
        // Before scan.js is in, the form is sent as a page of its own.
        await p.WaitForLoadStateAsync(LoadState.Load);
        await p.Locator("#scan-code").FillAsync(code);
        await p.Keyboard.PressAsync("Enter");
    }

    [BrowserFact]
    public async Task A_scanned_code_is_looked_up_in_place_without_its_cost()
    {
        var mug = await Create("Scan mug", "036000291452", new ItemUnit("case", 12m, null, "SCAN-CASE"));
        await app.InScope(sp => sp.GetRequiredService<InventoryAdjustmentService>().CreateAsync(new(new DateOnly(2026, 3, 1), [new(mug.Id, 1234m, 3.21m)])));
        await using var page = await app.SignedInAsync();
        var p = page.Page;
        await p.SetViewportSizeAsync(375, 800);
        await p.GotoAsync("/inventory/scan", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await p.EvaluateAsync("() => { window.stayed = true; }");

        // The scanner sends the 13-digit form of the 12 digits on the item.
        await ScanAsync(p, "0036000291452");
        var result = p.Locator("#scan-result");
        await Assertions.Expect(result.Locator("h2")).ToHaveTextAsync("Scan mug");
        await Assertions.Expect(result).ToContainTextAsync("1,234 on hand");
        Assert.DoesNotContain("3.21", await result.InnerTextAsync(), StringComparison.Ordinal);
        await Accessible(p);

        await ScanAsync(p, "scan-case");
        await Assertions.Expect(result).ToContainTextAsync("This is the code on a case of 12.");
        Assert.True(await p.EvaluateAsync<bool>("() => window.stayed === true"), "The page was reloaded.");
        Assert.Contains("code=scan-case", p.Url, StringComparison.Ordinal);
        await page.AssertCleanAsync();
    }

    [BrowserFact]
    public async Task An_unknown_code_is_put_on_a_product_or_starts_a_new_one()
    {
        await Create("Scan bowl", "SCAN-BOWL", new ItemUnit("crate", 6m));
        await using var page = await app.SignedInAsync();
        var p = page.Page;
        await p.SetViewportSizeAsync(375, 800);
        await p.GotoAsync("/inventory/scan", new() { WaitUntil = WaitUntilState.NetworkIdle });

        await ScanAsync(p, "NEW/1 A");
        await Assertions.Expect(p.Locator("#scan-result h2")).ToHaveTextAsync("No product has this barcode");
        await Accessible(p);
        // The product's picker came with the answer and still searches.
        await p.GetByRole(AriaRole.Combobox, new() { Name = "It's a product we have" }).FillAsync("scan bo");
        await p.GetByRole(AriaRole.Option, new() { Name = "Scan bowl" }).ClickAsync();
        await p.GetByRole(AriaRole.Button, new() { Name = "Continue" }).ClickAsync();
        await p.Locator("#scan-unit").SelectOptionAsync("crate");
        await p.GetByRole(AriaRole.Button, new() { Name = "Add the barcode" }).ClickAsync();
        await Assertions.Expect(p.Locator("#scan-result")).ToContainTextAsync("Added the barcode to Scan bowl.");
        await Assertions.Expect(p.Locator("#scan-result")).ToContainTextAsync("This is the code on a crate of 6.");

        await ScanAsync(p, "NEW-2");
        await p.GetByRole(AriaRole.Link, new() { Name = "New product" }).ClickAsync();
        await Assertions.Expect(p.Locator("#barcode")).ToHaveValueAsync("NEW-2");
        await p.Locator("#name").FillAsync("Scan plate");
        await p.Locator("form:has(#name) button[type=submit]").First.ClickAsync();
        await Assertions.Expect(p.Locator("#scan-result h2")).ToHaveTextAsync("Scan plate");
        await Assertions.Expect(p.Locator("#scan-result")).ToContainTextAsync("0 on hand");
        await page.AssertCleanAsync();
    }

    [BrowserFact]
    public async Task Scanning_a_case_on_a_line_puts_the_line_in_cases()
    {
        await Create("Scan tile", "TILE-1", new ItemUnit("case", 12m, null, "TILE-CASE"));
        await using var page = await app.SignedInAsync();
        var p = page.Page;
        foreach (var path in new[] { "/sales/invoices/new", "/purchases/bills/new", "/purchases/orders/new" })
        {
            await p.GotoAsync(path);
            var item = p.Locator("input[aria-label='Inventory item'], input[aria-label='Product or service']").First;
            await BrowserTests.PickAsync(p, item, "tile-case", "Scan tile");
            var unit = p.Locator("select.unit").First;
            await Assertions.Expect(unit).ToHaveValueAsync("case", new() { Timeout = 20_000 });
            // A choice sends the cursor on to the quantity, up to a second later (linegrid.js): going back to the box before
            // that would have it taken away, and the list closed, in the middle of the next code.
            try
            {
                await Assertions.Expect(p.Locator("[data-after-pick]:focus")).ToHaveCountAsync(1, new() { Timeout = 2000 });
            }
            catch (PlaywrightException)
            {
                // It stays where it is when the server took longer than that.
            }

            // The single's own code, on the same line, puts it back.
            await BrowserTests.OpenPickerAsync(p, item);
            await item.FillAsync("TILE-1");
            await Assertions.Expect(p.Locator($"#{await item.GetAttributeAsync("aria-controls")} .search-option.active")).ToContainTextAsync("Scan tile", new() { Timeout = 20_000 });
            await item.PressAsync("Enter");
            await Assertions.Expect(unit).ToHaveValueAsync("", new() { Timeout = 20_000 });
        }

        await page.AssertCleanAsync();
    }

    [BrowserFact]
    public async Task The_camera_reads_a_label_with_the_reader_this_server_ships()
    {
        await Create("Scan camera mug", "OB-CAM-1");
        var folder = Directory.CreateTempSubdirectory("openbook-camera-").FullName;
        try
        {
            var video = Path.Combine(folder, "label.y4m");
            await File.WriteAllBytesAsync(video, LabelVideo("OB-CAM-1"));
            await using var page = await app.SignedInWithCameraAsync(video);
            var p = page.Page;
            var requests = new List<string>();
            p.Request += (_, r) => { lock (requests) requests.Add(r.Url); };
            await p.GotoAsync("/inventory/scan", new() { WaitUntil = WaitUntilState.NetworkIdle });
            var use = p.GetByRole(AriaRole.Button, new() { Name = "Use the camera" });
            var stop = p.GetByRole(AriaRole.Button, new() { Name = "Stop the camera" });
            await Assertions.Expect(stop).ToBeHiddenAsync();
            await use.ClickAsync();
            await Assertions.Expect(p.Locator("#scan-result h2")).ToHaveTextAsync("Scan camera mug", new() { Timeout = 30_000 });

            await Assertions.Expect(use).ToBeHiddenAsync();
            await Assertions.Expect(stop).ToBeFocusedAsync();

            // Held still, it's one scan; and nothing came from anywhere else.
            await p.WaitForTimeoutAsync(2000);
            lock (requests)
            {
                Assert.Single(requests, r => r.Contains("scan?code=", StringComparison.Ordinal));
                Assert.Contains(requests, r => r.Contains(".wasm", StringComparison.Ordinal));
                Assert.All(requests, r => Assert.True(r.StartsWith(app.Address, StringComparison.Ordinal) || r.StartsWith("data:", StringComparison.Ordinal) || r.StartsWith("blob:", StringComparison.Ordinal), r));
            }

            await stop.ClickAsync();
            await Assertions.Expect(use).ToBeFocusedAsync();
            await Assertions.Expect(p.Locator("[data-scan-view]")).ToBeHiddenAsync();
            Assert.True(await p.EvaluateAsync<bool>("() => document.querySelector('[data-scan-view] video').srcObject === null"));
            await page.AssertCleanAsync();
        }
        finally
        {
            TestFolder.Delete(folder);
        }
    }

    private static async Task Accessible(IPage p)
    {
        // A page just gone to shows its heading before its style sheet is in, and every link is then a line of plain text.
        await p.WaitForLoadStateAsync(LoadState.Load);
        var axe = await p.RunAxe(new AxeRunOptions { RunOnly = new RunOnlyOptions { Type = "tag", Values = ["wcag2a", "wcag2aa", "wcag21a", "wcag21aa", "wcag22aa", "best-practice"] } });
        Assert.True(axe.Violations.Length == 0, string.Join(Environment.NewLine, axe.Violations.Select(v => $"{v.Id}: {string.Join(" | ", v.Nodes.Select(n => n.Html))}")));
        Assert.True(await p.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= document.documentElement.clientWidth"), "The page scrolls sideways at 375px.");
    }

    /// <summary>Three frames of a Code 128 label, black on white, as an uncompressed video Chromium plays for its camera.</summary>
    private static byte[] LabelVideo(string code)
    {
        const int width = 1280, height = 720, module = 5;
        var row = Enumerable.Repeat((byte)235, width).ToArray();
        var modules = Code128.Modules(code);
        var x = (width - modules.Sum() * module) / 2;
        for (var i = 0; i < modules.Count; i++)
        {
            if (i % 2 == 0)
                row.AsSpan(x, modules[i] * module).Fill(16);
            x += modules[i] * module;
        }

        using var video = new MemoryStream();
        video.Write(Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"YUV4MPEG2 W{width} H{height} F10:1 Ip A1:1 C420mpeg2\n")));
        var white = Enumerable.Repeat((byte)235, width).ToArray();
        var gray = Enumerable.Repeat((byte)128, width * height / 2).ToArray();
        for (var frame = 0; frame < 3; frame++)
        {
            video.Write("FRAME\n"u8);
            for (var y = 0; y < height; y++)
                video.Write(y is > 220 and < 500 ? row : white);
            video.Write(gray);
        }

        return video.ToArray();
    }
}
