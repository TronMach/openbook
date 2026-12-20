using OpenBook.Domain.Common;
using OpenBook.Domain.Payroll;
using OpenBook.Domain.Purchases;

namespace OpenBook.Domain.Tests;

/// <summary>
/// Direct deposit (L10 P5): the net pay split over an employee's accounts, the rules on those accounts, prenotes and
/// their wait, the Federal Reserve's banking days, and the NACHA file's payroll batch and prenote entries.
/// </summary>
public class DirectDepositTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    private static DateOnly D(int year, int month, int day) => new(year, month, day);

    private static EmployeeBankAccount Account(int position, DepositSplit split, decimal? value, bool prenote = false, string number = "123456789") =>
        EmployeeBankAccount.Create(Guid.Empty, position, new EmployeeBankAccountCommand("011000015", number, BankAccountKind.Checking, split, value, prenote),
            number, "protected:" + number, Now);

    [Fact]
    public void Fixed_amounts_and_percents_come_first_and_the_last_account_gets_the_rest()
    {
        var accounts = new[] { Account(1, DepositSplit.Amount, 100m, number: "1111"), Account(2, DepositSplit.Percent, 10m, number: "2222"), Account(3, DepositSplit.Rest, null, number: "3333") };
        var split = DirectDeposits.Split(1234.57m, accounts);
        Assert.Equal([100m, 123.46m, 1011.11m], split.Select(s => s.Amount));
        Assert.Equal(["1111", "2222", "3333"], split.Select(s => s.Last4));
        Assert.Equal(1234.57m, split.Sum(s => s.Amount));
    }

    [Fact]
    public void Pay_smaller_than_the_fixed_amounts_fills_them_in_order_and_leaves_out_accounts_that_get_nothing()
    {
        var accounts = new[] { Account(1, DepositSplit.Amount, 300m, number: "1111"), Account(2, DepositSplit.Amount, 300m, number: "2222"), Account(3, DepositSplit.Rest, null, number: "3333") };
        var split = DirectDeposits.Split(450m, accounts);
        Assert.Equal([("1111", 300m), ("2222", 150m)], split.Select(s => (s.Last4, s.Amount)));
    }

    [Fact]
    public void Accounts_need_one_account_taking_the_rest_and_it_comes_last()
    {
        Assert.Null(DirectDeposits.Problem([Account(1, DepositSplit.Rest, null)]));
        Assert.NotNull(DirectDeposits.Problem([Account(1, DepositSplit.Amount, 50m)]));
        Assert.NotNull(DirectDeposits.Problem([Account(1, DepositSplit.Rest, null), Account(2, DepositSplit.Amount, 50m)]));
        Assert.NotNull(DirectDeposits.Problem([Account(1, DepositSplit.Rest, null), Account(2, DepositSplit.Rest, null)]));
        Assert.NotNull(DirectDeposits.Problem([Account(1, DepositSplit.Percent, 60m), Account(2, DepositSplit.Percent, 40m), Account(3, DepositSplit.Rest, null)]));
        Assert.Throws<DomainException>(() => DirectDeposits.Split(100m, [Account(1, DepositSplit.Amount, 50m)]));
        Assert.Throws<DomainException>(() => Account(1, DepositSplit.Percent, 101m));
        Assert.Throws<DomainException>(() => Account(1, DepositSplit.Amount, 0m));
        Assert.Throws<DomainException>(() => Account(4, DepositSplit.Rest, null));
        Assert.Throws<DomainException>(() => EmployeeBankAccount.Create(Guid.Empty, 1,
            new EmployeeBankAccountCommand("011000016", "1234", BankAccountKind.Checking, DepositSplit.Rest, null, false), "1234", "p", Now));
    }

    [Fact]
    public void A_prenote_holds_pay_until_three_banking_days_after_its_effective_date()
    {
        var account = Account(1, DepositSplit.Rest, null, prenote: true);
        Assert.True(account.AwaitsPrenote);
        Assert.Null(account.ReadyOn);
        Assert.False(account.IsReadyFor(D(2030, 1, 1)));

        // Wednesday January 13, 2027: Thursday, Friday, then Tuesday the 19th (Monday is Martin Luther King Jr. Day).
        account.PrenoteSent(Guid.NewGuid(), D(2027, 1, 13));
        Assert.Equal(D(2027, 1, 19), account.ReadyOn);
        Assert.False(account.IsReadyFor(D(2027, 1, 18)));
        Assert.True(account.IsReadyFor(D(2027, 1, 19)));
        Assert.Throws<DomainException>(() => account.PrenoteSent(Guid.NewGuid(), D(2027, 1, 14)));

        // Only the split changes: the prenote stands. A new number: it's due again.
        account.Update(new EmployeeBankAccountCommand("011000015", null, BankAccountKind.Checking, DepositSplit.Rest, null, true), null, null, Now);
        Assert.Equal(D(2027, 1, 19), account.ReadyOn);
        account.Update(new EmployeeBankAccountCommand("011000015", "99998888", BankAccountKind.Checking, DepositSplit.Rest, null, true), "99998888", "p2", Now);
        Assert.True(account.AwaitsPrenote);
        Assert.Equal("8888", account.AccountLast4);
    }

    [Fact]
    public void A_return_stops_the_account_until_its_number_changes()
    {
        var account = Account(1, DepositSplit.Rest, null);
        Assert.True(account.IsReadyFor(D(2027, 1, 15)));
        account.Stop(D(2027, 1, 20), "R03 No account");
        Assert.False(account.IsReadyFor(D(2027, 2, 1)));
        Assert.Throws<DomainException>(() => account.Stop(D(2027, 1, 20), " "));
        account.Update(new EmployeeBankAccountCommand("011000015", "55554444", BankAccountKind.Checking, DepositSplit.Rest, null, false), "55554444", "p", Now);
        Assert.Null(account.StoppedOn);
        Assert.True(account.IsReadyFor(D(2027, 2, 1)));
    }

    [Fact]
    public void Banking_days_follow_the_Federal_Reserve_holidays()
    {
        // Saturday holidays (Juneteenth, Christmas) stay on the Saturday; a Sunday one (Independence Day) moves to Monday.
        Assert.Equal(
            [D(2027, 1, 1), D(2027, 1, 18), D(2027, 2, 15), D(2027, 5, 31), D(2027, 6, 19), D(2027, 7, 5), D(2027, 9, 6), D(2027, 10, 11), D(2027, 11, 11),
                D(2027, 11, 25), D(2027, 12, 25)],
            PayrollCalendar.Holidays(2027, HolidayCalendar.FederalReserve).Select(h => h.Date));
        Assert.True(DirectDeposits.IsBankingDay(D(2027, 12, 24)));
        Assert.True(DirectDeposits.IsBankingDay(D(2027, 12, 31)));
        // DC Emancipation Day is the IRS's holiday, not the Federal Reserve's.
        Assert.True(DirectDeposits.IsBankingDay(D(2027, 4, 16)));
        Assert.False(DirectDeposits.IsBankingDay(D(2027, 1, 18)));
    }

    [Fact]
    public void The_effective_date_is_the_payday_or_the_banking_day_before_and_the_file_is_due_two_banking_days_earlier()
    {
        Assert.Equal(D(2027, 1, 15), DirectDeposits.EffectiveDateFor(D(2027, 1, 15)));
        Assert.Equal(D(2027, 1, 13), DirectDeposits.UploadBy(D(2027, 1, 15)));
        // Payday on Martin Luther King Jr. Day: the Friday before; the file by the Wednesday.
        Assert.Equal(D(2027, 1, 15), DirectDeposits.EffectiveDateFor(D(2027, 1, 18)));
        // Payday Tuesday January 19: the file by Thursday the 14th (Monday's a holiday).
        Assert.Equal(D(2027, 1, 14), DirectDeposits.UploadBy(D(2027, 1, 19)));
        // Saturday Christmas: Friday the 24th.
        Assert.Equal(D(2027, 12, 24), DirectDeposits.EffectiveDateFor(D(2027, 12, 25)));
    }

    [Fact]
    public void The_payroll_file_is_one_PPD_batch_named_PAYROLL_and_prenotes_are_zero_dollar_entries()
    {
        var settings = AchSettings.For(Guid.NewGuid());
        settings.Update("011000015", "Federal Reserve Bank", "1123456789", "Peachtree Bakery", "1123456789", "Peachtree Bakery", null);
        var file = Ach.Build(settings,
        [
            new AchEntry("021000021", "123456789", BankAccountKind.Checking, 812.34m, "1001", "Avery Payton", Personal: true),
            new AchEntry("021000021", "987654321", BankAccountKind.Savings, 100m, "1001", "Avery Payton", Personal: true),
        ], D(2027, 1, 15), new DateTime(2027, 1, 12, 9, 30, 0), 'A', DirectDeposits.EntryDescription);
        var records = file.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.All(records, r => Assert.Equal(Ach.RecordLength, r.Length));
        Assert.Equal(10, records.Length);
        var batch = Assert.Single(records, r => r[0] == '5');
        Assert.Equal("PPD", batch[50..53]);
        Assert.Equal("PAYROLL   ", batch[53..63]);
        Assert.Equal("270115", batch[69..75]);
        var entries = records.Where(r => r[0] == '6').ToList();
        Assert.Equal(["22", "32"], entries.Select(e => e[1..3]));
        Assert.Equal(["0000081234", "0000010000"], entries.Select(e => e[29..39]));
        Assert.Equal("000000091234", records.First(r => r[0] == '9')[43..55]);

        var prenotes = Ach.Build(settings,
        [
            new AchEntry("021000021", "123456789", BankAccountKind.Checking, 0m, "PRENOTE", "Avery Payton", Personal: true, Prenote: true),
            new AchEntry("021000021", "987654321", BankAccountKind.Savings, 0m, "PRENOTE", "Avery Payton", Personal: true, Prenote: true),
        ], D(2027, 1, 13), new DateTime(2027, 1, 12, 9, 30, 0), 'B', DirectDeposits.EntryDescription);
        var pre = prenotes.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Where(r => r[0] == '6').ToList();
        Assert.Equal(["23", "33"], pre.Select(e => e[1..3]));
        Assert.All(pre, e => Assert.Equal("0000000000", e[29..39]));
        Assert.Throws<DomainException>(() => Ach.Build(settings,
            [new AchEntry("021000021", "123456789", BankAccountKind.Checking, 5m, "X", "Avery Payton", Prenote: true)], D(2027, 1, 13), DateTime.Now, 'C'));
    }

    [Fact]
    public void A_paycheck_paid_by_direct_deposit_has_no_check_to_print_and_its_deposits_add_up_to_the_net()
    {
        var paycheck = Paycheck.Create(Guid.NewGuid(), D(2027, 1, 9), D(2027, 1, 15), D(2027, 1, 15), false, null, Now, "test");
        paycheck.Typed([(PayLineKind.Regular, 1000m, 40m, 25m), (PayLineKind.FederalIncomeTax, 100m, null, null)],
            new TaxableWages(1000m, 1000m, 1000m, 1000m, 1000m, 1000m));
        var account = Account(1, DepositSplit.Rest, null);
        Assert.Throws<DomainException>(() => paycheck.Approve(1, Guid.NewGuid(), Guid.NewGuid(), null, Now, "test", [new PaycheckDeposit(account.Id, "6789", BankAccountKind.Checking, 899m)]));
        paycheck.Approve(1, Guid.NewGuid(), Guid.NewGuid(), null, Now, "test", DirectDeposits.Split(paycheck.Net, [account]));
        Assert.Equal(PaidBy.DirectDeposit, paycheck.PaidBy);
        Assert.Equal(900m, Assert.Single(paycheck.Deposits).Amount);
        Assert.Throws<DomainException>(() => paycheck.Printed("1001", Now));
        var batch = Guid.NewGuid();
        paycheck.InBankFile(batch);
        Assert.Throws<DomainException>(() => paycheck.Void("Wrong hours"));
        paycheck.BankFileWithdrawn();
        paycheck.Void("Wrong hours");
        Assert.Equal(PaycheckStatus.Voided, paycheck.Status);
    }
}
