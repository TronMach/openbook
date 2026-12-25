using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Accounts;
using OpenBook.Application.Ledger;
using OpenBook.Application.Payroll;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Common;
using OpenBook.Domain.Ledger;
using OpenBook.Domain.Payroll;

namespace OpenBook.Integration.Tests;

/// <summary>
/// Payroll's first step (L10 P1 + P2): the switch, employees and their protected Social Security numbers, draft paychecks
/// worked out from the W-4, G-4 and the year so far, amounts typed over the calculation, approving (one balanced entry,
/// the accounts made, the next number), paychecks from before OpenBook, voiding, and the books check.
/// </summary>
public sealed class PayrollTests : IAsyncLifetime
{
    private static readonly DateOnly PayDay = new(2027, 1, 15);

    private readonly LedgerDatabase _db = new();
    private Account _checking = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _checking = await _db.CreateAccount("Checking", AccountType.Bank, "1000");
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> In<T>(Func<PayrollService, Task<T>> work) => _db.InScope(sp => work(sp.GetRequiredService<PayrollService>()));

    private Task On() => _db.InScope(sp => sp.GetRequiredService<PayrollService>().SetOnAsync(true));

    private static EmployeeDetails Hourly(decimal rate = 25m, PayFrequency frequency = PayFrequency.Weekly) =>
        new("Dana", "Reyes", "12 Peach St, Macon GA", new DateOnly(2025, 6, 2), null, PayType.Hourly, rate, frequency, DefaultHours: 40m);

    private static readonly W4Details SingleW4 = new(new DateOnly(2025, 6, 2), W4Version.From2020, FederalFilingStatus.SingleOrSeparate, false, 0m, 0m, 0m, 0m, 0, false);
    private static readonly G4Details SingleG4 = new(new DateOnly(2025, 6, 2), GeorgiaFilingStatus.SingleFiler, 0, 0, 0m, false);

    private Task<Employee> NewEmployee(EmployeeDetails? details = null, string? ssn = "123-45-6789") =>
        In(s => s.CreateEmployeeAsync(details ?? Hourly(), ssn, SingleW4, SingleG4));

    private static PaycheckDraft Week(Guid employeeId, decimal hours = 40m, decimal overtime = 0m, DateOnly? payDate = null, IReadOnlyDictionary<PayLineKind, decimal>? typed = null)
    {
        var date = payDate ?? PayDay;
        return new PaycheckDraft(employeeId, date.AddDays(-6), date, date, hours, overtime, Typed: typed);
    }

    [Fact]
    public async Task Nothing_can_be_made_until_payroll_is_turned_on()
    {
        var ex = await Assert.ThrowsAsync<DomainException>(() => NewEmployee());
        Assert.Equal("payroll.off", ex.Code);
        Assert.False(await In(s => s.IsOnAsync()));
        await On();
        Assert.True(await In(s => s.IsOnAsync()));
        Assert.NotNull(await NewEmployee());
    }

    [Fact]
    public async Task The_Social_Security_number_is_kept_protected_and_out_of_the_audit_log()
    {
        await On();
        var employee = await NewEmployee();
        Assert.Equal("6789", employee.SsnLast4);
        Assert.NotNull(employee.ProtectedSsn);
        Assert.Equal("protected:123456789", employee.ProtectedSsn);
        Assert.Equal("123456789", await _db.InScope(sp => Task.FromResult(sp.GetRequiredService<PayrollService>().RevealSsn(employee))));

        // Saving again with the box blank keeps it.
        var updated = await In(s => s.UpdateEmployeeAsync(employee.Id, Hourly(26m), null, SingleW4, SingleG4));
        Assert.Equal("6789", updated.SsnLast4);
        Assert.Equal(26m, updated.Rate);

        var audit = await _db.InDb(db => db.AuditRecords.Where(a => a.EntityType == PayrollService.EmployeeEntity).ToListAsync());
        Assert.Equal(2, audit.Count);
        Assert.All(audit, a => Assert.DoesNotContain("6789", (a.Before ?? "") + a.After, StringComparison.Ordinal));
        Assert.Contains("\"SsnOnFile\":true", audit.Single(a => a.Before == null).After!, StringComparison.Ordinal);

        await Assert.ThrowsAsync<DomainException>(() => In(s => s.UpdateEmployeeAsync(employee.Id, Hourly(), "000-12-3456", SingleW4, SingleG4)));
    }

