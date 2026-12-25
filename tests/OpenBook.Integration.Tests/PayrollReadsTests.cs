using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Payroll;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Payroll;

namespace OpenBook.Integration.Tests;

/// <summary>
/// Payroll reads the paychecks a figure needs, not every paycheck ever (speed audit SP-1): the same figures as adding up
/// the whole list, and the store watched for the call that reads and tracks the whole history.
/// </summary>
public sealed class PayrollReadsTests : IAsyncLifetime
{
    private static readonly DateOnly Jan5 = new(2026, 1, 5);
    private static readonly DateOnly Today = new(2026, 12, 31);

    private readonly LedgerDatabase _db = new();
    private readonly List<string> _whole = [];
    private Account _checking = null!;
    private Employee _ann = null!;
    private Employee _bo = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _checking = await _db.CreateAccount("Checking", AccountType.Bank, "1000");
        await _db.InScope(sp => sp.GetRequiredService<PayrollService>().SetOnAsync(true));
        _ann = await Hire("Ann", 52000m);
        _bo = await Hire("Bo", 78000m);
        // Last year's, from before OpenBook, and three of this year's runs.
        foreach (var person in new[] { _ann, _bo })
        {
            var draft = await _db.InScope(sp => sp.GetRequiredService<PayrollService>().CreateDraftAsync(new PaycheckDraft(person.Id, new DateOnly(2025, 12, 8),
                new DateOnly(2025, 12, 21), new DateOnly(2025, 12, 21), IsHistory: true)));
            await _db.InScope(sp => sp.GetRequiredService<PayrollService>().ApproveAsync(draft.Id, null, null));
        }

        for (var i = 0; i < 3; i++)
            await _db.InScope(async sp => await Approve(sp, await Start(sp, Jan5.AddDays(14 * i))));
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<Employee> Hire(string first, decimal yearly) => _db.InScope(sp => sp.GetRequiredService<PayrollService>().CreateEmployeeAsync(
        new EmployeeDetails(first, "Stone", null, new DateOnly(2024, 1, 1), null, PayType.Salary, yearly, PayFrequency.Biweekly, OvertimeExempt: true), null, null, null));

    private static Task<PayRun> Start(IServiceProvider sp, DateOnly start) =>
        sp.GetRequiredService<PayRunService>().StartAsync(new PayRunCommand(PayFrequency.Biweekly, start, start.AddDays(13), start.AddDays(13)));

    private Task<PayRun> Approve(IServiceProvider sp, PayRun run) => sp.GetRequiredService<PayRunService>().ApproveAllAsync(run.Id, _checking.Id);

    /// <summary>Runs <paramref name="work"/> with payroll's services on a watched store.</summary>
    private Task<T> Watched<TService, T>(Func<TService, Task<T>> work) where TService : class => _db.InScope(async sp =>
    {
        var (store, calls) = Recording.Wrap(sp.GetRequiredService<IPayrollStore>());
        var payroll = ActivatorUtilities.CreateInstance<PayrollService>(sp, store);
        var quarters = ActivatorUtilities.CreateInstance<PayrollQuarterService>(sp, store);
        var service = typeof(TService) == typeof(PayrollService) ? (TService)(object)payroll
            : typeof(TService) == typeof(PayrollQuarterService) ? (TService)(object)quarters
            : typeof(TService) == typeof(PayRunService) ? ActivatorUtilities.CreateInstance<TService>(sp, store, payroll)
            : typeof(TService) == typeof(PayrollYearService) ? ActivatorUtilities.CreateInstance<TService>(sp, store, quarters)
            : ActivatorUtilities.CreateInstance<TService>(sp, store);
        var result = await work(service);
        _whole.AddRange(calls.Where(c => c == nameof(IPayrollStore.ListPaychecksAsync)));
        _reads = calls.Count(c => c is nameof(IPayrollStore.ReadPaychecksAsync) or nameof(IPayrollStore.ListPaychecksAsync));
        return result;
    });

    private int _reads;

    private Task<IReadOnlyList<PaycheckView>> Everything() => _db.InScope(sp => sp.GetRequiredService<PayrollService>().ListPaychecksAsync());

