using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Banking;
using OpenBook.Application.Import;
using OpenBook.Application.Ledger;
using OpenBook.Application.Sales;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Banking;
using OpenBook.Domain.Common;
using OpenBook.Domain.Sales;

namespace OpenBook.Integration.Tests;

/// <summary>
/// The bank feed with fewer clicks: matching every sure line at once, the category a payee had last time, a customer's
/// payment that came back, and bank files whose columns nobody named.
/// </summary>
public sealed class BankFeedFewerClicksTests : BankingFixture
{
    private Task<T> In<TService, T>(Func<TService, Task<T>> work) where TService : notnull => Db.InScope(sp => work(sp.GetRequiredService<TService>()));

    private static DateOnly D(int month, int day) => new(2026, month, day);

    private Task<FeedImportResult> FromBank(params FeedLine[] lines) => In<BankFeedService, FeedImportResult>(s => s.QueueAsync(Checking.Id, lines));

    private static FeedLine Line(DateOnly date, decimal amount, string text, string? reference = null) => new(date, amount, text, reference, null);

    private Task<IReadOnlyList<FeedReviewItem>> Review(BankFeedStatus status = BankFeedStatus.Pending) =>
        In<BankFeedService, IReadOnlyList<FeedReviewItem>>(s => s.ReviewAsync(Checking.Id, status));

    private Task<int> MatchSure() => In<BankFeedService, int>(s => s.MatchSureAsync(Checking.Id));

    private Task<BankImportPreview> Preview(string csv, BankImportOptions? options = null) =>
        In<BankFeedService, BankImportPreview>(s => s.PreviewAsync(Checking.Id, csv, options ?? new BankImportOptions()));

    [Fact]
    public async Task Every_line_that_can_only_be_one_entry_is_matched_at_once_and_the_others_are_left()
    {
        await Spend(Checking, D(3, 2), 40m, Supplies, "Paper Co");
        await Spend(Checking, D(3, 2), 75m, Supplies, "Ink Co");
        await Spend(Checking, D(3, 20), 75m, Supplies, "Ink Co");
        await Spend(Checking, D(3, 1), 60m, Supplies, "Far Co");
        await Spend(Checking, D(1, 5), 500m, Rent, "Landlord", "1042");
        await FromBank(
            Line(D(3, 4), -40m, "PAPER CO"),        // the only one, two days apart
            Line(D(3, 21), -75m, "INK CO"),         // two entries have this amount
            Line(D(3, 12), -60m, "FAR CO"),         // the only one, but eleven days apart
            Line(D(5, 4), -500m, "CHECK 01042"),    // four months later, with the check's number
            Line(D(3, 5), -9m, "NOTHING LIKE IT"));

        Assert.Equal(2, (await Review()).Count(r => r.SureMatch is not null));
        Assert.Equal(2, await MatchSure());

        Assert.Equal([-75m, -60m, -9m], (await Review()).Select(r => r.Item.Amount).Order());
        Assert.Equal([-500m, -40m], (await Review(BankFeedStatus.Matched)).Select(r => r.Item.Amount).Order());
        Assert.Equal(0, await MatchSure());
        // Nothing new was posted: the money is in the books once.
        Assert.Equal(-750m, await Balance(Checking));
    }

    [Fact]
    public async Task Two_lines_for_one_entry_another_check_number_or_an_open_invoice_make_a_match_unsure()
    {
        await Spend(Checking, D(3, 2), 40m, Supplies, "Paper Co");
        await Spend(Checking, D(3, 2), 80m, Supplies, "Ink Co", "2001");
        await Receive(Checking, D(3, 2), 300m, Sales, "Acme");
        var customer = await In<CustomerService, Customer>(s => s.CreateAsync(new CustomerDetails("Acme")));
        var work = await In<ItemService, Item>(s => s.CreateAsync(new ItemDetails("Work", ItemType.Service, Sales.Id)));
        await In<InvoiceService, Invoice>(s => s.CreateAsync(new CreateInvoiceCommand(customer.Id, D(2, 1), [new SalesLineDraft(work.Id, "Work", 1m, 300m)])));
        await FromBank(
            Line(D(3, 3), -40m, "PAPER CO"), Line(D(3, 4), -40m, "PAPER CO"),
            Line(D(3, 3), -80m, "CHECK", "2002"),
            Line(D(3, 3), 300m, "ACME"));

        Assert.All(await Review(), r => Assert.Null(r.SureMatch));
        Assert.All(await Review(), r => Assert.NotEmpty(r.Matches));
        Assert.Equal(0, await MatchSure());
    }

