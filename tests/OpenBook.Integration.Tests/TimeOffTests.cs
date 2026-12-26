using System.Net;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application;
using OpenBook.Application.Ledger;
using OpenBook.Application.Payroll;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Common;
using OpenBook.Domain.Ledger;
using OpenBook.Domain.Payroll;

namespace OpenBook.Integration.Tests;

/// <summary>
/// Time off (2026-12-26) through the services: recorded days go on the next pay run and come off the balance when it's
/// approved, a void gives them back, a salary isn't raised by them, a holiday for everyone needs no balance, and a
/// policy's new terms leave past years alone. The test clock is set in January 2027.
/// </summary>
public sealed class TimeOffTests : IAsyncLifetime
{
    private static readonly DateOnly Jan4 = new(2027, 1, 4);
    private static readonly DateOnly Jan10 = new(2027, 1, 10);

    private readonly LedgerDatabase _db = new();
    private Account _checking = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _db.Clock.UtcNow = new DateTimeOffset(2027, 1, 20, 15, 0, 0, TimeSpan.Zero);
        _checking = await _db.CreateAccount("Checking", AccountType.Bank, "1000");
        await In<PayrollService, object?>(async s => { await s.SetOnAsync(true); return null; });
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> In<TService, T>(Func<TService, Task<T>> work) where TService : notnull => _db.InScope(sp => work(sp.GetRequiredService<TService>()));

    private Task<int> Do(Func<TimeOffService, Task> work) => In<TimeOffService, int>(async s => { await work(s); return 0; });

    private Task<Employee> Hire(string first, PayType type = PayType.Hourly, decimal rate = 20m, DateOnly? hired = null) =>
        In<PayrollService, Employee>(s => s.CreateEmployeeAsync(new EmployeeDetails(first, "Hale", null, hired ?? new DateOnly(2026, 6, 1), null, type, rate, PayFrequency.Weekly,
            OvertimeExempt: type == PayType.Salary, DefaultHours: type == PayType.Hourly ? 40m : null), null, null, null));

    private Task<TimeOffPolicy> Policy(TimeOffPolicyCommand command, bool everyone = false) => In<TimeOffService, TimeOffPolicy>(s => s.SavePolicyAsync(null, command, everyone));

    private static readonly TimeOffPolicyCommand SickTerms = new("Sick leave", TimeOffKind.Sick, TimeOffEarning.HoursWorked, 40m, YearlyMax: 40m);

    private async Task<decimal> Hours(Guid employee, TimeOffKind kind = TimeOffKind.Sick) =>
        (await In<TimeOffService, IReadOnlyList<TimeOffAccount>>(s => s.AccountsAsync(employee))).Single(a => a.Place.Kind == kind).Balance(new DateOnly(2027, 1, 20)).Hours;

    private Task<PayRun> Run() => In<PayRunService, PayRun>(s => s.StartAsync(new PayRunCommand(PayFrequency.Weekly, Jan4, Jan10, Jan10.AddDays(5))));

    private Task<PayRunView> View(Guid run) => In<PayRunService, PayRunView>(async s => (await s.GetAsync(run))!);

    private Task<PayRun> ApproveAll(Guid run) => In<PayRunService, PayRun>(s => s.ApproveAllAsync(run, _checking.Id));

