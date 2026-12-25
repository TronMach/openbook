using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Ledger;
using OpenBook.Application.Payroll;
using OpenBook.Application.Purchases;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Payroll;
using OpenBook.Domain.Purchases;

namespace OpenBook.Integration.Tests;

/// <summary>
/// Direct deposit (L10 P5): employees' accounts kept encrypted and out of the audit log, paychecks paid by direct deposit
/// posting their net pay to Net Pay Clearing, the payday's bank file moving it to the bank, withdrawing a file, prenotes,
/// returns, and payroll's files kept off the purchases ACH page. The test clock's today is Saturday January 31, 2026.
/// </summary>
public sealed class DirectDepositTests : IAsyncLifetime
{
    private readonly LedgerDatabase _db = new();
    private Account _checking = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _checking = await _db.CreateAccount("Checking", AccountType.Bank, "1000");
        await _db.InScope(sp => sp.GetRequiredService<PayrollService>().SetOnAsync(true));
        await _db.InScope(sp => sp.GetRequiredService<AchService>().SaveSettingsAsync(_checking.Id,
            new AchSettingsCommand("011000015", "Federal Reserve Bank", "1123456789", "Peachtree Bakery", "1123456789", "Peachtree Bakery")));
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private static DateOnly D(int month, int day) => new(2026, month, day);

    private Task<T> Payroll<T>(Func<PayrollService, Task<T>> work) => _db.InScope(sp => work(sp.GetRequiredService<PayrollService>()));

    private Task<T> Deposits<T>(Func<DirectDepositService, Task<T>> work) => _db.InScope(sp => work(sp.GetRequiredService<DirectDepositService>()));

    private Task<Employee> Hire(string first) =>
        Payroll(s => s.CreateEmployeeAsync(
            new EmployeeDetails(first, "Baker", "1 Oak St\nAtlanta, GA 30303", new DateOnly(2025, 6, 2), null, PayType.Hourly, 25m, PayFrequency.Weekly, DefaultHours: 40m),
            "123-45-6789",
            new W4Details(null, W4Version.From2020, FederalFilingStatus.SingleOrSeparate, false, 0m, 0m, 0m, 0m, 0, false),
            new G4Details(null, GeorgiaFilingStatus.SingleFiler, 0, 0, 0m, false)));

    private Task<EmployeeBankAccount> AddAccount(Employee employee, string number, DepositSplit split = DepositSplit.Rest, decimal? value = null, bool prenote = false,
        BankAccountKind kind = BankAccountKind.Checking) =>
        Deposits(s => s.SaveAccountAsync(employee.Id, null, new EmployeeBankAccountCommand("021000021", number, kind, split, value, prenote)));

    private async Task<Paycheck> Pay(Employee employee, DateOnly payDate)
    {
        var draft = await Payroll(s => s.CreateDraftAsync(new PaycheckDraft(employee.Id, payDate.AddDays(-6), payDate, payDate, 40m)));
        return await Payroll(s => s.ApproveAsync(draft.Id, _checking.Id, null));
    }

    private Task<decimal> Balance(Guid accountId) =>
        _db.InDb(async db => (await db.JournalEntries.AsNoTracking().Include(e => e.Lines).ToListAsync()).SelectMany(e => e.Lines).Where(l => l.AccountId == accountId).Sum(l => l.Amount));

    private Task<Guid> Clearing() => _db.InDb(async db => (await db.PayrollSettings.SingleAsync()).NetPayClearingAccountId!.Value);

