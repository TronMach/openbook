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

/// <summary>
/// Payroll's reports (register, by employee, by item) from approved paychecks in a period, and their CSV.
/// </summary>
public sealed class PayrollReportsTests : IAsyncLifetime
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

    private Task<ReportTable> Run(PayrollReport report, DateOnly from, DateOnly to) =>
        _db.InScope(sp => sp.GetRequiredService<PayrollReports>().RunAsync(report, from, to));

    [Fact]
    public async Task The_reports_add_up_the_periods_approved_paychecks()
    {
        var lee = await Hire("Lee", 25m);
        var kim = await Hire("Kim", 20m);
        var a = await Paid(lee.Id, D(1, 9));
        var b = await Paid(kim.Id, D(1, 9));
        var c = await Paid(lee.Id, D(1, 16));
        await Paid(lee.Id, D(2, 6)); // outside the period
        var draft = await Payroll(s => s.CreateDraftAsync(new PaycheckDraft(kim.Id, D(1, 10), D(1, 16), D(1, 16), 40m))); // a draft doesn't count

        var register = await Run(PayrollReport.Register, D(1, 1), D(1, 31));
        Assert.Equal("Payroll register", register.Title);
        Assert.Equal(4, register.Rows.Count);
        var total = register.Rows[^1];
        Assert.Equal(ReportRowStyle.Total, total.Style);
        Assert.Equal(a.Gross + b.Gross + c.Gross, total.Cells[3].Value);
        Assert.Equal(a.Net + b.Net + c.Net, total.Cells[10].Value);
        Assert.Equal(a.EmployerTaxes + b.EmployerTaxes + c.EmployerTaxes, total.Cells[11].Value);
        Assert.Equal(a.Amount(PayLineKind.GeorgiaIncomeTax) + b.Amount(PayLineKind.GeorgiaIncomeTax) + c.Amount(PayLineKind.GeorgiaIncomeTax), total.Cells[7].Value);

        var byEmployee = await Run(PayrollReport.ByEmployee, D(1, 1), D(1, 31));
        Assert.Equal(["Park, Kim", "Park, Lee", "Total"], byEmployee.Rows.Select(r => r.Cells[0].Value));
        Assert.Equal(2m, byEmployee.Rows[1].Cells[1].Value);
        Assert.Equal(a.Net + c.Net, byEmployee.Rows[1].Cells[9].Value);

        var byItem = await Run(PayrollReport.ByItem, D(1, 1), D(1, 31));
        Assert.Equal(a.Net + b.Net + c.Net, byItem.Rows[^1].Cells[1].Value);
        Assert.Contains(byItem.Rows, r => (string?)r.Cells[0].Value == "Gross pay" && (decimal?)r.Cells[1].Value == a.Gross + b.Gross + c.Gross);

        // A voided paycheck leaves the register.
        await Payroll(s => s.VoidAsync(b.Id, null));
        Assert.Equal(3, (await Run(PayrollReport.Register, D(1, 1), D(1, 31))).Rows.Count);
        Assert.Contains("Payroll register", System.Text.Encoding.UTF8.GetString(ReportCsv.Write(register)), StringComparison.Ordinal);
        await Assert.ThrowsAsync<DomainException>(() => Run(PayrollReport.Register, D(2, 1), D(1, 1)));
        _ = draft;
    }

    [Fact]
    public async Task The_register_adds_across_to_the_net_pay_with_cash_tips()
    {
        var lee = await Hire("Lee", 20m);
        var draft = await Payroll(s => s.CreateDraftAsync(new PaycheckDraft(lee.Id, D(1, 3), D(1, 9), D(1, 9), 40m, CashTips: 100m, ChargedTips: 50m)));
        await Payroll(s => s.ApproveAsync(draft.Id, _checking.Id, null));

        foreach (var report in new[] { PayrollReport.Register, PayrollReport.ByEmployee })
        {
            var table = await Run(report, D(1, 1), D(1, 31));
            var headers = table.Columns.Select(c => c.Header).ToList();
            foreach (var row in table.Rows)
            {
                decimal V(string header) => (decimal)row.Cells[headers.IndexOf(header)]!.Value!;
                Assert.Equal(950m, V("Gross"));
                Assert.Equal(100m, V("Cash tips already received"));
                Assert.Equal(V("Net pay"), V("Gross") - V("Federal income tax") - V("Social Security") - V("Medicare") - V("State income tax") - V("Other employee taxes")
                    - V("Deductions") - V("Cash tips already received"));
            }
        }

        Assert.Contains((await Run(PayrollReport.ByItem, D(1, 1), D(1, 31))).Rows, r => (string?)r.Cells[0]?.Value == "Cash tips already received" && (decimal?)r.Cells[1]?.Value == 100m);
        // Without tips or contributions the columns stay as they were.
        Assert.DoesNotContain((await Run(PayrollReport.Register, D(2, 1), D(2, 28))).Columns, c => c.Header is "Cash tips already received" or "Your contributions");
    }

    private Task<decimal> Balance(Guid accountId) => _db.InDb(async db =>
        (await db.JournalEntries.AsNoTracking().Include(e => e.Lines).ToListAsync()).SelectMany(e => e.Lines).Where(l => l.AccountId == accountId).Sum(l => l.Amount));

    private async Task AssertBooksAgree()
    {
        var check = await _db.InScope(sp => sp.GetRequiredService<BooksCheckService>().RunAsync());
        Assert.Empty(check.Results.Where(r => r.Outcome == CheckOutcome.Problem).Select(r => $"{r.Key}: {r.Summary}"));
    }
}
