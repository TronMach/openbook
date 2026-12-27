using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using OpenBook.Application.Accounts;
using OpenBook.Application.Banking;
using OpenBook.Application.Documents;
using OpenBook.Application.Purchases;
using OpenBook.Application.Sales;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Banking;
using OpenBook.Domain.Common;
using OpenBook.Domain.Documents;
using OpenBook.Domain.Purchases;
using OpenBook.Domain.Sales;
using OpenBook.Infrastructure.Persistence;
using static OpenBook.Integration.Tests.Browser.BrowserTests;

namespace OpenBook.Integration.Tests.Browser;

/// <summary>
/// The everyday interactive forms driven as a person would, from the first click to the saved record: a journal entry,
/// a bill, a customer payment, paying bills, a bank expense, a deposit, a reconciliation and a customer import. Each
/// checks what was saved in the books, and fails on any script error or failed request. The company is shared with the
/// other browser tests, so each test makes its own records, named with a tag.
/// </summary>
[Collection(BrowserGroup.Name)]
public sealed class FormFlowTests(BrowserApp app)
{
    private static readonly float Slow = 20_000;

    [BrowserFact]
    public async Task A_journal_entry_is_typed_balanced_and_posted()
    {
        var tag = Tag();
        await NewAccount($"Rent {tag}", AccountType.Expense);
        await NewAccount($"Cash box {tag}", AccountType.Bank);

        await using var page = await app.SignedInAsync();
        var p = page.Page;
        await p.GotoAsync("/journal/new");
        var accounts = p.Locator("input[aria-label='Account']");
        // The memo first: a Tab from it lands in the first line's account picker, whose list opens over the buttons.
        await OpenPickerAsync(p, accounts.Nth(0));
        await p.Keyboard.PressAsync("Escape");
        await p.Locator("#memo").FillAsync($"November rent {tag}");
        await PickAsync(p, accounts.Nth(0), $"rent {tag}", $"Rent {tag}");
        await p.Locator("input[aria-label='Debit']").Nth(0).FillAsync("250");
        await PickAsync(p, accounts.Nth(1), $"cash box {tag}", $"Cash box {tag}");
        var credit = p.Locator("input[aria-label='Credit']").Nth(1);
        await credit.FillAsync("250");
        await credit.PressAsync("Tab");

        var post = p.GetByRole(AriaRole.Button, new() { Name = "Post entry" });
        await Assertions.Expect(post).ToBeEnabledAsync(new() { Timeout = Slow });
        await post.ClickAsync();
        await p.WaitForURLAsync(new Regex("/journal/[0-9a-f-]{36}$"), new() { Timeout = Slow });

        var id = Guid.Parse(p.Url[^36..]);
        var entry = await Db(db => db.JournalEntries.AsNoTracking().Include(e => e.Lines).SingleAsync(e => e.Id == id));
        Assert.Equal(250m, entry.Lines.Sum(l => l.Debit));
        Assert.Contains(tag, entry.Memo, StringComparison.Ordinal);
        await page.AssertCleanAsync();
    }

    [BrowserFact]
    public async Task A_carrier_settlement_is_pasted_given_accounts_and_posted()
    {
        var tag = Tag();
        var bank = await NewAccount($"Truck bank {tag}", AccountType.Bank);
        await NewAccount($"Freight {tag}", AccountType.Income);
        await NewAccount($"Truck lease {tag}", AccountType.Expense);
        await app.InScope(sp => sp.GetRequiredService<OpenBook.Application.Settlements.SettlementService>().CreateCarrierAsync(
            new OpenBook.Domain.Settlements.CarrierDetails($"Lines {tag}", bank.Id)));

        await using var page = await app.SignedInAsync();
        var p = page.Page;
        await p.GotoAsync("/settlements/new");
        // A click before the circuit is up reaches only the page: the account column showing says the server is listening.
        var accounts = p.GetByLabel("Choose accounts for single lines");
        var column = p.Locator("table.entry th", new() { HasTextString = "Account for this line only" });
        var deadline = DateTime.UtcNow.AddMilliseconds(Slow);
        while (true)
        {
            await accounts.SetCheckedAsync(false);
            await accounts.SetCheckedAsync(true);
            try
            {
                await Assertions.Expect(column).ToBeVisibleAsync(new() { Timeout = 1000 });
                break;
            }
            catch (PlaywrightException) when (DateTime.UtcNow < deadline)
            {
            }
        }

        // A line grid: typing on the line waiting at the end puts another under it, in the same part.
        await p.Locator("input[aria-label='Code']").Nth(0).FillAsync("FU");
        await p.Locator("input[aria-label='Code']").Nth(0).PressAsync("Tab");
        await Assertions.Expect(p.Locator("input[aria-label='Code']")).ToHaveCountAsync(2, new() { Timeout = Slow });
        await p.GetByRole(AriaRole.Button, new() { Name = "Remove line" }).ClickAsync();
        await Assertions.Expect(p.Locator("input[aria-label='Code']")).ToHaveCountAsync(1, new() { Timeout = Slow });
        await Assertions.Expect(p.GetByRole(AriaRole.Button, new() { Name = "Remove line" })).ToHaveCountAsync(0);

        await p.Locator("#carrier").SelectOptionAsync(new SelectOptionValue { Label = $"Lines {tag}" });
        await p.Locator("#number").FillAsync($"S-{tag}");
        await p.Locator("#net").FillAsync("600");
        await p.Locator("#paste").FillAsync("Section,Code,Description,Amount,Loaded miles\nRevenue,RV,Trip revenue,\"1,000.00\",500\nDeductions,ZL,Monthly lease,400.00,\n");
        await p.Locator("#paste").PressAsync("Tab");
        await p.GetByRole(AriaRole.Button, new() { Name = "Add these lines" }).ClickAsync();
        await Assertions.Expect(p.GetByText("Lines added: 2.")).ToBeVisibleAsync(new() { Timeout = Slow });
        await p.GetByRole(AriaRole.Button, new() { Name = "Save settlement" }).ClickAsync();
        await p.WaitForURLAsync(new Regex("/settlements/[0-9a-f-]{36}$"), new() { Timeout = Slow });
        var id = Guid.Parse(p.Url[^36..]);

        // The codes get accounts on the settlement's own page, and then it posts.
        var post = p.GetByRole(AriaRole.Button, new() { Name = "Post settlement" });
        await Assertions.Expect(post).ToBeDisabledAsync();
        await app.InScope(async sp =>
        {
            var service = sp.GetRequiredService<OpenBook.Application.Settlements.SettlementService>();
            var settlement = (await service.GetAsync(id))!;
            var chart = await sp.GetRequiredService<AccountService>().GetChartAsync();
            return await service.SetCodesAsync(settlement.CarrierId,
            [
                new(OpenBook.Domain.Settlements.SettlementSection.Revenue, "RV", chart.FindByFullName($"Freight {tag}")!.Id),
                new(OpenBook.Domain.Settlements.SettlementSection.Deduction, "ZL", chart.FindByFullName($"Truck lease {tag}")!.Id),
            ]);
        });
        await p.ReloadAsync();
        await post.ClickAsync();
        await Assertions.Expect(p.GetByRole(AriaRole.Button, new() { Name = "Void the entry" })).ToBeVisibleAsync(new() { Timeout = Slow });
        var posted = await Db(db => db.Settlements.AsNoTracking().SingleAsync(s => s.Id == id));
        Assert.Equal((OpenBook.Domain.Settlements.SettlementStatus.Posted, 500m, 600m), (posted.Status, posted.LoadedMiles, posted.NetPaid));
        await page.AssertCleanAsync();
    }