    [Fact]
    public async Task A_recorded_sick_day_is_paid_on_the_run_and_comes_back_when_its_voided()
    {
        var dana = await Hire("Dana");
        var policy = await Policy(SickTerms);
        await Do(s => s.SetPlaceAsync(dana.Id, TimeOffKind.Sick, policy.Id, new DateOnly(2027, 1, 1), 12m));
        await Do(s => s.RecordAsync(dana.Id, TimeOffKind.Sick, Jan4.AddDays(1), Jan4.AddDays(1), 8m, "Flu"));

        var run = await Run();
        var check = Assert.Single((await View(run.Id)).Paychecks).Paycheck;
        Assert.Equal((32m, 0m), PayrollService.HoursOn(check)); // the usual 40, less the day off
        Assert.Equal(new TimeOffHours(8m), check.TimeOff);
        Assert.Equal(160m, check.Amount(PayLineKind.SickPay));
        Assert.Equal(800m, check.Gross);
        Assert.Equal(800m, check.SocialSecurityWages);
        Assert.Single(check.TimeOffTaken);

        await ApproveAll(run.Id);
        // 12 less 8, and 32 hours worked earn 0.8.
        Assert.Equal(4.8m, await Hours(dana.Id));
        Assert.Empty(await In<TimeOffService, IReadOnlyList<TimeOffTaken>>(s => s.WaitingAsync(dana.Id)));

        var stub = await In<PayStubs, Application.Forms.PayStubForm>(s => s.FormAsync(check.Id));
        Assert.Equal(new Application.Forms.PayStubTimeOff("Sick leave", 0.8m, 8m, 8m, 4.8m), Assert.Single(stub.TimeOff!));
        Assert.Equal(160m, stub.Earnings.Single(l => l.Description == "Sick pay").YearToDate);
        Assert.NotEmpty((await In<PayStubs, Application.Forms.RenderedForm>(s => s.RenderAsync(check.Id))).Pdf);
        Assert.NotEmpty((await In<PayStubs, PrintedPaychecks>(s => s.PrintChecksAsync([check.Id], "101"))).Pdf);

        // Posted as wages, like the rest of the pay.
        var posted = (await In<PayrollService, PaycheckView>(async s => (await s.GetPaycheckAsync(check.Id))!)).Paycheck;
        var entry = await In<PostingEngine, JournalEntry>(async e => (await e.GetAsync(posted.JournalEntryId!.Value))!);
        Assert.Equal(800m, entry.Lines.Single(l => l.Memo == "Gross pay").Amount);

        await In<PayrollService, Paycheck>(s => s.VoidAsync(check.Id, "Wrong day"));
        Assert.Equal(12m, await Hours(dana.Id));
        Assert.Single(await In<TimeOffService, IReadOnlyList<TimeOffTaken>>(s => s.WaitingAsync(dana.Id)));
    }

    [Fact]
    public async Task Time_off_is_part_of_a_salary_and_a_raise_still_counts()
    {
        var sam = await Hire("Sam", PayType.Salary, 52_000m); // $1,000 a week
        await Do(s => s.RecordAsync(sam.Id, TimeOffKind.Vacation, Jan4, Jan4.AddDays(1), 8m, null));
        var run = await Run();
        var check = Assert.Single((await View(run.Id)).Paychecks).Paycheck;
        Assert.Equal((600m, 400m, 1_000m), (check.Amount(PayLineKind.Salary), check.Amount(PayLineKind.VacationPay), check.Gross));
        Assert.False(check.AnyOverridden);
        Assert.Null(PayrollService.TypedSalary(check));

        // The whole week off, then a raise: the run works it out at the new salary.
        await Do(s => s.RecordAsync(sam.Id, TimeOffKind.Vacation, Jan4.AddDays(2), Jan4.AddDays(4), 8m, null));
        await In<PayRunService, PayRun>(s => s.RefreshAsync(run.Id));
        check = Assert.Single((await View(run.Id)).Paychecks).Paycheck;
        Assert.Equal((0m, 1_000m), (check.Amount(PayLineKind.Salary), check.Amount(PayLineKind.VacationPay)));
        Assert.Null(PayrollService.TypedSalary(check));

        // A salary typed on it stays the whole pay, the time off a part of it.
        var typed = await In<PayrollService, Paycheck>(s => s.UpdateDraftAsync(check.Id, new PaycheckDraft(sam.Id, Jan4, Jan10, Jan10, SalaryAmount: 900m, TimeOff: new TimeOffHours(Vacation: 8m))));
        Assert.Equal((700m, 200m), (typed.Amount(PayLineKind.Salary), typed.Amount(PayLineKind.VacationPay)));
        Assert.Equal(900m, PayrollService.TypedSalary(typed));
        await ApproveAll(run.Id);
        Assert.Equal(900m, (await In<PayrollService, PaycheckView>(async s => (await s.GetPaycheckAsync(check.Id))!)).Paycheck.Gross);
    }

    [Fact]
    public async Task A_day_removed_after_the_run_was_worked_out_stops_it_until_its_worked_out_again()
    {
        var dana = await Hire("Dana");
        var day = Assert.Single(await In<TimeOffService, IReadOnlyList<TimeOffTaken>>(s => s.RecordAsync(dana.Id, TimeOffKind.Sick, Jan4, Jan4, 8m, null)));
        var run = await Run();
        await Do(s => s.RemoveAsync(day.Id));
        var refused = await Assert.ThrowsAsync<DomainException>(() => ApproveAll(run.Id));
        Assert.Equal("payrun.changed", refused.Code);

        await In<PayRunService, PayRun>(s => s.RefreshAsync(run.Id));
        var check = Assert.Single((await View(run.Id)).Paychecks).Paycheck;
        Assert.Equal((40m, 0m), PayrollService.HoursOn(check)); // back to the usual 40
        Assert.Equal(0m, check.TimeOff.Total);
        await ApproveAll(run.Id);
        Assert.Equal("time_off.gone", (await Assert.ThrowsAsync<DomainException>(() => Do(s => s.RemoveAsync(day.Id)))).Code);
    }