    /// <summary>Whichever field of the employee's page changed, the change is kept, and the audit log says so.</summary>
    [Fact]
    public async Task Each_change_to_an_employee_is_kept_and_recorded()
    {
        await On();
        var employee = await NewEmployee(Hourly() with { BirthDate = new DateOnly(1990, 3, 4), Memo = "Mornings only" });
        var (d, w, g) = (Hourly() with { BirthDate = new DateOnly(1990, 3, 4), Memo = "Mornings only" }, SingleW4, SingleG4);
        var state = new StateW4Details(null, StateFilingStatus.SingleFiler, 0, 0m, false);
        var changes = new (string Field, EmployeeDetails D, string? Ssn, W4Details W, G4Details G, StateW4Details? S, Func<Employee, bool> Kept)[]
        {
            ("address", d with { Address = "99 New St, Macon GA" }, null, w, g, null, e => e.Address == "99 New St, Macon GA"),
            ("birth date", d with { BirthDate = new DateOnly(1991, 2, 2) }, null, w, g, null, e => e.BirthDate == new DateOnly(1991, 2, 2)),
            ("usual hours", d with { DefaultHours = 32m }, null, w, g, null, e => e.DefaultHours == 32m),
            ("note", d with { Memo = "Evenings only" }, null, w, g, null, e => e.Memo == "Evenings only"),
            ("Social Security number", d, "123-45-6780", w, g, null, e => e.ProtectedSsn == "protected:123456780"),
            ("Social Security number with the same last four", d, "124-45-6780", w, g, null, e => e.ProtectedSsn == "protected:124456780"),
            ("W-4 received", d, null, w with { ReceivedOn = new DateOnly(2026, 1, 5) }, g, null, e => e.W4ReceivedOn == new DateOnly(2026, 1, 5)),
            ("W-4 step 3", d, null, w with { Step3Credits = 2_000m }, g, null, e => e.W4Step3Credits == 2_000m),
            ("W-4 step 4(a)", d, null, w with { Step4aOtherIncome = 500m }, g, null, e => e.W4Step4aOtherIncome == 500m),
            ("W-4 step 4(b)", d, null, w with { Step4bDeductions = 700m }, g, null, e => e.W4Step4bDeductions == 700m),
            ("W-4 extra", d, null, w with { ExtraPerPeriod = 25m }, g, null, e => e.W4ExtraPerPeriod == 25m),
            ("W-4 allowances", d, null, w with { Allowances = 2 }, g, null, e => e.W4Allowances == 2),
            ("G-4 received", d, null, w, g with { ReceivedOn = new DateOnly(2026, 1, 5) }, null, e => e.G4ReceivedOn == new DateOnly(2026, 1, 5)),
            ("G-4 extra", d, null, w, g with { ExtraPerPeriod = 10m }, null, e => e.GeorgiaExtraPerPeriod == 10m),
            ("state certificate", d, null, w, g, state, e => e.HasStateW4),
            ("state certificate received", d, null, w, g, state with { ReceivedOn = new DateOnly(2026, 1, 5) }, e => e.StateW4ReceivedOn == new DateOnly(2026, 1, 5)),
            ("state certificate extra", d, null, w, g, state with { ExtraPerPeriod = 5m }, e => e.StateW4ExtraPerPeriod == 5m),
        };
        var lost = new List<string>();
        foreach (var c in changes)
        {
            var records = await EmployeeAudit();
            await In(s => s.UpdateEmployeeAsync(employee.Id, c.D, c.Ssn, c.W, c.G, c.S));
            if (!c.Kept(await _db.InDb(db => db.Employees.AsNoTracking().SingleAsync(e => e.Id == employee.Id))))
                lost.Add(c.Field);
            var after = await EmployeeAudit();
            if (after.Count == records.Count || after[^1].Before == after[^1].After)
                lost.Add($"audit record of {c.Field}");
        }

        Assert.True(lost.Count == 0, "Lost: " + string.Join(", ", lost));

        // Private details are named in the audit log, never written there.
        var log = string.Join('\n', (await EmployeeAudit()).Select(a => a.Before + a.After));
        Assert.Contains("\"PrivateDetailsChanged\":[\"Address\"]", log, StringComparison.Ordinal);
        Assert.Contains("Social Security number", log, StringComparison.Ordinal);
        Assert.All(["Peach St", "New St", "1990", "1991", "Mornings", "Evenings", "6789", "6780"], secret => Assert.DoesNotContain(secret, log, StringComparison.Ordinal));

        // Saving the page without a change records nothing, and typing the number on file again isn't a change.
        var last = changes[^1];
        var before = (await EmployeeAudit()).Count;
        await In(s => s.UpdateEmployeeAsync(employee.Id, last.D, "124-45-6780", last.W, last.G, last.S));
        Assert.Equal(before, (await EmployeeAudit()).Count);
    }

