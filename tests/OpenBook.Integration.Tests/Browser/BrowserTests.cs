using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using OpenBook.Application.Accounts;
using OpenBook.Application.Sales;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Sales;
using OpenBook.Infrastructure.Persistence;

namespace OpenBook.Integration.Tests.Browser;

/// <summary>
/// OpenBook in a real browser: the pages' own scripts (shortcuts.js, searchselect.js, the theme), the interactive
/// forms over their circuit, and the static forms' guards. Every test also fails on any script error, console error
/// or failed request on the pages it opened. The tests share one company, so each makes its own records.
/// </summary>
[Collection(BrowserGroup.Name)]
public sealed partial class BrowserTests(BrowserApp app)
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);
    private static readonly float Slow = (float)Wait.TotalMilliseconds;

    [BrowserFact]
    public async Task Signing_in_through_the_page_reaches_home()
    {
        await using var page = await app.SignedInAsync();

        Assert.Equal(app.Address + "/", page.Page.Url);
        await Assertions.Expect(page.Page.Locator("h1").First).ToBeVisibleAsync();
        await page.AssertCleanAsync();
    }

    [BrowserFact]
    public async Task Everyday_pages_open_without_script_errors()
    {
        await using var page = await app.SignedInAsync();
        string[] paths =
        [
            "/", "/sales", "/sales/invoices/new", "/sales/receipts/new", "/customers", "/customers/center", "/purchases",
            "/purchases/bills/new", "/banking", "/accounts", "/journal/new", "/reports", "/reports/balance-sheet",
            "/dashboard", "/accountant/check", "/settings", "/settings/forms", "/help", "/capture", "/search?q=acme",
        ];
        foreach (var path in paths)
        {
            var response = await page.Page.GotoAsync(path, new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
            Assert.True(response?.Ok, $"{path} answered {response?.Status}");
            Assert.DoesNotContain("/login", page.Page.Url, StringComparison.Ordinal);
        }

        await page.AssertCleanAsync();
    }

    [BrowserFact]
    public async Task Keyboard_shortcuts_search_show_help_and_go_places()
    {
        await using var page = await app.SignedInAsync();
        var p = page.Page;

        // "/" opens Go to, the top bar's one box since the first-look review (2026-12-21).
        await p.Keyboard.PressAsync("/");
        await Assertions.Expect(p.Locator("dialog#goto-box")).ToBeVisibleAsync();
        await p.Keyboard.PressAsync("Escape");
        await Assertions.Expect(p.Locator("dialog#goto-box")).ToBeHiddenAsync();

        await p.Locator("body").ClickAsync(new LocatorClickOptions { Position = new Position { X = 5, Y = 5 } });
        await p.Keyboard.PressAsync("Shift+Slash");
        await Assertions.Expect(p.Locator("dialog#shortcut-help")).ToBeVisibleAsync();
        await p.Keyboard.PressAsync("Escape");
        await Assertions.Expect(p.Locator("dialog#shortcut-help")).ToBeHiddenAsync();

        await PressPairAsync(p, "g", "s");
        await p.WaitForURLAsync(new Regex("/sales$"));
        await page.AssertCleanAsync();
    }

    // Fingers leave a moment between two keys; without one it reads as dictated words, which go nowhere.
    private static async Task PressPairAsync(IPage page, string first, string second)
    {
        await page.Keyboard.PressAsync(first);
        await page.WaitForTimeoutAsync(100);
        await page.Keyboard.PressAsync(second);
    }

    [BrowserFact]
    public async Task Dictated_words_go_nowhere_and_single_keys_can_be_turned_off()
    {
        await using var page = await app.SignedInAsync();
        var p = page.Page;
        await p.GotoAsync("/customers", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await p.Locator("main h1").First.ClickAsync();
        foreach (var word in new[] { "invoice", "next", "cancel", "agree" })
        {
            await p.Keyboard.TypeAsync(word);
            await p.WaitForTimeoutAsync(700);
        }

        Assert.EndsWith("/customers", p.Url, StringComparison.Ordinal);

        await p.GotoAsync("/shortcuts", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        var keys = p.GetByLabel("Single-key shortcuts");
        await Assertions.Expect(keys).ToBeCheckedAsync();
        await keys.UncheckAsync();
        await p.Locator("main h1").First.ClickAsync();
        await PressPairAsync(p, "g", "s");
        await p.WaitForTimeoutAsync(700);
        Assert.EndsWith("/shortcuts", p.Url, StringComparison.Ordinal);
        await p.ReloadAsync(new PageReloadOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await Assertions.Expect(keys).Not.ToBeCheckedAsync();
        await keys.CheckAsync();
        await p.Locator("main h1").First.ClickAsync();
        await PressPairAsync(p, "g", "s");
        await p.WaitForURLAsync(new Regex("/sales$"), new() { Timeout = Slow });
        await page.AssertCleanAsync();
    }

    [BrowserFact]
    public async Task Links_to_a_part_of_the_page_open_it_and_take_the_focus_there()
    {
        var invoice = await app.InScope(async sp =>
        {
            var item = await sp.GetRequiredService<ItemService>().CreateQuickAsync($"Loaf {Guid.NewGuid():N}", ItemType.NonInventory, 8m, false, null);
            var customer = await sp.GetRequiredService<CustomerService>().CreateAsync(new CustomerDetails($"Rosa {Guid.NewGuid():N}"));
            return (await sp.GetRequiredService<InvoiceService>().CreateAsync(new CreateInvoiceCommand(customer.Id, DateOnly.FromDateTime(DateTime.Today), [new SalesLineDraft(item.Id, null, 1m, 8m)]))).Id;
        });
        await using var page = await app.SignedInAsync();
        var p = page.Page;
        await p.GotoAsync($"/sales/invoices/{invoice}", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await p.Locator("details.page-menu summary").Filter(new() { HasTextRegex = new Regex("More") }).First.ClickAsync();
        await p.GetByRole(AriaRole.Link, new() { Name = "Void this invoice" }).ClickAsync();
        await Assertions.Expect(p.Locator("details#void")).ToHaveAttributeAsync("open", "", new() { Timeout = Slow });
        await Assertions.Expect(p.Locator("details#void > summary")).ToBeFocusedAsync();
        Assert.EndsWith($"/sales/invoices/{invoice}#void", p.Url, StringComparison.Ordinal);

        await p.Locator(".skip-link").FocusAsync();
        await p.Keyboard.PressAsync("Enter");
        await Assertions.Expect(p.Locator("#main")).ToBeFocusedAsync(new() { Timeout = Slow });
        Assert.EndsWith($"/sales/invoices/{invoice}#main", p.Url, StringComparison.Ordinal);
        await page.AssertCleanAsync();
    }

    [BrowserFact]
    public async Task A_click_beside_a_tick_box_in_its_cell_ticks_it()
    {
        await app.InScope(sp => sp.GetRequiredService<ItemService>().CreateQuickAsync($"Loaf {Guid.NewGuid():N}", ItemType.NonInventory, 8m, false, null));
        await using var page = await app.SignedInAsync();
        var p = page.Page;
        await p.GotoAsync("/items", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        var box = p.Locator("td.select-col input[type=checkbox]").First;
        var size = await box.BoundingBoxAsync();
        Assert.True(size!.Width >= 24 && size.Height >= 24, $"{size.Width} by {size.Height}");
        await p.Locator("td.select-col").First.ClickAsync(new LocatorClickOptions { Position = new Position { X = 2, Y = 2 } });
        await Assertions.Expect(box).ToBeCheckedAsync();
        await box.ClickAsync();
        await Assertions.Expect(box).Not.ToBeCheckedAsync();
        await page.AssertCleanAsync();
    }

    [BrowserFact]
    public async Task The_boxes_on_the_settings_page_jump_to_their_group_and_follow_the_search()
    {
        await using var page = await app.SignedInAsync();
        var p = page.Page;
        await p.GotoAsync("/settings", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });

        // The last group starts below the screen; its box brings it into view and stays on the page.
        var last = p.Locator("section.settings-section").Last;
        await Assertions.Expect(last).Not.ToBeInViewportAsync();
        await p.Locator(".settings-jump a").Last.ClickAsync();
        await Assertions.Expect(last).ToBeInViewportAsync(new LocatorAssertionsToBeInViewportOptions { Timeout = Slow });
        Assert.Matches(new Regex("/settings#settings-[a-z]+$"), p.Url);

        // A search that leaves groups empty hides their boxes too.
        await p.Locator("#settings-filter").FillAsync("backup");
        const string Matching = """
            [...document.querySelectorAll('.settings-jump a')].every(a => a.hidden === document.getElementById(a.dataset.filterJump).hidden)
            && [...document.querySelectorAll('.settings-jump a')].some(a => a.hidden)
            && [...document.querySelectorAll('.settings-jump a')].some(a => !a.hidden)
            """;
        Assert.True(await p.EvaluateAsync<bool>(Matching));
        await p.Locator("#settings-filter").FillAsync("");
        Assert.Equal(0, await p.Locator(".settings-jump a[hidden]").CountAsync());
        await page.AssertCleanAsync();
    }

    [BrowserFact]
    public async Task The_top_bar_keeps_to_its_rows_with_More_and_g_then_a_number_opens_its_pages()
    {
        await using var page = await app.SignedInAsync();
        var p = page.Page;

        async Task SaveRowsAsync(int rows)
        {
            await p.GotoAsync("/account/top-bar");
            await p.Locator($"input[name='rows'][value='{rows}']").CheckAsync();
            await p.GetByRole(AriaRole.Button, new() { Name = "Save rows" }).ClickAsync();
            await Assertions.Expect(p.Locator("nav[data-bar]")).ToHaveAttributeAsync("data-bar-rows", rows.ToString(System.Globalization.CultureInfo.InvariantCulture), new() { Timeout = Slow });
        }

        try
        {
            // One row of links (Customize the top bar, 2026-12-21), and more pages than fit across a laptop: the edition's
            // areas and eight more.
            await SaveRowsAsync(1);
            await p.GotoAsync("/account/top-bar");
            var used = p.Locator("p.muted").Filter(new() { HasTextRegex = new Regex(@"\d+ of \d+ places used") });
            for (var i = 0; i < 8; i++)
            {
                var before = int.Parse(Regex.Match(await used.InnerTextAsync(), @"(\d+) of").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                await p.Locator("#pin-pages form button:enabled").First.ClickAsync();
                await Assertions.Expect(used).ToContainTextAsync($"{before + 1} of", new() { Timeout = Slow });
            }

            // Everything still sits on the one row chosen: the last pages went into More, which shows, before Settings.
            // Nothing runs past the bar's right edge.
            // How many rows the bar takes: its height over its tallest item's, gaps between rows included; 99 when an item
            // runs past its right edge.
            const string Rows = """
                (() => {
                    const nav = document.querySelector('nav[data-bar]');
                    const box = nav.getBoundingClientRect();
                    const shown = [...nav.children].filter(c => !c.hidden).map(c => c.getBoundingClientRect());
                    if (!shown.every(r => r.right <= box.right + 1)) return 99;
                    const line = Math.max(...shown.map(r => r.height));
                    const gap = parseFloat(getComputedStyle(nav).rowGap) || 0;
                    return Math.round((box.height + gap) / (line + gap));
                })()
                """;
            const string Shape = """
                (() => {
                    const nav = document.querySelector('nav[data-bar]');
                    const r = nav.getBoundingClientRect();
                    return `nav ${Math.round(r.width)}x${Math.round(r.height)} wrap=${getComputedStyle(nav).flexWrap} classes=${nav.className}: `
                        + [...nav.children].filter(c => !c.hidden).map(c => { const b = c.getBoundingClientRect(); return `${c.tagName}${c.className ? '.' + c.className.split(' ').join('.') : ''} ${Math.round(b.left)},${Math.round(b.top)} ${Math.round(b.width)}x${Math.round(b.height)}`; }).join('; ');
                })()
                """;
            await p.GotoAsync("/", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
            var more = p.Locator("nav[data-bar] details.bar-more");
            await Assertions.Expect(more).ToBeVisibleAsync();
            Assert.Equal(1, await p.EvaluateAsync<int>(Rows));
            var inMore = p.Locator("nav[data-bar] .bar-more-pages a.bar-entry");
            var inMoreOnOneRow = await inMore.CountAsync();
            Assert.True(inMoreOnOneRow > 0, "Nothing went under More on one row.");
            var hrefs = await p.EvaluateAsync<string[]>("[...document.querySelectorAll('nav[data-bar] a.bar-entry')].map(a => a.getAttribute('href'))");
            Assert.Equal(hrefs[^1], await inMore.Last.GetAttributeAsync("href"));

            // Opening a page from More: More reads as the current place there.
            await more.Locator("summary").ClickAsync();
            var last = inMore.Last;
            await Assertions.Expect(last).ToBeVisibleAsync();
            await last.ClickAsync();
            await p.WaitForURLAsync(new Regex(Regex.Escape(hrefs[^1]) + "$"), new() { Timeout = Slow });
            await Assertions.Expect(p.Locator("nav[data-bar] details.bar-more > summary.active")).ToBeVisibleAsync();

            // On a phone the bar keeps one row, nothing runs off the screen, and g then 9 opens the ninth page wherever it is.
            await p.SetViewportSizeAsync(375, 800);
            await p.GotoAsync("/", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
            await Assertions.Expect(more).ToBeVisibleAsync();
            Assert.Equal(1, await p.EvaluateAsync<int>(Rows));
            Assert.True(await p.EvaluateAsync<bool>("document.documentElement.scrollWidth <= window.innerWidth"), "The phone page scrolls sideways.");
            await p.Locator("main h1").First.ClickAsync();
            await PressPairAsync(p, "g", "9");
            await p.WaitForURLAsync(new Regex(Regex.Escape(hrefs[8]) + "$"), new() { Timeout = Slow });

            // Back on a wide screen, g then 1 opens the first page after Home.
            await p.SetViewportSizeAsync(1280, 900);
            await p.GotoAsync("/", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
            await p.Locator("main h1").First.ClickAsync();
            await PressPairAsync(p, "g", "1");
            await p.WaitForURLAsync(new Regex(Regex.Escape(hrefs[0]) + "$"), new() { Timeout = Slow });

            // Two rows (the usual): the bar wraps onto a second row before anything goes into More, and never a third.
            await SaveRowsAsync(2);
            await p.GotoAsync("/", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
            Assert.Equal("2", await p.Locator("nav[data-bar]").GetAttributeAsync("data-bar-rows"));
            var shape = await p.EvaluateAsync<string>(Shape);
            Assert.True(await p.EvaluateAsync<int>(Rows) is >= 1 and <= 2, shape);
            var inMoreOnTwoRows = await inMore.CountAsync();
            Assert.True(inMoreOnTwoRows < inMoreOnOneRow, $"Under More: {inMoreOnTwoRows} on two rows, {inMoreOnOneRow} on one. {shape}");
            await page.AssertCleanAsync();
        }
        finally
        {
            // The tests share the owner: the usual bar, in its usual two rows, again for the rest.
            await p.SetViewportSizeAsync(1280, 900);
            await SaveRowsAsync(2);
            await p.GotoAsync("/account/top-bar");
            var reset = p.GetByRole(AriaRole.Button, new() { Name = "Go back to the usual bar" });
            if (await reset.CountAsync() > 0)
            {
                await reset.ClickAsync();
                await AnswerAsync(p, yes: true);
                await Assertions.Expect(reset).ToHaveCountAsync(0, new() { Timeout = Slow });
            }
        }
    }

    [BrowserFact]
    public async Task The_theme_chosen_is_kept_after_reloading()
    {
        await using var page = await app.SignedInAsync();
        var p = page.Page;

        // Auto, then light, then dark.
        var menu = p.Locator("details.user-menu");
        for (var i = 0; i < 2; i++)
        {
            // The account menu stays open after a click inside it, so open it only when it's closed.
            if (!await menu.EvaluateAsync<bool>("d => d.open"))
                await menu.Locator("summary").ClickAsync();
            await p.Locator("#theme-toggle").ClickAsync();
        }

        Assert.Equal("dark", await p.Locator("html").GetAttributeAsync("data-theme"));
        await p.ReloadAsync();
        Assert.Equal("dark", await p.Locator("html").GetAttributeAsync("data-theme"));
        await Assertions.Expect(p.Locator("#theme-toggle")).ToHaveTextAsync("Theme: dark");
        await page.AssertCleanAsync();
    }

    [BrowserFact]
    public async Task An_invoice_is_made_by_typing_into_the_pickers()
    {
        var tag = Tag();
        var income = await app.InScope(sp => sp.GetRequiredService<AccountService>().CreateAsync(new CreateAccountCommand($"Fees {tag}", AccountType.Income)));
        await app.InScope(sp => sp.GetRequiredService<CustomerService>().CreateAsync(new CustomerDetails($"Harbor Lights {tag}")));
        await app.InScope(sp => sp.GetRequiredService<ItemService>().CreateAsync(new ItemDetails($"Bookkeeping {tag}", ItemType.Service, income.Id, 85m)));

        await using var page = await app.SignedInAsync();
        var p = page.Page;
        await p.GotoAsync("/sales/invoices/new");

        await PickAsync(p, p.Locator("#customer"), $"harbor {tag}", $"Harbor Lights {tag}");
        await PickAsync(p, p.Locator("input[aria-label='Product or service']").First, $"bookk {tag}", $"Bookkeeping {tag}");
        var quantity = p.Locator("input[aria-label='Quantity']").First;
        await quantity.FillAsync("3");
        await quantity.PressAsync("Tab");
        await Assertions.Expect(p.Locator("body")).ToContainTextAsync("255.00", new LocatorAssertionsToContainTextOptions { Timeout = (float)Wait.TotalMilliseconds });

        await p.GetByRole(AriaRole.Button, new() { Name = "Save invoice" }).ClickAsync();
        await p.WaitForURLAsync(new Regex("/sales/invoices/[0-9a-f-]{36}$"), new PageWaitForURLOptions { Timeout = (float)Wait.TotalMilliseconds });

        var id = Guid.Parse(p.Url[^36..]);
        var invoice = await app.InScope(sp => sp.GetRequiredService<OpenBookDbContext>().Invoices.AsNoTracking().SingleAsync(i => i.Id == id));
        Assert.Equal(255m, invoice.Total);
        await page.AssertCleanAsync();
    }

    [BrowserFact]
    public async Task A_barcode_scanned_into_the_item_picker_arrives_whole()
    {
        // A scanner types its digits with no pause between them, then Enter. The picker once wrote each keystroke's
        // text back into the box as its render came back, dropping the digits typed meanwhile.
        var tag = Tag();
        var barcode = $"0{Random.Shared.NextInt64(100_000_000_000, 999_999_999_999)}";
        var income = await app.InScope(sp => sp.GetRequiredService<AccountService>().CreateAsync(new CreateAccountCommand($"Shop {tag}", AccountType.Income)));
        await app.InScope(sp => sp.GetRequiredService<ItemService>().CreateAsync(new ItemDetails($"Scanned Widget {tag}", ItemType.NonInventory, income.Id, 4.5m, Barcode: barcode)));

        await using var page = await app.SignedInAsync();
        var p = page.Page;
        await p.GotoAsync("/sales/invoices/new");
        var item = p.Locator("input[aria-label='Product or service']").First;
        await OpenPickerAsync(p, item);

        await p.Keyboard.TypeAsync(barcode);
        await Assertions.Expect(item).ToHaveValueAsync(barcode);
        await Assertions.Expect(p.Locator($"#{await item.GetAttributeAsync("aria-controls")} .search-option.active:not(.search-add)"))
            .ToContainTextAsync($"Scanned Widget {tag}");
        await p.Keyboard.PressAsync("Enter");
        await Assertions.Expect(item).ToHaveValueAsync($"Scanned Widget {tag}");
        await page.AssertCleanAsync();
    }

    [BrowserFact]
    public async Task A_double_click_on_save_makes_one_record()
    {
        var name = $"Double Click {Tag()}";
        await using var page = await app.SignedInAsync();
        var p = page.Page;
        await p.GotoAsync("/customers/new");
        await p.Locator("#name").FillAsync(name);

        await p.GetByRole(AriaRole.Button, new() { Name = "Create customer" }).DblClickAsync();
        await p.WaitForURLAsync(new Regex("/customers/[0-9a-f-]{36}"));
        await p.WaitForLoadStateAsync(LoadState.NetworkIdle);

        Assert.Equal(1, await app.InScope(sp => sp.GetRequiredService<OpenBookDbContext>().Customers.CountAsync(c => c.DisplayName == name)));
        await page.AssertCleanAsync();
    }

    [BrowserFact]
    public async Task A_button_that_asks_first_does_nothing_until_the_question_is_accepted()
    {
        var customer = await app.InScope(sp => sp.GetRequiredService<CustomerService>().CreateAsync(new CustomerDetails($"Asks First {Tag()}")));
        await using var page = await app.SignedInAsync();
        var p = page.Page;
        await p.GotoAsync($"/customers/{customer.Id}");
        // Files are folded with the other rarely used cards on a customer's page (first-look review, 2026-12-21).
        await p.Locator("details:has(#attachments) > summary").ClickAsync();

        // An apostrophe and an ampersand (which Windows file names may have) stay text in the question.
        const string file = "O'Brien & Sons receipt (1).txt";
        await p.Locator("input[aria-label='File to attach']").SetInputFilesAsync(new FilePayload
        {
            Name = file,
            MimeType = "text/plain",
            Buffer = Encoding.UTF8.GetBytes("a receipt"),
        });
        await p.Locator("#attachments").GetByRole(AriaRole.Button, new() { Name = "Attach", Exact = true }).ClickAsync();
        var remove = p.Locator("#attachments").GetByRole(AriaRole.Button, new() { Name = "Remove" });
        await Assertions.Expect(remove).ToHaveCountAsync(1);

        await remove.ClickAsync();
        Assert.Equal($"Remove {file}?", await AnswerAsync(p, yes: false));
        await Assertions.Expect(remove).ToHaveCountAsync(1);
        await Assertions.Expect(remove).ToBeFocusedAsync();

        await remove.ClickAsync();
        await AnswerAsync(p, yes: true);
        await Assertions.Expect(remove).ToHaveCountAsync(0);
        await page.AssertCleanAsync();
    }

    /// <summary>Answers the bar that asks first (confirm.js) and returns what it asked.</summary>
    internal static async Task<string> AnswerAsync(IPage page, bool yes)
    {
        var bar = page.Locator("#ob-confirm");
        await Assertions.Expect(bar).ToBeVisibleAsync();
        await Assertions.Expect(bar.Locator("[data-confirm-no]")).ToBeFocusedAsync();
        var asked = await bar.Locator("[data-confirm-question]").TextContentAsync() ?? "";
        await bar.Locator(yes ? "[data-confirm-yes]" : "[data-confirm-no]").ClickAsync();
        return asked;
    }

    /// <summary>
    /// The Accessibility page (2026-12-26): bigger buttons on every page of this browser, and numbers to say or type that
    /// press a link, tick a box and put the cursor in a field, in a dialog too.
    /// </summary>
    [BrowserFact]
    public async Task Bigger_buttons_and_numbers_to_say_work_on_every_page()
    {
        await using var page = await app.SignedInAsync();
        var p = page.Page;
        await p.GotoAsync("/account/accessibility");
        await p.GetByLabel("Bigger buttons and boxes").CheckAsync();
        await Assertions.Expect(p.Locator("html")).ToHaveAttributeAsync("data-targets", "large");
        await p.GotoAsync("/customers");
        await Assertions.Expect(p.Locator("html")).ToHaveAttributeAsync("data-targets", "large");
        const string Small = """
            () => [...document.querySelectorAll('button, .button, summary, .topbar nav > a, .tabs a, .pager-links a')]
                .filter(e => e.checkVisibility() && !e.closest('.visually-hidden')).filter(e => { const r = e.getBoundingClientRect(); return r.width > 1 && r.height < 43.5; })
                .map(e => e.outerHTML.slice(0, 80))
            """;
        Assert.Empty(await p.EvaluateAsync<string[]>(Small));

        // The number on a link, said as digits, opens it.
        await p.GotoAsync("/account/accessibility");
        await p.Keyboard.PressAsync("Alt+n");
        await Assertions.Expect(p.Locator("#ob-numbers-box")).ToBeFocusedAsync();
        const string NumberAt = """
            el => { const r = el.getBoundingClientRect();
                const near = [...document.querySelectorAll('.numbers-layer span')].map(s => [s.textContent, Math.hypot(parseFloat(s.style.left) - Math.max(r.left - 6, 0), parseFloat(s.style.top) - Math.max(r.top - 8, 0))]);
                return near.sort((a, b) => a[1] - b[1])[0][0]; }
            """;
        var box = p.GetByLabel("Bigger buttons and boxes");
        await p.Locator("#ob-numbers-box").FillAsync(await box.EvaluateAsync<string>(NumberAt));
        await Assertions.Expect(box).Not.ToBeCheckedAsync();
        await Assertions.Expect(p.Locator("#ob-numbers")).ToHaveCountAsync(0);

        // In Go to's box, only what's in the box has a number, and a field gets the cursor.
        await p.Keyboard.PressAsync("Control+k");
        await p.Keyboard.PressAsync("Alt+n");
        await Assertions.Expect(p.Locator("#goto-box #ob-numbers")).ToHaveCountAsync(1);
        await p.Locator("#ob-numbers-box").FillAsync(await p.Locator("#goto-q").EvaluateAsync<string>(NumberAt));
        await Assertions.Expect(p.Locator("#goto-q")).ToBeFocusedAsync();
        await p.Keyboard.PressAsync("Alt+n");
        await p.Keyboard.PressAsync("Escape");
        await Assertions.Expect(p.Locator("#ob-numbers")).ToHaveCountAsync(0);
        await Assertions.Expect(p.Locator("#goto-box")).ToBeVisibleAsync();
        await page.AssertCleanAsync();
    }

    /// <summary>
    /// Types into a search picker and chooses the match with Enter. An interactive page answers only once its circuit
    /// is up, so this waits until the list opens before typing, and until the highlighted choice is the one wanted
    /// (while the list catches up with the typing, "+ Add" can be the highlighted row).
    /// </summary>
    internal static async Task PickAsync(IPage page, ILocator input, string text, string expected)
    {
        await OpenPickerAsync(page, input);
        await input.PressSequentiallyAsync(text);
        var listbox = page.Locator($"#{await input.GetAttributeAsync("aria-controls")}");
        await Assertions.Expect(listbox.Locator(".search-option.active:not(.search-add)")).ToContainTextAsync(expected, new LocatorAssertionsToContainTextOptions { Timeout = Slow });
        await input.PressAsync("Enter");
        // Choosing runs the page's own work (a customer's credit check) before the box redraws: slow on a busy machine.
        await Assertions.Expect(input).ToHaveValueAsync(expected, new LocatorAssertionsToHaveValueOptions { Timeout = Slow });
    }

    /// <summary>Clicks into a picker until its list opens: the first clicks may come before the page's circuit is up.</summary>
    internal static async Task OpenPickerAsync(IPage page, ILocator input)
    {
        var deadline = DateTime.UtcNow + Wait;
        while (true)
        {
            await input.ClickAsync();
            try
            {
                await Assertions.Expect(input).ToHaveAttributeAsync("aria-expanded", "true", new LocatorAssertionsToHaveAttributeOptions { Timeout = 1000 });
                break;
            }
            catch (PlaywrightException) when (DateTime.UtcNow < deadline)
            {
                await page.Keyboard.PressAsync("Escape");
            }
        }
    }

    [BrowserFact]
    public async Task Ticked_products_become_inventory_products_with_their_starting_stock()
    {
        var tag = Tag();
        var income = await app.InScope(sp => sp.GetRequiredService<AccountService>().CreateAsync(new CreateAccountCommand($"Goods {tag}", AccountType.Income)));
        foreach (var name in new[] { $"Jar {tag}", $"Lid {tag}" })
            await app.InScope(sp => sp.GetRequiredService<ItemService>().CreateAsync(new ItemDetails(name, ItemType.NonInventory, income.Id, 6m, PurchaseCost: 2m)));

        await using var page = await app.SignedInAsync();
        var p = page.Page;
        await p.GotoAsync("/items?type=NonInventory");
        var change = p.GetByRole(AriaRole.Button, new() { Name = "Change ticked items…" });
        var count = p.Locator("[data-checked-count]");
        await Assertions.Expect(change).ToBeDisabledAsync();

        // The header box ticks every row shown (the tests share a company, so other tests' items are listed too).
        var all = p.Locator("input[data-check-all]");
        await all.CheckAsync();
        var rows = await p.Locator("tbody input[type=checkbox]").CountAsync();
        await Assertions.Expect(count).ToHaveTextAsync(rows.ToString(System.Globalization.CultureInfo.InvariantCulture));
        await Assertions.Expect(change).ToBeEnabledAsync();
        await all.UncheckAsync();
        await Assertions.Expect(count).ToHaveTextAsync("0");

        await p.GetByLabel($"Tick Jar {tag}").CheckAsync();
        await p.GetByLabel($"Tick Lid {tag}").CheckAsync();
        await Assertions.Expect(count).ToHaveTextAsync("2");
        await change.ClickAsync();

        await p.Locator("#batch-type").SelectOptionAsync("Inventory");
        await p.GetByRole(AriaRole.Button, new() { Name = "See what will change" }).ClickAsync();
        await p.GetByLabel($"Starting quantity of Jar {tag}").FillAsync("12");
        await p.GetByRole(AriaRole.Button, new() { Name = "Change 2 item(s)" }).ClickAsync();
        await Assertions.Expect(p.Locator(".alert.success")).ToContainTextAsync("2 item(s) changed.", new LocatorAssertionsToContainTextOptions { Timeout = Slow });

        var stock = (await app.InScope(sp => sp.GetRequiredService<OpenBook.Application.Inventory.InventoryService>().StockAsync()))
            .Where(s => s.Item.Name.EndsWith(tag, StringComparison.Ordinal)).ToDictionary(s => s.Item.Name, s => (s.Quantity, s.Value));
        Assert.Equal((12m, 24m), stock[$"Jar {tag}"]);
        Assert.Equal((0m, 0m), stock[$"Lid {tag}"]);
        await page.AssertCleanAsync();
    }

    private static string Tag() => Guid.NewGuid().ToString("N")[..6];
}
