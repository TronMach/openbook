using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Payroll;
using OpenBook.Application.Projects;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Common;
using OpenBook.Domain.Payroll;
using OpenBook.Domain.Projects;
using UglyToad.PdfPig.AcroForms;
using UglyToad.PdfPig.AcroForms.Fields;

namespace OpenBook.Integration.Tests;

/// <summary>
/// The payroll findings the overnight audit left open (payroll you can check, 2026-12-26): pay that isn't hours times
/// the rate, time approved after its period was paid, a year's limits after a voided paycheck, quarters without wages,
/// a 501(c)(3) and a seasonal business, and a pay date's gap kept from run to run.
/// </summary>
public sealed class PayrollOpenItemsTests : IAsyncLifetime
{
    private readonly LedgerDatabase _db = new();
    private Account _checking = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _db.Clock.UtcNow = new DateTimeOffset(2026, 12, 26, 15, 0, 0, TimeSpan.Zero);
        _checking = await _db.CreateAccount("Checking", AccountType.Bank, "1000");
        await _db.InScope(sp => sp.GetRequiredService<PayrollService>().SetOnAsync(true));
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private static DateOnly D(int month, int day) => new(2026, month, day);

    private Task<T> In<TService, T>(Func<TService, Task<T>> work) where TService : notnull => _db.InScope(sp => work(sp.GetRequiredService<TService>()));

    private Task<T> Payroll<T>(Func<PayrollService, Task<T>> work) => In(work);

    private Task<Employee> Hourly(decimal rate = 25m, Guid? workerId = null, string state = "GA") => Payroll(s => s.CreateEmployeeAsync(
        new EmployeeDetails("Dana", "Reyes", null, new DateOnly(2025, 6, 2), null, PayType.Hourly, rate, PayFrequency.Weekly, WorkState: state, WorkerId: workerId), "123-45-6789", null, null));

    private Task<Employee> Salaried(decimal yearly) => Payroll(s => s.CreateEmployeeAsync(
        new EmployeeDetails("Rich", "Stone", null, new DateOnly(2025, 1, 1), null, PayType.Salary, yearly, PayFrequency.Monthly, OvertimeExempt: true), "123-45-6788", null, null));

    private async Task<Paycheck> Pay(PaycheckDraft draft)
    {
        var paycheck = await Payroll(s => s.CreateDraftAsync(draft));
        return await Payroll(s => s.ApproveAsync(paycheck.Id, _checking.Id, null));
    }

    private Task<Paycheck> PayMonth(Employee employee, int month) => Pay(new PaycheckDraft(employee.Id, D(month, 1), D(month, 1).AddMonths(1).AddDays(-1), D(month, 1).AddMonths(1).AddDays(-1)));

    [Fact]
    public async Task Pay_typed_in_place_of_hours_times_the_rate_is_kept_and_taxed()
    {
        var dana = await Hourly();
        // 40 hours, 16 of them at 30 after a raise in the week, and overtime worked out with a bonus in it.
        var draft = await Payroll(s => s.CreateDraftAsync(new PaycheckDraft(dana.Id, D(12, 7), D(12, 13), D(12, 18), 40m, 4m, RegularAmount: 1_080m, OvertimeAmount: 165.5m)));
        Assert.Equal((1_080m, 165.5m, 1_245.5m), (draft.Amount(PayLineKind.Regular), draft.Amount(PayLineKind.Overtime), draft.Gross));
        Assert.Equal((40m, 4m), PayrollService.HoursOn(draft));
        Assert.Equal(decimal.Round(1_245.5m * 0.062m, 2, MidpointRounding.AwayFromZero), draft.Amount(PayLineKind.SocialSecurity));
        // What the hours alone would have come to is kept beside it.
        Assert.Equal(1_000m, draft.Lines.Single(l => l.Kind == PayLineKind.Regular).Calculated);
        var approved = await Payroll(s => s.ApproveAsync(draft.Id, _checking.Id, null));
        Assert.Equal(1_245.5m, approved.Gross);
    }

    [Fact]
    public async Task A_salary_nobody_typed_follows_a_raise_when_the_draft_is_worked_out_again()
    {
        var rich = await Salaried(60_000m);
        var draft = await Payroll(s => s.CreateDraftAsync(new PaycheckDraft(rich.Id, D(12, 1), D(12, 31), D(12, 31))));
        Assert.Equal(5_000m, draft.Gross);
        await Payroll(s => s.ChangeRateAsync(rich.Id, D(12, 1), 72_000m));
        // Approving what no longer holds is refused; worked out again it's the new salary.
        Assert.Equal("paycheck.changed", (await Assert.ThrowsAsync<DomainException>(() => Payroll(s => s.ApproveAsync(draft.Id, _checking.Id, null)))).Code);
        await Payroll(s => s.UpdateDraftAsync(draft.Id, new PaycheckDraft(rich.Id, D(12, 1), D(12, 31), D(12, 31))));
        Assert.Equal(6_000m, (await Payroll(s => s.ApproveAsync(draft.Id, _checking.Id, null))).Gross);
    }

