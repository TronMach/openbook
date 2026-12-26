using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Banking;
using OpenBook.Application.Forms;
using OpenBook.Application.Ledger;
using OpenBook.Application.Payroll;
using OpenBook.Application.Projects;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Common;
using OpenBook.Domain.Email;
using OpenBook.Domain.Ledger;
using OpenBook.Domain.Payroll;
using OpenBook.Domain.Projects;

namespace OpenBook.Integration.Tests;

/// <summary>
/// Payroll's second step (L10 P3): pay runs from salaries and approved time sheets, overtime by the FLSA workweek, a
/// salary's share for a period someone started or left in, Approve all in one save, the time sheets a run paid locked
/// like billed time, checks and pay stubs with the year to date, and stubs emailed only when asked (to the test mailbox).
/// </summary>
public sealed class PayRunTests : IAsyncLifetime
{
    // 2027: Monday January 4 starts the first full week.
    private static readonly DateOnly Jan4 = new(2027, 1, 4);

    private readonly LedgerDatabase _db = new();
    private Account _checking = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _checking = await _db.CreateAccount("Checking", AccountType.Bank, "1000");
        await _db.InScope(sp => sp.GetRequiredService<PayrollService>().SetOnAsync(true));
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> In<TService, T>(Func<TService, Task<T>> work) where TService : notnull => _db.InScope(sp => work(sp.GetRequiredService<TService>()));

    private Task<PayRun> Start(PayFrequency frequency, DateOnly start, DateOnly end, DateOnly? payDate = null) =>
        In<PayRunService, PayRun>(s => s.StartAsync(new PayRunCommand(frequency, start, end, payDate ?? end)));

    private Task<PayRunView> View(Guid run) => In<PayRunService, PayRunView>(async s => (await s.GetAsync(run))!);

    private Task<PayRun> ApproveAll(Guid run) => In<PayRunService, PayRun>(s => s.ApproveAllAsync(run, _checking.Id));

    private async Task<(Employee Employee, Worker Worker)> HourlyWithTime(string first, PayFrequency frequency = PayFrequency.Weekly, decimal rate = 20m, bool exempt = false)
    {
        var worker = await In<WorkerService, Worker>(s => s.CreateAsync(new WorkerDetails($"{first} Time", CostRate: rate)));
        var employee = await In<PayrollService, Employee>(s => s.CreateEmployeeAsync(
            new EmployeeDetails(first, "Hale", null, new DateOnly(2025, 1, 6), null, PayType.Hourly, rate, frequency, exempt, WorkerId: worker.Id, Email: $"{first.ToLowerInvariant()}@staff.test"),
            null, null, null));
        return (employee, worker);
    }

    private Task<Employee> Salaried(string first, decimal yearly, PayFrequency frequency, DateOnly hired, DateOnly? left = null) =>
        In<PayrollService, Employee>(s => s.CreateEmployeeAsync(
            new EmployeeDetails(first, "Stone", null, hired, left, PayType.Salary, yearly, frequency, OvertimeExempt: true), null, null, null));

    /// <summary>Logs the hours from <paramref name="day"/> on, one entry a day.</summary>
    private async Task Log(Worker worker, DateOnly day, params decimal[] hours)
    {
        for (var i = 0; i < hours.Length; i++)
        {
            if (hours[i] > 0m)
                await In<TimeService, TimeEntry>(s => s.CreateAsync(new TimeEntryDetails(worker.Id, day.AddDays(i), hours[i])));
        }
    }

    private async Task<TimeSheet> Approve(Worker worker, DateOnly day)
    {
        var sheet = await In<TimeService, TimeSheet>(s => s.SubmitWeekAsync(worker.Id, day));
        return await In<TimeService, TimeSheet>(s => s.ApproveSheetAsync(sheet.Id));
    }

    private static (decimal Regular, decimal Overtime) Hours(PaycheckView view) => PayrollService.HoursOn(view.Paycheck);