    [Fact]
    public async Task Hours_typed_on_a_paycheck_stay_and_days_it_doesnt_take_wait()
    {
        var dana = await Hire("Dana");
        await Do(s => s.RecordAsync(dana.Id, TimeOffKind.Sick, Jan4, Jan4, 8m, null));
        await Do(s => s.RecordAsync(dana.Id, TimeOffKind.Holiday, Jan4.AddDays(1), Jan4.AddDays(1), 8m, null));
        var run = await Run();
        var check = Assert.Single((await View(run.Id)).Paychecks).Paycheck;
        Assert.Equal(new TimeOffHours(8m, 0m, 8m), check.TimeOff);
        await In<PayrollService, Paycheck>(s => s.UpdateDraftAsync(check.Id, new PaycheckDraft(dana.Id, Jan4, Jan10, Jan10, 36m, TimeOff: new TimeOffHours(4m))));
        await In<PayRunService, PayRun>(s => s.RefreshAsync(run.Id));
        check = Assert.Single((await View(run.Id)).Paychecks).Paycheck;
        Assert.Equal(new TimeOffHours(4m), check.TimeOff);
        await ApproveAll(run.Id);
        Assert.Equal(TimeOffKind.Holiday, Assert.Single(await In<TimeOffService, IReadOnlyList<TimeOffTaken>>(s => s.WaitingAsync(dana.Id))).Kind);

        // The next paycheck is told about it.
        Assert.Equal(new TimeOffHours(Holiday: 8m), await In<TimeOffService, TimeOffHours>(s => s.RecordedAsync(dana.Id, Jan10.AddDays(7))));
    }

    [Fact]
    public async Task A_holiday_goes_to_everyone_once_and_a_balance_that_runs_short_is_said()
    {
        var dana = await Hire("Dana");
        var sam = await Hire("Sam", PayType.Salary, 52_000m, new DateOnly(2027, 1, 2));
        await Policy(SickTerms with { WaitingDays = 90 }, everyone: true);
        Assert.Equal(2, await In<TimeOffService, int>(s => s.RecordHolidayAsync(Jan4.AddDays(4), 8m, "Founders' day")));
        Assert.Equal("time_off.nobody", (await Assert.ThrowsAsync<DomainException>(() => In<TimeOffService, int>(s => s.RecordHolidayAsync(Jan4.AddDays(4), 8m, null)))).Code);

        // From today, so set back to the year's start for this run.
        foreach (var e in new[] { dana, sam })
        {
            var policy = (await In<TimeOffService, IReadOnlyList<TimeOffPolicy>>(s => s.ListPoliciesAsync()))[0];
            await Do(s => s.SetPlaceAsync(e.Id, TimeOffKind.Sick, policy.Id, new DateOnly(2027, 1, 1), 0m));
        }

        await Do(s => s.RecordAsync(sam.Id, TimeOffKind.Sick, Jan4, Jan4, 8m, null));
        var run = await Run();
        var checks = (await View(run.Id)).Paychecks.ToDictionary(p => p.Paycheck.EmployeeId, p => p.Paycheck);
        Assert.Equal(200m, checks[sam.Id].Amount(PayLineKind.HolidayPay));
        Assert.Null(checks[dana.Id].Warnings?.Split('\n').FirstOrDefault(w => w.Contains("Sick leave", StringComparison.Ordinal)));
        Assert.Contains("the balance goes below zero", checks[sam.Id].Warnings, StringComparison.Ordinal);
        Assert.Contains("can be used from", checks[sam.Id].Warnings, StringComparison.Ordinal);
        await ApproveAll(run.Id);
        Assert.Equal(0.8m, await Hours(dana.Id)); // 32 worked and a holiday
        Assert.Equal(-8m + 0.6m, await Hours(sam.Id)); // exempt: 40 less the holiday and the sick day

        // Paid now, and still not recorded, or paid, a second time.
        Assert.Equal("time_off.nobody", (await Assert.ThrowsAsync<DomainException>(() => In<TimeOffService, int>(s => s.RecordHolidayAsync(Jan4.AddDays(4), 8m, null)))).Code);
    }