    private Task<List<OpenBook.Domain.Auditing.AuditRecord>> EmployeeAudit() =>
        _db.InDb(db => db.AuditRecords.AsNoTracking().Where(a => a.EntityType == PayrollService.EmployeeEntity).OrderBy(a => a.Id).ToListAsync());

    [Fact]
    public async Task A_draft_is_worked_out_from_the_W4_G4_and_hours()
    {
        await On();
        var employee = await NewEmployee();
        var draft = await In(s => s.CreateDraftAsync(Week(employee.Id, 40m, 2m)));

        // $25 × 40 = $1,000 regular, 2 × $37.50 = $75 overtime: $1,075 gross.
        Assert.Equal(PaycheckStatus.Draft, draft.Status);
        Assert.Equal(0, draft.Number);
        Assert.Equal(1000m, draft.Amount(PayLineKind.Regular));
        Assert.Equal(75m, draft.Amount(PayLineKind.Overtime));
        Assert.Equal(1075m, draft.Gross);
        var expected = PayCalculator.Calculate(new PayInput(PayFrequency.Weekly, PayDay, [(PayLineKind.Regular, 1000m), (PayLineKind.Overtime, 75m)],
            employee.Federal, employee.Georgia, YearToDate.Zero, 2.7m));
        Assert.Equal(expected.Amount(PayLineKind.FederalIncomeTax), draft.Amount(PayLineKind.FederalIncomeTax));
        Assert.Equal(66.65m, draft.Amount(PayLineKind.SocialSecurity));
        Assert.Equal(15.59m, draft.Amount(PayLineKind.Medicare));
        Assert.Equal(expected.Amount(PayLineKind.GeorgiaIncomeTax), draft.Amount(PayLineKind.GeorgiaIncomeTax));
        Assert.Equal(6.45m, draft.Amount(PayLineKind.Futa));
        // Paid in 2027: the new employer rate is 2.7%, with no assessment.
        Assert.Equal(29.03m, draft.Amount(PayLineKind.GeorgiaSuta));
        Assert.Equal(0m, draft.Amount(PayLineKind.GeorgiaSutaAssessment));
        Assert.Equal(expected.Net, draft.Net);
        Assert.Equal(1075m, draft.SocialSecurityWages);
        Assert.Contains("Georgia 2026", draft.TablesUsed, StringComparison.Ordinal);
        Assert.Contains("2026 rate", draft.Warnings, StringComparison.Ordinal);
        Assert.Contains(PayrollService.StepsOf(draft), s => s.Line == "4b");
    }

