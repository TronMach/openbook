using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Payroll;
using OpenBook.Domain.Common;
using OpenBook.Domain.Payroll;

namespace OpenBook.Integration.Tests;

/// <summary>
/// Past pay from another service (payroll you can check, 2026-12-26): a pay register shown beside OpenBook's own
/// calculation before anything is saved, brought in all at once without posting, taken back whole, and what was said
/// about its columns and names kept for the next file.
/// </summary>
public sealed class PayRegisterImportTests : IAsyncLifetime
{
    private static readonly W4Details W4 = new(new DateOnly(2025, 6, 2), W4Version.From2020, FederalFilingStatus.SingleOrSeparate, false, 0m, 0m, 0m, 0m, 0, false);
    private static readonly G4Details G4 = new(new DateOnly(2025, 6, 2), GeorgiaFilingStatus.SingleFiler, 0, 0, 0m, false);

    private readonly LedgerDatabase _db = new();
    private Employee _dana = null!;
    private Employee _bo = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _db.Clock.UtcNow = new DateTimeOffset(2026, 12, 26, 15, 0, 0, TimeSpan.Zero);
        await _db.InScope(sp => sp.GetRequiredService<PayrollService>().SetOnAsync(true));
        _dana = await In<PayrollService, Employee>(s => s.CreateEmployeeAsync(new EmployeeDetails("Dana", "Reyes", null, new DateOnly(2025, 6, 2), null, PayType.Hourly, 25m, PayFrequency.Weekly, DefaultHours: 40m), null, W4, G4));
        _bo = await In<PayrollService, Employee>(s => s.CreateEmployeeAsync(new EmployeeDetails("Bo", "Hale", null, new DateOnly(2025, 6, 2), null, PayType.Salary, 104_000m, PayFrequency.Weekly, OvertimeExempt: true), null, W4, G4));
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> In<TService, T>(Func<TService, Task<T>> work) where TService : notnull => _db.InScope(sp => work(sp.GetRequiredService<TService>()));

    private Task<PayRegisterPlan> Plan(PayRegisterRequest request) => In<PayRegisterImportService, PayRegisterPlan>(s => s.PlanAsync(request));

    private Task<PayRegisterImport> Import(PayRegisterRequest request) => In<PayRegisterImportService, PayRegisterImport>(s => s.ImportAsync(request));

    private async Task<List<Paycheck>> Standing() =>
        [.. (await In<PayrollService, IReadOnlyList<PaycheckView>>(s => s.ListPaychecksAsync())).Select(v => v.Paycheck).Where(p => p.Counts).OrderBy(p => p.PayDate).ThenBy(p => p.EmployeeId)];