    [Fact]
    public async Task Overtime_is_over_40_hours_in_each_workweek_not_over_the_pay_period()
    {
        var (dana, time) = await HourlyWithTime("Dana", PayFrequency.Biweekly);
        // 45 hours the first week, 35 the second: 80 in the period, yet 5 of them are overtime.
        await Log(time, Jan4, 9m, 9m, 9m, 9m, 9m);
        await Log(time, Jan4.AddDays(7), 7m, 7m, 7m, 7m, 7m);
        await Approve(time, Jan4);
        await Approve(time, Jan4.AddDays(7));

        var run = await Start(PayFrequency.Biweekly, Jan4, Jan4.AddDays(13), Jan4.AddDays(18));
        var check = Assert.Single((await View(run.Id)).Paychecks);
        Assert.Equal((75m, 5m), Hours(check));
        Assert.Equal(75m * 20m + 5m * 30m, check.Paycheck.Gross);
        Assert.True(check.Paycheck.FromTimeSheets);
        Assert.Equal(2, check.Paycheck.TimeSheets.Count);
        Assert.Equal(run.Id, check.Paycheck.PayRunId);
        Assert.Equal(dana.Id, check.Paycheck.EmployeeId);
    }

    [Fact]
    public async Task A_workweek_that_started_in_the_last_period_counts_its_earlier_days_first()
    {
        // Twice a month: January 16, 2027 is a Saturday, inside the workweek of Monday the 11th.
        var (_, time) = await HourlyWithTime("Rae", PayFrequency.Semimonthly);
        var monday = new DateOnly(2027, 1, 11);
        await Log(time, monday, 8m, 8m, 8m, 8m, 8m, 5m);
        await Log(time, monday.AddDays(7), 8m, 8m, 8m, 8m);
        await Approve(time, monday);
        await Approve(time, monday.AddDays(7));

        var run = await Start(PayFrequency.Semimonthly, new DateOnly(2027, 1, 16), new DateOnly(2027, 1, 31));
        var check = Assert.Single((await View(run.Id)).Paychecks);
        // Saturday's 5 hours come after the 40 worked Monday to Friday (paid on the first half), so they're overtime.
        Assert.Equal((32m, 5m), Hours(check));

        // With the workweek starting on Saturday, Saturday opens a new week of 37 hours: no overtime.
        await In<PayrollService, PayrollSettings>(s => s.SetWorkweekAsync(DayOfWeek.Saturday));
        await In<PayRunService, PayRun>(s => s.RefreshAsync(run.Id));
        Assert.Equal((37m, 0m), Hours(Assert.Single((await View(run.Id)).Paychecks)));
    }

    [Fact]
    public async Task Time_in_a_week_that_isnt_approved_is_left_out_and_named_until_it_is()
    {
        var (_, time) = await HourlyWithTime("Lee");
        await Log(time, Jan4, 8m, 8m, 8m, 8m, 8m);
        await In<TimeService, TimeSheet>(s => s.SubmitWeekAsync(time.Id, Jan4));

        var run = await Start(PayFrequency.Weekly, Jan4, Jan4.AddDays(6));
        var view = await View(run.Id);
        Assert.Empty(view.Paychecks);
        Assert.Contains(view.Notes, n => n.Contains("waiting for approval", StringComparison.Ordinal));
        Assert.Contains(view.Notes, n => n.Contains("no approved hours", StringComparison.Ordinal));

        var sheet = await In<TimeService, TimeSheet>(async s => (await s.SheetAsync(time.Id, Jan4))!);
        await In<TimeService, TimeSheet>(s => s.ApproveSheetAsync(sheet.Id));
        await In<PayRunService, PayRun>(s => s.RefreshAsync(run.Id));
        view = await View(run.Id);
        Assert.Equal((40m, 0m), Hours(Assert.Single(view.Paychecks)));
        Assert.Empty(view.Notes);
    }