    [Fact]
    public async Task A_typed_tax_stays_typed_with_the_calculated_amount_beside_it()
    {
        await On();
        var employee = await NewEmployee();
        var draft = await In(s => s.CreateDraftAsync(Week(employee.Id)));
        var calculated = draft.Amount(PayLineKind.FederalIncomeTax);

        var typed = await In(s => s.UpdateDraftAsync(draft.Id, Week(employee.Id, typed: new Dictionary<PayLineKind, decimal> { [PayLineKind.FederalIncomeTax] = 100m })));
        var line = typed.Lines.Single(l => l.Kind == PayLineKind.FederalIncomeTax);
        Assert.Equal(100m, line.Amount);
        Assert.Equal(calculated, line.Calculated);
        Assert.True(line.Overridden);
        Assert.True(typed.AnyOverridden);

        // Earnings can't be typed over.
        var ex = await Assert.ThrowsAsync<DomainException>(() => In(s => s.UpdateDraftAsync(draft.Id,
            Week(employee.Id, typed: new Dictionary<PayLineKind, decimal> { [PayLineKind.Regular] = 1m }))));
        Assert.Equal("paycheck.typed_earning", ex.Code);
    }

    [Fact]
    public async Task Approving_posts_one_balanced_entry_and_makes_the_accounts()
    {
        await On();
        var employee = await NewEmployee();
        var draft = await In(s => s.CreateDraftAsync(Week(employee.Id)));

        var missing = await Assert.ThrowsAsync<DomainException>(() => In(s => s.ApproveAsync(draft.Id, null, null)));
        Assert.Equal("paycheck.bank_required", missing.Code);

        var approved = await In(s => s.ApproveAsync(draft.Id, _checking.Id, "1042"));
        Assert.Equal(PaycheckStatus.Approved, approved.Status);
        Assert.Equal(1, approved.Number);
        Assert.Equal("1042", approved.CheckNumber);

        var entry = await _db.InScope(sp => sp.GetRequiredService<PostingEngine>().GetAsync(approved.JournalEntryId!.Value));
        Assert.NotNull(entry);
        Assert.Equal(Paycheck.Source, entry!.Source);
        Assert.Equal(approved.Id, entry.SourceId);
        Assert.Equal(PayDay, entry.Date);
        Assert.Equal(0m, entry.Lines.Sum(l => l.Amount));
        var chart = await _db.InScope(sp => sp.GetRequiredService<AccountService>().GetChartAsync());
        decimal Posted(string name) => entry.Lines.Where(l => chart.Find(l.AccountId)!.Name == name).Sum(l => l.Amount);
        Assert.Equal(approved.Gross, Posted("Salaries and Wages"));
        Assert.Equal(approved.EmployerTaxes, Posted("Payroll Taxes"));
        Assert.Equal(-approved.Net, Posted("Checking"));
        Assert.Equal(-approved.Amount(PayLineKind.FederalIncomeTax), Posted("Federal Withholding Payable"));
        Assert.Equal(-2m * (approved.Amount(PayLineKind.SocialSecurity) + approved.Amount(PayLineKind.Medicare)), Posted("FICA Payable"));
        Assert.Equal(-approved.Amount(PayLineKind.Futa), Posted("Federal Unemployment Payable"));
        Assert.Equal(-approved.Amount(PayLineKind.GeorgiaIncomeTax), Posted("Georgia Withholding Payable"));
        Assert.Equal(-(approved.Amount(PayLineKind.GeorgiaSuta) + approved.Amount(PayLineKind.GeorgiaSutaAssessment)), Posted("Georgia Unemployment Payable"));
        Assert.Equal(AccountType.OtherCurrentLiability, chart.Ordered().Select(x => x.Account).Single(a => a.Name == "FICA Payable").Type);

        // A second paycheck reuses the accounts and takes the next number.
        var second = await In(s => s.CreateDraftAsync(Week(employee.Id, payDate: PayDay.AddDays(7))));
        Assert.Equal(2, (await In(s => s.ApproveAsync(second.Id, _checking.Id, null))).Number);
        var after = await _db.InScope(sp => sp.GetRequiredService<AccountService>().GetChartAsync());
        Assert.Single(after.Ordered().Select(x => x.Account), a => a.Name == "Salaries and Wages");

        // An approved paycheck can't be changed.
        var ex = await Assert.ThrowsAsync<DomainException>(() => In(s => s.UpdateDraftAsync(approved.Id, Week(employee.Id))));
        Assert.Equal("paycheck.not_draft", ex.Code);

        await AssertBooksAgree();
    }

