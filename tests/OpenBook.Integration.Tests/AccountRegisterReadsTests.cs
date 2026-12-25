using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application;
using OpenBook.Application.Ledger;
using OpenBook.Application.Reporting;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Ledger;
using static OpenBook.Domain.Ledger.JournalLineDraft;

namespace OpenBook.Integration.Tests;

/// <summary>An account's register reads its own lines only (speed audit S1-4), and shows what the whole general ledger shows for it.</summary>
public sealed class AccountRegisterReadsTests : IAsyncLifetime
{
    private readonly LedgerDatabase _db = new();
    private Account _checking = null!;
    private Account _utilities = null!;
    private Account _power = null!;
    private Account _equity = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _checking = await _db.CreateAccount("Checking", AccountType.Bank, "1000");
        _equity = await _db.CreateAccount("Owner's Equity", AccountType.Equity, "3000");
        _utilities = await _db.CreateAccount("Utilities", AccountType.Expense, "6500");
        _power = await _db.InScope(sp => sp.GetRequiredService<OpenBook.Application.Accounts.AccountService>().CreateAsync(
            new OpenBook.Application.Accounts.CreateAccountCommand("Power", AccountType.Expense, "6510", ParentId: _utilities.Id)));
        await Post(new DateOnly(2025, 12, 30), Dr(_checking.Id, 1000m), Cr(_equity.Id, 1000m));
        await Post(new DateOnly(2025, 12, 31), Dr(_power.Id, 25m), Cr(_checking.Id, 25m));
        await Post(new DateOnly(2026, 2, 1), Dr(_utilities.Id, 40m), Cr(_checking.Id, 40m));
        await Post(new DateOnly(2026, 3, 5), Dr(_power.Id, 60m), Cr(_checking.Id, 60m));
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task Post(DateOnly date, params JournalLineDraft[] lines) =>
        _db.InScope(sp => sp.GetRequiredService<PostingEngine>().PostAsync(new PostJournalEntryCommand(date, lines, "Entry")));

    [Theory]
    [InlineData("2026-03-01")]
    [InlineData("2026-01-01")]
    [InlineData(null)]
    public async Task One_account_shows_what_the_whole_ledger_shows_for_it_reading_only_its_lines(string? from)
    {
        DateOnly? start = from is null ? null : DateOnly.Parse(from, System.Globalization.CultureInfo.InvariantCulture);
        var end = new DateOnly(2026, 12, 31);
        var whole = await _db.InScope(sp => sp.GetRequiredService<FinancialReports>().GeneralLedgerAsync(start, end, ReportBasis.Accrual));
        foreach (var account in new[] { _checking, _utilities, _equity })
        {
            var (mine, calls) = await _db.InScope(async sp =>
            {
                var (store, calls) = Recording.Wrap(sp.GetRequiredService<ILedgerStore>());
                var reports = ActivatorUtilities.CreateInstance<FinancialReports>(sp, ActivatorUtilities.CreateInstance<ReportLedger>(sp, store));
                return (await reports.GeneralLedgerAsync(start, end, ReportBasis.Accrual, account.Id), calls);
            });

            HashSet<Guid> wanted = account.Id == _utilities.Id ? [_utilities.Id, _power.Id] : [account.Id];
            var expected = whole.Accounts.Where(a => wanted.Contains(a.Account.Id)).ToList();
            Assert.Equal(expected.Select(a => (a.Account.Id, a.OpeningBalance)), mine.Accounts.Select(a => (a.Account.Id, a.OpeningBalance)));
            Assert.Equal(expected.SelectMany(a => a.Lines).Select(l => (l.Line.JournalLineId, l.Balance)), mine.Accounts.SelectMany(a => a.Lines).Select(l => (l.Line.JournalLineId, l.Balance)));
            Assert.DoesNotContain(nameof(ILedgerStore.GetLinesAsync), calls);
            Assert.DoesNotContain(nameof(ILedgerStore.GetAccrualTotalsAsync), calls);
        }
    }
}