    [Fact]
    public async Task A_salary_is_shared_by_weekdays_for_someone_hired_or_leaving_in_the_period()
    {
        // Every two weeks, $52,000 a year: $2,000 a period, 10 weekdays from Monday January 4 to Sunday the 17th.
        var full = await Salaried("Full", 52_000m, PayFrequency.Biweekly, new DateOnly(2025, 1, 1));
        var hired = await Salaried("Hired", 52_000m, PayFrequency.Biweekly, new DateOnly(2027, 1, 6));
        var left = await Salaried("Left", 52_000m, PayFrequency.Biweekly, new DateOnly(2025, 1, 1), new DateOnly(2027, 1, 12));
        var gone = await Salaried("Gone", 52_000m, PayFrequency.Biweekly, new DateOnly(2025, 1, 1), new DateOnly(2026, 12, 31));
        var weekly = await Salaried("Weekly", 52_000m, PayFrequency.Weekly, new DateOnly(2025, 1, 1));

        var run = await Start(PayFrequency.Biweekly, Jan4, Jan4.AddDays(13));
        var checks = (await View(run.Id)).Paychecks.ToDictionary(p => p.Paycheck.EmployeeId, p => p.Paycheck.Amount(PayLineKind.Salary));
        Assert.Equal(2000m, checks[full.Id]);
        // Wednesday the 6th to the 15th: 8 of 10 weekdays.
        Assert.Equal(1600m, checks[hired.Id]);
        // To Tuesday the 12th: 7 of 10.
        Assert.Equal(1400m, checks[left.Id]);
        Assert.False(checks.ContainsKey(gone.Id));
        Assert.False(checks.ContainsKey(weekly.Id));
        Assert.Equal(3, checks.Count);
    }

    [Fact]
    public async Task Approve_all_posts_every_paycheck_in_one_go_and_locks_the_time_sheets_it_paid()
    {
        var (_, time) = await HourlyWithTime("Ana");
        var boss = await Salaried("Boss", 104_000m, PayFrequency.Weekly, new DateOnly(2025, 1, 1));
        await Log(time, Jan4, 10m, 10m, 10m, 10m, 2m);
        var sheet = await Approve(time, Jan4);
        var run = await Start(PayFrequency.Weekly, Jan4, Jan4.AddDays(6), Jan4.AddDays(8));

        // A paycheck on a run is approved with the run, not on its own.
        var one = (await View(run.Id)).Paychecks[0].Paycheck.Id;
        Assert.Equal("paycheck.on_run", (await Assert.ThrowsAsync<DomainException>(() => In<PayrollService, Paycheck>(s => s.ApproveAsync(one, _checking.Id, null)))).Code);

        var approved = await ApproveAll(run.Id);
        Assert.Equal(PayRunStatus.Approved, approved.Status);
        var view = await View(run.Id);
        Assert.All(view.Paychecks, p => Assert.Equal(PaycheckStatus.Approved, p.Paycheck.Status));
        Assert.Equal([1, 2], view.Paychecks.Select(p => p.Paycheck.Number).Order());
        var ana = view.Paychecks.Single(p => p.Paycheck.EmployeeId != boss.Id).Paycheck;
        Assert.Equal((40m, 2m), PayrollService.HoursOn(ana));

        foreach (var check in view.Paychecks.Select(p => p.Paycheck))
        {
            var entry = await _db.InScope(sp => sp.GetRequiredService<PostingEngine>().GetAsync(check.JournalEntryId!.Value));
            Assert.Equal((Paycheck.Source, check.Id, Jan4.AddDays(8)), (entry!.Source, entry.SourceId, entry.Date));
            Assert.Equal(0m, entry.Lines.Sum(l => l.Amount));
            Assert.Equal(-check.Net, entry.Lines.Where(l => l.AccountId == _checking.Id).Sum(l => l.Amount));
        }

        // The week is paid: it can't be returned (so its time can't change) until the paycheck is voided.
        Assert.True((await In<TimeService, TimeSheet>(async s => (await s.GetSheetAsync(sheet.Id))!)).Paid);
        Assert.Equal("timesheet.paid", (await Assert.ThrowsAsync<DomainException>(() => In<TimeService, TimeSheet>(s => s.ReturnSheetAsync(sheet.Id, "Wrong hours")))).Code);
        Assert.Equal("time.submitted", (await Assert.ThrowsAsync<DomainException>(() =>
            In<TimeService, TimeEntry>(s => s.CreateAsync(new TimeEntryDetails(time.Id, Jan4.AddDays(5), 1m))))).Code);
        Assert.Equal("payrun.not_draft", (await Assert.ThrowsAsync<DomainException>(() => ApproveAll(run.Id))).Code);

        await In<PayrollService, Paycheck>(s => s.VoidAsync(ana.Id, "Hours were wrong"));
        Assert.False((await In<TimeService, TimeSheet>(async s => (await s.GetSheetAsync(sheet.Id))!)).Paid);
        var returned = await In<TimeService, TimeSheet>(s => s.ReturnSheetAsync(sheet.Id, "Wrong hours"));
        Assert.Equal(TimeSheetStatus.Returned, returned.Status);
        var books = await _db.InScope(sp => sp.GetRequiredService<BooksCheckService>().RunAsync());
        Assert.Empty(books.Results.Where(r => r.Outcome == CheckOutcome.Problem).Select(r => $"{r.Key}: {r.Summary}"));
    }