    [Fact]
    public async Task Existing_accounts_with_the_usual_names_are_used()
    {
        await On();
        var wages = await _db.CreateAccount("Wages", AccountType.Expense, "6020");
        var employee = await NewEmployee();
        var draft = await In(s => s.CreateDraftAsync(Week(employee.Id)));
        var approved = await In(s => s.ApproveAsync(draft.Id, _checking.Id, null));
        var entry = await _db.InScope(sp => sp.GetRequiredService<PostingEngine>().GetAsync(approved.JournalEntryId!.Value));
        Assert.Equal(approved.Gross, entry!.Lines.Where(l => l.AccountId == wages.Id).Sum(l => l.Amount));
        var chart = await _db.InScope(sp => sp.GetRequiredService<AccountService>().GetChartAsync());
        Assert.DoesNotContain(chart.Ordered().Select(x => x.Account), a => a.Name == "Salaries and Wages");
    }

    [Fact]
    public async Task Putting_one_payroll_account_away_moves_no_other_and_unused_ones_can_be_put_away()
    {
        await On();
        var dana = await NewEmployee(Hourly() with { WorkState = "NC" });
        await In(async s => await s.ApproveAsync((await s.CreateDraftAsync(Week(dana.Id))).Id, _checking.Id, null));
        var before = await In(s => s.GetSettingsAsync());
        Task Accounts(Func<AccountService, Task> work) => _db.InScope(sp => work(sp.GetRequiredService<AccountService>()));

        // Renamed, as the guide allows; the business uses its own wages account; and it has nobody in Georgia.
        await Accounts(a => a.UpdateAsync(new UpdateAccountCommand(before.FicaAccountId!.Value, "941 Social Security and Medicare", AccountType.OtherCurrentLiability, null, null, null)));
        await Accounts(a => a.DeactivateAsync(before.WagesAccountId!.Value));
        var wages = await _db.CreateAccount("Wages", AccountType.Expense, "6000");
        await Accounts(a => a.DeactivateAsync(before.GeorgiaWithholdingAccountId!.Value));
        await Accounts(a => a.DeactivateAsync(before.GeorgiaSutaAccountId!.Value));

        await In(async s => await s.ApproveAsync((await s.CreateDraftAsync(Week(dana.Id, payDate: PayDay.AddDays(7)))).Id, _checking.Id, null));
        var after = await In(s => s.GetSettingsAsync());
        Assert.Equal((wages.Id, before.FicaAccountId, before.EmployerTaxesAccountId, before.GeorgiaSutaAccountId),
            (after.WagesAccountId, after.FicaAccountId, after.EmployerTaxesAccountId, after.GeorgiaSutaAccountId));

        // Someone working in Georgia needs them: said by name, nothing posted.
        var lee = await NewEmployee(Hourly() with { FirstName = "Lee" });
        var draft = await In(s => s.CreateDraftAsync(Week(lee.Id)));
        var ex = await Assert.ThrowsAsync<DomainException>(() => In(s => s.ApproveAsync(draft.Id, _checking.Id, null)));
        Assert.Contains("Georgia Withholding Payable", ex.Message, StringComparison.Ordinal);
        await Accounts(a => a.ReactivateAsync(before.GeorgiaWithholdingAccountId!.Value));
        await Accounts(a => a.ReactivateAsync(before.GeorgiaSutaAccountId!.Value));
        Assert.NotNull((await In(s => s.ApproveAsync(draft.Id, _checking.Id, null))).JournalEntryId);
    }