    [Fact]
    public async Task A_payee_seen_before_comes_with_last_times_category_and_a_rule_goes_first()
    {
        await FromBank(Line(D(3, 2), -21.50m, "POS PURCHASE STARBUCKS #1183 ATLANTA"), Line(D(3, 2), -50m, "ATM WITHDRAWAL 88112"));
        foreach (var r in await Review())
            await In<BankFeedService, BankTransaction>(s => s.AddAsync(r.Item.Id, new AddFeedItemCommand(Supplies.Id, "Starbucks")));
        await FromBank(Line(D(4, 2), -9.75m, "POS PURCHASE STARBUCKS #0420 ATLANTA"), Line(D(4, 3), -60m, "ATM WITHDRAWAL 91007"), Line(D(4, 4), 9.75m, "STARBUCKS ATLANTA"));

        var lines = (await Review()).ToDictionary(r => r.Item.Amount);
        var last = lines[-9.75m].LastTime!;
        Assert.Equal((Supplies.Id, "Starbucks", D(3, 2)), (last.CategoryAccountId, last.Payee, last.Date));
        // A cash withdrawal says nothing of what it was for, and money back isn't a purchase.
        Assert.Null(lines[-60m].LastTime);
        Assert.Null(lines[9.75m].LastTime);

        await In<BankRuleService, BankRule>(s => s.CreateAsync(new BankRuleDetails("Coffee", "STARBUCKS", Rent.Id, RuleDirection.MoneyOut)));
        lines = (await Review()).ToDictionary(r => r.Item.Amount);
        Assert.Null(lines[-9.75m].LastTime);
        Assert.Equal(Rent.Id, lines[-9.75m].Suggestion!.CategoryAccountId);
    }

    [Fact]
    public async Task A_category_switched_off_since_or_a_split_isnt_offered_again()
    {
        await FromBank(Line(D(3, 2), -20m, "PAPER CO"), Line(D(3, 3), -30m, "INK CO"));
        var lines = (await Review()).ToDictionary(r => r.Item.Amount);
        await In<BankFeedService, BankTransaction>(s => s.AddAsync(lines[-20m].Item.Id, new AddFeedItemCommand(Supplies.Id)));
        await In<BankFeedService, BankTransaction>(s => s.AddAsync(lines[-30m].Item.Id,
            new AddFeedItemCommand(Supplies.Id, Splits: [new BankSplit(Supplies.Id, 10m), new BankSplit(Rent.Id, 20m)])));
        await FromBank(Line(D(4, 2), -21m, "PAPER CO"), Line(D(4, 3), -31m, "INK CO"));
        lines = (await Review()).ToDictionary(r => r.Item.Amount);
        Assert.NotNull(lines[-21m].LastTime);
        Assert.Null(lines[-31m].LastTime);

        await In<OpenBook.Application.Accounts.AccountService, Account>(s => s.DeactivateAsync(Supplies.Id));
        Assert.All(await Review(), r => Assert.Null(r.LastTime));
    }

    private async Task<(Customer Customer, Invoice Invoice, CustomerPayment Payment)> PaidInvoice(decimal amount, DateOnly paid, string? reference)
    {
        var customer = await In<CustomerService, Customer>(s => s.CreateAsync(new CustomerDetails($"Acme {amount}")));
        var work = await In<ItemService, Item>(s => s.CreateAsync(new ItemDetails("Work", ItemType.Service, Sales.Id)));
        var invoice = await In<InvoiceService, Invoice>(s => s.CreateAsync(new CreateInvoiceCommand(customer.Id, D(2, 1), [new SalesLineDraft(work.Id, "Work", 1m, amount)])));
        var payment = await In<PaymentService, CustomerPayment>(s => s.ReceiveAsync(new ReceivePaymentCommand(customer.Id, paid, Checking.Id, [new ApplyToInvoice(invoice.Id, amount)], Reference: reference)));
        return (customer, invoice, payment);
    }