    [SqliteFact]
    public async Task Account_numbers_are_kept_encrypted_and_the_history_shows_only_the_last_four()
    {
        var ana = await Hire("Ana");
        await AddAccount(ana, "123456789");
        await AddAccount(ana, "555566667777", DepositSplit.Amount, 200m, kind: BankAccountKind.Savings);

        var accounts = await Deposits(s => s.AccountsAsync(ana.Id));
        // The new fixed amount goes before the account taking the rest.
        Assert.Equal([("7777", DepositSplit.Amount), ("6789", DepositSplit.Rest)], accounts.Select(a => (a.AccountLast4, a.Split)));
        Assert.Equal("protected:123456789", accounts[1].ProtectedAccountNumber);

        var audit = await _db.InDb(db => db.AuditRecords.Where(a => a.EntityType == PayrollService.EmployeeEntity && a.EntityId == ana.Id).ToListAsync());
        Assert.Contains(audit, a => a.After?.Contains("7777", StringComparison.Ordinal) == true);
        Assert.DoesNotContain(audit, a => (a.Before + a.After).Contains("123456789", StringComparison.Ordinal) || (a.Before + a.After).Contains("555566667777", StringComparison.Ordinal));

        // Only one account takes the rest; it can't be removed while another remains; at most three.
        var ex = await Assert.ThrowsAsync<DomainException>(() => AddAccount(ana, "999988887777"));
        Assert.Equal("deposit.accounts", ex.Code);
        ex = await Assert.ThrowsAsync<DomainException>(() => Deposits(async s => { await s.RemoveAccountAsync(accounts[1].Id); return 0; }));
        Assert.Equal("deposit.rest_needed", ex.Code);
        await AddAccount(ana, "11112222", DepositSplit.Percent, 10m);
        ex = await Assert.ThrowsAsync<DomainException>(() => AddAccount(ana, "33334444", DepositSplit.Amount, 5m));
        Assert.Equal("deposit.position", ex.Code);
    }