    [Fact]
    public async Task Hours_approved_after_their_period_was_paid_go_on_the_next_run_once()
    {
        var worker = await In<WorkerService, Worker>(s => s.CreateAsync(new WorkerDetails("Dana Time", CostRate: 20m)));
        var dana = await Hourly(20m, worker.Id);
        async Task Week(DateOnly monday, decimal hours)
        {
            for (var i = 0; i < 5; i++)
                await In<TimeService, TimeEntry>(s => s.CreateAsync(new TimeEntryDetails(worker.Id, monday.AddDays(i), hours)));
        }

        async Task Approve(DateOnly monday)
        {
            var sheet = await In<TimeService, TimeSheet>(s => s.SubmitWeekAsync(worker.Id, monday));
            await In<TimeService, TimeSheet>(s => s.ApproveSheetAsync(sheet.Id));
        }

        async Task<Paycheck?> Run(DateOnly monday)
        {
            var run = await In<PayRunService, PayRun>(s => s.StartAsync(new PayRunCommand(PayFrequency.Weekly, monday, monday.AddDays(6), monday.AddDays(6))));
            var view = (await In<PayRunService, PayRunView>(async s => (await s.GetAsync(run.Id))!));
            _notes = view.Notes;
            if (view.Paychecks.Count == 0)
                return null;
            await In<PayRunService, PayRun>(s => s.ApproveAllAsync(run.Id, _checking.Id));
            return view.Paychecks.Single().Paycheck;
        }

        await Week(D(11, 2), 8m);
        await Approve(D(11, 2));
        Assert.Equal(800m, (await Run(D(11, 2)))!.Gross);
        // The next week's sheet isn't approved in time, so its run has no hours for it.
        await Week(D(11, 9), 9m);
        await Run(D(11, 9));
        await Approve(D(11, 9));

        await Week(D(11, 16), 8m);
        await Approve(D(11, 16));
        var late = (await Run(D(11, 16)))!;
        // 40 of its own week, and 45 of the week before with that week's 5 of overtime.
        Assert.Equal((80m, 5m), PayrollService.HoursOn(late));
        Assert.Equal(5, late.Late.Count);
        Assert.Contains(_notes, n => n.Contains("Dana Reyes: 45 hours", StringComparison.Ordinal));

        await Week(D(11, 23), 8m);
        await Approve(D(11, 23));
        var after = (await Run(D(11, 23)))!;
        Assert.Equal((40m, 0m), PayrollService.HoursOn(after));
        Assert.Empty(after.Late);
    }

    private IReadOnlyList<string> _notes = [];

    [Fact]
    public async Task A_voided_paycheck_that_used_up_a_limit_is_named_until_the_next_paycheck_takes_it()
    {
        var rich = await Salaried(96_000m); // 8,000 a month: January uses up FUTA's 7,000
        var january = await PayMonth(rich, 1);
        await PayMonth(rich, 2);
        Assert.Empty(await Payroll(s => s.LimitGapsAsync(2026)));
        await Payroll(s => s.VoidAsync(january.Id, "Wrong month"));

        var gap = Assert.Single(await Payroll(s => s.LimitGapsAsync(2026)), g => g.Contains("FUTA", StringComparison.Ordinal));
        Assert.Contains("Rich Stone", gap, StringComparison.Ordinal);
        Assert.Contains("7,000.00", gap, StringComparison.Ordinal);
        Assert.Contains((await In<PayrollYearService, YearReport>(s => s.YearAsync(2026))).Warnings, w => w.Contains("FUTA", StringComparison.Ordinal));

        var march = await PayMonth(rich, 3);
        Assert.Equal(7_000m, march.FutaWages);
        Assert.Empty(await Payroll(s => s.LimitGapsAsync(2026)));
    }