    private static string N(decimal amount) => amount.ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>A register as another service would write it, its taxes OpenBook's own for the same pay, so all of it should match.</summary>
    private async Task<string> Register(params (string Name, Employee Employee, DateOnly PayDate, decimal Hours, decimal Overtime)[] rows)
    {
        var text = new StringBuilder("Employee,Period Begin,Period End,Pay Date,Regular Hours,Overtime Hours,Regular Pay,Overtime Pay,Gross Pay,Federal Income Tax,Social Security,Medicare,GA Income Tax,Net Pay,Employer Social Security,Employer Medicare\n");
        foreach (var r in rows)
        {
            var start = r.PayDate.AddDays(-10);
            var draft = await In<PayrollService, Paycheck>(s => s.CreateDraftAsync(new PaycheckDraft(r.Employee.Id, start, start.AddDays(6), r.PayDate, r.Hours, r.Overtime)));
            decimal A(PayLineKind kind) => draft.Amount(kind);
            text.AppendLine(string.Join(',', r.Name, start.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture), start.AddDays(6).ToString("MM/dd/yyyy", CultureInfo.InvariantCulture),
                r.PayDate.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture), N(r.Hours), N(r.Overtime), N(A(PayLineKind.Regular) + A(PayLineKind.Salary)), N(A(PayLineKind.Overtime)), N(draft.Gross),
                N(A(PayLineKind.FederalIncomeTax)), N(A(PayLineKind.SocialSecurity)), N(A(PayLineKind.Medicare)), N(A(PayLineKind.GeorgiaIncomeTax)), N(draft.Net),
                N(A(PayLineKind.EmployerSocialSecurity)), N(A(PayLineKind.EmployerMedicare))));
            await In<PayrollService, Paycheck>(s => s.VoidAsync(draft.Id, null));
        }

        return text.ToString();
    }

    private static DateOnly Dec(int day) => new(2026, 12, day);

    [Fact]
    public async Task Past_pay_is_shown_matching_then_brought_in_without_posting_and_taken_back()
    {
        var text = await Register(("\"Reyes, Dana M\"", _dana, Dec(11), 40m, 2m), ("Bo Hale", _bo, Dec(11), 0m, 0m), ("\"Reyes, Dana M\"", _dana, Dec(18), 38m, 0m));
        var request = new PayRegisterRequest("december.csv", text);
        var plan = await Plan(request);
        Assert.Empty(plan.Warnings);
        Assert.Equal((3, 0, 3, 3), (plan.Coming, plan.Problems, plan.Compared, plan.Matching));
        Assert.Equal([_bo.Id, _dana.Id], plan.Names.Select(n => n.EmployeeId!.Value));
        // Looking saves nothing.
        Assert.Empty(await Standing());

        var entries = await _db.InDb(db => db.JournalEntries.CountAsync());
        var import = await Import(request);
        Assert.Equal((3, Dec(11), Dec(18)), (import.Paychecks, import.FirstPayDate, import.LastPayDate));
        var standing = await Standing();
        Assert.Equal(3, standing.Count);
        Assert.All(standing, p => Assert.Equal((true, import.Id), (p.IsHistory, p.PayRegisterImportId)));
        Assert.Equal(entries, await _db.InDb(db => db.JournalEntries.CountAsync()));
        // They count toward the year.
        var years = await In<PayrollService, IReadOnlyList<EmployeeYear>>(s => s.YearAsync(2026));
        Assert.Equal(1075m + 950m, years.Single(y => y.Employee.Id == _dana.Id).Gross);

        // The same file again brings nothing in twice.
        plan = await Plan(request);
        Assert.Equal((0, 0), (plan.Coming, plan.Problems));
        Assert.All(plan.Lines, l => Assert.NotNull(l.AlreadyHere));
        Assert.Equal("payregister.nothing", (await Assert.ThrowsAsync<DomainException>(() => Import(request))).Code);

        Assert.Equal(3, await In<PayRegisterImportService, int>(s => s.UndoAsync(import.Id)));
        Assert.Empty(await Standing());
        Assert.Equal("payregister.undone", (await Assert.ThrowsAsync<DomainException>(() => In<PayRegisterImportService, int>(s => s.UndoAsync(import.Id)))).Code);
        // Taken back, the file can come in again.
        Assert.Equal(3, (await Plan(request)).Coming);
    }

    [Fact]
    public async Task What_is_said_about_columns_and_names_is_kept_for_the_next_file()
    {
        const string heading = "Employee,Period Begin,Period End,Pay Date,Shift Pay,Gross Pay,Federal Income Tax,Social Security,Medicare,GA Income Tax,Net Pay\n";
        var request = new PayRegisterRequest("one.csv", heading + "D. Reyes,12/01/2026,12/07/2026,12/11/2026,1000.00,1000.00,60.00,62.00,14.50,40.00,823.50\nPat Gone,12/01/2026,12/07/2026,12/11/2026,500.00,500.00,0.00,31.00,7.25,10.00,451.75");
        var plan = await Plan(request);
        // "D. Reyes" could be anyone, so nobody is guessed.
        Assert.Equal((0, 2), (plan.Coming, plan.Problems));
        Assert.Equal("payregister.has_problems", (await Assert.ThrowsAsync<DomainException>(() => Import(request))).Code);
        request = request with
        {
            Columns = new Dictionary<string, PayRegisterField> { ["Shift Pay"] = PayRegisterField.RegularPay },
            Names = new Dictionary<string, Guid> { ["D. Reyes"] = _dana.Id, ["Pat Gone"] = Guid.Empty },
        };
        plan = await Plan(request);
        Assert.Equal((1, 0), (plan.Coming, plan.Problems));
        await Import(request);

        plan = await Plan(new PayRegisterRequest("two.csv", heading + "D. Reyes,12/08/2026,12/14/2026,12/18/2026,1000.00,1000.00,60.00,62.00,14.50,40.00,823.50\nPat Gone,12/08/2026,12/14/2026,12/18/2026,500.00,500.00,0.00,31.00,7.25,10.00,451.75"));
        Assert.Equal((1, 0), (plan.Coming, plan.Problems));
        Assert.True(plan.Columns.Single(c => c.Heading == "Shift Pay") is { Field: PayRegisterField.RegularPay, Remembered: true });
        Assert.True(plan.Names.Single(n => n.Name == "Pat Gone").LeftOut);
    }

    [Fact]
    public async Task A_deduction_in_a_column_nobody_named_is_caught_by_the_files_net_pay()
    {
        var text = "Employee,Period Begin,Period End,Pay Date,Regular Pay,Code 7,Federal Income Tax,Social Security,Medicare,GA Income Tax,Net Pay\n"
            + "Dana Reyes,12/01/2026,12/07/2026,12/11/2026,1000.00,50.00,60.00,62.00,14.50,40.00,773.50";
        var line = Assert.Single((await Plan(new PayRegisterRequest("a.csv", text))).Lines);
        Assert.Contains("50.00", line.Problem, StringComparison.Ordinal);
        Assert.Contains("isn't used", line.Problem, StringComparison.Ordinal);

        var named = new PayRegisterRequest("a.csv", text, new Dictionary<string, PayRegisterField> { ["Code 7"] = PayRegisterField.AfterTaxDeduction });
        Assert.Null(Assert.Single((await Plan(named)).Lines).Problem);
        // Or taken as it is.
        Assert.Null(Assert.Single((await Plan(new PayRegisterRequest("a.csv", text, AcceptDifferences: true))).Lines).Problem);
    }

    [Fact]
    public async Task A_tax_that_differs_is_named_with_a_reason_and_accepting_it_ends_the_preview()
    {
        var text = "Employee,Period Begin,Period End,Pay Date,Regular Pay,Federal Income Tax,Social Security,Medicare,GA Income Tax\n"
            + "Dana Reyes,12/01/2026,12/07/2026,12/11/2026,1000.00,200.00,55.80,14.50,40.00";
        var request = new PayRegisterRequest("a.csv", text);
        var comparison = Assert.Single((await Plan(request)).Lines).Comparison!;
        Assert.False(comparison.Matches);
        var federal = comparison.Differences.Single(d => d.Kind == PayLineKind.FederalIncomeTax);
        Assert.Equal(200m, federal.OldService);
        Assert.Contains("W-4", federal.Why, StringComparison.Ordinal);
        // 55.80 is 6.2% of 900: 100 of the pay wasn't taxed there.
        Assert.Contains("900", comparison.Differences.Single(d => d.Kind == PayLineKind.SocialSecurity).Why, StringComparison.Ordinal);
        // Employer taxes the file doesn't have aren't compared.
        Assert.DoesNotContain(comparison.Lines, l => l.Kind == PayLineKind.EmployerSocialSecurity);

        await Import(request);
        Assert.Equal([2026], await In<PayCompare, IReadOnlyList<int>>(s => s.YearsAsync()));
        var compared = Assert.Single(await In<PayCompare, IReadOnlyList<ComparedPaycheck>>(s => s.YearAsync(2026)));
        Assert.Equal(comparison.Differences.Select(d => (d.Kind, d.OldService, d.OpenBook)), compared.Comparison.Differences.Select(d => (d.Kind, d.OldService, d.OpenBook)));

        Assert.Null((await In<PayrollService, PayrollSettings>(s => s.GetSettingsAsync())).ComparedOn);
        Assert.Equal(Dec(26), (await In<PayCompare, PayrollSettings>(s => s.SetComparedAsync(true))).ComparedOn);
        Assert.Null((await In<PayCompare, PayrollSettings>(s => s.SetComparedAsync(false))).ComparedOn);
    }

    [Fact]
    public async Task Rows_without_dates_take_the_ones_typed_and_a_quarters_total_is_brought_in_but_not_compared()
    {
        var text = "Employee,Gross Pay,Federal Income Tax,Social Security,Medicare\nDana Reyes,13000.00,800.00,806.00,188.50";
        var line = Assert.Single((await Plan(new PayRegisterRequest("q3.csv", text))).Lines);
        Assert.Contains("pay date", line.Problem, StringComparison.Ordinal);

        var request = new PayRegisterRequest("q3.csv", text, PeriodStart: new DateOnly(2026, 7, 1), PeriodEnd: new DateOnly(2026, 9, 30), PayDate: new DateOnly(2026, 9, 30));
        line = Assert.Single((await Plan(request)).Lines);
        Assert.Null(line.Problem);
        Assert.NotNull(line.Comparison!.CantCompare);
        await Import(request);
        Assert.Equal(13_000m, Assert.Single(await Standing()).Gross);
        // The FUTA limit was used up in that quarter.
        var next = await In<PayrollService, Paycheck>(s => s.CreateDraftAsync(new PaycheckDraft(_dana.Id, Dec(1), Dec(7), Dec(11), 40m)));
        Assert.Equal(0m, next.FutaWages);
    }

    [Fact]
    public async Task A_correction_or_a_period_paid_here_already_isnt_brought_in()
    {
        var bank = await _db.CreateAccount("Checking", Domain.Accounts.AccountType.Bank, "1000");
        var paid = await In<PayrollService, Paycheck>(s => s.CreateDraftAsync(new PaycheckDraft(_dana.Id, Dec(1), Dec(7), Dec(11), 40m)));
        await In<PayrollService, Paycheck>(s => s.ApproveAsync(paid.Id, bank.Id, null));
        var plan = await Plan(new PayRegisterRequest("a.csv", "Employee,Period Begin,Period End,Pay Date,Regular Pay,Federal Income Tax\nDana Reyes,12/01/2026,12/07/2026,12/11/2026,900.00,50.00\nBo Hale,12/01/2026,12/07/2026,12/11/2026,-100.00,0.00"));
        Assert.Contains("already made in OpenBook", plan.Lines.Single(l => l.Name == "Dana Reyes").Problem, StringComparison.Ordinal);
        Assert.Contains("negative", plan.Lines.Single(l => l.Name == "Bo Hale").Problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_first_run_follows_the_last_payday_brought_in()
    {
        await Import(new PayRegisterRequest("a.csv", await Register(("Dana Reyes", _dana, Dec(18), 40m, 0m))));
        // The period was December 8 to 14, paid four days after it.
        Assert.Equal((Dec(15), Dec(21), Dec(25)), await In<PayRunService, (DateOnly, DateOnly, DateOnly)>(s => s.SuggestAsync(PayFrequency.Weekly)));
    }
}
