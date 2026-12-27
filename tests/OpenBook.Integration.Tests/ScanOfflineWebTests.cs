using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Accounts;
using OpenBook.Application.Capture;
using OpenBook.Application.Companies;
using OpenBook.Application.Inventory;
using OpenBook.Application.Sales;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Companies;
using OpenBook.Domain.Inventory;
using OpenBook.Domain.Sales;

namespace OpenBook.Integration.Tests;

// The API a phone uses to go on scanning without a connection (L25 I6) and scanning lots on the pages.
public sealed partial class SalespersonAccessGapsTests
{
    private async Task<(Item Item, ScanSession Count)> CountGoingOnAsync(string barcode, ItemTracking tracking)
    {
        var income = (await In(sp => sp.GetRequiredService<AccountService>().GetChartAsync())).Ordered(includeInactive: false).Select(a => a.Account).First(a => a.Type == AccountType.Income);
        var item = await In(sp => sp.GetRequiredService<ItemService>().CreateAsync(new ItemDetails("Offline " + barcode, ItemType.Inventory, income.Id, 6543.21m, PurchaseCost: 3456.78m, Barcode: barcode, Tracking: tracking)));
        return (item, await In(sp => sp.GetRequiredService<ScanStockService>().StartAsync(new StartStockScanCommand(ScanPurpose.Count))));
    }