    [Fact]
    public async Task Approve_all_is_refused_when_the_time_sheets_changed_since_the_run_was_worked_out()
    {
        var (_, time) = await HourlyWithTime("Kim");
        await Log(time, Jan4, 8m, 8m, 8m, 8m, 8m);
        var sheet = await Approve(time, Jan4);
        var run = await Start(PayFrequency.Weekly, Jan4, Jan4.AddDays(6));
        await In<TimeService, TimeSheet>(s => s.ReturnSheetAsync(sheet.Id, "Friday was 6 hours"));

        var ex = await Assert.ThrowsAsync<DomainException>(() => ApproveAll(run.Id));
        Assert.Equal("payrun.time_changed", ex.Code);
        Assert.All((await View(run.Id)).Paychecks, p => Assert.Null(p.Paycheck.JournalEntryId));
        Assert.Equal(PaycheckStatus.Draft, Assert.Single((await View(run.Id)).Paychecks).Paycheck.Status);
    }

    [Fact]
    public async Task A_paycheck_changed_on_its_page_keeps_the_runs_dates_and_its_typed_hours_lock_no_time_sheets()
    {
        var (dana, time) = await HourlyWithTime("Dana");
        await Log(time, Jan4, 8m, 8m, 8m, 8m, 8m);
        var sheet = await Approve(time, Jan4);
        var run = await Start(PayFrequency.Weekly, Jan4, Jan4.AddDays(6));
        var check = Assert.Single((await View(run.Id)).Paychecks).Paycheck;

        await In<PayrollService, Paycheck>(s => s.UpdateDraftAsync(check.Id,
            new PaycheckDraft(dana.Id, Jan4.AddDays(-30), Jan4.AddDays(-20), Jan4.AddDays(-20), 38m, 0m, Bonus: 100m)));
        check = Assert.Single((await View(run.Id)).Paychecks).Paycheck;
        Assert.Equal((Jan4, Jan4.AddDays(6), Jan4.AddDays(6)), (check.PeriodStart, check.PeriodEnd, check.PayDate));
        Assert.Equal(100m, check.Amount(PayLineKind.Bonus));
        Assert.False(check.FromTimeSheets);

        await ApproveAll(run.Id);
        Assert.False((await In<TimeService, TimeSheet>(async s => (await s.GetSheetAsync(sheet.Id))!)).Paid);
    }

    [Fact]
    public async Task Someone_already_paid_for_the_period_isnt_paid_twice_and_a_second_run_waits_for_the_first()
    {
        var boss = await Salaried("Boss", 104_000m, PayFrequency.Weekly, new DateOnly(2025, 1, 1));
        var run = await Start(PayFrequency.Weekly, Jan4, Jan4.AddDays(6));
        Assert.Equal("payrun.waiting", (await Assert.ThrowsAsync<DomainException>(() => Start(PayFrequency.Weekly, Jan4.AddDays(3), Jan4.AddDays(9)))).Code);
        await ApproveAll(run.Id);

        var again = await Start(PayFrequency.Weekly, Jan4, Jan4.AddDays(6));
        var view = await View(again.Id);
        Assert.Empty(view.Paychecks);
        Assert.Contains(view.Notes, n => n.Contains("already has a paycheck", StringComparison.Ordinal));
        await In<PayRunService, bool>(async s => { await s.DiscardAsync(again.Id); return true; });

        // The next period follows the last run.
        var next = await In<PayRunService, (DateOnly, DateOnly, DateOnly)>(s => s.SuggestAsync(PayFrequency.Weekly));
        Assert.Equal((Jan4.AddDays(7), Jan4.AddDays(13), Jan4.AddDays(13)), next);
        Assert.NotNull(boss);
    }