    [Fact]
    public async Task New_terms_leave_past_years_alone_and_a_move_keeps_the_balance()
    {
        var dana = await Hire("Dana", hired: new DateOnly(2025, 6, 2));
        var vacation = await Policy(new TimeOffPolicyCommand("Vacation", TimeOffKind.Vacation, TimeOffEarning.YearStart, HoursGiven: 80m, CarryoverMax: 10m));
        await Do(s => s.SetPlaceAsync(dana.Id, TimeOffKind.Vacation, vacation.Id, new DateOnly(2026, 1, 1), 30m));
        Assert.Equal(90m, await Hours(dana.Id, TimeOffKind.Vacation)); // 30, 10 of them kept, and 80

        await In<TimeOffService, TimeOffPolicy>(s => s.SavePolicyAsync(vacation.Id, new TimeOffPolicyCommand("Vacation", TimeOffKind.Vacation, TimeOffEarning.YearStart, HoursGiven: 120m)));
        Assert.Equal(90m, await Hours(dana.Id, TimeOffKind.Vacation));

        var other = await Policy(new TimeOffPolicyCommand("Managers", TimeOffKind.Vacation, TimeOffEarning.PayPeriod, HoursGiven: 4m));
        await Do(s => s.SetPlaceAsync(dana.Id, TimeOffKind.Vacation, other.Id, new DateOnly(2026, 1, 1), 30m));
        Assert.Equal(90m, await Hours(dana.Id, TimeOffKind.Vacation));
        await Do(s => s.CorrectAsync(dana.Id, TimeOffKind.Vacation, new DateOnly(2027, 1, 5), -2.5m, "Half a day in 2026"));
        Assert.Equal(87.5m, await Hours(dana.Id, TimeOffKind.Vacation));

        // Retired once no one is on it.
        Assert.Equal("time_off.in_use", (await Assert.ThrowsAsync<DomainException>(() => In<TimeOffService, TimeOffPolicy>(s =>
            s.SavePolicyAsync(other.Id, new TimeOffPolicyCommand("Managers", TimeOffKind.Vacation, TimeOffEarning.PayPeriod, HoursGiven: 4m, IsActive: false))))).Code);
        await Do(s => s.SetPlaceAsync(dana.Id, TimeOffKind.Vacation, null, new DateOnly(2026, 1, 1), 0m));
        Assert.Empty(await In<TimeOffService, IReadOnlyList<TimeOffAccount>>(s => s.AccountsAsync(dana.Id)));
        Assert.False((await In<TimeOffService, TimeOffPolicy>(s =>
            s.SavePolicyAsync(other.Id, new TimeOffPolicyCommand("Managers", TimeOffKind.Vacation, TimeOffEarning.PayPeriod, HoursGiven: 4m, IsActive: false)))).IsActive);
    }

    [Fact]
    public async Task Weekends_are_left_out_and_impossible_days_are_refused()
    {
        var dana = await Hire("Dana");
        Assert.Equal(6, (await In<TimeOffService, IReadOnlyList<TimeOffTaken>>(s => s.RecordAsync(dana.Id, TimeOffKind.Vacation, Jan4, Jan4.AddDays(7), 8m, null))).Count);
        async Task Refused(string code, Func<TimeOffService, Task> work) => Assert.Equal(code, (await Assert.ThrowsAsync<DomainException>(() => Do(work))).Code);
        await Refused("time_off.days", s => s.RecordAsync(dana.Id, TimeOffKind.Vacation, Jan10.AddDays(-1), Jan10, 8m, null));
        await Refused("time_off.days", s => s.RecordAsync(dana.Id, TimeOffKind.Vacation, Jan10, Jan4, 8m, null));
        await Refused("time_off.hours", s => s.RecordAsync(dana.Id, TimeOffKind.Sick, Jan4, Jan4, 17m, null)); // 8 there already
        await Refused("time_off.not_employed", s => s.RecordAsync(dana.Id, TimeOffKind.Sick, new DateOnly(2026, 5, 4), new DateOnly(2026, 5, 4), 8m, null));
        await Refused("time_off.no_policy", s => s.CorrectAsync(dana.Id, TimeOffKind.Sick, Jan4, 1m, "Why"));
        await Policy(SickTerms);
        await Refused("time_off.name_taken", s => s.SavePolicyAsync(null, SickTerms with { Name = " sick LEAVE " }));
    }
}

/// <summary>Time off through its pages: a policy from a state's law, an employee put on it, a day recorded, and the paycheck form filled in with it.</summary>
public sealed class TimeOffPagesTests(EmptyCompanyApp app) : IClassFixture<EmptyCompanyApp>
{
    private async Task<string> Post(string page, string action, params (string Name, string Value)[] fields)
    {
        var form = new Dictionary<string, string> { ["__RequestVerificationToken"] = WebUtility.HtmlDecode(PageSmokeTests.Token().Match(page).Groups[1].Value) };
        foreach (var (name, value) in fields)
            form[name] = value;
        return (await app.Browser.PostAsync(action, new FormUrlEncodedContent(form))).Headers.Location?.OriginalString ?? "";
    }