    [Fact]
    public async Task A_pay_run_reads_this_years_paychecks_only_and_gets_the_same_year_to_date()
    {
        var run = await Watched<PayRunService, PayRun>(s => s.StartAsync(new PayRunCommand(PayFrequency.Biweekly, Jan5.AddDays(42), Jan5.AddDays(55), Jan5.AddDays(55))));

        Assert.Empty(_whole);
        var mine = (await Everything()).Select(v => v.Paycheck).ToList();
        foreach (var draft in mine.Where(p => p.PayRunId == run.Id))
        {
            // FUTA stops at $7,000 a year: what the three runs before took, and none of last year's.
            var before = mine.Where(p => p.Counts && p.EmployeeId == draft.EmployeeId && p.PayDate.Year == 2026).Sum(p => p.FutaWages);
            Assert.Equal(Math.Min(draft.Gross, 7000m - before), draft.FutaWages);
        }

        Assert.Equal(2, mine.Count(p => p.PayRunId == run.Id));
    }

    [Fact]
    public async Task A_run_still_leaves_off_someone_already_paid_for_the_period()
    {
        await _db.InScope(sp => sp.GetRequiredService<PayrollService>().CreateDraftAsync(
            new PaycheckDraft(_ann.Id, Jan5.AddDays(50), Jan5.AddDays(57), Jan5.AddDays(57), SalaryAmount: 100m)));

        var run = await Watched<PayRunService, PayRun>(s => s.StartAsync(new PayRunCommand(PayFrequency.Biweekly, Jan5.AddDays(42), Jan5.AddDays(55), Jan5.AddDays(55))));

        Assert.Contains("Ann Stone already has a paycheck", run.Notes, StringComparison.Ordinal);
        Assert.Equal(_bo.Id, Assert.Single(await Everything(), v => v.Paycheck.PayRunId == run.Id).Paycheck.EmployeeId);
    }

    [Fact]
    public async Task The_year_and_the_report_match_the_whole_list()
    {
        var people = await Watched<PayrollService, IReadOnlyList<EmployeeYear>>(s => s.YearAsync(2026));
        var report = await Watched<PayrollReports, OpenBook.Application.Reporting.ReportTable>(s => s.RunAsync(PayrollReport.Register, new DateOnly(2026, 1, 1), Today));

        Assert.Empty(_whole);
        var approved = (await Everything()).Select(v => v.Paycheck).Where(p => p.Counts && p.PayDate.Year == 2026).ToList();
        Assert.Equal(6, approved.Count);
        Assert.Equal(approved.Sum(p => p.Net), people.Sum(p => p.Net));
        Assert.Equal(approved.Sum(p => p.Gross), people.Sum(p => p.Gross));
        Assert.All(people, p => Assert.Equal(3, p.Paychecks));
        Assert.Contains(report.Rows, r => r.Cells.Any(c => Equals(c.Value, approved.Sum(p => p.Net))));
    }

    [Fact]
    public async Task What_is_owed_the_returns_and_the_year_each_read_the_paychecks_once()
    {
        var owed = await Watched<PayrollQuarterService, PayrollLiabilities>(s => s.LiabilitiesAsync());
        Assert.Equal(1, _reads);
        var approved = (await Everything()).Select(v => v.Paycheck).Where(p => p.Counts && !p.IsHistory).ToList();
        var futa = owed.Agencies.Single(a => a.Agency == PayrollAgency.Irs940);
        Assert.Equal(approved.Sum(p => p.Amount(PayLineKind.Futa)), futa.Deposits.Sum(d => d.Deposit.Amount));

        var returns = await Watched<PayrollQuarterService, IReadOnlyList<PayrollReturnDue>>(s => s.ReturnsDueAsync(new DateOnly(2026, 12, 31)));
        Assert.Equal(1, _reads);
        Assert.Contains(returns, r => r is { Form: PayrollForm.Form941, Year: 2026, Quarter: 1 });

        var year = await Watched<PayrollYearService, YearReport>(s => s.YearAsync(2026));
        Assert.Equal(1, _reads);
        Assert.Equal(2, year.W2s.Count);
        Assert.Empty(_whole);
    }
}