    [Fact]
    public async Task A_pay_stub_shows_this_check_and_the_year_to_date()
    {
        var boss = await Salaried("Boss", 104_000m, PayFrequency.Weekly, new DateOnly(2025, 1, 1));
        // From before OpenBook, in the year before and this year; and a voided one this year.
        var lastYear = await In<PayrollService, Paycheck>(s => s.CreateDraftAsync(new PaycheckDraft(boss.Id, new DateOnly(2026, 12, 21), new DateOnly(2026, 12, 27),
            new DateOnly(2026, 12, 28), SalaryAmount: 2000m, IsHistory: true, Typed: new Dictionary<PayLineKind, decimal> { [PayLineKind.FederalIncomeTax] = 250m })));
        await In<PayrollService, Paycheck>(s => s.ApproveAsync(lastYear.Id, null, null));

        var first = await Start(PayFrequency.Weekly, Jan4, Jan4.AddDays(6), Jan4.AddDays(7));
        await ApproveAll(first.Id);
        var second = await Start(PayFrequency.Weekly, Jan4.AddDays(7), Jan4.AddDays(13), Jan4.AddDays(14));
        await ApproveAll(second.Id);
        var firstCheck = Assert.Single((await View(first.Id)).Paychecks).Paycheck;
        var secondCheck = Assert.Single((await View(second.Id)).Paychecks).Paycheck;

        var stub = await In<PayStubs, Application.Forms.PayStubForm>(s => s.FormAsync(secondCheck.Id));
        Assert.Equal(2000m, stub.Gross);
        Assert.Equal(4000m, stub.GrossYearToDate);
        Assert.Equal(firstCheck.Net + secondCheck.Net, stub.NetYearToDate);
        var federal = stub.Taxes.Single(t => t.Description == "Federal income tax");
        Assert.Equal(secondCheck.Amount(PayLineKind.FederalIncomeTax), federal.Current);
        Assert.Equal(firstCheck.Amount(PayLineKind.FederalIncomeTax) + secondCheck.Amount(PayLineKind.FederalIncomeTax), federal.YearToDate);
        Assert.Equal(4000m, stub.Earnings.Single(e => e.Description == "Salary").YearToDate);

        // The first stub doesn't see the later paycheck; a voided one leaves the year's totals.
        Assert.Equal(2000m, (await In<PayStubs, Application.Forms.PayStubForm>(s => s.FormAsync(firstCheck.Id))).GrossYearToDate);
        await In<PayrollService, Paycheck>(s => s.VoidAsync(firstCheck.Id, "Duplicate"));
        Assert.Equal(2000m, (await In<PayStubs, Application.Forms.PayStubForm>(s => s.FormAsync(secondCheck.Id))).GrossYearToDate);
        Assert.Equal("paycheck.not_approved", (await Assert.ThrowsAsync<DomainException>(() =>
            In<PayStubs, Application.Forms.PayStubForm>(s => s.FormAsync(firstCheck.Id)))).Code);

        var pdf = await In<PayStubs, RenderedForm>(s => s.RenderRunAsync(second.Id));
        Assert.Equal("%PDF"u8.ToArray(), pdf.Pdf[..4]);
    }