    [Fact]
    public async Task A_phone_without_a_connection_gets_names_only_and_sends_its_scans_by_the_same_rules()
    {
        var (item, count) = await CountGoingOnAsync("OFF-1", ItemTracking.Lot);
        await UserWithSetAsync("off-warehouse", new() { ["inventory"] = UserRole.Standard });
        await UserWithSetAsync("off-reader", new() { ["inventory"] = UserRole.ViewOnly });
        await UserWithSetAsync("off-buyer", new() { ["purchases"] = UserRole.Standard });
        var phone = await SignInAsync("off-warehouse");

        // Inventory access is enough to register the phone.
        using var registered = await phone.PostAsync("/api/inventory/scan/devices", Json("{\"name\":\"Phone\"}"));
        Assert.Equal(HttpStatusCode.Created, registered.StatusCode);
        var device = JsonDocument.Parse(await registered.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetGuid();
        var text = await phone.GetStringAsync($"/api/inventory/scan/lists?device={device}");
        var lists = JsonDocument.Parse(text).RootElement;
        Assert.Equal("off-warehouse", lists.GetProperty("me").GetString());
        Assert.Contains(lists.GetProperty("sessions").EnumerateArray(), s => s.GetProperty("id").GetGuid() == count.Id && s.GetProperty("purpose").GetString() == "Count");
        var product = lists.GetProperty("products").EnumerateArray().Single(p => p.GetProperty("id").GetGuid() == item.Id);
        Assert.Equal("Lot", product.GetProperty("tracking").GetString());
        Assert.DoesNotContain("6543", text, StringComparison.Ordinal);
        Assert.DoesNotContain("3456", text, StringComparison.Ordinal);

        var now = DateTimeOffset.UtcNow.ToString("O");
        var (good, asks) = (Guid.NewGuid(), Guid.NewGuid());
        var body = $$"""{"deviceId":"{{device}}","now":"{{now}}","scans":[{"id":"{{good}}","sessionId":"{{count.Id}}","code":"OFF-1","at":"{{now}}","lot":"L-1","name":"kept on the phone"},{"id":"{{asks}}","sessionId":"{{count.Id}}","code":"OFF-1","at":"{{now}}"}]}""";
        for (var time = 0; time < 2; time++)
        {
            using var sent = await phone.PostAsync("/api/inventory/scan/entries", Json(body));
            var outcomes = JsonDocument.Parse(await sent.Content.ReadAsStringAsync()).RootElement.EnumerateArray().Select(o => (o.GetProperty("id").GetGuid(), o.GetProperty("status").GetString())).ToList();
            Assert.Equal([(good, "Added"), (asks, "Lot")], outcomes);
        }

        var view = await In(sp => sp.GetRequiredService<ScanStockService>().GetAsync(count.Id));
        Assert.Equal(1m, view!.RowOf(item.Id, "L-1")!.Scanned);
        // The scan is in the name of whoever made it.
        Assert.Equal("off-warehouse", (await In(sp => sp.GetRequiredService<IScanStore>().ListEntriesAsync(count.Id, default))).Single(e => e.Id == good).By);

        // Their own phone is listed for them to remove, though they've no other use for Capture.
        Assert.Contains("Phone", await phone.GetStringAsync("/capture"), StringComparison.Ordinal);

        // Looking isn't scanning; someone without inventory gets neither.
        Assert.Equal(HttpStatusCode.Forbidden, (await (await SignInAsync("off-reader")).PostAsync("/api/inventory/scan/entries", Json(body))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await (await SignInAsync("off-buyer")).GetAsync("/api/inventory/scan/lists")).StatusCode);
        // Another person on the same phone registers it for themselves; one whose access was removed is told to clear it.
        var owner = await SignInAsync("owner");
        Assert.Equal(HttpStatusCode.Conflict, (await owner.GetAsync($"/api/inventory/scan/lists?device={device}")).StatusCode);
        await In(async sp => { await sp.GetRequiredService<CaptureService>().RevokeDeviceAsync(device, null); return true; });
        // It's signed out with it, and still told so if someone signs in there again.
        Assert.Equal(HttpStatusCode.Unauthorized, (await phone.PostAsync("/api/inventory/scan/entries", Json(body))).StatusCode);
        phone = await SignInAsync("off-warehouse");
        Assert.Equal(HttpStatusCode.Gone, (await phone.GetAsync($"/api/inventory/scan/lists?device={device}")).StatusCode);
        Assert.Equal(HttpStatusCode.Gone, (await phone.PostAsync("/api/inventory/scan/entries", Json(body))).StatusCode);
    }

    [Fact]
    public async Task The_page_asks_for_a_lot_and_counts_each_one_and_a_label_is_looked_up_with_its_lot()
    {
        var (item, count) = await CountGoingOnAsync("08412345678905", ItemTracking.Lot);
        await In(sp => sp.GetRequiredService<InventoryAdjustmentService>().CreateAsync(new(new DateOnly(2026, 3, 1), [new(item.Id, 7m, 3m, Lots: "L-1 x 5; L-2 x 2")])));
        var owner = await SignInAsync("owner");
        var path = $"/inventory/scanning/{count.Id}";
        var page = await owner.GetStringAsync(path);
        async Task<string> ScanAsync(params (string Name, string Value)[] fields)
        {
            using var answer = await owner.PostAsync(path + "/scan", new FormUrlEncodedContent(fields.Select(f => new KeyValuePair<string, string>(f.Name, f.Value))
                .Append(new("__RequestVerificationToken", WebUtility.HtmlDecode(Token().Match(page).Groups[1].Value))).Append(new("entry", Guid.NewGuid().ToString()))));
            Assert.Equal(HttpStatusCode.Redirect, answer.StatusCode);
            return WebUtility.HtmlDecode(await owner.GetStringAsync(answer.Headers.Location));
        }

        var asked = await ScanAsync(("code", "08412345678905"));
        Assert.Contains("data-scan-lot", asked, StringComparison.Ordinal);
        Assert.Contains("Lot number", asked, StringComparison.Ordinal);
        // The person counting isn't told what the books have.
        Assert.DoesNotContain("value=\"L-2\"", asked, StringComparison.Ordinal);
        var added = await ScanAsync(("code", "08412345678905"), ("item", item.Id.ToString()), ("lot", "L-1"));
        Assert.Contains("L-1", added, StringComparison.Ordinal);
        Assert.DoesNotContain("data-scan-lot", added, StringComparison.Ordinal);
        Assert.Contains("L-2", await ScanAsync(("code", "(01)08412345678905(17)290331(10)L-2")), StringComparison.Ordinal);

        var looked = WebUtility.HtmlDecode(await owner.GetStringAsync("/inventory/scan?code=" + Uri.EscapeDataString("(01)08412345678905(17)290331(10)L-2")));
        Assert.Contains("Lot L-2", looked, StringComparison.Ordinal);
        Assert.Contains("2 of it on hand", looked, StringComparison.Ordinal);
        Assert.Contains("7 on hand", looked, StringComparison.Ordinal);
        Assert.Contains("That's a lot or serial number", WebUtility.HtmlDecode(await owner.GetStringAsync("/inventory/scan?code=" + Uri.EscapeDataString("(10)L-2"))), StringComparison.Ordinal);
    }
}
