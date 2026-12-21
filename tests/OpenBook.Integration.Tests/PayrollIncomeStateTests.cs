using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Accounts;
using OpenBook.Application.Ledger;
using OpenBook.Application.Payroll;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Ledger;
using OpenBook.Domain.Payroll;

namespace OpenBook.Integration.Tests;

/// <summary>
/// Payroll in North Carolina (L10 P9) through the services: an employee with an NC-4, paychecks that withhold North
/// Carolina income tax and its unemployment, each owed in its own payable; the withholding's deposits on the company's
/// payer type, a payment against them, the quarter's withholding figures and returns to file, the year's W-2 lines,
/// the NC-3's figures and the North Carolina W-2 file with its download recorded, and the books check.
/// </summary>
public sealed class PayrollIncomeStateTests : IAsyncLifetime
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

    private Task<Employee> Hire(string first, decimal rate, StateW4Details? nc4) =>
        Payroll(s => s.CreateEmployeeAsync(
            new EmployeeDetails(first, "Park", "1 Elm St\nRaleigh, NC 27601", new DateOnly(2025, 6, 2), null, PayType.Hourly, rate, PayFrequency.Weekly,
                DefaultHours: 40m, WorkState: "NC"),
            "123-45-6789", SingleW4, null, nc4));

    private async Task<Paycheck> Paid(Guid employeeId, DateOnly payDate)
    {
        var draft = await Payroll(s => s.CreateDraftAsync(new PaycheckDraft(employeeId, payDate.AddDays(-6), payDate, payDate, 40m)));
        return await Payroll(s => s.ApproveAsync(draft.Id, _checking.Id, null));
    }

    [Fact]
    public async Task A_North_Carolina_paycheck_withholds_its_income_tax_and_files_through_the_year()
    {
        await Payroll(s => s.SetStateAsync("NC", 1.2m, 2026, null, "12345678", false, (StatePayer.Monthly, "600123456")));
        var lee = await Hire("Lee", 25m, new StateW4Details(new DateOnly(2025, 6, 2), StateFilingStatus.SingleFiler, 2, 0m, false)); // $1,000 a week
        Assert.True(lee.HasStateW4);

        var first = await Paid(lee.Id, D(1, 9));
        Assert.Equal("NC", first.WorkState);
        // 2026: ($1,000 × 52 − $12,750 − $5,000) × 4.09% ÷ 52 = $26.90, rounded to $27.
        Assert.Equal(27m, first.Amount(PayLineKind.StateIncomeTax));
        Assert.Equal(1_000m, first.StateIncomeWages);
        Assert.Equal(12.00m, first.Amount(PayLineKind.StateUnemployment)); // 1.2% of $1,000
        Assert.Equal(0m, first.GeorgiaIncomeWages);
        Assert.DoesNotContain(first.Lines, l => l.Kind is PayLineKind.GeorgiaIncomeTax or PayLineKind.GeorgiaSuta);

        var entry = await _db.InScope(sp => sp.GetRequiredService<PostingEngine>().GetAsync(first.JournalEntryId!.Value));
        Assert.Equal(0m, entry!.Lines.Sum(l => l.Amount));
        var chart = await _db.InScope(sp => sp.GetRequiredService<AccountService>().GetChartAsync());
        decimal On(string name) => entry.Lines.Where(l => chart.Find(l.AccountId)!.Name == name).Sum(l => l.Amount);
        Assert.Equal(-27m, On("North Carolina Withholding Payable"));
        Assert.Equal(-12.00m, On("North Carolina Unemployment Payable"));
        var setup = Assert.Single(await Payroll(s => s.ListStateSetupsAsync()));
        Assert.NotNull(setup.WithholdingAccountId);
        Assert.Equal("600123456", setup.WithholdingNumber);

        await Paid(lee.Id, D(1, 16));
        await Paid(lee.Id, D(2, 6));

        // Monthly payer: January's withholding by February 16 (the 15th is a Sunday), February's by March 16.
        var liabilities = await Quarters(q => q.LiabilitiesAsync());
        var nc = Assert.Single(liabilities.Agencies, a => a.Agency == PayrollAgency.WithholdingNC);
        Assert.Equal([(D(2, 16), 54m), (D(3, 16), 27m)], nc.Deposits.Select(d => (d.Deposit.Due, d.Deposit.Amount)));
        Assert.Contains(PayrollAgency.WithholdingNC, await Quarters(q => q.AgenciesAsync()));
        Assert.Contains(PayrollAgency.UnemploymentNC, await Quarters(q => q.AgenciesAsync()));
        await Quarters(q => q.RecordPaymentAsync(new RecordPayrollPayment(PayrollAgency.WithholdingNC, D(1, 1), D(1, 31), D(2, 10), 54m, _checking.Id)));
        nc = Assert.Single((await Quarters(q => q.LiabilitiesAsync())).Agencies, a => a.Agency == PayrollAgency.WithholdingNC);
        Assert.Equal(27m, nc.Owed);
        var payable = chart.Ordered(includeInactive: false).Select(x => x.Account).Single(a => a.Name == "North Carolina Withholding Payable");
        Assert.Equal(-27m, await Balance(payable.Id));

        // The quarter: withholding by month and what was paid, and the returns to file.
        var report = await Quarters(q => q.QuarterAsync(2026, 1));
        var withholding = Assert.Single(report.Withholding!);
        Assert.Equal([54m, 27m, 0m], withholding.Withheld);
        Assert.Equal([54m, 0m, 0m], withholding.Paid);
        Assert.Equal(81m, report.Reported(PayrollForm.WithholdingNC));
        Assert.Equal("NC", Assert.Single(report.States!).State.Code);
        Assert.DoesNotContain(report.Warnings, w => w.Contains("North Carolina withholding account number", StringComparison.Ordinal));
        var due = await Quarters(q => q.ReturnsDueAsync(D(4, 20)));
        Assert.Contains(due, r => r.Form == PayrollForm.WithholdingNC && r.Due == D(4, 30));
        Assert.Contains(due, r => r.Form == PayrollForm.UnemploymentNC && r.Due == D(4, 30));
        Assert.DoesNotContain(due, r => r.Form is PayrollForm.GeorgiaG7 or PayrollForm.GeorgiaDol4);
        _db.Clock.UtcNow = new DateTimeOffset(2026, 4, 20, 15, 0, 0, TimeSpan.Zero);
        var filed = await Quarters(q => q.MarkFiledAsync(2026, 1, PayrollForm.WithholdingNC, D(4, 20), false, "NC5-1"));
        Assert.Equal(81m, filed.AmountReported);

        // The year: the W-2's North Carolina line, the NC-3's figures, the W-2 file.
        var year = await Years(y => y.YearAsync(2026));
        var w2 = Assert.Single(year.W2s);
        Assert.Equal(new W2State("NC", 3_000m, 81m), Assert.Single(w2.States));
        Assert.False(w2.HasGeorgia);
        Assert.Equal(0, year.Georgia.Forms);
        var annual = Assert.Single(year.States);
        Assert.Equal((1, 3_000m, 81m, 54m, 27m), (annual.Forms, annual.W2Wages, annual.W2Tax, annual.Paid, annual.BalanceDue));
        Assert.Equal(new DateOnly(2027, 2, 1), annual.Due);
        Assert.Equal("600123456", year.StateIds!["NC"]);
        Assert.Equal("NC", year.Federal.State);

        _db.Clock.UtcNow = new DateTimeOffset(2027, 1, 10, 15, 0, 0, TimeSpan.Zero);
        Assert.Contains(await Quarters(q => q.ReturnsDueAsync(new DateOnly(2027, 1, 10))), r => r.Form == PayrollForm.AnnualNC && r.Quarter == 0);
        await Years(y => y.SetW2DetailsAsync("Pat Rivera", "404-555-0100", "pat@bakery.test", "ab12cd34", 'N'));
        var (name, content) = await Years(y => y.StateW2FileAsync(2026, "NC"));
        Assert.Equal("W2REPORT.txt", name);
        var records = Encoding.ASCII.GetString(content).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        var rs = Assert.Single(records, r => r.StartsWith("RS", StringComparison.Ordinal));
        Assert.Equal("37", rs.Substring(2, 2));
        Assert.Equal("600123456", rs.Substring(247, 9));
        Assert.Equal("00000300000", rs.Substring(275, 11));
        Assert.Equal("00000008100", rs.Substring(286, 11));
        Assert.Contains(await _db.InDb(db => db.AuditRecords.AsNoTracking().Where(a => a.Action == AuditAction.Exported).ToListAsync()),
            a => a.After!.Contains("North Carolina W-2 file", StringComparison.Ordinal));
        var g7 = await Years(y => y.MarkFiledAsync(2026, PayrollForm.AnnualNC, new DateOnly(2027, 1, 10), false, "NC3"));
        Assert.Equal(81m, g7.AmountReported);
        await AssertBooksAgree();
    }

    [Fact]
    public async Task The_NC4_is_saved_and_audited_and_a_new_hire_is_due_in_20_days()
    {
        var kim = await Hire("Kim", 20m, null);
        Assert.False(kim.HasStateW4);
        var updated = await Payroll(s => s.UpdateEmployeeAsync(kim.Id, new EmployeeDetails("Kim", "Park", "1 Elm St\nRaleigh, NC 27601", new DateOnly(2025, 6, 2), null,
            PayType.Hourly, 20m, PayFrequency.Weekly, DefaultHours: 40m, WorkState: "NC"), null, SingleW4, null,
            new StateW4Details(null, StateFilingStatus.HeadOfHousehold, 1, 5m, false)));
        Assert.Equal(StateFilingStatus.HeadOfHousehold, updated.StateW4Status);
        Assert.Equal(20, updated.NewHireDays);
        var audit = await _db.InDb(db => db.AuditRecords.AsNoTracking().Where(a => a.EntityId == kim.Id && a.Action == AuditAction.Updated).ToListAsync());
        Assert.Contains(audit, a => a.After!.Contains("HeadOfHousehold 1", StringComparison.Ordinal));

        // Typed over: allowed for North Carolina, refused where no state payable could take it.
        var typed = await Payroll(s => s.CreateDraftAsync(new PaycheckDraft(kim.Id, D(3, 7), D(3, 13), D(3, 13), 40m,
            Typed: new Dictionary<PayLineKind, decimal> { [PayLineKind.StateIncomeTax] = 30m })));
        Assert.Equal((30m, true), (typed.Amount(PayLineKind.StateIncomeTax), typed.Lines.Single(l => l.Kind == PayLineKind.StateIncomeTax).Overridden));
        var gus = await Payroll(s => s.CreateEmployeeAsync(new EmployeeDetails("Gus", "Hill", "2 Oak St\nMacon, GA 31201", new DateOnly(2025, 6, 2), null,
            PayType.Hourly, 20m, PayFrequency.Weekly, DefaultHours: 40m), "123-45-6789", SingleW4, null));
        Assert.Equal("paycheck.state_tax", (await Assert.ThrowsAsync<DomainException>(() => Payroll(s => s.CreateDraftAsync(new PaycheckDraft(gus.Id, D(3, 7), D(3, 13),
            D(3, 13), 40m, Typed: new Dictionary<PayLineKind, decimal> { [PayLineKind.StateIncomeTax] = 30m }))))).Code);

        await Assert.ThrowsAsync<DomainException>(() => Payroll(s => s.SetStateAsync("NC", 1m, 2026, null, null, false, (StatePayer.Monthly, "123"))));
        var setup = await Payroll(s => s.SetStateAsync("NC", null, null, null, null, false, (StatePayer.Quarterly, null)));
        Assert.Equal(StatePayer.Quarterly, setup.WithholdingPayer);
    }

    private Task<decimal> Balance(Guid accountId) => _db.InDb(async db =>
        (await db.JournalEntries.AsNoTracking().Include(e => e.Lines).ToListAsync()).SelectMany(e => e.Lines).Where(l => l.AccountId == accountId).Sum(l => l.Amount));

    private async Task AssertBooksAgree()
    {
        var check = await _db.InScope(sp => sp.GetRequiredService<BooksCheckService>().RunAsync());
        Assert.Empty(check.Results.Where(r => r.Outcome == CheckOutcome.Problem).Select(r => $"{r.Key}: {r.Summary}"));
    }
}