    [Fact]
    public async Task Paychecks_from_before_OpenBook_count_toward_the_wage_bases_and_post_nothing()
    {
        await On();
        var employee = await NewEmployee(new EmployeeDetails("Sam", "Lee", null, new DateOnly(2020, 1, 6), null, PayType.Salary, 400_000m, PayFrequency.Monthly));

        // Paid before OpenBook: $190,000 so far in 2027, with what the old service withheld typed in (Additional Medicare left blank: none).
        var history = await In(s => s.CreateDraftAsync(new PaycheckDraft(employee.Id, new DateOnly(2027, 1, 1), new DateOnly(2027, 5, 31), new DateOnly(2027, 5, 31),
            SalaryAmount: 190_000m, IsHistory: true, Typed: new Dictionary<PayLineKind, decimal>
            {
                [PayLineKind.FederalIncomeTax] = 40_000m, [PayLineKind.SocialSecurity] = 11_780m, [PayLineKind.Medicare] = 2_755m, [PayLineKind.GeorgiaIncomeTax] = 8_700m,
            })));
        Assert.True(history.IsHistory);
        Assert.Equal(0m, history.Amount(PayLineKind.AdditionalMedicare));
        Assert.Equal(11_780m, history.Amount(PayLineKind.SocialSecurity));
        Assert.Equal(7000m, history.FutaWages);
        Assert.Equal(9500m, history.GeorgiaSutaWages);
        var kept = await In(s => s.ApproveAsync(history.Id, null, null));
        Assert.Equal(PaycheckStatus.Approved, kept.Status);
        Assert.Null(kept.JournalEntryId);
        Assert.Equal(1, kept.Number);

        // June's $33,333.33: only $2,300 left under the $192,300 base; no FUTA or SUTA left; $23,333.33 over $200,000.
        var june = await In(s => s.CreateDraftAsync(new PaycheckDraft(employee.Id, new DateOnly(2027, 6, 1), new DateOnly(2027, 6, 30), new DateOnly(2027, 6, 30))));
        Assert.Equal(33_333.33m, june.Gross);
        Assert.Equal(2300m, june.SocialSecurityWages);
        Assert.Equal(142.60m, june.Amount(PayLineKind.SocialSecurity));
        Assert.Equal(0m, june.Amount(PayLineKind.Futa));
        Assert.Equal(0m, june.Amount(PayLineKind.GeorgiaSuta));
        Assert.Equal(210m, june.Amount(PayLineKind.AdditionalMedicare));
        // Income tax was withheld this year, so nothing about the supplemental rule changes; the year's totals add both.
        var year = Assert.Single(await In(s => s.YearAsync(2027)));
        Assert.Equal(190_000m, year.Gross);
        await AssertBooksAgree();
    }

    [Fact]
    public async Task An_hourly_quarter_from_before_OpenBook_is_entered_in_one_paycheck()
    {
        await On();
        var hourly = await NewEmployee();
        // 13 weeks of 40 hours. A paycheck OpenBook pays covers a month at most, so it stops at 400.
        PaycheckDraft Hours(bool history) => new(hourly.Id, new DateOnly(2027, history ? 1 : 3, 1), new DateOnly(2027, 3, 31), new DateOnly(2027, 3, 31), 520m, IsHistory: history);
        Assert.Equal(13_000m, (await In(s => s.CreateDraftAsync(Hours(true)))).Gross);
        Assert.Equal("paycheck.hours", (await Assert.ThrowsAsync<DomainException>(() => In(s => s.CreateDraftAsync(Hours(false))))).Code);
    }

