using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Banking;
using OpenBook.Application.Ledger;
using OpenBook.Application.Purchases;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Banking;
using OpenBook.Domain.Ledger;
using OpenBook.Domain.Purchases;

namespace OpenBook.Integration.Tests;

/// <summary>What the bank feed takes for a transaction already in the books: a check that clears weeks later, and money an open bill is owed.</summary>
public sealed class BankFeedClearingTests : IAsyncLifetime
{
    private readonly LedgerDatabase _db = new();
    private Account _checking = null!, _labor = null!, _power = null!;
    private Vendor _rosa = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _checking = await _db.CreateAccount("Checking", AccountType.Bank, "1000");
        _labor = await _db.CreateAccount("Contract Labor", AccountType.Expense, "6100");
        _power = await _db.CreateAccount("Electric", AccountType.Expense, "6200");
        _rosa = await In<VendorService, Vendor>(s => s.CreateAsync(new VendorDetails("Rosa Painting")));
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> In<TService, T>(Func<TService, Task<T>> work) where TService : notnull => _db.InScope(sp => work(sp.GetRequiredService<TService>()));

    private static DateOnly D(int month, int day) => new(2026, month, day);

    private async Task<decimal> Balance(Account account) =>
        (await In<TrialBalanceQuery, TrialBalance>(s => s.RunAsync(D(12, 31), ReportBasis.Accrual))).Lines
            .Where(l => l.AccountId == account.Id).Sum(l => l.Debit.Amount - l.Credit.Amount);

    private Task<Bill> EnterBill(Account category, decimal amount, DateOnly date) =>
        In<BillService, Bill>(s => s.CreateAsync(new CreateBillCommand(_rosa.Id, date, [new BillLineDraft(category.Id, amount)])));

    private async Task PayByCheck(Bill bill, DateOnly date, string number) =>
        await In<BillPaymentService, IReadOnlyList<BillPayment>>(s => s.PayAsync(new PayBillsCommand(date, _checking.Id, [new ApplyToBill(bill.Id, bill.Total)], number)));

    private Task<FeedImportResult> FromBank(DateOnly date, decimal amount, string text, string? checkNumber = null) =>
        In<BankFeedService, FeedImportResult>(s => s.QueueAsync(_checking.Id, [new FeedLine(date, amount, text, checkNumber, null)]));

    private Task<IReadOnlyList<FeedReviewItem>> Review() => In<BankFeedService, IReadOnlyList<FeedReviewItem>>(s => s.ReviewAsync(_checking.Id));

    /// <summary>A mailed check usually clears one to three weeks later; the bank gives its number.</summary>
    [Fact]
    public async Task A_check_that_clears_13_days_later_is_offered_as_a_match()
    {
        await PayByCheck(await EnterBill(_labor, 1900m, D(8, 5)), D(8, 14), "5007");
        await FromBank(D(8, 27), -1900m, "CHECK", "5007");

        Assert.Single(Assert.Single(await Review()).Matches);
    }

    [Fact]
    public async Task A_check_cleared_late_can_be_matched_by_hand_for_six_months_and_a_later_entry_for_a_week()
    {
        await PayByCheck(await EnterBill(_labor, 900m, D(2, 1)), D(2, 2), "5001");
        // Without the check's number: with it, the check is offered however late it clears.
        await FromBank(D(7, 20), -900m, "CHECK");
        var line = Assert.Single(await Review());
        Assert.Empty(line.Matches);
        var entry = await _db.InDb(d => d.BillPayments.Select(p => p.JournalEntryId).SingleAsync());
        await In<BankFeedService, int>(async s => { await s.MatchAsync(line.Item.Id, entry); return 0; });
        Assert.Empty(await Review());

        await PayByCheck(await EnterBill(_labor, 700m, D(9, 1)), D(9, 20), "5002");
        await FromBank(D(9, 10), -700m, "CHECK", "5002");
        Assert.Empty(Assert.Single(await Review()).Matches);
    }

    /// <summary>User guide 06-banking: automatic rules wait when the books already have the amount "within a week"; the bulk Add leaves lines that pay an open bill.</summary>
    [Fact]
    public async Task An_automatic_rule_leaves_a_line_that_pays_an_open_bill_for_review()
    {
        await In<BankRuleService, BankRule>(s => s.CreateAsync(new BankRuleDetails("Power", "GEORGIA POWER", _power.Id, RuleDirection.MoneyOut, AutoAdd: true)));
        await EnterBill(_power, 151.07m, D(10, 5));
        await FromBank(D(10, 9), -151.07m, "GEORGIA POWER ACH");

        Assert.Equal(151.07m, await Balance(_power));
    }

    [Fact]
    public async Task An_automatic_rule_doesnt_add_a_bill_payment_that_cleared_8_days_later_again()
    {
        await In<BankRuleService, BankRule>(s => s.CreateAsync(new BankRuleDetails("Power", "GEORGIA POWER", _power.Id, RuleDirection.MoneyOut, AutoAdd: true)));
        await PayByCheck(await EnterBill(_power, 143.18m, D(7, 15)), D(7, 28), "77");
        await FromBank(D(8, 5), -143.18m, "GEORGIA POWER ACH");

        Assert.Equal(143.18m, await Balance(_power));
    }
}