    [BrowserFact]
    public async Task A_statements_chosen_pages_are_read_on_this_computer()
    {
        var tag = Tag();
        var bank = await NewAccount($"Statement bank {tag}", AccountType.Bank);
        await app.InScope(sp => sp.GetRequiredService<OpenBook.Application.Settlements.SettlementService>().CreateCarrierAsync(
            new OpenBook.Domain.Settlements.CarrierDetails($"Reader {tag}", bank.Id)));

        await using var page = await app.SignedInAsync();
        var p = page.Page;
        await p.GotoAsync("/settlements/new/statement");
        var first = p.GetByLabel("Page 1");
        // A file given before the circuit is up is given again, until the pages show.
        var deadline = DateTime.UtcNow.AddMilliseconds(Slow);
        while (true)
        {
            await p.Locator("#file").SetInputFilesAsync(new FilePayload { Name = "week.pdf", MimeType = "application/pdf", Buffer = FakeStatementPages.Pdf(SettlementCaptureTests.Statement, "PAY STUB", null) });
            try
            {
                await Assertions.Expect(first).ToBeVisibleAsync(new() { Timeout = 2000 });
                break;
            }
            catch (PlaywrightException) when (DateTime.UtcNow < deadline)
            {
            }
        }

        await p.Locator("#carrier").SelectOptionAsync(new SelectOptionValue { Label = $"Reader {tag}" });
        var read = p.GetByRole(AriaRole.Button, new() { Name = "Read it on this computer", Exact = true });
        await Assertions.Expect(read).ToBeDisabledAsync();
        await first.CheckAsync();
        await Assertions.Expect(p.GetByText("Pages chosen: 1", new() { Exact = true })).ToBeVisibleAsync(new() { Timeout = Slow });
        await read.ClickAsync();
        await p.WaitForURLAsync(new Regex("/settlements/[0-9a-f-]{36}$"), new() { Timeout = Slow });
        var id = Guid.Parse(p.Url[^36..]);
        var settlement = await Db(db => db.Settlements.AsNoTracking().AsSplitQuery().SingleAsync(s => s.Id == id));
        Assert.Equal((11, 1406.95m, "text"), (settlement.Lines.Count, settlement.NetPaid, settlement.ReadMethod));
        await Assertions.Expect(p.GetByText("Read from the PDF's own text.", new() { Exact = false })).ToBeVisibleAsync();

        // The banner follows how it was read: a scan keeps its warning (a string parameter given without @ once showed every read as text).
        await Db(async db =>
        {
            (await db.Settlements.SingleAsync(s => s.Id == id)).SetReading(OpenBook.Domain.Settlements.SettlementReadMethods.Ocr, null);
            return await db.SaveChangesAsync();
        });
        await p.ReloadAsync();
        await Assertions.Expect(p.GetByText("Read from a scan by OCR on this computer.")).ToBeVisibleAsync();
        await page.AssertCleanAsync();
    }

    [BrowserFact]
    public async Task A_bill_is_entered_with_a_category_line()
    {
        var tag = Tag();
        await NewAccount($"Postage {tag}", AccountType.Expense);
        await app.InScope(sp => sp.GetRequiredService<VendorService>().CreateAsync(new VendorDetails($"Mail Co {tag}")));

        await using var page = await app.SignedInAsync();
        var p = page.Page;
        await p.GotoAsync("/purchases/bills/new");
        await PickAsync(p, p.Locator("#vendor"), $"mail co {tag}", $"Mail Co {tag}");
        await p.Locator("#reference").FillAsync($"M-{tag}");
        await PickAsync(p, p.Locator("input[aria-label='Category']").First, $"postage {tag}", $"Postage {tag}");
        var amount = p.Locator("input[aria-label='Amount']").First;
        await amount.FillAsync("120");
        await amount.PressAsync("Tab");
        // Tab from a line's last box goes on to the next line, past the remove button (Ctrl + Delete removes a line).
        await Assertions.Expect(p.Locator("table.entry > tbody > tr:nth-child(2) input:visible").First).ToBeFocusedAsync();

        // A click into a number box selects what's in it, so typing replaces the amount rather than adding to it.
        await amount.ClickAsync();
        await p.Keyboard.TypeAsync("130");
        await Assertions.Expect(amount).ToHaveValueAsync("130");
        await amount.PressAsync("Tab");

        await p.GetByRole(AriaRole.Button, new() { Name = "Save bill" }).ClickAsync();
        await p.WaitForURLAsync(new Regex("/purchases/bills/[0-9a-f-]{36}$"), new() { Timeout = Slow });

        var bill = await Db(db => db.Bills.AsNoTracking().SingleAsync(b => b.Reference == $"M-{tag}"));
        Assert.Equal((130m, DocumentStatus.Posted), (bill.Total, bill.Status));
        await page.AssertCleanAsync();
    }

    [BrowserFact]
    public async Task A_customer_payment_pays_an_invoice_in_full()
    {
        var tag = Tag();
        var (customer, invoice) = await InvoiceAsync(tag, 340m);
        await NewAccount($"Bank {tag}", AccountType.Bank); // somewhere to put it, when this runs before the tests that make one

        await using var page = await app.SignedInAsync();
        var p = page.Page;
        await p.GotoAsync($"/sales/payments/new?customer={customer}");
        var payInFull = p.GetByRole(AriaRole.Button, new() { Name = "Pay in full" });
        await Assertions.Expect(payInFull).ToHaveCountAsync(1, new() { Timeout = Slow });
        await ClickUntilAsync(payInFull, p.Locator("input[aria-label^='Payment for invoice']"), new Regex(@"^340(\.00)?$"));
        await p.Locator("#reference").FillAsync($"CHK-{tag}");
        await p.Locator("#reference").PressAsync("Tab");

        await p.GetByRole(AriaRole.Button, new() { Name = "Save payment" }).ClickAsync();
        await p.WaitForURLAsync(new Regex("/sales/payments/[0-9a-f-]{36}$"), new() { Timeout = Slow });

        Assert.Equal(0m, (await Db(db => db.Invoices.AsNoTracking().SingleAsync(i => i.Id == invoice))).Balance);
        await page.AssertCleanAsync();
    }

