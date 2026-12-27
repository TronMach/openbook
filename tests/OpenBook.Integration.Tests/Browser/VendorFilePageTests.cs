using System.Text;
using Deque.AxeCore.Commons;
using Deque.AxeCore.Playwright;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using OpenBook.Application.Purchases;
using OpenBook.Application.Sales;
using OpenBook.Domain.Purchases;
using OpenBook.Domain.Sales;

namespace OpenBook.Integration.Tests.Browser;

/// <summary>A vendor's CSV file from the inbox to products (L25 I3): choosing its columns, making what's new, and the next file read by itself.</summary>
[Collection(BrowserGroup.Name)]
public sealed class VendorFilePageTests(BrowserApp app)
{
    private static async Task UploadAsync(IPage p, string name, string csv)
    {
        await p.GotoAsync("/documents");
        await p.Locator("input[type=file][accept*='.csv']").First.SetInputFilesAsync(new FilePayload { Name = name, MimeType = "text/csv", Buffer = Encoding.UTF8.GetBytes(csv) });
        await p.Locator("form[action='/documents/upload'] button[type=submit]").First.ClickAsync();
        await p.WaitForURLAsync(u => !u.EndsWith("/documents", StringComparison.Ordinal));
    }

    [BrowserFact]
    public async Task Columns_are_chosen_once_and_new_products_made_from_the_lines()
    {
        await app.InScope(sp => sp.GetRequiredService<VendorService>().CreateAsync(new VendorDetails("VF Supply")));
        await using var page = await app.SignedInAsync();
        var p = page.Page;
        await p.SetViewportSizeAsync(375, 800);
        await UploadAsync(p, "vf-1.csv", "VF Supply price file\nRef,What,Num,Per,Each Cost\nVF-1,VF vase,2,CS,30\nVF-2,VF jug,1,EA,4\n");

        await Assertions.Expect(p.GetByRole(AriaRole.Heading, new() { Name = "Choose the columns" })).ToBeVisibleAsync();
        await Accessible(p);
        await ShotAsync(p, "columns");
        foreach (var (field, column) in new[] { ("code", "Ref"), ("description", "What"), ("quantity", "Num"), ("unit", "Per"), ("cost", "Each Cost") })
            await p.Locator($"#col-{field}").SelectOptionAsync(new SelectOptionValue { Label = column });
        await p.Locator("#vendorId").SelectOptionAsync(new SelectOptionValue { Label = "VF Supply" }, new() { Force = true });
        await p.GetByRole(AriaRole.Button, new() { Name = "Read the file" }).ClickAsync();

        await Assertions.Expect(p.GetByText("Read by the columns you chose.")).ToBeVisibleAsync();
        await Assertions.Expect(p.GetByLabel("Unit, line 1", new() { Exact = true })).ToHaveValueAsync("CS");
        await Accessible(p);
        await ShotAsync(p, "review");
        await p.GetByRole(AriaRole.Link, new() { Name = "Make products…" }).ClickAsync();

        await Assertions.Expect(p.GetByRole(AriaRole.Heading, new() { Name = "Make products", Exact = true })).ToBeVisibleAsync();
        await Accessible(p);
        await p.GetByLabel("How many in one case, line 1").FillAsync("6");
        await p.GetByLabel("Markup on cost (%)").FillAsync("100");
        await ShotAsync(p, "products");
        await p.GetByRole(AriaRole.Button, new() { Name = "Make these products" }).ClickAsync();
        await Assertions.Expect(p.GetByText("2 products were made and put on their lines.")).ToBeVisibleAsync();
        await Assertions.Expect(p.Locator("#new-products")).ToHaveCountAsync(0);

        var items = await app.InScope(sp => sp.GetRequiredService<ItemService>().ListAsync());
        var vase = items.Single(i => i.Name == "VF vase");
        Assert.Equal((5m, 10m, 6m), (vase.PurchaseCost, vase.Rate, vase.Units.Single().Factor));

        // The vendor's next file goes straight to its lines.
        await UploadAsync(p, "vf-2.csv", "VF Supply price file\nRef,What,Num,Per,Each Cost\nVF-2,VF jug,9,EA,4\n");
        Assert.DoesNotContain("/columns", p.Url, StringComparison.Ordinal);
        await Assertions.Expect(p.GetByLabel("Quantity, line 1", new() { Exact = true })).ToHaveValueAsync("9");
        await page.AssertCleanAsync();
    }

    private static async Task ShotAsync(IPage p, string name)
    {
        if (Environment.GetEnvironmentVariable("OPENBOOK_TEST_SHOTS") is { Length: > 0 } folder)
            await p.ScreenshotAsync(new() { Path = Path.Combine(folder, "vf-" + name + ".png"), FullPage = true });
    }

    private static async Task Accessible(IPage p)
    {
        // A page just gone to shows its heading before its style sheet is in, and every link is then a line of plain text.
        await p.WaitForLoadStateAsync(LoadState.Load);
        var axe = await p.RunAxe(new AxeRunOptions { RunOnly = new RunOnlyOptions { Type = "tag", Values = ["wcag2a", "wcag2aa", "wcag21a", "wcag21aa", "wcag22aa", "best-practice"] } });
        Assert.True(axe.Violations.Length == 0, string.Join(Environment.NewLine, axe.Violations.Select(v => $"{v.Id}: {string.Join(" | ", v.Nodes.Select(n => n.Html))}")));
        Assert.True(await p.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= document.documentElement.clientWidth"), "The page scrolls sideways at 375px.");
    }
}