    private Task<IReadOnlyDictionary<Guid, IReadOnlyList<FeedReturn>>> Returns() =>
        Db.InScope(async sp => await sp.GetRequiredService<FeedReturnService>().CandidatesAsync(Checking.Id,
            await sp.GetRequiredService<IBankingStore>().ListFeedItemsAsync(Checking.Id, default)));

    [Fact]
    public async Task A_line_for_a_payment_that_came_back_records_the_return_and_is_matched_to_it()
    {
        var (_, invoice, payment) = await PaidInvoice(300m, D(3, 2), "5512");
        await FromBank(Line(D(3, 9), -300m, "DEPOSITED ITEM RETURNED"), Line(D(3, 9), -12m, "RETURNED ITEM FEE"), Line(D(3, 9), -300m, "OFFICE DEPOT"));

        var offered = Assert.Single(await Returns());
        Assert.Equal((payment.Id, "5512"), (offered.Value.Single().PaymentId, offered.Value.Single().Reference));
        await In<FeedReturnService, Guid>(s => s.ApplyAsync(offered.Key, payment.Id));

        var back = await Db.InDb(d => d.CustomerPayments.SingleAsync(p => p.Id == payment.Id));
        Assert.Equal((D(3, 9), 0m), (back.ReturnedOn, back.ReturnFee));
        Assert.Equal(300m, (await Db.InDb(d => d.Invoices.Include(i => i.Lines).SingleAsync(i => i.Id == invoice.Id))).Balance);
        Assert.Equal(2, (await Review()).Count);
        Assert.Equal(0m, await Balance(Checking));
        Assert.Empty(await Returns());
        await Assert.ThrowsAsync<DomainException>(() => In<FeedReturnService, Guid>(s => s.ApplyAsync(offered.Key, payment.Id)));
    }

    [Fact]
    public async Task A_payment_of_another_amount_or_another_account_cant_be_the_one_that_came_back()
    {
        var (_, _, payment) = await PaidInvoice(300m, D(3, 2), null);
        await FromBank(Line(D(3, 9), -299m, "RETURNED ITEM"));
        await In<BankFeedService, FeedImportResult>(s => s.QueueAsync(Visa.Id, [Line(D(3, 9), -300m, "RETURNED ITEM")]));
        var line = Assert.Single(await Review()).Item.Id;
        var card = await Db.InDb(d => d.BankFeedItems.Where(i => i.AccountId == Visa.Id).Select(i => i.Id).SingleAsync());

        Assert.Empty(await Returns());
        Assert.Equal("feed.return_amount", (await Assert.ThrowsAsync<DomainException>(() => In<FeedReturnService, Guid>(s => s.ApplyAsync(line, payment.Id)))).Code);
        Assert.Equal("feed.return_account", (await Assert.ThrowsAsync<DomainException>(() => In<FeedReturnService, Guid>(s => s.ApplyAsync(card, payment.Id)))).Code);
        Assert.Null((await Db.InDb(d => d.CustomerPayments.SingleAsync())).ReturnedOn);
    }