    [BrowserFact]
    public async Task A_scanned_check_is_recorded_as_a_payment_that_waits_in_undeposited_funds()
    {
        var tag = Tag();
        var (customer, invoice) = await InvoiceAsync(tag, 210m);
        var undeposited = await app.InScope(sp => sp.GetRequiredService<SalesAccounts>().GetOrCreateUndepositedFundsAsync(default));
        // A check as it's left once read and checked: a real picture, so the page shows it without an error.
        var picture = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
        var check = await app.InScope(async sp =>
        {
            var documents = sp.GetRequiredService<DocumentCaptureService>();
            var uploaded = await documents.UploadAsync(DocumentKind.CustomerCheck, $"check-{tag}.png", new MemoryStream([.. picture, .. System.Text.Encoding.ASCII.GetBytes(tag)]), false);
            return await documents.ReviewCheckAsync(uploaded.Id, new CheckReviewCommand(new CheckReview(
                $"Payer {tag}", customer, $"K{tag}", OpenBook.Application.CompanyTime.Today.AddDays(-3), 210m, null, null, null, null, null)));
        });

        await using var page = await app.SignedInAsync();
        var p = page.Page;
        await p.GotoAsync($"/sales/payments/new?check={check.Id}");
        await Assertions.Expect(p.Locator("#check img")).ToBeVisibleAsync(new() { Timeout = Slow });
        await Assertions.Expect(p.Locator("input[aria-label^='Payment for invoice']")).ToHaveValueAsync(new Regex(@"^210(\.00)?$"), new() { Timeout = Slow });
        await Assertions.Expect(p.Locator("#reference")).ToHaveValueAsync($"K{tag}");

        // A click before the circuit is up reaches only the page: click until the payment's page opens.
        var save = p.GetByRole(AriaRole.Button, new() { Name = "Save payment" });
        var deadline = DateTime.UtcNow.AddMilliseconds(Slow);
        while (!Regex.IsMatch(p.Url, "/sales/payments/[0-9a-f-]{36}$") && DateTime.UtcNow < deadline)
        {
            if (await save.IsVisibleAsync() && await save.IsEnabledAsync())
                await save.ClickAsync();
            try
            {
                await p.WaitForURLAsync(new Regex("/sales/payments/[0-9a-f-]{36}$"), new() { Timeout = 1000 });
            }
            catch (TimeoutException)
            {
            }
        }

        await p.WaitForURLAsync(new Regex("/sales/payments/[0-9a-f-]{36}$"), new() { Timeout = Slow });
        await Assertions.Expect(p.Locator("#scanned-check")).ToBeVisibleAsync(new() { Timeout = Slow });

        // The books: the invoice paid, the money in Undeposited Funds, the check done and its picture on the payment.
        var id = Guid.Parse(p.Url[^36..]);
        var payment = await Db(db => db.CustomerPayments.AsNoTracking().SingleAsync(x => x.Id == id));
        Assert.Equal((customer, 210m, undeposited.Id, PaymentMethod.Check, $"K{tag}"), (payment.CustomerId, payment.Amount, payment.DepositAccountId, payment.Method, payment.Reference));
        Assert.Equal(0m, (await Db(db => db.Invoices.AsNoTracking().SingleAsync(i => i.Id == invoice))).Balance);
        var entry = await Db(db => db.JournalEntries.AsNoTracking().Include(e => e.Lines).SingleAsync(e => e.Id == payment.JournalEntryId));
        Assert.Equal(210m, entry.Lines.Where(l => l.AccountId == undeposited.Id).Sum(l => l.Amount));
        var done = await Db(db => db.CapturedDocuments.AsNoTracking().SingleAsync(d => d.Id == check.Id));
        Assert.Equal((CapturedDocumentStatus.Done, "payment", (Guid?)id), (done.Status, done.ResultType, done.ResultId));
        Assert.Equal(1, await Db(db => db.Attachments.CountAsync(a => a.EntityType == "payment" && a.EntityId == id)));
        await page.AssertCleanAsync();
    }

    [BrowserFact]
    public async Task A_check_photographed_on_the_capture_page_arrives_as_one_check_with_its_back()
    {
        var tag = Tag();
        var picture = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

        await using var page = await app.SignedInAsync();
        var p = page.Page;
        // A slow key, so this first draft and the lists the page downloads both ask for one before there is any.
        await p.AddInitScriptAsync("""
            const make = crypto.subtle.generateKey.bind(crypto.subtle);
            crypto.subtle.generateKey = async (...how) => { await new Promise(r => setTimeout(r, 1500)); return make(...how); };
            """);
        await p.GotoAsync("/capture.html");
        await p.GetByRole(AriaRole.Tab, new() { Name = "Check" }).ClickAsync();
        var form = p.Locator("#form-check");
        await Assertions.Expect(form).ToBeVisibleAsync();
        await Assertions.Expect(form.Locator("input[name=photo]")).ToHaveAttributeAsync("capture", "environment");
        await form.Locator("input[name=photo]").SetInputFilesAsync(new FilePayload { Name = $"check-{tag}.png", MimeType = "image/png", Buffer = [.. picture, .. Encoding.ASCII.GetBytes(tag)] });
        await form.Locator("input[name=back]").SetInputFilesAsync(new FilePayload { Name = $"back-{tag}.png", MimeType = "image/png", Buffer = [.. picture, .. Encoding.ASCII.GetBytes("back " + tag)] });
        await form.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();

        // Sent as soon as it's saved, or with Send now when the page's first send was still running.
        CapturedDocument? check = null;
        var deadline = DateTime.UtcNow.AddMilliseconds(Slow);
        while (check is null && DateTime.UtcNow < deadline)
        {
            var send = p.Locator("#sync");
            if (await send.IsEnabledAsync())
            {
                try
                {
                    await send.ClickAsync(new() { Timeout = 2000 });
                }
                catch (Exception ex) when (ex is TimeoutException or PlaywrightException)
                {
                    // The page's own send began, or finished, in between: the button waits with it.
                }
            }

            await Task.Delay(500);
            check = await Db(db => db.CapturedDocuments.AsNoTracking().SingleOrDefaultAsync(d => d.FileName == $"check-{tag}.png"));
        }

        Assert.NotNull(check);
        Assert.Equal((DocumentKind.CustomerCheck, true), (check.Kind, check.HasBack));
        Assert.Equal(2, await Db(db => db.Attachments.CountAsync(a => a.EntityType == DocumentCaptureService.EntityType && a.EntityId == check.Id)));
        await Assertions.Expect(p.Locator("#drafts")).ToContainTextAsync("No drafts on this device", new() { Timeout = Slow });
        await page.AssertCleanAsync();
    }

    [BrowserFact]
    public async Task Ticked_bills_are_paid_from_the_chosen_account()
    {
        var tag = Tag();
        var bank = await NewAccount($"Operating {tag}", AccountType.Bank);
        var expense = await NewAccount($"Repairs {tag}", AccountType.Expense);
        var vendor = await app.InScope(sp => sp.GetRequiredService<VendorService>().CreateAsync(new VendorDetails($"Fix It {tag}")));
        var bill = await app.InScope(sp => sp.GetRequiredService<BillService>().CreateAsync(new CreateBillCommand(vendor.Id,
            OpenBook.Application.CompanyTime.Today.AddDays(-5), [new BillLineDraft(expense.Id, 80m)], Reference: $"R-{tag}")));

        await using var page = await app.SignedInAsync();
        var p = page.Page;
        await p.GotoAsync("/purchases/pay-bills");
        var tick = p.GetByLabel($"Pay bill R-{tag}");
        // The button says what will be paid: "Pay 0.00" until a bill is ticked.
        var pay = p.GetByRole(AriaRole.Button, new() { NameRegex = new Regex(@"^Pay [0-9]") });
        var deadline = DateTime.UtcNow.AddMilliseconds(Slow);
        // A tick before the circuit is up shows in the page but never reaches the server: untick and tick again.
        while (await pay.TextContentAsync() != "Pay 80.00" && DateTime.UtcNow < deadline)
        {
            await p.Locator("#account").SelectOptionAsync(bank.Id.ToString());
            await tick.SetCheckedAsync(false);
            await tick.SetCheckedAsync(true);
            await p.WaitForTimeoutAsync(400);
        }

        await pay.ClickAsync();
        await Assertions.Expect(p.Locator(".alert.notice")).ToContainTextAsync("Paid 1 vendor(s)", new() { Timeout = Slow });
        Assert.Equal(0m, (await Db(db => db.Bills.AsNoTracking().SingleAsync(b => b.Id == bill.Id))).Balance);
        await page.AssertCleanAsync();
    }