    [SqliteFact]
    public async Task A_direct_deposit_paycheck_waits_in_Net_Pay_Clearing_until_its_bank_file_moves_it_to_the_bank()
    {
        var ana = await Hire("Ana");
        var bo = await Hire("Bo");
        var checking = await AddAccount(ana, "123456789");
        var savings = await AddAccount(ana, "555566667777", DepositSplit.Amount, 100m, kind: BankAccountKind.Savings);

        var paid = await Pay(ana, D(2, 6));
        var byCheck = await Pay(bo, D(2, 6));
        Assert.Equal(PaidBy.DirectDeposit, paid.PaidBy);
        Assert.Equal(PaidBy.Check, byCheck.PaidBy);
        Assert.Equal([(savings.Id, 100m), (checking.Id, paid.Net - 100m)], paid.Deposits.Select(d => (d.AccountId, d.Amount)));
        var clearing = await Clearing();
        Assert.Equal(-paid.Net, await Balance(clearing));
        Assert.Equal(-byCheck.Net, await Balance(_checking.Id));

        // No check to print; the account's number can't change while its deposit isn't in a file.
        var ex = await Assert.ThrowsAsync<DomainException>(() => _db.InScope(sp => sp.GetRequiredService<PayStubs>().PrintChecksAsync([paid.Id], "1001")));
        Assert.Equal("paycheck.direct_deposit", ex.Code);
        ex = await Assert.ThrowsAsync<DomainException>(() => Deposits(s => s.SaveAccountAsync(ana.Id, checking.Id,
            new EmployeeBankAccountCommand("021000021", "4444333322", BankAccountKind.Checking, DepositSplit.Rest, null, false))));
        Assert.Equal("deposit.unsent", ex.Code);
        var stub = await _db.InScope(sp => sp.GetRequiredService<PayStubs>().FormAsync(paid.Id));
        Assert.Contains("•••• 7777", stub.Message, StringComparison.Ordinal);

        var toSend = Assert.Single(await Deposits(s => s.ToSendAsync()));
        Assert.Equal(D(2, 6), toSend.EffectiveDate);
        Assert.Equal(D(2, 4), toSend.UploadBy);

        // A Saturday, a check paycheck and the past are refused.
        ex = await Assert.ThrowsAsync<DomainException>(() => Deposits(s => s.CreatePayFileAsync(_checking.Id, D(2, 7), [paid.Id])));
        Assert.Equal("ach.date_not_banking", ex.Code);
        ex = await Assert.ThrowsAsync<DomainException>(() => Deposits(s => s.CreatePayFileAsync(_checking.Id, D(2, 6), [byCheck.Id])));
        Assert.Equal("deposit.not_eligible", ex.Code);
        ex = await Assert.ThrowsAsync<DomainException>(() => Deposits(s => s.CreatePayFileAsync(_checking.Id, D(1, 30), [paid.Id])));
        Assert.Equal("ach.date_past", ex.Code);

        var batch = await Deposits(s => s.CreatePayFileAsync(_checking.Id, D(2, 6), [paid.Id]));
        Assert.Equal(AchPurpose.Payroll, batch.Purpose);
        Assert.Equal(2, batch.EntryCount);
        Assert.Equal(paid.Net, batch.Total);
        Assert.Equal(0m, await Balance(clearing));
        Assert.Equal(-byCheck.Net - paid.Net, await Balance(_checking.Id));
        var entry = await _db.InDb(db => db.JournalEntries.AsNoTracking().Include(e => e.Lines).SingleAsync(e => e.Id == batch.JournalEntryId));
        Assert.Equal(D(2, 6), entry.Date);
        Assert.Equal(DirectDepositService.Source, entry.Source);

        var (name, text) = await Deposits(s => s.DownloadAsync(batch.Id));
        Assert.StartsWith("payroll-20260206-", name, StringComparison.Ordinal);
        var records = text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains(records, r => r.StartsWith("5220", StringComparison.Ordinal) && r[50..63] == "PPDPAYROLL   ");
        Assert.Equal(["32", "22"], records.Where(r => r[0] == '6').Select(r => r[1..3]));
        Assert.Contains(records, r => r[0] == '6' && r[12..29].TrimEnd() == "555566667777" && r[29..39] == "0000010000");
        Assert.True(await _db.InDb(db => db.AuditRecords.AnyAsync(a => a.Action == AuditAction.Exported && a.EntityType == DirectDepositService.FileEntity)));
        Assert.DoesNotContain(await _db.InDb(db => db.AuditRecords.Select(a => a.Before + a.After).ToListAsync()), a => a.Contains("555566667777", StringComparison.Ordinal));

        // In a file: can't be voided, and the file is payroll's only.
        ex = await Assert.ThrowsAsync<DomainException>(() => Payroll(s => s.VoidAsync(paid.Id, "Wrong hours")));
        Assert.Equal("paycheck.in_bank_file", ex.Code);
        Assert.Empty(await Deposits(s => s.ToSendAsync()));
        await _db.InScope(async sp =>
        {
            var ach = sp.GetRequiredService<AchService>();
            Assert.Empty(await ach.FilesAsync(_checking.Id));
            Assert.Null(await ach.GetBatchAsync(batch.Id));
            await Assert.ThrowsAsync<EntityNotFoundException>(() => ach.WithdrawFileAsync(batch.Id, "No"));
        });
        await AssertBooksAgree();

        // Withdrawn: the entry is reversed, the paycheck waits for a new file and can then be voided.
        await Deposits(s => s.WithdrawFileAsync(batch.Id, "The bank never got it"));
        Assert.Equal(-paid.Net, await Balance(clearing));
        Assert.Single(await Deposits(s => s.ToSendAsync()));
        await Assert.ThrowsAsync<DomainException>(() => Deposits(s => s.DownloadAsync(batch.Id)));
        await AssertBooksAgree();
        await Payroll(s => s.VoidAsync(paid.Id, "Wrong hours"));
        Assert.Equal(0m, await Balance(clearing));
        await AssertBooksAgree();
    }