    [Fact]
    public async Task A_policy_a_balance_and_a_day_off_through_the_pages()
    {
        var browser = app.Browser;
        Assert.Contains("Payroll is turned off.", await browser.GetStringAsync("/payroll/time-off"), StringComparison.Ordinal);
        await Post(await browser.GetStringAsync("/payroll"), "/payroll/turn-on");
        var saved = await Post(await browser.GetStringAsync("/payroll/employees/new"), "/payroll/employees",
            ("firstName", "Ana"), ("lastName", "Ruiz"), ("ssn", "123-45-6789"), ("hireDate", "2025-06-02"), ("payType", "Hourly"), ("rate", "20"),
            ("frequency", "Weekly"), ("defaultHours", "40"), ("workState", "AZ"), ("hasW4", "true"), ("w4Version", "From2020"), ("w4Status", "SingleOrSeparate"),
            ("hasStateW4", "true"), ("stateW4Percent", "2.5"));
        var id = saved.Split('/')[3].Split('?')[0];

        var arizona = await browser.GetStringAsync("/payroll/time-off?state=AZ");
        Assert.Contains("One hour for every 30 worked", arizona, StringComparison.Ordinal);
        Assert.Contains("value=\"Arizona sick time\"", arizona, StringComparison.Ordinal);
        Assert.Equal("/payroll/time-off?saved=1#policies", await Post(arizona, "/payroll/time-off/policies",
            ("name", "Arizona sick time"), ("kind", "Sick"), ("earning", "HoursWorked"), ("hoursWorkedFor", "30"), ("yearlyMax", "40"), ("waitingDays", "0"), ("everyone", "true")));
        Assert.Contains("error=", await Post(arizona, "/payroll/time-off/policies", ("name", "Other"), ("kind", "Sick"), ("earning", "HoursWorked")), StringComparison.Ordinal);

        var page = await browser.GetStringAsync("/payroll/time-off");
        Assert.Contains("One hour for every 30 worked, up to 40 a year", page, StringComparison.Ordinal);
        Assert.Contains($"/payroll/employees/{id}/time-off", page, StringComparison.Ordinal);
        var theirs = await browser.GetStringAsync($"/payroll/employees/{id}/time-off");
        Assert.Contains("Starting balance", theirs, StringComparison.Ordinal);
        Assert.Equal($"/payroll/employees/{id}/time-off?saved=1", await Post(theirs, $"/payroll/employees/{id}/time-off/correct",
            ("kind", "Sick"), ("way", "add"), ("hours", "10"), ("date", CompanyTime.Today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)), ("note", "Before OpenBook")));
        Assert.Contains("Before OpenBook", await browser.GetStringAsync($"/payroll/employees/{id}/time-off"), StringComparison.Ordinal);

        var today = CompanyTime.Today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal("/payroll/time-off?saved=1#waiting", await Post(page, "/payroll/time-off", ("employeeId", id), ("kind", "Sick"), ("from", today), ("to", ""), ("hours", "8"), ("note", "Flu")));
        var recorded = await browser.GetStringAsync("/payroll/time-off");
        Assert.Contains("Recorded, not paid yet", recorded, StringComparison.Ordinal);
        Assert.Contains("2 once what", WebUtility.HtmlDecode(recorded), StringComparison.Ordinal);

        // The next paycheck starts with it: 32 regular hours and 8 of sick leave.
        var paycheck = await browser.GetStringAsync($"/payroll/paychecks/new?employee={id}");
        Assert.Matches("name=\"regularHours\"[^>]* value=\"32\"", paycheck);
        Assert.Matches("name=\"sickHours\"[^>]* value=\"8\"", paycheck);
        var drafted = await Post(paycheck, "/payroll/paychecks", ("employeeId", id), ("periodStart", today), ("periodEnd", today), ("payDate", today), ("regularHours", "32"), ("sickHours", "8"));
        var draft = await browser.GetStringAsync(drafted);
        Assert.Contains("Sick pay", draft, StringComparison.Ordinal);
        Assert.Contains("Arizona income tax", draft, StringComparison.Ordinal);
        Assert.Matches("name=\"sickHours\"[^>]* value=\"8\"", draft);
        Assert.Contains("Sick leave and vacation", await browser.GetStringAsync($"/payroll/employees/{id}"), StringComparison.Ordinal);
        Assert.Contains("/payroll/time-off", await browser.GetStringAsync("/payroll"), StringComparison.Ordinal);
    }
}