    [Fact]
    public async Task Quarters_without_wages_still_owe_their_returns_but_for_a_season_or_once_wages_stop()
    {
        var rich = await Salaried(96_000m);
        await PayMonth(rich, 1);
        Task<IReadOnlyList<PayrollReturnDue>> Due() => In<PayrollQuarterService, IReadOnlyList<PayrollReturnDue>>(s => s.ReturnsDueAsync(D(12, 26)));
        IEnumerable<int> Quarters(IReadOnlyList<PayrollReturnDue> due, PayrollForm form) => due.Where(d => d.Form == form && d.Year == 2026).Select(d => d.Quarter).Order();

        var all = await Due();
        Assert.Equal([1, 2, 3], Quarters(all, PayrollForm.Form941));
        Assert.Equal([1, 2, 3], Quarters(all, PayrollForm.GeorgiaDol4));
        // The 941 of zeros can be filled in.
        var (_, pdf) = await In<PayrollQuarterService, (string, byte[])>(s => s.Form941PdfAsync(2026, 3));
        Assert.Equal("%PDF"u8.ToArray(), pdf[..4]);

        await Payroll(s => s.SetEmployerFactsAsync(false, seasonal: true, null));
        Assert.Equal([1], Quarters(await Due(), PayrollForm.Form941));
        await Payroll(s => s.SetEmployerFactsAsync(false, false, D(1, 31)));
        all = await Due();
        Assert.Equal([1], Quarters(all, PayrollForm.Form941));
        Assert.Equal([1], Quarters(all, PayrollForm.GeorgiaDol4));
        // Line 17 is ticked with the last day wages were paid.
        (_, pdf) = await In<PayrollQuarterService, (string, byte[])>(s => s.Form941PdfAsync(2026, 1));
        using var document = UglyToad.PdfPig.PdfDocument.Open(pdf);
        Assert.True(document.TryGetForm(out var form));
        var fields = Flatten(form.Fields).ToList();
        Assert.Contains(fields, x => x.Name.EndsWith("Page2[0].c2_2[0]", StringComparison.Ordinal) && x.Field is AcroCheckboxField { IsChecked: true });
        Assert.Contains(fields, x => x.Name.EndsWith("Page2[0].f2_9[0]", StringComparison.Ordinal) && x.Field is AcroTextField { Value: "01312026" });
        Assert.Contains(fields, x => x.Name.EndsWith("Page2[0].c2_3[0]", StringComparison.Ordinal) && x.Field is AcroCheckboxField { IsChecked: false });
    }

    private static IEnumerable<(string Name, AcroFieldBase Field)> Flatten(IEnumerable<AcroFieldBase> fields, string prefix = "")
    {
        foreach (var field in fields)
        {
            var name = prefix + field.Information.PartialName;
            if (field is AcroNonTerminalField parent)
            {
                foreach (var child in Flatten(parent.Children, name + "."))
                    yield return child;
            }
            else
            {
                yield return (name, field);
            }
        }
    }

    [Fact]
    public async Task A_501c3_owes_no_federal_unemployment_and_files_no_940()
    {
        var rich = await Salaried(96_000m);
        await Payroll(s => s.SetEmployerFactsAsync(futaExempt: true, false, null));
        var paid = await PayMonth(rich, 1);
        Assert.Equal((0m, 0m), (paid.FutaWages, paid.Amount(PayLineKind.Futa)));
        Assert.True(paid.Amount(PayLineKind.GeorgiaSuta) >= 0m);
        Assert.Empty(await Payroll(s => s.LimitGapsAsync(2026)));
        _db.Clock.UtcNow = new DateTimeOffset(2027, 1, 20, 15, 0, 0, TimeSpan.Zero);
        var due = await In<PayrollQuarterService, IReadOnlyList<PayrollReturnDue>>(s => s.ReturnsDueAsync(new DateOnly(2027, 1, 20)));
        Assert.DoesNotContain(due, d => d.Form == PayrollForm.Form940);
        Assert.Contains(due, d => d.Form == PayrollForm.FormW2);
    }

    [Fact]
    public async Task A_run_is_paid_as_long_after_its_period_as_the_one_before()
    {
        await Hourly();
        await In<PayRunService, PayRun>(s => s.StartAsync(new PayRunCommand(PayFrequency.Weekly, D(12, 14), D(12, 20), D(12, 24))));
        Assert.Equal((D(12, 21), D(12, 27), D(12, 31)), await In<PayRunService, (DateOnly, DateOnly, DateOnly)>(s => s.SuggestAsync(PayFrequency.Weekly)));

        var notes = PayRunService.PayDateNotes(D(12, 27), new DateOnly(2027, 1, 1));
        Assert.Contains(notes, n => n.Contains("bank holiday", StringComparison.Ordinal));
        Assert.Contains(notes, n => n.Contains("2027's W-2s", StringComparison.Ordinal));
        Assert.Empty(PayRunService.PayDateNotes(D(12, 13), D(12, 17)));
    }
}