    [SqliteFact]
    public async Task A_new_account_with_a_prenote_is_paid_by_check_until_three_banking_days_after_the_prenote()
    {
        var ana = await Hire("Ana");
        var account = await AddAccount(ana, "123456789", prenote: true);

        var draft = await Payroll(s => s.CreateDraftAsync(new PaycheckDraft(ana.Id, D(1, 31), D(2, 6), D(2, 6), 40m)));
        var plan = await Deposits(s => s.PlanAsync(draft));
        Assert.Equal(PaidBy.Check, plan.PaidBy);
        Assert.Contains("prenote", plan.Why, StringComparison.Ordinal);
        Assert.Equal(PaidBy.Check, (await Payroll(s => s.ApproveAsync(draft.Id, _checking.Id, "1001"))).PaidBy);

        Assert.Equal(account.Id, Assert.Single(await Deposits(s => s.PrenotesToSendAsync())).Account.Id);
        // Monday February 2, 2026: ready Thursday the 5th.
        var prenote = await Deposits(s => s.CreatePrenoteFileAsync(_checking.Id, D(2, 2), [account.Id]));
        Assert.Equal(AchPurpose.Prenote, prenote.Purpose);
        Assert.Null(prenote.JournalEntryId);
        Assert.Equal(0m, prenote.Total);
        var (_, text) = await Deposits(s => s.DownloadAsync(prenote.Id));
        var entry = Assert.Single(text.Split("\r\n"), r => r.StartsWith('6'));
        Assert.Equal("23", entry[1..3]);
        Assert.Empty(await Deposits(s => s.PrenotesToSendAsync()));

        var sent = Assert.Single(await Deposits(s => s.AccountsAsync(ana.Id)));
        Assert.Equal(D(2, 5), sent.ReadyOn);
        var early = await Payroll(s => s.CreateDraftAsync(new PaycheckDraft(ana.Id, D(1, 29), D(2, 4), D(2, 4), 40m, IsHistory: false)));
        Assert.Equal(PaidBy.Check, (await Deposits(s => s.PlanAsync(early))).PaidBy);
        await Payroll(s => s.VoidAsync(early.Id, "Discarded"));
        Assert.Equal(PaidBy.DirectDeposit, (await Pay(ana, D(2, 13))).PaidBy);

        // Withdrawing the prenote file puts the account back to waiting.
        await Deposits(s => s.WithdrawFileAsync(prenote.Id, "Sent twice"));
        Assert.True(Assert.Single(await Deposits(s => s.AccountsAsync(ana.Id))).AwaitsPrenote);
    }

    [SqliteFact]
    public async Task A_returned_deposit_stops_the_account_and_check_this_time_pays_a_draft_by_check()
    {
        var ana = await Hire("Ana");
        var account = await AddAccount(ana, "123456789");

        var draft = await Payroll(s => s.CreateDraftAsync(new PaycheckDraft(ana.Id, D(1, 31), D(2, 6), D(2, 6), 40m)));
        Assert.Equal(PaidBy.DirectDeposit, (await Deposits(s => s.PlanAsync(draft))).PaidBy);
        await Deposits(s => s.SetCheckThisTimeAsync(draft.Id, true));
        Assert.Equal(PaidBy.Check, (await Payroll(s => s.ApproveAsync(draft.Id, _checking.Id, null))).PaidBy);

        await Deposits(s => s.StopAccountAsync(account.Id, D(2, 10), "R03 No account"));
        var next = await Payroll(s => s.CreateDraftAsync(new PaycheckDraft(ana.Id, D(2, 7), D(2, 13), D(2, 13), 40m)));
        var plan = await Deposits(s => s.PlanAsync(next));
        Assert.Equal(PaidBy.Check, plan.PaidBy);
        Assert.Contains("returned", plan.Why, StringComparison.Ordinal);

        // A corrected number pays again.
        await Deposits(s => s.SaveAccountAsync(ana.Id, account.Id, new EmployeeBankAccountCommand("021000021", "123456780", BankAccountKind.Checking, DepositSplit.Rest, null, false)));
        Assert.Equal(PaidBy.DirectDeposit, (await Deposits(s => s.PlanAsync(next))).PaidBy);
    }

