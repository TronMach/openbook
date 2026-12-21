using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Accounts;
using OpenBook.Application.Ledger;
using OpenBook.Application.Payroll;
using OpenBook.Application.Reporting;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Ledger;
using OpenBook.Domain.Payroll;

namespace OpenBook.Integration.Tests;

/// <summary>A change of pay through the service: audited, used by paychecks for periods ending on or after it, taken back.</summary>
public sealed class PayrollRateChangeTests : IAsyncLifetime
{
    private readonly LedgerDatabase _db = new();
    private Account _checking = null!;

    private static DateOnly D(int month, int day) => new(2026, month, day);

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _checking = await _db.CreateAccount("Checking", AccountType.Bank, "1000");
        await _db.InScope(sp => sp.GetRequiredService<PayrollService>().SetOnAsync(true));
        await _db.InDb(async db =>
        {
            var company = await db.Companies.SingleAsync();
            company.UpdateDetails("Peachtree Test Bakery", company.BusinessType, "Peachtree Test Bakery LLC", null, "404-555-0100", "12 Peach St\nAtlanta, GA 30303");
            company.SetTaxId("12-3456789");
            await db.SaveChangesAsync();
            return 0;
        });
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> Payroll<T>(Func<PayrollService, Task<T>> work) => _db.InScope(sp => work(sp.GetRequiredService<PayrollService>()));

    private Task<T> Quarters<T>(Func<PayrollQuarterService, Task<T>> work) => _db.InScope(sp => work(sp.GetRequiredService<PayrollQuarterService>()));

    private Task<T> Years<T>(Func<PayrollYearService, Task<T>> work) => _db.InScope(sp => work(sp.GetRequiredService<PayrollYearService>()));

    private static readonly W4Details SingleW4 = new(new DateOnly(2025, 6, 2), W4Version.From2020, FederalFilingStatus.SingleOrSeparate, false, 0m, 0m, 0m, 0m, 0, false);

    private Task<Employee> Hire(string first, decimal rate) =>
        Payroll(s => s.CreateEmployeeAsync(
            new EmployeeDetails(first, "Park", "1 Elm St\nAtlanta, GA 30303", new DateOnly(2025, 6, 2), null, PayType.Hourly, rate, PayFrequency.Weekly, DefaultHours: 40m),
            "123-45-6789", SingleW4, null));

    private async Task<Paycheck> Paid(Guid employeeId, DateOnly payDate)
    {
        var draft = await Payroll(s => s.CreateDraftAsync(new PaycheckDraft(employeeId, payDate.AddDays(-6), payDate, payDate, 40m)));
        return await Payroll(s => s.ApproveAsync(draft.Id, _checking.Id, null));
    }

    [Fact]
    public async Task A_raise_applies_from_its_date_and_is_audited()
    {
        var lee = await Hire("Lee", 20m);
        await Payroll(s => s.ChangeRateAsync(lee.Id, D(3, 1), 22m));
        var before = await Payroll(s => s.CreateDraftAsync(new PaycheckDraft(lee.Id, D(2, 22), D(2, 28), D(3, 6), 40m)));
        Assert.Equal(800m, before.Amount(PayLineKind.Regular));
        var inside = await Payroll(s => s.CreateDraftAsync(new PaycheckDraft(lee.Id, D(2, 26), D(3, 4), D(3, 6), 40m)));
        Assert.Equal(880m, inside.Amount(PayLineKind.Regular));
        var after = await Payroll(s => s.CreateDraftAsync(new PaycheckDraft(lee.Id, D(3, 1), D(3, 7), D(3, 13), 40m)));
        Assert.Equal(880m, after.Amount(PayLineKind.Regular));
        var audit = await _db.InDb(db => db.AuditRecords.AsNoTracking().Where(a => a.EntityId == lee.Id && a.Action == AuditAction.Updated).ToListAsync());
        Assert.Contains(audit, a => a.After!.Contains("2026-03-01: 20 to 22", StringComparison.Ordinal));

        var undone = await Payroll(s => s.UndoRateChangeAsync(lee.Id));
        Assert.Equal(20m, undone.Rate);
        Assert.Empty(undone.RateChanges);
        await Assert.ThrowsAsync<DomainException>(() => Payroll(s => s.UndoRateChangeAsync(lee.Id)));
        var saved = await Payroll(s => s.ChangeRateAsync(lee.Id, D(4, 1), 21m));
        Assert.Single((await Payroll(s => s.GetEmployeeAsync(lee.Id)))!.RateChanges);
        _ = saved;
    }

    private Task<decimal> Balance(Guid accountId) => _db.InDb(async db =>
        (await db.JournalEntries.AsNoTracking().Include(e => e.Lines).ToListAsync()).SelectMany(e => e.Lines).Where(l => l.AccountId == accountId).Sum(l => l.Amount));

    private async Task AssertBooksAgree()
    {
        var check = await _db.InScope(sp => sp.GetRequiredService<BooksCheckService>().RunAsync());
        Assert.Empty(check.Results.Where(r => r.Outcome == CheckOutcome.Problem).Select(r => $"{r.Key}: {r.Summary}"));
    }
}