    [BrowserFact]
    public async Task An_expense_is_recorded_from_a_bank_account()
    {
        var tag = Tag();
        var bank = await NewAccount($"Petty {tag}", AccountType.Bank);
        await NewAccount($"Coffee {tag}", AccountType.Expense);

        await using var page = await app.SignedInAsync();
        var p = page.Page;
        await p.GotoAsync($"/banking/{bank.Id}/record/spend");
        await PickAsync(p, p.Locator("input[aria-label='Category']").First, $"coffee {tag}", $"Coffee {tag}");
        await p.Locator("#payee").FillAsync($"Corner Cafe {tag}");
        var amount = p.Locator("input[aria-label='Amount']").First;
        await amount.FillAsync("18.40");
        await amount.PressAsync("Tab");

        await p.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }).ClickAsync();
        await p.WaitForURLAsync(new Regex("/banking/transactions/[0-9a-f-]{36}$"), new() { Timeout = Slow });

        var id = Guid.Parse(p.Url[^36..]);
        var spent = await Db(db => db.BankTransactions.AsNoTracking().SingleAsync(t => t.Id == id));
        Assert.Equal((BankTransactionKind.Spend, 18.40m, bank.Id), (spent.Kind, spent.Amount, spent.AccountId));
        await page.AssertCleanAsync();
    }

    [BrowserFact]
    public async Task A_payment_waiting_in_undeposited_funds_is_deposited()
    {
        var tag = Tag();
        var bank = await NewAccount($"Deposits {tag}", AccountType.Bank);
        var (customer, invoice) = await InvoiceAsync(tag, 75m);
        var undeposited = await app.InScope(sp => sp.GetRequiredService<SalesAccounts>().GetOrCreateUndepositedFundsAsync(default));
        await app.InScope(sp => sp.GetRequiredService<PaymentService>().ReceiveAsync(new ReceivePaymentCommand(customer,
            OpenBook.Application.CompanyTime.Today, undeposited.Id, [new ApplyToInvoice(invoice, 75m)], Reference: $"D-{tag}")));

        await using var page = await app.SignedInAsync();
        var p = page.Page;
        await p.GotoAsync("/banking/deposits/new");
        await p.Locator("#bank").SelectOptionAsync(bank.Id.ToString());
        var tick = p.GetByLabel(new Regex($"^Deposit .*{tag}"));
        var save = p.GetByRole(AriaRole.Button, new() { Name = "Save deposit" });
        var deadline = DateTime.UtcNow.AddMilliseconds(Slow);
        while (!await save.IsEnabledAsync() && DateTime.UtcNow < deadline)
        {
            await tick.SetCheckedAsync(true);
            await p.WaitForTimeoutAsync(300);
        }

        await save.ClickAsync();
        await p.WaitForURLAsync(new Regex("/banking/deposits/[0-9a-f-]{36}$"), new() { Timeout = Slow });

        var id = Guid.Parse(p.Url[^36..]);
        var deposit = await Db(db => db.BankDeposits.AsNoTracking().SingleAsync(d => d.Id == id));
        Assert.Equal((bank.Id, 75m), (deposit.BankAccountId, deposit.Total));
        await page.AssertCleanAsync();
    }

    [BrowserFact]
    public async Task The_checks_scanned_today_are_picked_and_deposited_with_their_pictures()
    {
        var tag = Tag();
        var bank = await NewAccount($"Scanned {tag}", AccountType.Bank);
        var (customer, _) = await InvoiceAsync(tag, 1m);
        var undeposited = await app.InScope(sp => sp.GetRequiredService<SalesAccounts>().GetOrCreateUndepositedFundsAsync(default));
        var picture = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
        var scanned = await app.InScope(async sp =>
        {
            var documents = sp.GetRequiredService<DocumentCaptureService>();
            var uploaded = await documents.UploadAsync(DocumentKind.CustomerCheck, $"check-{tag}.png", new MemoryStream([.. picture, .. System.Text.Encoding.ASCII.GetBytes(tag)]), false);
            var check = await documents.ReviewCheckAsync(uploaded.Id, new CheckReviewCommand(new CheckReview(
                $"Payer {tag}", customer, $"S{tag}", OpenBook.Application.CompanyTime.Today, 64m, null, null, null, null, null)));
            return await sp.GetRequiredService<DocumentConversionService>().RecordPaymentAsync(check.Id, new ReceivePaymentCommand(customer,
                OpenBook.Application.CompanyTime.Today, undeposited.Id, [], $"S{tag}", null, 64m, PaymentMethod.Check));
        });
        var cash = await app.InScope(sp => sp.GetRequiredService<PaymentService>().ReceiveAsync(new ReceivePaymentCommand(customer,
            OpenBook.Application.CompanyTime.Today, undeposited.Id, [], $"C{tag}", null, 9m, PaymentMethod.Cash)));

        await using var page = await app.SignedInAsync();
        var p = page.Page;
        await p.GotoAsync("/banking/deposits/new");
        var row = p.Locator("tr", new() { HasText = $"S{tag}" }).GetByRole(AriaRole.Checkbox);
        var cashRow = p.Locator("tr", new() { HasText = $"C{tag}" }).GetByRole(AriaRole.Checkbox);
        // A click before the circuit is up reaches only the page: click until the server ticks the row.
        var pick = p.Locator("#tick-scanned-today");
        var deadline = DateTime.UtcNow.AddMilliseconds(Slow);
        while (!await row.IsCheckedAsync() && DateTime.UtcNow < deadline)
        {
            await pick.ClickAsync();
            await p.WaitForTimeoutAsync(300);
        }

        Assert.True(await row.IsCheckedAsync());
        Assert.False(await cashRow.IsCheckedAsync());
        await p.Locator("#bank").SelectOptionAsync(bank.Id.ToString());

        await p.GetByRole(AriaRole.Button, new() { Name = "Save deposit" }).ClickAsync();
        await p.WaitForURLAsync(new Regex("/banking/deposits/[0-9a-f-]{36}$"), new() { Timeout = Slow });
        await Assertions.Expect(p.Locator("#scanned-checks img").First).ToBeVisibleAsync(new() { Timeout = Slow });

        var id = Guid.Parse(p.Url[^36..]);
        Assert.Equal(id, (await Db(db => db.CustomerPayments.AsNoTracking().SingleAsync(x => x.Id == scanned.Id))).DepositId);
        Assert.Null((await Db(db => db.CustomerPayments.AsNoTracking().SingleAsync(x => x.Id == cash.Id))).DepositId);
        await page.AssertCleanAsync();
    }

    [BrowserFact]
    public async Task A_bank_account_is_reconciled_by_ticking_what_cleared()
    {
        var tag = Tag();
        var bank = await NewAccount($"Statement {tag}", AccountType.Bank);
        var expense = await NewAccount($"Fees {tag}", AccountType.Expense);
        var income = await NewAccount($"Interest {tag}", AccountType.Income);
        var day = OpenBook.Application.CompanyTime.Today.AddDays(-3);
        await app.InScope(sp => sp.GetRequiredService<BankingService>().RecordAsync(new RecordBankTransactionCommand(
            BankTransactionKind.Receive, bank.Id, day, [new BankSplit(income.Id, 500m)])));
        await app.InScope(sp => sp.GetRequiredService<BankingService>().RecordAsync(new RecordBankTransactionCommand(
            BankTransactionKind.Spend, bank.Id, day, [new BankSplit(expense.Id, 12.50m)])));

        await using var page = await app.SignedInAsync();
        var p = page.Page;
        await p.GotoAsync($"/banking/{bank.Id}/reconcile");
        var start = p.GetByRole(AriaRole.Button, new() { Name = "Start reconciling" });
        await FillUntilAsync(p.Locator("#statement-balance"), "487.50", start);
        await start.ClickAsync();

        var finish = p.GetByRole(AriaRole.Button, new() { Name = "Finish reconciliation" });
        await Assertions.Expect(finish).ToBeDisabledAsync(new() { Timeout = Slow });
        // A tick made while the page is still saving the one before is ignored (the handler is busy): tick again until
        // everything that cleared is ticked and the difference is nil.
        var deadline = DateTime.UtcNow.AddMilliseconds(Slow);
        while (!await finish.IsEnabledAsync() && DateTime.UtcNow < deadline)
        {
            foreach (var all in await p.Locator("input[aria-label^='Tick all']").AllAsync())
                if (await all.IsEnabledAsync() && !await all.IsCheckedAsync())
                    await all.CheckAsync();
            await p.WaitForTimeoutAsync(400);
        }

        await Assertions.Expect(finish).ToBeEnabledAsync(new() { Timeout = Slow });
        await finish.ClickAsync();
        await p.WaitForURLAsync(new Regex("/banking/reconciliations/[0-9a-f-]{36}$"), new() { Timeout = Slow });

        Assert.True(await Db(db => db.Reconciliations.AsNoTracking().AnyAsync(r => r.AccountId == bank.Id && r.CompletedAt != null)));
        await page.AssertCleanAsync();
    }

    [BrowserFact]
    public async Task Customers_are_imported_from_a_csv_file_after_a_preview()
    {
        var tag = Tag();
        await using var page = await app.SignedInAsync();
        var p = page.Page;
        await p.GotoAsync("/customers/import");
        var import = p.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("^Import 2 customer") });
        var deadline = DateTime.UtcNow.AddMilliseconds(Slow);
        // The file is read over the circuit, which may not be up for the first try.
        do
        {
            await p.Locator("#file").SetInputFilesAsync(new FilePayload
            {
                Name = "customers.csv",
                MimeType = "text/csv",
                Buffer = Encoding.UTF8.GetBytes($"Name,Email\nOak Cafe {tag},oak@{tag}.test\nPine Bakery {tag},pine@{tag}.test\n"),
            });
            try
            {
                await Assertions.Expect(import).ToBeEnabledAsync(new() { Timeout = 2000 });
                break;
            }
            catch (PlaywrightException) when (DateTime.UtcNow < deadline)
            {
            }
        }
        while (true);

        await import.ClickAsync();
        await Assertions.Expect(p.Locator("body")).ToContainTextAsync("2", new() { Timeout = Slow });
        var deadline2 = DateTime.UtcNow.AddMilliseconds(Slow);
        while (await Db(db => db.Customers.CountAsync(c => c.DisplayName.EndsWith(tag))) < 2 && DateTime.UtcNow < deadline2)
            await p.WaitForTimeoutAsync(300);
        Assert.Equal(2, await Db(db => db.Customers.CountAsync(c => c.DisplayName.EndsWith(tag))));
        await page.AssertCleanAsync();
    }

    [BrowserFact]
    public async Task A_half_typed_journal_entry_comes_back_after_the_page_reloads()
    {
        var tag = Tag();
        await NewAccount($"Supplies {tag}", AccountType.Expense);

        await using var page = await app.SignedInAsync();
        var p = page.Page;
        await p.GotoAsync("/journal/new");
        await PickAsync(p, p.Locator("input[aria-label='Account']").First, $"supplies {tag}", $"Supplies {tag}");
        var debit = p.Locator("input[aria-label='Debit']").First;
        await debit.FillAsync("42");
        await debit.PressAsync("Tab");
        // Kept on the server every five seconds while it changes (L20 E6).
        await p.WaitForTimeoutAsync(6500);

        // A dropped connection reloads the page empty; a new form offers the person's latest draft of it.
        await p.ReloadAsync();
        var bringBack = p.GetByRole(AriaRole.Button, new() { Name = "Continue it" });
        await Assertions.Expect(bringBack).ToBeVisibleAsync(new() { Timeout = Slow });
        await ClickUntilAsync(bringBack, p.Locator("input[aria-label='Debit']").First, new Regex("^42(\\.00)?$"));
        await Assertions.Expect(p.Locator("input[aria-label='Account']").First).ToHaveValueAsync($"Supplies {tag}");
        await page.AssertCleanAsync();
    }

    [BrowserFact]
    public async Task An_invoice_left_at_its_suggested_number_takes_the_next_one_when_its_gone_and_a_typed_one_is_refused()
    {
        var tag = Tag();
        var (customer, _) = await InvoiceAsync(tag, 60m);
        var item = (await Db(db => db.Items.AsNoTracking().SingleAsync(i => i.Name == $"Work {tag}"))).Id;

        await using var page = await app.SignedInAsync();
        var p = page.Page;
        await p.GotoAsync($"/sales/invoices/new?customer={customer}&item={item}");
        var number = p.Locator("#number");
        var save = p.GetByRole(AriaRole.Button, new() { Name = "Save invoice" });
        await Assertions.Expect(save).ToBeEnabledAsync(new() { Timeout = Slow });
        var memo = p.Locator("#memo");
        await memo.FillAsync($"Left as suggested {tag}");
        await memo.PressAsync("Tab");
        var suggested = await number.InputValueAsync();

        // Someone else saves with that number first.
        var theirs = await app.InScope(sp => sp.GetRequiredService<InvoiceService>().CreateAsync(new CreateInvoiceCommand(customer,
            OpenBook.Application.CompanyTime.Today, [new SalesLineDraft(item, null, 1m, 60m)], Number: suggested)));
        var deadline = DateTime.UtcNow.AddMilliseconds(Slow);
        while (!Regex.IsMatch(p.Url, "/sales/invoices/[0-9a-f-]{36}$") && DateTime.UtcNow < deadline)
        {
            // The first click may come before the circuit is up.
            try
            {
                await save.ClickAsync(new() { Timeout = 1000 });
            }
            catch (TimeoutException)
            {
                // Saving, or gone with the page.
            }

            await p.WaitForTimeoutAsync(1000);
        }

        await p.WaitForURLAsync(new Regex("/sales/invoices/[0-9a-f-]{36}$"), new() { Timeout = Slow });
        var id = Guid.Parse(p.Url[^36..]);
        var saved = await Db(db => db.Invoices.AsNoTracking().SingleAsync(i => i.Id == id));
        Assert.Equal(SalesAccounts.NextNumber([theirs.Number]), saved.Number);

        // A number typed in is the person's own choice.
        await p.GotoAsync($"/sales/invoices/new?customer={customer}&item={item}");
        await Assertions.Expect(save).ToBeEnabledAsync(new() { Timeout = Slow });
        // The server greys the button out without a number: then the typing reaches it.
        deadline = DateTime.UtcNow.AddMilliseconds(Slow);
        while (await save.IsEnabledAsync() && DateTime.UtcNow < deadline)
        {
            await number.FillAsync(theirs.Number);
            await number.FillAsync(string.Empty);
            await number.PressAsync("Tab");
            await p.WaitForTimeoutAsync(500);
        }

        await FillUntilAsync(number, theirs.Number, save);
        await save.ClickAsync();
        await Assertions.Expect(p.Locator(".alert.error")).ToContainTextAsync($"Invoice number {theirs.Number} is already used.", new() { Timeout = Slow });
        Assert.Equal(3, await Db(db => db.Invoices.CountAsync(i => i.CustomerId == customer)));
        await page.AssertCleanAsync();
    }

    [BrowserFact]
    public async Task A_lines_tax_is_changed_from_its_items_setting_and_kept()
    {
        // L20 E2: the Tax box shows on every item line, even with no tax code chosen, and changes that line only.
        var tag = Tag();
        var income = await NewAccount($"Taxed sales {tag}", AccountType.Income);
        var agency = await app.InScope(sp => sp.GetRequiredService<OpenBook.Application.SalesTax.SalesTaxService>().CreateAgencyAsync(new OpenBook.Application.SalesTax.TaxAgencyDetails($"Revenue {tag}")));
        await app.InScope(sp => sp.GetRequiredService<OpenBook.Application.SalesTax.SalesTaxService>().CreateRateAsync(new OpenBook.Domain.SalesTax.TaxRateDetails($"State {tag}", agency.Id, 6m)));
        var customer = await app.InScope(sp => sp.GetRequiredService<CustomerService>().CreateAsync(new CustomerDetails($"Untaxed Co {tag}")));
        var item = await app.InScope(sp => sp.GetRequiredService<ItemService>().CreateAsync(new ItemDetails($"Widget {tag}", ItemType.Service, income.Id, 10m, Taxable: true)));

        await using var page = await app.SignedInAsync();
        var p = page.Page;
        await p.GotoAsync($"/sales/invoices/new?customer={customer.Id}&item={item.Id}");
        var taxed = p.Locator("input[aria-label='Taxable']").First;
        await Assertions.Expect(taxed).ToBeCheckedAsync(new() { Timeout = Slow });

        // The first click may come before the circuit is up: until the line says it differs from its item.
        var note = p.Locator(".tax-note").First;
        var deadline = DateTime.UtcNow.AddMilliseconds(Slow);
        while (true)
        {
            if (await taxed.IsCheckedAsync())
                await taxed.ClickAsync();
            try
            {
                await Assertions.Expect(note).ToHaveTextAsync("item: taxable", new() { Timeout = 1000 });
                break;
            }
            catch (PlaywrightException) when (DateTime.UtcNow < deadline)
            {
                await taxed.CheckAsync();
            }
        }

        await Assertions.Expect(p.Locator("input[aria-label='Tax every line']")).Not.ToBeCheckedAsync();
        await p.GetByRole(AriaRole.Button, new() { Name = "Save invoice" }).ClickAsync();
        await p.WaitForURLAsync(new Regex("/sales/invoices/[0-9a-f-]{36}$"), new() { Timeout = Slow });
        var id = Guid.Parse(p.Url[^36..]);
        var invoice = await Db(db => db.Invoices.AsNoTracking().SingleAsync(i => i.Id == id));
        Assert.False(Assert.Single(invoice.Lines).Taxable);
        Assert.True((await Db(db => db.Items.AsNoTracking().SingleAsync(i => i.Id == item.Id))).Taxable);
        await page.AssertCleanAsync();
    }

    [BrowserFact]
    public async Task An_invoice_is_entered_by_keyboard_alone()
    {
        // L20 E3: the line grid's keys, from the first line to the saved invoice.
        var tag = Tag();
        var income = await NewAccount($"Keyed sales {tag}", AccountType.Income);
        var customer = await app.InScope(sp => sp.GetRequiredService<CustomerService>().CreateAsync(new CustomerDetails($"Keyboard Co {tag}")));
        var apples = await app.InScope(sp => sp.GetRequiredService<ItemService>().CreateAsync(new ItemDetails($"Apples {tag}", ItemType.Service, income.Id, 2m)));
        var pears = await app.InScope(sp => sp.GetRequiredService<ItemService>().CreateAsync(new ItemDetails($"Pears {tag}", ItemType.Service, income.Id, 5m)));

        await using var page = await app.SignedInAsync();
        var p = page.Page;
        await p.GotoAsync($"/sales/invoices/new?customer={customer.Id}");
        var products = p.Locator("input[aria-label='Product or service']");
        var quantities = p.Locator("input[aria-label='Quantity']");
        var expect = new LocatorAssertionsToBeFocusedOptions { Timeout = Slow };

        // Enter in the product picker chooses and goes on to the quantity; choosing on the last line adds a blank one.
        await OpenPickerAsync(p, products.Nth(0));
        await products.Nth(0).PressSequentiallyAsync($"apples {tag}");
        await Assertions.Expect(p.Locator($"#{await products.Nth(0).GetAttributeAsync("aria-controls")} .search-option.active")).ToContainTextAsync($"Apples {tag}", new() { Timeout = Slow });
        await p.Keyboard.PressAsync("Enter");
        await Assertions.Expect(quantities.Nth(0)).ToBeFocusedAsync(expect);
        await Assertions.Expect(products).ToHaveCountAsync(2, new() { Timeout = Slow });
        await p.Keyboard.TypeAsync("3");

        // Down: the same column a line below. The arrows don't change the number.
        await p.Keyboard.PressAsync("ArrowDown");
        await Assertions.Expect(quantities.Nth(1)).ToBeFocusedAsync(expect);
        await Assertions.Expect(quantities.Nth(0)).ToHaveValueAsync("3", new() { Timeout = Slow });

        // Left from an empty box: the description, then the product picker, whose list stays closed.
        await p.Keyboard.PressAsync("ArrowLeft");
        await Assertions.Expect(p.Locator("input[aria-label='Description']").Nth(1)).ToBeFocusedAsync(expect);
        await p.Keyboard.PressAsync("ArrowLeft");
        await Assertions.Expect(products.Nth(1)).ToBeFocusedAsync(expect);
        await Assertions.Expect(products.Nth(1)).ToHaveAttributeAsync("aria-expanded", "false");

        // Typing opens the list.
        await p.Keyboard.TypeAsync($"pears {tag}");
        await Assertions.Expect(p.Locator($"#{await products.Nth(1).GetAttributeAsync("aria-controls")} .search-option.active")).ToContainTextAsync($"Pears {tag}", new() { Timeout = Slow });
        await p.Keyboard.PressAsync("Enter");
        await Assertions.Expect(quantities.Nth(1)).ToBeFocusedAsync(expect);
        await p.Keyboard.TypeAsync("2");

        // Ctrl + D copies the line under it; Ctrl + Delete takes the copy away again.
        await p.Keyboard.PressAsync("Control+d");
        await Assertions.Expect(products).ToHaveCountAsync(4, new() { Timeout = Slow });
        await Assertions.Expect(products.Nth(2)).ToHaveValueAsync($"Pears {tag}", new() { Timeout = Slow });
        await Assertions.Expect(quantities.Nth(2)).ToBeFocusedAsync(expect);
        await p.Keyboard.PressAsync("Control+Delete");
        await Assertions.Expect(products).ToHaveCountAsync(3, new() { Timeout = Slow });
        // The focus goes to the same box of the line now in the copy's place (the blank one).
        await Assertions.Expect(quantities.Nth(2)).ToBeFocusedAsync(expect);

        // Alt + Up moves the pears above the apples. Going to another box straight after a key keeps the focus there,
        // however late the page redraws (failed on a slow CI runner when the redraw pulled it back, 2026-12-01).
        await quantities.Nth(1).FocusAsync();
        await p.Keyboard.PressAsync("Alt+ArrowUp");
        await Assertions.Expect(products.Nth(0)).ToHaveValueAsync($"Pears {tag}", new() { Timeout = Slow });
        await Assertions.Expect(quantities.Nth(0)).ToBeFocusedAsync(expect);

        // Ctrl + Enter saves; the blank line isn't saved.
        await p.Keyboard.PressAsync("Control+Enter");
        await p.WaitForURLAsync(new Regex("/sales/invoices/[0-9a-f-]{36}$"), new() { Timeout = Slow });
        var id = Guid.Parse(p.Url[^36..]);
        var invoice = await Db(db => db.Invoices.AsNoTracking().SingleAsync(i => i.Id == id));
        Assert.Equal([(pears.Id, 2m), (apples.Id, 3m)], invoice.Lines.OrderBy(l => l.LineNumber).Select(l => (l.ItemId!.Value, l.Quantity)));
        Assert.Equal(16m, invoice.Total);
        await page.AssertCleanAsync();
    }

    [BrowserFact]
    public async Task Tab_from_an_open_picker_goes_on_to_the_next_field()
    {
        // UI pass 2026-12-11: Chrome made the scrolling list a Tab stop, so Tab went into the list, which closed and
        // dropped the focus on the page. It only does that once the list is long enough to scroll.
        var tag = Tag();
        for (var i = 0; i < 15; i++)
            await app.InScope(sp => sp.GetRequiredService<CustomerService>().CreateAsync(new CustomerDetails($"Tabbing {i:00} {tag}")));
        await using var page = await app.SignedInAsync();
        var p = page.Page;
        await p.GotoAsync("/sales/invoices/new");
        var customer = p.Locator("#customer");
        await OpenPickerAsync(p, customer);
        await p.Keyboard.PressAsync("Tab");
        await Assertions.Expect(p.Locator("#number")).ToBeFocusedAsync(new() { Timeout = Slow });
        await Assertions.Expect(customer).ToHaveAttributeAsync("aria-expanded", "false", new() { Timeout = Slow });
        await page.AssertCleanAsync();
    }

    [BrowserFact]
    public async Task An_items_fields_show_on_the_line_when_its_picked_and_typed_values_are_saved()
    {
        // L20 E4: item fields marked for invoices show as soon as the item is picked, under the description or in a
        // column of their own, and what's typed on the line is what the invoice keeps. Invoices only, switched off after,
        // since the company is shared.
        var tag = Tag();
        var fields = await app.InScope(async sp =>
        {
            var service = sp.GetRequiredService<OpenBook.Application.CustomFields.CustomFieldService>();
            return (
                Pack: await service.CreateAsync(OpenBook.Domain.CustomFields.CustomFieldTarget.Item, new OpenBook.Domain.CustomFields.CustomFieldDetails(
                    $"Pack {tag}", OpenBook.Domain.CustomFields.CustomFieldType.Text, Documents: OpenBook.Domain.CustomFields.CustomFieldDocuments.Invoice)),
                Shelf: await service.CreateAsync(OpenBook.Domain.CustomFields.CustomFieldTarget.Item, new OpenBook.Domain.CustomFields.CustomFieldDetails(
                    $"Shelf {tag}", OpenBook.Domain.CustomFields.CustomFieldType.Text, Documents: OpenBook.Domain.CustomFields.CustomFieldDocuments.Invoice,
                    Placement: OpenBook.Domain.CustomFields.CustomFieldPlacement.Column)));
        });
        try
        {
            var income = await NewAccount($"Packed sales {tag}", AccountType.Income);
            var customer = await app.InScope(sp => sp.GetRequiredService<CustomerService>().CreateAsync(new CustomerDetails($"Packed Co {tag}")));
            var item = await app.InScope(sp => sp.GetRequiredService<ItemService>().CreateAsync(new ItemDetails($"Crate {tag}", ItemType.Service, income.Id, 30m)));
            await app.InScope(sp => sp.GetRequiredService<OpenBook.Application.CustomFields.CustomFieldService>().SaveAsync("item", item.Id,
                new Dictionary<Guid, string?> { [fields.Pack.Id] = "Case of 12", [fields.Shelf.Id] = "A1" }));

            await using var page = await app.SignedInAsync();
            var p = page.Page;
            await p.GotoAsync($"/sales/invoices/new?customer={customer.Id}");
            await Assertions.Expect(p.Locator("table.entry th", new() { HasTextString = $"Shelf {tag}" })).ToBeVisibleAsync(new() { Timeout = Slow });
            var pack = p.GetByLabel($"Pack {tag}");
            var shelf = p.GetByLabel($"Shelf {tag}");
            await Assertions.Expect(pack).ToHaveCountAsync(0);

            await PickAsync(p, p.Locator("input[aria-label='Product or service']").First, $"crate {tag}", $"Crate {tag}");
            await Assertions.Expect(pack).ToHaveValueAsync("Case of 12", new() { Timeout = Slow });
            await Assertions.Expect(shelf.First).ToHaveValueAsync("A1", new() { Timeout = Slow });
            await pack.FillAsync("Case of 6");
            await pack.PressAsync("Tab");
            await shelf.First.FillAsync("");
            await shelf.First.PressAsync("Tab");

            await p.GetByRole(AriaRole.Button, new() { Name = "Save invoice" }).ClickAsync();
            await p.WaitForURLAsync(new Regex("/sales/invoices/[0-9a-f-]{36}$"), new() { Timeout = Slow });
            var id = Guid.Parse(p.Url[^36..]);
            var saved = await app.InScope(sp => sp.GetRequiredService<OpenBook.Application.CustomFields.CustomFieldService>().LineValuesAsync(id));
            Assert.Equal(new Dictionary<Guid, string> { [fields.Pack.Id] = "Case of 6" }, Assert.Single(saved).Value);
            await Assertions.Expect(p.Locator(".field-line", new() { HasTextString = $"Pack {tag}: Case of 6" })).ToBeVisibleAsync(new() { Timeout = Slow });
            await page.AssertCleanAsync();
        }
        finally
        {
            await app.InScope(async sp =>
            {
                var service = sp.GetRequiredService<OpenBook.Application.CustomFields.CustomFieldService>();
                await service.SetActiveAsync(fields.Pack.Id, false);
                return await service.SetActiveAsync(fields.Shelf.Id, false);
            });
        }
    }

    [BrowserFact]
    public async Task A_lines_item_is_changed_in_a_panel_from_the_invoice()
    {
        // L20 E5: Ctrl + E on a line opens its item in a panel; saving updates the item, reprices the automatic line and,
        // with "Also update this line", copies the new description and field. Someone else's change since is refused.
        var tag = Tag();
        var pack = await app.InScope(sp => sp.GetRequiredService<OpenBook.Application.CustomFields.CustomFieldService>().CreateAsync(
            OpenBook.Domain.CustomFields.CustomFieldTarget.Item, new OpenBook.Domain.CustomFields.CustomFieldDetails(
                $"Box {tag}", OpenBook.Domain.CustomFields.CustomFieldType.Text, Documents: OpenBook.Domain.CustomFields.CustomFieldDocuments.Invoice)));
        try
        {
            var income = await NewAccount($"Panel sales {tag}", AccountType.Income);
            var customer = await app.InScope(sp => sp.GetRequiredService<CustomerService>().CreateAsync(new CustomerDetails($"Panel Co {tag}")));
            var item = await app.InScope(sp => sp.GetRequiredService<ItemService>().CreateAsync(new ItemDetails($"Tray {tag}", ItemType.Service, income.Id, 10m, $"Tray {tag}")));
            await app.InScope(sp => sp.GetRequiredService<OpenBook.Application.CustomFields.CustomFieldService>().SaveAsync("item", item.Id,
                new Dictionary<Guid, string?> { [pack.Id] = "Box of 12" }));

            await using var page = await app.SignedInAsync();
            var p = page.Page;
            await p.GotoAsync($"/sales/invoices/new?customer={customer.Id}");
            await PickAsync(p, p.Locator("input[aria-label='Product or service']").First, $"tray {tag}", $"Tray {tag}");
            var quantity = p.Locator("input[aria-label='Quantity']").First;
            await Assertions.Expect(quantity).ToBeFocusedAsync(new() { Timeout = Slow });

            // Ctrl + E opens the panel on the item, the name box focused.
            await p.Keyboard.PressAsync("Control+e");
            var panel = p.Locator(".item-panel");
            await Assertions.Expect(panel.GetByLabel("Name")).ToBeFocusedAsync(new() { Timeout = Slow });
            await Assertions.Expect(panel.GetByLabel($"Box {tag}")).ToHaveValueAsync("Box of 12");
            await panel.GetByLabel("Sales price").FillAsync("12");
            await panel.Locator("textarea").FillAsync($"Tray {tag}, stacking");
            await panel.GetByLabel($"Box {tag}").FillAsync("Box of 6");
            await panel.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
            await Assertions.Expect(panel).ToHaveCountAsync(0, new() { Timeout = Slow });
            await Assertions.Expect(quantity).ToBeFocusedAsync(new() { Timeout = Slow });

            // The automatic price followed the item; the line took the new description and field.
            await Assertions.Expect(p.Locator("input[aria-label='Rate']").First).ToHaveValueAsync(new Regex(@"^12(\.00)?$"), new() { Timeout = Slow });
            await Assertions.Expect(p.Locator("input[aria-label='Description']").First).ToHaveValueAsync($"Tray {tag}, stacking");
            await Assertions.Expect(p.GetByLabel($"Box {tag}").First).ToHaveValueAsync("Box of 6");
            var changed = await Db(db => db.Items.AsNoTracking().SingleAsync(i => i.Id == item.Id));
            Assert.Equal((12m, $"Tray {tag}, stacking"), (changed.Rate, changed.Description));

            // Opened again, then changed by someone else: saving is refused and the item keeps their change.
            await p.Locator("button[data-line-action='edit-item']").First.ClickAsync();
            await Assertions.Expect(panel.GetByLabel("Name")).ToBeFocusedAsync(new() { Timeout = Slow });
            await app.InScope(sp => sp.GetRequiredService<ItemService>().UpdateAsync(item.Id, changed.Details() with { Rate = 15m }));
            await panel.GetByLabel("Sales price").FillAsync("13");
            await panel.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
            await Assertions.Expect(panel.Locator(".alert.error")).ToBeVisibleAsync(new() { Timeout = Slow });
            await panel.GetByRole(AriaRole.Button, new() { Name = "Cancel" }).ClickAsync();
            Assert.Equal(15m, (await Db(db => db.Items.AsNoTracking().SingleAsync(i => i.Id == item.Id))).Rate);

            await p.GetByRole(AriaRole.Button, new() { Name = "Save invoice" }).ClickAsync();
            await p.WaitForURLAsync(new Regex("/sales/invoices/[0-9a-f-]{36}$"), new() { Timeout = Slow });
            var id = Guid.Parse(p.Url[^36..]);
            var line = Assert.Single((await Db(db => db.Invoices.AsNoTracking().SingleAsync(i => i.Id == id))).Lines);
            Assert.Equal($"Tray {tag}, stacking", line.Description);
            var saved = await app.InScope(sp => sp.GetRequiredService<OpenBook.Application.CustomFields.CustomFieldService>().LineValuesAsync(id));
            Assert.Equal("Box of 6", Assert.Single(saved).Value[pack.Id]);
            await page.AssertCleanAsync();
        }
        finally
        {
            await app.InScope(sp => sp.GetRequiredService<OpenBook.Application.CustomFields.CustomFieldService>().SetActiveAsync(pack.Id, false));
        }
    }

    /// <summary>Types into a box until the button it unlocks is enabled: the first typing may come before the circuit is up.</summary>
    private static async Task FillUntilAsync(ILocator input, string value, ILocator unlocks)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(Slow);
        while (true)
        {
            await input.FillAsync(value);
            await input.PressAsync("Tab");
            try
            {
                await Assertions.Expect(unlocks).ToBeEnabledAsync(new() { Timeout = 1000 });
                return;
            }
            catch (PlaywrightException) when (DateTime.UtcNow < deadline)
            {
            }
        }
    }

    /// <summary>Clicks until a box shows what the click should have put there (the circuit may not be up for the first).</summary>
    private static async Task ClickUntilAsync(ILocator button, ILocator box, Regex expected)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(Slow);
        while (true)
        {
            await button.ClickAsync();
            try
            {
                await Assertions.Expect(box).ToHaveValueAsync(expected, new() { Timeout = 1000 });
                return;
            }
            catch (PlaywrightException) when (DateTime.UtcNow < deadline)
            {
            }
        }
    }

    private async Task<(Guid Customer, Guid Invoice)> InvoiceAsync(string tag, decimal amount)
    {
        var income = await NewAccount($"Sales {tag}", AccountType.Income);
        var customer = await app.InScope(sp => sp.GetRequiredService<CustomerService>().CreateAsync(new CustomerDetails($"Payer {tag}")));
        var item = await app.InScope(sp => sp.GetRequiredService<ItemService>().CreateAsync(new ItemDetails($"Work {tag}", ItemType.Service, income.Id, amount)));
        var invoice = await app.InScope(sp => sp.GetRequiredService<InvoiceService>().CreateAsync(new CreateInvoiceCommand(customer.Id,
            OpenBook.Application.CompanyTime.Today.AddDays(-10), [new SalesLineDraft(item.Id, null, 1m, amount)])));
        return (customer.Id, invoice.Id);
    }

    private Task<Account> NewAccount(string name, AccountType type) =>
        app.InScope(sp => sp.GetRequiredService<AccountService>().CreateAsync(new CreateAccountCommand(name, type)));

    private Task<T> Db<T>(Func<OpenBookDbContext, Task<T>> read) => app.InScope(sp => read(sp.GetRequiredService<OpenBookDbContext>()));

    private static string Tag() => Guid.NewGuid().ToString("N")[..6];
}