    [Fact]
    public async Task Voiding_reverses_the_entry_and_a_discarded_draft_posts_nothing()
    {
        await On();
        var employee = await NewEmployee();
        var draft = await In(s => s.CreateDraftAsync(Week(employee.Id)));
        var approved = await In(s => s.ApproveAsync(draft.Id, _checking.Id, null));
        var voided = await In(s => s.VoidAsync(approved.Id, "Wrong hours"));
        Assert.Equal(PaycheckStatus.Voided, voided.Status);
        Assert.Equal("Wrong hours", voided.VoidReason);
        var entry = await _db.InScope(sp => sp.GetRequiredService<PostingEngine>().GetAsync(approved.JournalEntryId!.Value));
        Assert.Equal(JournalEntryStatus.Voided, entry!.Status);
        await Assert.ThrowsAsync<DomainException>(() => In(s => s.VoidAsync(approved.Id, "again")));

        // A voided paycheck no longer counts toward the year.
        Assert.Equal(0m, Assert.Single(await In(s => s.YearAsync(2027))).Gross);

        var other = await In(s => s.CreateDraftAsync(Week(employee.Id, payDate: PayDay.AddDays(7))));
        var discarded = await In(s => s.VoidAsync(other.Id, null));
        Assert.Equal(PaycheckStatus.Voided, discarded.Status);
        Assert.Null(discarded.JournalEntryId);
        Assert.Equal("Discarded", discarded.VoidReason);
        await AssertBooksAgree();
    }

    [Fact]
    public async Task Overtime_needs_a_nonexempt_employee_and_a_bonus_raises_a_weeks_overtime_rate()
    {
        await On();
        var exempt = await NewEmployee(Hourly() with { OvertimeExempt = true, FirstName = "Ana" });
        var ex = await Assert.ThrowsAsync<DomainException>(() => In(s => s.CreateDraftAsync(Week(exempt.Id, 40m, 5m))));
        Assert.Equal("paycheck.overtime_exempt", ex.Code);

        // 40 + 10 hours at $20, and a $500 production bonus: regular rate (800 + 200 + 500) / 50 = $30; overtime = 10 × 20 × 1.5
        // + 10 × 0.5 × 500 / 50 = 300 + 50 = $350.
        var hourly = await NewEmployee(Hourly(20m) with { FirstName = "Bo" });
        var draft = await In(s => s.CreateDraftAsync(Week(hourly.Id, 40m, 10m) with { Bonus = 500m }));
        Assert.Equal(800m, draft.Amount(PayLineKind.Regular));
        Assert.Equal(350m, draft.Amount(PayLineKind.Overtime));
        Assert.Equal(500m, draft.Amount(PayLineKind.Bonus));
    }

    [Fact]
    public async Task A_salaried_weeks_bonus_is_spread_over_the_salarys_40_hours_and_the_overtime()
    {
        await On();
        var employee = await NewEmployee(Hourly() with { FirstName = "Dee", PayType = PayType.Salary, Rate = 41_600m });
        // $20 an hour (29 CFR 778.209): 5 × $30, plus 5 × half of $500 ÷ 45 = $27.78. The premium half goes on the W-2.
        var draft = await In(s => s.CreateDraftAsync(Week(employee.Id) with { RegularHours = null, OvertimeHours = 5m, Bonus = 500m }));
        Assert.Equal((177.78m, 77.78m), (draft.Amount(PayLineKind.Overtime), draft.QualifiedOvertime));
    }