    [SqliteFact]
    public async Task A_file_never_pays_an_account_the_bank_sent_a_deposit_back_from()
    {
        var ana = await Hire("Ana");
        var bo = await Hire("Bo");
        var account = await AddAccount(ana, "123456789");
        await AddAccount(bo, "987654321");
        var waiting = await Pay(ana, D(2, 6));
        var other = await Pay(bo, D(2, 6));
        await Deposits(s => s.StopAccountAsync(account.Id, D(2, 2), "R02 Account closed"));

        var ex = await Assert.ThrowsAsync<DomainException>(() => Deposits(s => s.CreatePayFileAsync(_checking.Id, D(2, 6), [waiting.Id, other.Id])));
        Assert.Equal("deposit.account_not_ready", ex.Code);
        Assert.Contains("Ana Baker", ex.Message, StringComparison.Ordinal);
        Assert.Contains("•••• 6789", ex.Message, StringComparison.Ordinal);
        // The others can go without it.
        await Deposits(s => s.CreatePayFileAsync(_checking.Id, D(2, 6), [other.Id]));

        // A stopped account can be corrected though a deposit waits for it, and the deposit follows it: after a prenote, when one is wanted.
        await Deposits(s => s.SaveAccountAsync(ana.Id, account.Id, new EmployeeBankAccountCommand("021000021", "555544443333", BankAccountKind.Savings, DepositSplit.Rest, null, true)));
        ex = await Assert.ThrowsAsync<DomainException>(() => Deposits(s => s.CreatePayFileAsync(_checking.Id, D(2, 6), [waiting.Id])));
        Assert.Equal("deposit.account_not_ready", ex.Code);
        await Deposits(s => s.CreatePrenoteFileAsync(_checking.Id, D(2, 2), [account.Id])); // ready Thursday the 5th
        ex = await Assert.ThrowsAsync<DomainException>(() => Deposits(s => s.CreatePayFileAsync(_checking.Id, D(2, 4), [waiting.Id])));
        Assert.Equal("deposit.account_not_ready", ex.Code);
        var batch = await Deposits(s => s.CreatePayFileAsync(_checking.Id, D(2, 6), [waiting.Id]));
        var (_, text) = await Deposits(s => s.DownloadAsync(batch.Id));
        Assert.Contains(text.Split("\r\n"), r => r.StartsWith("632", StringComparison.Ordinal) && r[12..29].TrimEnd() == "555544443333");
        var stub = await _db.InScope(sp => sp.GetRequiredService<PayStubs>().FormAsync(waiting.Id));
        Assert.Contains("savings •••• 3333", stub.Message, StringComparison.Ordinal);
        Assert.Equal(0m, await Balance(await Clearing()));
        await AssertBooksAgree();
    }

    [SqliteFact]
    public async Task A_pay_run_pays_each_employee_the_way_their_accounts_allow()
    {
        var ana = await Hire("Ana");
        var bo = await Hire("Bo");
        await AddAccount(ana, "123456789");
        await AddAccount(bo, "987654321", prenote: true);

        var run = await _db.InScope(sp => sp.GetRequiredService<PayRunService>().StartAsync(new PayRunCommand(PayFrequency.Weekly, D(1, 31), D(2, 6), D(2, 6))));
        await _db.InScope(sp => sp.GetRequiredService<PayRunService>().ApproveAllAsync(run.Id, _checking.Id));
        var checks = await _db.InDb(db => db.Paychecks.AsNoTracking().Where(p => p.PayRunId == run.Id).ToListAsync());
        Assert.Equal(PaidBy.DirectDeposit, checks.Single(p => p.EmployeeId == ana.Id).PaidBy);
        Assert.Equal(PaidBy.Check, checks.Single(p => p.EmployeeId == bo.Id).PaidBy);
        Assert.Equal(-checks.Single(p => p.EmployeeId == ana.Id).Net, await Balance(await Clearing()));
        await AssertBooksAgree();
    }

    private async Task AssertBooksAgree()
    {
        var check = await _db.InScope(sp => sp.GetRequiredService<BooksCheckService>().RunAsync());
        var documents = Assert.Single(check.Results, r => r.Key == "documents-entries");
        Assert.True(documents.Outcome == CheckOutcome.Ok, string.Join("; ", documents.Findings.Select(f => f.Text)));
        Assert.Empty(check.Results.Where(r => r.Outcome == CheckOutcome.Problem).Select(r => $"{r.Key}: {r.Summary}"));
    }
}
