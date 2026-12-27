using System.Globalization;
using System.Text;
using System.Text.Json;
using OpenBook.Application.Companies;
using OpenBook.Application.Forms;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Email;
using OpenBook.Domain.Payroll;

namespace OpenBook.Application.Payroll;

/// <summary>A year on the year-end list: its paychecks and which yearly returns are marked filed.</summary>
public sealed record YearStatus(int Year, int Paychecks, bool Ended, bool HasGeorgia, DateOnly DueW2, DateOnly Due940, IReadOnlyList<PayrollFiling> Filings)
{
    public PayrollFiling? Filed(PayrollForm form) => Filings.FirstOrDefault(f => f.Form == form);
}

/// <summary>A year's W-2s, W-3, Form 940 and Georgia G-1003, worked out from its approved paychecks and FUTA payments.</summary>
public sealed record YearReport(
    int Year, IReadOnlyList<W2Form> W2s, FormW3 W3, Form940 Federal, FormG1003 Georgia, PayrollEmployer Employer, PayrollSettings Settings,
    IReadOnlyDictionary<Guid, Employee> Employees, IReadOnlyList<PayrollFiling> Filings, int Paychecks, DateOnly DueW2, DateOnly Due940, DateOnly DueGeorgia,
    bool CanFill940, bool CanFillW2, IReadOnlyList<string> Warnings, IReadOnlyList<string> FileProblems,
    IReadOnlyList<StateAnnualReturn>? StateReturns = null, IReadOnlyDictionary<string, string?>? StateIds = null)
{
    /// <summary>The yearly reconciliations of the states with income tax other than Georgia the year paid wages in (L10 P9).</summary>
    public IReadOnlyList<StateAnnualReturn> States => StateReturns ?? [];

    public PayrollFiling? Filed(PayrollForm form) => Filings.FirstOrDefault(f => f.Form == form);

    public bool Ended(DateOnly today) => new DateOnly(Year, 12, 31) < today;

    /// <summary>The W-2s in name order.</summary>
    public IEnumerable<W2Form> Sorted => W2s.OrderBy(w => Employees.GetValueOrDefault(w.EmployeeId)?.SortName, StringComparer.OrdinalIgnoreCase);

    /// <summary>What marking the return filed records as reported.</summary>
    public decimal Reported(PayrollForm form) => form switch
    {
        PayrollForm.Form940 => Federal.Tax,
        PayrollForm.FormW2 => W3.Wages,
        PayrollForm.GeorgiaG1003 => Georgia.Withheld,
        _ => States.FirstOrDefault(r => r.State.AnnualForm == form)?.W2Tax ?? 0m,
    };

    /// <summary>Employees with a W-2 who agreed to get it by email.</summary>
    public IReadOnlyList<Employee> ElectronicCopies => [.. W2s.Select(w => Employees.GetValueOrDefault(w.EmployeeId)).OfType<Employee>().Where(e => e.ElectronicW2ConsentOn is not null)];
}

/// <summary>What happened when the year's W-2s were emailed: sent, and who wasn't (no consent, no address, or a failure).</summary>
public sealed record W2EmailRun(int Sent, IReadOnlyList<string> OnPaper, IReadOnlyList<string> NoEmail, IReadOnlyList<string> Failed);