    [Fact]
    public async Task An_exemption_from_income_tax_runs_out_on_February_15()
    {
        await On();
        Task<Employee> Exempt(string first, DateOnly? signed) => In(s => s.CreateEmployeeAsync(Hourly() with { FirstName = first }, "123-45-6789",
            SingleW4 with { ReceivedOn = signed, Exempt = true }, SingleG4));
        var fay = await Exempt("Fay", new DateOnly(2026, 1, 5));
        var last = await In(s => s.CreateDraftAsync(Week(fay.Id, payDate: new DateOnly(2027, 2, 15))));
        Assert.Equal(0m, last.Amount(PayLineKind.FederalIncomeTax));
        var after = await In(s => s.CreateDraftAsync(Week(fay.Id, payDate: new DateOnly(2027, 2, 16))));
        // Pub 15, section 9: as single or married filing separately, with no entries in steps 2 to 4.
        var single = PayCalculator.Worksheet1A(PayrollTables.FederalFor(after.PayDate), FederalSetup.None, 1_000m, 52);
        Assert.Equal(single, after.Amount(PayLineKind.FederalIncomeTax));
        Assert.Contains("ended February 15, 2027", after.Warnings, StringComparison.Ordinal);

        // This year's W-4 keeps the exemption; one with no date does too, and says to add it.
        var gus = await Exempt("Gus", new DateOnly(2027, 1, 4));
        Assert.Equal(0m, (await In(s => s.CreateDraftAsync(Week(gus.Id, payDate: new DateOnly(2027, 3, 5))))).Amount(PayLineKind.FederalIncomeTax));
        var hal = await Exempt("Hal", null);
        var undated = await In(s => s.CreateDraftAsync(Week(hal.Id, payDate: new DateOnly(2027, 3, 5))));
        Assert.Equal(0m, undated.Amount(PayLineKind.FederalIncomeTax));
        Assert.Contains("has no date", undated.Warnings, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_bonus_on_its_own_check_says_it_takes_the_fixed_deductions_again()
    {
        await On();
        var employee = await NewEmployee();
        await _db.InScope(sp => sp.GetRequiredService<PayrollBenefitService>().SaveAsync(employee.Id, null,
            new EmployeeBenefitCommand(PayLineKind.HealthPremium, BenefitMethod.Amount, 60m, null, "Plan", null, null)));
        var regular = await In(s => s.CreateDraftAsync(Week(employee.Id)));
        Assert.DoesNotContain("only a bonus", regular.Warnings ?? "", StringComparison.Ordinal);
        await In(s => s.ApproveAsync(regular.Id, _checking.Id, null));
        var bonus = await In(s => s.CreateDraftAsync(Week(employee.Id, 0m) with { Bonus = 1_000m }));
        Assert.Contains("usual deductions of 60.00", bonus.Warnings, StringComparison.Ordinal);
        Assert.Equal(206.80m, bonus.Amount(PayLineKind.FederalIncomeTax)); // 22% of $940.
        var without = await In(s => s.CreateDraftAsync(Week(employee.Id, 0m, typed: new Dictionary<PayLineKind, decimal> { [PayLineKind.HealthPremium] = 0m }) with { Bonus = 1_000m }));
        Assert.DoesNotContain("only a bonus", without.Warnings ?? "", StringComparison.Ordinal);
        Assert.Equal(220m, without.Amount(PayLineKind.FederalIncomeTax));
    }

    [Fact]
    public async Task A_pay_date_past_the_tables_is_refused_with_a_plain_message()
    {
        await On();
        var employee = await NewEmployee();
        var ex = await Assert.ThrowsAsync<DomainException>(() => In(s => s.CreateDraftAsync(Week(employee.Id, payDate: new DateOnly(2028, 1, 7)))));
        Assert.Equal("payroll.no_federal_table", ex.Code);
        Assert.Contains("Update OpenBook", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_Georgia_unemployment_rate_is_the_companys_own()
    {
        await On();
        await In(s => s.SetSutaAsync(1.5m, 2027));
        var employee = await NewEmployee();
        var draft = await In(s => s.CreateDraftAsync(Week(employee.Id)));
        Assert.Equal(15m, draft.Amount(PayLineKind.GeorgiaSuta));
        await Assert.ThrowsAsync<DomainException>(() => In(s => s.SetSutaAsync(20m, 2027)));
    }

    private async Task AssertBooksAgree()
    {
        var check = await _db.InScope(sp => sp.GetRequiredService<BooksCheckService>().RunAsync());
        var documents = Assert.Single(check.Results, r => r.Key == "documents-entries");
        Assert.True(documents.Outcome == CheckOutcome.Ok, string.Join("; ", documents.Findings.Select(f => f.Text)));
        var balanced = check.Results.Where(r => r.Outcome == CheckOutcome.Problem).Select(r => $"{r.Key}: {r.Summary}").ToList();
        Assert.Empty(balanced);
    }
}