    [Fact]
    public async Task Checks_print_numbered_from_the_first_number_and_the_next_check_follows_them()
    {
        await Salaried("Avery", 104_000m, PayFrequency.Weekly, new DateOnly(2025, 1, 1));
        await Salaried("Blake", 104_000m, PayFrequency.Weekly, new DateOnly(2025, 1, 1));
        var run = await Start(PayFrequency.Weekly, Jan4, Jan4.AddDays(6));
        await ApproveAll(run.Id);
        var ids = (await In<PayStubs, IReadOnlyList<Paycheck>>(s => s.ApprovedOnAsync(run.Id))).Select(p => p.Id).ToList();

        var printed = await In<PayStubs, PrintedPaychecks>(s => s.PrintChecksAsync(ids, "001041"));
        Assert.Equal(2, printed.Count);
        Assert.Equal("%PDF"u8.ToArray(), printed.Pdf[..4]);
        var checks = (await View(run.Id)).Paychecks.Select(p => p.Paycheck).ToList();
        Assert.Equal(["001041", "001042"], checks.Select(c => c.CheckNumber));
        Assert.All(checks, c => Assert.NotNull(c.PrintedAt));
        Assert.Equal("1043", await In<PayStubs, string?>(s => s.SuggestCheckNumberAsync(_checking.Id)));

        // Printed again, they keep their numbers.
        await In<PayStubs, PrintedPaychecks>(s => s.PrintChecksAsync(ids, "5000"));
        Assert.Equal(["001041", "001042"], (await View(run.Id)).Paychecks.Select(p => p.Paycheck.CheckNumber));

        // The positive pay file has them for someone who may see pay; for anyone else its page names the check numbers it leaves out.
        var (from, to) = (Jan4.AddDays(-7), Jan4.AddDays(31));
        Assert.Empty(await In<PositivePayService, IReadOnlyList<PositivePayCheck>>(s => s.ListAsync(_checking.Id, from, to)));
        await In<PayrollService, Paycheck>(s => s.VoidAsync(ids[1], "Not cashed"));
        var leftOut = await In<PositivePayService, IReadOnlyList<PaycheckLeftOut>>(s => s.PaychecksLeftOutAsync(_checking.Id, from, to));
        Assert.Equal([("001041", checks[0].Net, false), ("001042", checks[1].Net, true)], leftOut.Select(c => (c.Number, c.Amount, c.Void)));
        Assert.Empty(await In<PositivePayService, IReadOnlyList<PaycheckLeftOut>>(s => s.PaychecksLeftOutAsync(_checking.Id, to, to)));
        Task<IReadOnlyList<PositivePayCheck>> Unsent() => In<PositivePayService, IReadOnlyList<PositivePayCheck>>(s => s.UnsentAsync(_checking.Id, withPaychecks: true));
        // The one voided before the bank ever heard of it isn't news.
        var unsent = Assert.Single(await Unsent());
        Assert.Equal((CheckKind.Paycheck, "001041", checks[0].Net, false), (unsent.Kind, unsent.Number, unsent.Amount, unsent.Void));
        await In<PositivePayService, PositivePayFile>(s => s.ExportAsync(_checking.Id, null, null, new PositivePayOptions("5550001", OpenBook.Domain.Banking.PositivePayDateFormat.MonthDayYear, true), withPaychecks: true));
        Assert.Empty(await Unsent());
        // Voided after its check was sent, it goes to the bank again as void.
        await In<PayrollService, Paycheck>(s => s.VoidAsync(ids[0], "Lost"));
        unsent = Assert.Single(await Unsent());
        Assert.Equal(("001041", true), (unsent.Number, unsent.Void));
    }

    [Fact]
    public async Task Pay_stubs_are_emailed_only_when_asked_to_those_with_an_address()
    {
        var (_, time) = await HourlyWithTime("Ana");
        await Salaried("Boss", 104_000m, PayFrequency.Weekly, new DateOnly(2025, 1, 1));
        await Log(time, Jan4, 8m, 8m);
        await Approve(time, Jan4);
        var run = await Start(PayFrequency.Weekly, Jan4, Jan4.AddDays(6));

        // A draft's stub can't go.
        var draft = (await View(run.Id)).Paychecks[0].Paycheck.Id;
        var source = new EmailSource(EmailKind.PayStub, draft);
        await _db.InScope(sp => sp.GetRequiredService<EmailService>().SaveSettingsAsync(new EmailSettingsCommand(
            Domain.Companies.EmailDelivery.Smtp, "smtp.test", 587, Domain.Companies.SmtpSecurity.Auto, "books", "s3cret", false, "books@company.test", "Company", null)));
        Assert.Equal("paycheck.not_approved", (await Assert.ThrowsAsync<DomainException>(() =>
            In<EmailService, Domain.Email.SentEmail>(async e => await e.SendAsync(source, await e.DraftAsync(source))))).Code);

        await ApproveAll(run.Id);
        Assert.Empty(_db.Mail.Sent);
        var each = (await In<PayStubs, IReadOnlyList<Paycheck>>(s => s.ApprovedOnAsync(run.Id))).Select(p => new EmailSource(EmailKind.PayStub, p.Id)).ToList();
        var result = await In<EmailService, EmailRun>(e => e.SendEachAsync(each));
        Assert.Equal(["Ana Hale"], result.Sent);
        Assert.Equal(["Boss Stone"], result.NoEmail);
        var sent = Assert.Single(_db.Mail.Sent);
        Assert.Equal("ana@staff.test", sent.Message.To);
        Assert.Equal("application/pdf", Assert.Single(sent.Message.Attachments).ContentType);
        Assert.Contains("Ana", sent.Message.Body, StringComparison.Ordinal);
    }
}