    /// <summary>The return was recorded on the payment's page with the bank's fee: one entry of 312, two lines at the bank (EV-3).</summary>
    [Fact]
    public async Task A_return_recorded_with_its_fee_matches_the_banks_two_lines_and_both_are_ticked()
    {
        var (_, _, payment) = await PaidInvoice(300m, D(3, 2), null);
        await In<PaymentService, CustomerPayment>(s => s.ReturnAsync(payment.Id, D(3, 9), 12m, null, "Bounced"));
        await FromBank(Line(D(3, 9), -300m, "RETURNED ITEM"), Line(D(3, 9), -12m, "RETURNED ITEM FEE"));

        var fee = (await Review()).Single(r => r.Item.Amount == -12m);
        await In<BankFeedService, int>(async s => { await s.MatchAsync(fee.Item.Id, Assert.Single(fee.Matches).JournalEntryId); return 0; });

        // Only the fee has come through so far, so only its line starts out ticked.
        var half = await Reconciling(s => s.StartAsync(Checking.Id, D(3, 31), 0m));
        var lines = (await Reconciling(s => s.GetWorksheetAsync(half.Id))).Items.ToDictionary(l => l.Line.JournalLineId, l => l.Line.Amount);
        Assert.Equal([-12m], half.ClearedLineIds.Select(id => lines[id]));
        await Reconciling(async s => { await s.CancelAsync(half.Id); return 0; });

        var rest = Assert.Single(await Review());
        await In<BankFeedService, int>(async s => { await s.MatchAsync(rest.Item.Id, Assert.Single(rest.Matches).JournalEntryId); return 0; });
        Assert.Empty(await Review());
        var full = await Reconciling(s => s.StartAsync(Checking.Id, D(3, 31), 0m));
        Assert.Equal([-300m, -12m], full.ClearedLineIds.Select(id => lines[id]).Order());

        // Taking the return back puts both lines back for review.
        await Reconciling(async s => { await s.CancelAsync(full.Id); return 0; });
        await In<PaymentService, CustomerPayment>(s => s.UndoReturnAsync(payment.Id, "Wrong one"));
        Assert.Equal(2, (await Review()).Count);
    }

    private const string WellsFargo = "\"03/02/2026\",\"-42.10\",\"*\",\"\",\"PURCHASE AUTHORIZED ON 03/01 PUBLIX\"\n\"03/14/2026\",\"1,200.00\",\"*\",\"\",\"ACME CORP PAYMENT\"\n\"03/15/2026\",\"-500.00\",\"*\",\"1042\",\"CHECK\"\n";

    [Fact]
    public async Task A_file_without_headings_is_read_by_what_its_columns_hold()
    {
        var preview = await Preview(WellsFargo);

        Assert.True(preview.Guessed);
        Assert.Equal([(D(3, 2), -42.10m), (D(3, 14), 1200m), (D(3, 15), -500m)], preview.Rows.Select(r => (r.Date!.Value, r.Amount!.Value)));
        Assert.Equal(["PURCHASE AUTHORIZED ON 03/01 PUBLIX", "ACME CORP PAYMENT", "CHECK"], preview.Rows.Select(r => r.Payee));
        Assert.Equal("1042", preview.Rows[2].Reference);
    }

    [Theory]
    // Money out and money in apart, with the balance after.
    [InlineData("3/2/2026,PUBLIX,42.10,,957.90\n3/14/2026,ACME,,1200.00,2157.90\n")]
    // One amount without a sign, and a column that says which way it went.
    [InlineData("3/2/2026,DEBIT,42.10,PUBLIX\n3/14/2026,CREDIT,1200.00,ACME\n")]
    [InlineData("Date,Description,Transaction Type,Amount\n3/2/2026,PUBLIX,Debit,42.10\n3/14/2026,ACME,Credit,1200.00\n")]
    [InlineData("Posting Date,Amount,Credit Debit Indicator,Description\n3/2/2026,42.10,Debit,PUBLIX\n3/14/2026,1200.00,Credit,ACME\n")]
    // The side written after the amount.
    [InlineData("Date,Description,Amount\n3/2/2026,PUBLIX,42.10 DR\n3/14/2026,ACME,\"1,200.00 CR\"\n")]
    public async Task Money_out_is_told_from_money_in(string csv)
    {
        var preview = await Preview(csv);
        Assert.Equal([(-42.10m, "PUBLIX"), (1200m, "ACME")], preview.Rows.Select(r => (r.Amount!.Value, r.Payee!)));
        Assert.Null(preview.Notice);
    }