/// <summary>
/// Payroll's year end (L10 P4b): each employee's W-2 and the W-3's totals, the W-2 file for SSA Business Services Online
/// and the Georgia Tax Center (EFW2, with Georgia's RS records), Georgia's G-1003 upload line, and Form 940 filled from
/// the IRS's PDF, all worked out from the year's approved paychecks (typed, imported, calculated or from before OpenBook).
/// OpenBook fills and writes the files; the business checks, signs, files and pays, and notes here that it did.
/// </summary>
public sealed class PayrollYearService(
    IPayrollStore store, ICompanyStore companies, ISecretProtector protector, IPayrollFormFiller forms, PayrollQuarterService quarters, PayrollService payroll,
    EmailService email, IClock clock, ICurrentUser user)
{
    public async Task<PayrollSettings> SetW2DetailsAsync(string? contactName, string? contactPhone, string? contactEmail, string? bsoUserId, char kindOfEmployer,
        CancellationToken ct = default)
    {
        await EnsureOnAsync(ct);
        var settings = await store.GetSettingsAsync(ct);
        if (settings is null)
        {
            settings = PayrollSettings.Create();
            store.Add(settings);
        }

        var before = Snapshot(settings);
        settings.SetW2Details(contactName, contactPhone, contactEmail, bsoUserId, kindOfEmployer);
        var after = Snapshot(settings);
        if (after != before)
            store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, PayrollService.SettingsEntity, settings.Id, before, after));
        await store.SaveChangesAsync(ct);
        return settings;
    }

    private static string Snapshot(PayrollSettings s) => JsonSerializer.Serialize(new
    {
        s.W2ContactName,
        s.W2ContactPhone,
        s.W2ContactEmail,
        s.BsoUserId,
        KindOfEmployer = s.KindOfEmployer.ToString(),
    });

    /// <summary>Notes the day the employee agreed to an electronic W-2, or clears it when they take it back.</summary>
    public async Task<Employee> SetW2ConsentAsync(Guid employeeId, DateOnly? on, CancellationToken ct = default)
    {
        await EnsureOnAsync(ct);
        var employee = await store.GetEmployeeAsync(employeeId, ct) ?? throw new EntityNotFoundException(PayrollService.EmployeeEntity, employeeId);
        var before = employee.ElectronicW2ConsentOn;
        employee.SetElectronicW2Consent(on);
        if (before != employee.ElectronicW2ConsentOn)
        {
            store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, PayrollService.EmployeeEntity, employee.Id,
                JsonSerializer.Serialize(new { ElectronicW2ConsentOn = before }), JsonSerializer.Serialize(new { employee.ElectronicW2ConsentOn })));
            await store.SaveChangesAsync(ct);
        }

        return employee;
    }

    /// <summary>Every year with an approved paycheck, newest first.</summary>
    public async Task<IReadOnlyList<YearStatus>> YearsAsync(DateOnly today, CancellationToken ct = default)
    {
        var checks = (await quarters.ChecksAsync(ct)).Select(c => c.Check).ToList();
        var filings = await store.ListFilingsAsync(ct);
        return [.. checks.GroupBy(c => c.PayDate.Year).OrderByDescending(g => g.Key).Select(g => new YearStatus(g.Key, g.Count(), new DateOnly(g.Key, 12, 31) < today,
            g.Any(c => c.GeorgiaIncomeTax != 0m || c.GeorgiaIncomeWages != 0m), YearForms.W2Due(g.Key, HolidayCalendar.DistrictOfColumbia), YearForms.Form940Due(g.Key),
            [.. filings.Where(f => f.Year == g.Key && f.Quarter == 0).OrderBy(f => f.Form)]))];
    }

    public async Task<YearReport> YearAsync(int year, CancellationToken ct = default)
    {
        var settings = await store.GetSettingsAsync(ct) ?? PayrollSettings.Create();
        var company = await companies.GetRequiredCompanyAsync(ct);
        List<QuarterCheck> all = [.. (await quarters.ChecksAsync(ct)).Select(c => c.Check)];
        var checks = all.Where(c => c.PayDate.Year == year).ToList();
        var w2s = YearForms.W2s(year, checks, settings.ReportHealthCoverage);
        var w3 = YearForms.W3(year, w2s);
        var futaPaid = (await store.ListPaymentsAsync(ct)).Where(p => p.Counts && p.Agency == PayrollAgency.Irs940 && p.PeriodEnd.Year == year).Sum(p => p.Amount);
        var wageBase = PayrollTables.Federal.Where(t => t.Year <= year).OrderByDescending(t => t.Year).FirstOrDefault()?.FutaWageBase
            ?? PayrollTables.Federal.OrderBy(t => t.Year).First().FutaWageBase;
        var federal = Form940.Build(year, checks, futaPaid, wageBase);
        var georgia = YearForms.G1003(year, w2s);
        var employer = PayrollQuarterService.Employer(company);
        var employees = (await store.ListEmployeesAsync(ct)).ToDictionary(e => e.Id);
        var filings = await store.ListFilingsAsync(ct);

        var warnings = new List<string>();
        if (employer.Ein.Length != 9)
            warnings.Add("The company's EIN isn't set (Settings, Company details): every year-end form needs it.");
        if (!employer.HasAddress)
            warnings.Add("OpenBook couldn't read a street, city, two-letter state and ZIP code from the company's address (Settings, Company details). Put the city, state and ZIP on the address's last line, like Atlanta, GA 30303.");
        if (georgia.Forms > 0 && Efw2.GeorgiaWithholdingId(settings.GeorgiaWithholdingId) is null)
            warnings.Add("Add your Georgia withholding number in Payroll settings, as seven digits and two letters (like 1234567AB): it goes in box 15 of the W-2s and on the G-1003.");

        // The W-3 against the year's four 941s, and against what each 941 reported when it was marked filed.
        var today = CompanyTime.TodayAt(clock.UtcNow, CompanyTime.Zone);
        var quarter941s = new List<Form941>();
        for (var q = 1; q <= 4; q++)
        {
            var report = await quarters.QuarterAsync(year, q, all, ct);
            quarter941s.Add(report.Federal);
            if (report.Filed(PayrollForm.Form941) is { Outside: false } filed && filed.AmountReported != report.Federal.TotalTaxes)
                warnings.Add($"The 941 for quarter {q} reported {filed.AmountReported:N2}, but its paychecks now come to {report.Federal.TotalTaxes:N2}. A paycheck changed after it was filed; a Form 941-X corrects the return.");
            if (report.Paychecks > 0 && report.Ended(today) && report.Filed(PayrollForm.Form941) is null)
                warnings.Add($"The 941 for quarter {q} isn't marked filed. The W-3's totals should match the four 941s you filed.");
        }

        warnings.AddRange(YearForms.Reconcile(w3, quarter941s));
        if (georgia.Forms > 0)
        {
            var g7 = Enumerable.Range(1, 4).Select(q => filings.FirstOrDefault(f => f.Year == year && f.Quarter == q && f.Form == PayrollForm.GeorgiaG7)).ToList();
            if (g7.All(f => f is not null && !f.Outside) && g7.Sum(f => f!.AmountReported) != georgia.Withheld)
                warnings.Add($"The four G-7s reported {g7.Sum(f => f!.AmountReported):N2} of Georgia withholding; the W-2s show {georgia.Withheld:N2}. The G-1003 compares them.");
        }

        // The states with income tax other than Georgia (L10 P9): their yearly reconciliation, against what was paid and the quarters' returns.
        var setups = await store.ListStateSetupsAsync(ct);
        var payments = await store.ListPaymentsAsync(ct);
        var stateReturns = new List<StateAnnualReturn>();
        var stateIds = new Dictionary<string, string?> { [PayrollStates.Georgia] = Efw2.GeorgiaWithholdingId(settings.GeorgiaWithholdingId) };
        foreach (var state in PayrollStates.IncomeTax.Where(s => checks.Any(c => c.WorkState == s.Code)))
        {
            var setup = setups.FirstOrDefault(x => x.State == state.Code);
            stateIds[state.Code] = setup?.WithholdingNumber;
            var paid = payments.Where(p => p.Counts && p.Agency == state.Withholding && p.PeriodEnd.Year == year).Sum(p => p.Amount);
            var annual = StateAnnualReturn.Build(state, year, checks, w2s, paid);
            stateReturns.Add(annual);
            if (string.IsNullOrWhiteSpace(setup?.WithholdingNumber))
                warnings.Add($"Add your {state.Name} withholding account number in Payroll settings: it goes in box 15 of the W-2s, on the {state.AnnualReturn} and in its W-2 file.");
            // South Carolina's fourth quarter is its yearly return (WH-1606), which compares the quarters itself.
            var returns = !state.HasQuarterReturn(4) ? [] : Enumerable.Range(1, 4).Select(q => filings.FirstOrDefault(f => f.Year == year && f.Quarter == q && f.Form == state.QuarterForm)).ToList();
            if (returns.Count == 4 && returns.All(f => f is not null && !f.Outside) && returns.Sum(f => f!.AmountReported) != annual.W2Tax)
                warnings.Add($"The {state.Name} withholding returns ({state.QuarterReturn}) reported {returns.Sum(f => f!.AmountReported):N2}; the W-2s show {annual.W2Tax:N2}. The {state.AnnualReturn} compares them.");
            if (annual.Paid != annual.W2Tax)
                warnings.Add($"{annual.Paid:N2} of {state.Name} withholding is recorded as paid for {year}; the W-2s show {annual.W2Tax:N2}. The {state.AnnualReturn} settles the difference.");
        }

        warnings.AddRange(await payroll.LimitGapsAsync(year, null, ct));
        var problems = FileProblems(year, w2s, employees, settings, employer);
        return new YearReport(year, w2s, w3, federal, georgia, employer, settings, employees,
            [.. filings.Where(f => f.Year == year && f.Quarter == 0).OrderBy(f => f.Form)], checks.Count,
            YearForms.W2Due(year, HolidayCalendar.DistrictOfColumbia), YearForms.Form940Due(year), YearForms.W2Due(year, HolidayCalendar.Georgia),
            forms.Has940For(year), forms.HasW2For(year), [.. settings.FutaExempt ? [] : federal.Warnings, .. warnings], problems, stateReturns, stateIds);
    }

    /// <summary>What stops the W-2 file being written: settings and employees' details the file needs.</summary>
    private List<string> FileProblems(int year, IReadOnlyList<W2Form> w2s, IReadOnlyDictionary<Guid, Employee> employees, PayrollSettings settings, PayrollEmployer employer)
    {
        var problems = new List<string>();
        if (w2s.Count == 0)
            problems.Add($"No paychecks were paid in {year}.");
        if (employer.Ein.Length != 9)
            problems.Add("The company's EIN (Settings, Company details).");
        if (!employer.HasAddress)
            problems.Add("The company's street, city, state and ZIP code (Settings, Company details).");
        if (settings.BsoUserId is null)
            problems.Add("Your Business Services Online user ID (below).");
        if (settings.W2ContactName is null || settings.W2ContactPhone is null || settings.W2ContactEmail is null)
            problems.Add("A contact's name, phone number and email address (below).");
        foreach (var w in w2s)
        {
            var e = employees.GetValueOrDefault(w.EmployeeId);
            if (e?.ProtectedSsn is null)
                problems.Add($"{e?.Name ?? "An employee"}'s Social Security number (the employee's page).");
            else if (ReadSsn(e) is null)
                problems.Add($"{e.Name}'s Social Security number, which can't be read on this computer: enter it again on the employee's page.");
            if (e is not null && !Address(e.Address).IsComplete)
                problems.Add($"{e.Name}'s street, city, state and ZIP code (the employee's page; the city, state and ZIP on the last line).");
            if (e is not null && w.Code("TP") > 0m && e.TipOccupationCode is null)
                problems.Add($"{e.Name}'s tipped occupation code, since they reported tips (the employee's Deductions and tips page).");
        }

        return problems;
    }

    /// <summary>
    /// The nine digits, or null when none are stored or they can't be read: the books were restored or moved without the keys
    /// folder they were stored with. A W-2 file with blanks in their place would be refused, or credit wages to nobody.
    /// </summary>
    private string? ReadSsn(Employee person) => person.ProtectedSsn is { } stored && protector.Unprotect(stored) is { Length: 9 } digits ? digits : null;

    /// <summary>
    /// The W-2 file (EFW2) for the year: upload it in SSA's Business Services Online (after checking it in AccuWage) and in
    /// the Georgia Tax Center. It holds full Social Security numbers, so each download is recorded.
    /// </summary>
    public async Task<(string FileName, byte[] Content)> W2FileAsync(int year, CancellationToken ct = default)
    {
        await EnsureOnAsync(ct);
        var report = await YearAsync(year, ct);
        if (report.FileProblems.Count > 0)
            throw new DomainException("efw2.incomplete", "The W-2 file needs: " + string.Join(" ", report.FileProblems));
        var s = report.Settings;
        var e = report.Employer;
        var employer = new Efw2Employer(e.Ein, e.Name, new Efw2Address(e.Street, e.City, e.State, e.Zip), s.BsoUserId!, s.W2ContactName!, s.W2ContactPhone!,
            s.W2ContactEmail!, s.KindOfEmployer, Efw2.GeorgiaWithholdingId(s.GeorgiaWithholdingId));
        var people = report.Sorted.Select(w =>
        {
            var person = report.Employees[w.EmployeeId];
            return new Efw2Employee(ReadSsn(person)!, person.FirstName, person.LastName, Address(person.Address), w, person.TipOccupationCode);
        }).ToList();
        var content = Efw2.Build(year, employer, people);
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Exported, PayrollQuarterService.FilingEntity, Guid.Empty, null,
            JsonSerializer.Serialize(new { File = "W-2 file", Year = year, Employees = people.Count })));
        await store.SaveChangesAsync(ct);
        return ($"W2 {year}.txt", Encoding.ASCII.GetBytes(content));
    }

    /// <summary>
    /// A state with income tax other than Georgia's W-2 file (L10 P9): North Carolina's eNC3 upload ("W2REPORT.txt") or
    /// South Carolina's MyDORWAY upload ("W2Report_YY.txt"), in the EFW2 layout with the state's RS records, for the employees with its wages. It needs what the SSA file needs and
    /// the state withholding number; it holds full Social Security numbers, so each download is recorded.
    /// </summary>
    public async Task<(string FileName, byte[] Content)> StateW2FileAsync(int year, string state, CancellationToken ct = default)
    {
        await EnsureOnAsync(ct);
        var income = PayrollStates.FindIncomeTax(state) ?? throw new DomainException("payroll.state", "OpenBook doesn't make a W-2 file for that state.");
        var report = await YearAsync(year, ct);
        if (report.FileProblems.Count > 0)
            throw new DomainException("efw2.incomplete", "The W-2 file needs: " + string.Join(" ", report.FileProblems));
        var number = report.StateIds?.GetValueOrDefault(income.Code)
            ?? throw new DomainException("efw2.no_state_id", $"Add your {income.Name} withholding account number in Payroll settings first.");
        var s = report.Settings;
        var e = report.Employer;
        var employer = new Efw2Employer(e.Ein, e.Name, new Efw2Address(e.Street, e.City, e.State, e.Zip), s.BsoUserId!, s.W2ContactName!, s.W2ContactPhone!,
            s.W2ContactEmail!, s.KindOfEmployer, null);
        var people = report.Sorted.Where(w => w.StateLine(income.Code) is not null).Select(w =>
        {
            var person = report.Employees[w.EmployeeId];
            return new Efw2Employee(ReadSsn(person)!, person.FirstName, person.LastName, Address(person.Address), w, person.TipOccupationCode);
        }).ToList();
        var content = Efw2.BuildState(year, employer, people, income, number);
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Exported, PayrollQuarterService.FilingEntity, Guid.Empty, null,
            JsonSerializer.Serialize(new { File = $"{income.Name} W-2 file", Year = year, Employees = people.Count })));
        await store.SaveChangesAsync(ct);
        return (income.W2File(year), Encoding.ASCII.GetBytes(content));
    }

    /// <summary>
    /// Georgia's G-1003 as the Georgia Tax Center's "G1003 CSV File Upload" takes it: one line, every field filled (period
    /// end, software, version, amended, FEIN, withholding number, due date, year, no tax, forms, Georgia wages, tax withheld).
    /// </summary>
    public async Task<(string FileName, byte[] Content)> G1003FileAsync(int year, CancellationToken ct = default)
    {
        await EnsureOnAsync(ct);
        var report = await YearAsync(year, ct);
        var id = Efw2.GeorgiaWithholdingId(report.Settings.GeorgiaWithholdingId)
            ?? throw new DomainException("g1003.no_id", "Add your Georgia withholding number in Payroll settings first, as seven digits and two letters.");
        if (report.Employer.Ein.Length != 9)
            throw new DomainException("g1003.no_ein", "Add the company's EIN in Settings, Company details first.");
        var g = report.Georgia;
        var line = string.Join(',', $"{year:0000}-12-31", "0", "0", "0", report.Employer.Ein, id, $"{year + 1:0000}-01-31", year.ToString("0000", CultureInfo.InvariantCulture),
            g.Withheld == 0m ? "1" : "0", g.Forms.ToString(CultureInfo.InvariantCulture), g.Wages.ToString("0.00", CultureInfo.InvariantCulture),
            g.Withheld.ToString("0.00", CultureInfo.InvariantCulture)) + "\r\n";
        return ($"G-1003 {year}.csv", Encoding.ASCII.GetBytes(line));
    }

    /// <summary>Form 940 for the year, filled from the IRS's fillable PDF.</summary>
    public async Task<(string FileName, byte[] Content)> Form940PdfAsync(int year, CancellationToken ct = default)
    {
        await EnsureOnAsync(ct);
        if (!forms.Has940For(year))
            throw new DomainException("form940.no_form", $"This version of OpenBook doesn't have the IRS's Form 940 for {year} yet. Update OpenBook, or copy the figures from this page onto the form.");
        var report = await YearAsync(year, ct);
        if (report.Paychecks == 0)
            throw new DomainException("form940.empty", $"No paychecks were paid in {year}.");
        return ($"Form 940 {year}.pdf", forms.Fill940(report.Federal, report.Employer));
    }

    /// <summary>
    /// The employees' copies of their W-2s (B, C and 2), with the Social Security number shortened to the last four as the
    /// IRS allows on employee copies: every employee's, two to a sheet, or one employee's.
    /// </summary>
    public bool HasW2For(int year) => forms.HasW2For(year);

    public async Task<(string FileName, byte[] Content)> W2CopiesAsync(int year, Guid? employeeId = null, CancellationToken ct = default)
    {
        await EnsureOnAsync(ct);
        if (!forms.HasW2For(year))
            throw new DomainException("formw2.no_form", $"This version of OpenBook doesn't have the IRS's Form W-2 for {year} yet. Update OpenBook.");
        var report = await YearAsync(year, ct);
        var w2s = report.Sorted.Where(w => employeeId is null || w.EmployeeId == employeeId).ToList();
        if (w2s.Count == 0)
            throw new DomainException("formw2.none", employeeId is null ? $"No paychecks were paid in {year}." : $"This employee wasn't paid in {year}.");
        var copies = w2s.Select(w => Copy(w, report.Employees[w.EmployeeId])).ToList();
        var name = employeeId is null ? $"W-2 copies {year}.pdf" : $"W-2 {year} {Letters(report.Employees[employeeId.Value].Name)}.pdf";
        return (name, forms.FillW2(year, copies, report.Employer, report.StateIds ?? new Dictionary<string, string?>()));
    }

    /// <summary>
    /// Emails each employee who agreed to an electronic W-2 their copies, attached. Each is sent on its own; a failure
    /// doesn't stop the rest. Everyone else gets theirs on paper.
    /// </summary>
    public async Task<W2EmailRun> EmailW2sAsync(int year, CancellationToken ct = default)
    {
        await EnsureOnAsync(ct);
        var report = await YearAsync(year, ct);
        if (!report.Ended(CompanyTime.TodayAt(clock.UtcNow, CompanyTime.Zone)))
            throw new DomainException("formw2.year_not_over", $"W-2s for {year} are sent once the year is over.");
        var company = await companies.GetRequiredCompanyAsync(ct);
        List<string> onPaper = [], noEmail = [], failed = [];
        var sent = 0;
        foreach (var w in report.Sorted)
        {
            var employee = report.Employees[w.EmployeeId];
            if (employee.ElectronicW2ConsentOn is null)
            {
                onPaper.Add(employee.Name);
                continue;
            }

            if (employee.Email is not { } address)
            {
                noEmail.Add(employee.Name);
                continue;
            }

            try
            {
                var (name, pdf) = await W2CopiesAsync(year, employee.Id, ct);
                await email.SendWordedAsync(EmailKind.W2Copy, address,
                    new Dictionary<string, string> { ["employee"] = employee.FirstName, ["year"] = year.ToString(CultureInfo.InvariantCulture), ["company"] = company.Name },
                    [new EmailAttachment(name, "application/pdf", pdf)], null, PayrollService.EmployeeEntity, employee.Id, ct);
                store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Emailed, PayrollService.EmployeeEntity, employee.Id, null,
                    JsonSerializer.Serialize(new { Emailed = "W-2", Year = year })));
                await store.SaveChangesAsync(ct);
                sent++;
            }
            catch (DomainException ex) when (ex.Code != "email.not_configured")
            {
                failed.Add($"{employee.Name}: {ex.Message}");
            }
        }

        return new W2EmailRun(sent, onPaper, noEmail, failed);
    }

    /// <summary>Notes that a yearly return was filed, with what it reported (worked out now, unless a previous payroll service filed it).</summary>
    public async Task<PayrollFiling> MarkFiledAsync(int year, PayrollForm form, DateOnly filedOn, bool outside, string? reference, decimal? amountReported = null,
        CancellationToken ct = default)
    {
        await EnsureOnAsync(ct);
        if (!PayrollFiling.IsAnnual(form))
            throw new DomainException("payrollfiling.form", "Choose the form that was filed.");
        if ((await store.ListFilingsAsync(ct)).Any(f => f.Year == year && f.Quarter == 0 && f.Form == form))
            throw new DomainException("payrollfiling.exists", $"{PayrollFiling.FormLabel(form)} for {year} is already marked filed.");
        if (!outside && new DateOnly(year, 12, 31) >= CompanyTime.TodayAt(clock.UtcNow, CompanyTime.Zone))
            throw new DomainException("payrollfiling.not_ended", "The year hasn't ended yet. A year's returns are filed once it's over.");
        var reported = outside ? amountReported ?? 0m : (await YearAsync(year, ct)).Reported(form);
        var filing = PayrollFiling.Create(year, 0, form, filedOn, outside, reported, reference, user.Actor, clock.UtcNow);
        store.Add(filing);
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Created, PayrollQuarterService.FilingEntity, filing.Id, null, JsonSerializer.Serialize(new
        {
            filing.Year,
            Form = filing.Label,
            filing.FiledOn,
            filing.Outside,
            filing.AmountReported,
            filing.Reference,
        })));
        await store.SaveChangesAsync(ct);
        return filing;
    }

    /// <summary>An employee's address split for the W-2: the street from the first lines, the city, state and ZIP from the last.</summary>
    public static Efw2Address Address(string? address)
    {
        var (street, city, state, zip) = PayrollQuarterService.ParseAddress(address);
        return new Efw2Address(street, city, state, zip);
    }

    private static W2Copy Copy(W2Form w, Employee e)
    {
        var a = Address(e.Address);
        var lines = a.IsComplete ? $"{a.Street}\n{a.City}, {a.State} {a.Zip}" : e.Address ?? "";
        return new W2Copy(w, e.SsnLast4 is { } last ? $"XXX-XX-{last}" : "", e.FirstName, e.LastName, lines, e.TipOccupationCode);
    }

    private static string Letters(string value) => new([.. value.Where(c => char.IsLetterOrDigit(c) || c == ' ')]);

    private async Task EnsureOnAsync(CancellationToken ct)
    {
        if ((await companies.GetCompanyAsync(ct))?.UsesPayroll != true)
            throw new DomainException("payroll.off", "Payroll is turned off. Turn it on from Payroll in the menu first.");
    }
}