    /// <summary>Chase's own files: Details says DEBIT or CREDIT, and the amounts have their sign already.</summary>
    [Fact]
    public async Task Amounts_with_a_sign_keep_it_whatever_another_column_says()
    {
        var preview = await Preview("Details,Posting Date,Description,Amount,Type,Balance,Check or Slip #\nDEBIT,03/02/2026,PUBLIX,-42.10,DEBIT_CARD,957.90,\nCHECK,03/15/2026,CHECK 1042,-500.00,CHECK_PAID,457.90,1042\nCREDIT,03/16/2026,REFUND,12.00,MISC_CREDIT,469.90,\n");
        Assert.Equal([-42.10m, -500m, 12m], preview.Rows.Select(r => r.Amount!.Value));
        Assert.Equal(["PUBLIX", "CHECK 1042", "REFUND"], preview.Rows.Select(r => r.Payee));
        Assert.Equal("1042", preview.Rows[1].Reference);
    }

    [Fact]
    public async Task A_file_that_reads_as_all_money_in_or_without_words_says_so()
    {
        Assert.Contains("money in", (await Preview("Date,Description,Amount\n3/2/2026,A,1.00\n3/3/2026,B,2.00\n3/4/2026,C,3.00\n")).Notice, StringComparison.Ordinal);
        Assert.Contains("description", (await Preview("Date,Amount,What for\n3/2/2026,-1.00,Lunch\n")).Notice, StringComparison.Ordinal);
    }

    private const string Odd = "When,What for,Sum,Side\n3/2/2026,PUBLIX,42.10,1\n3/14/2026,ACME,-1200.00,2\n";

    [Fact]
    public async Task Columns_chosen_once_are_used_for_the_accounts_next_file_of_the_same_kind()
    {
        Assert.Equal("import.no_date_column", (await Assert.ThrowsAsync<DomainException>(() => Preview(Odd))).Code);
        var look = BankImportService.Look(Odd);
        Assert.True(look.HasHeader);
        Assert.Equal(["When", "What for", "Sum", "Side"], look.ColumnNames);

        var chosen = new BankImportOptions(AmountSign: AmountSign.PositiveIsMoneyOut, Columns: new BankCsvColumns(true, 0, 2, null, null, null, 1, null, null));
        var preview = await Preview(Odd, chosen);
        Assert.Equal([(-42.10m, "PUBLIX"), (1200m, "ACME")], preview.Rows.Select(r => (r.Amount!.Value, r.Payee!)));
        await Importing(async s => { await s.RememberAsync(Checking.Id, Odd, chosen); return 0; });

        var next = await Preview("When,What for,Sum,Side\n4/2/2026,KROGER,10.00,1\n");
        Assert.True(next.FromLastTime);
        Assert.Equal((-10m, "KROGER", AmountSign.PositiveIsMoneyOut), (next.Rows.Single().Amount!.Value, next.Rows.Single().Payee, next.AmountSign));
        // A file of another kind is read on its own terms, and so is another account's.
        Assert.False((await Preview("Date,Description,Amount\n4/2/2026,X,10.00\n")).FromLastTime);
        await Assert.ThrowsAsync<DomainException>(() => In<BankFeedService, BankImportPreview>(s => s.PreviewAsync(Visa.Id, Odd, new BankImportOptions())));

        await Importing(async s => { await s.RememberAsync(Checking.Id, Odd, new BankImportOptions(Remembered: false)); return 0; });
        await Assert.ThrowsAsync<DomainException>(() => Preview(Odd));
        Assert.Equal(2, await Db.InDb(d => d.AuditRecords.CountAsync(a => a.EntityType == "bank_csv_layout")));
    }

    [Fact]
    public async Task Columns_that_cant_say_the_date_and_the_money_are_refused()
    {
        async Task<string> Code(BankCsvColumns columns) => (await Assert.ThrowsAsync<DomainException>(() => Preview(Odd, new BankImportOptions(Columns: columns)))).Code;
        Assert.Equal("import.column_unknown", await Code(new BankCsvColumns(true, 9, 2, null, null, null, null, null, null)));
        Assert.Equal("import.no_amount_column", await Code(new BankCsvColumns(true, 0, null, 2, null, null, null, null, null)));
        Assert.Equal("import.two_amounts", await Code(new BankCsvColumns(true, 0, 2, 3, null, null, null, null, null)));
        Assert.Equal("import.column_twice", await Code(new BankCsvColumns(true, 0, 0, null, null, null, null, null, null)));
    }
}
