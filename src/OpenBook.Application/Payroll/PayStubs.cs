using System.Globalization;
using OpenBook.Application.Accounts;
using OpenBook.Application.Banking;
using OpenBook.Application.Companies;
using OpenBook.Application.Forms;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Email;
using OpenBook.Domain.Payroll;

namespace OpenBook.Application.Payroll;

/// <summary>Printed checks for paychecks: one PDF, and how many it holds.</summary>
public sealed record PrintedPaychecks(string FileName, byte[] Pdf, int Count);

/// <summary>
/// Pay stubs and paycheck checks (L10 P3). A stub shows the paycheck's earnings and taxes beside the year to date (every
/// approved paycheck of the employee paid that calendar year up to and including this one, those from before OpenBook
/// too). Checks print on the same voucher stock as other checks, the pay stub on both stubs, numbered from a first number
/// for those without one. Nothing here sends money: printing a check only records that it was printed.
/// </summary>
public sealed class PayStubs(
    IPayrollStore store, ICompanyStore companies, AccountService accounts, BankingService banking, FormDesignService designs, IFormRenderer renderer,
    PayrollService payroll, IClock clock, ICurrentUser user)
{
    /// <summary>The stub of an approved paycheck.</summary>
    public async Task<PayStubForm> FormAsync(Guid paycheckId, CancellationToken ct = default)
    {
        var paycheck = await store.GetPaycheckAsync(paycheckId, ct) ?? throw new EntityNotFoundException(PayrollService.PaycheckEntity, paycheckId);
        var company = await companies.GetRequiredCompanyAsync(ct);
        return await FormAsync(paycheck, company, await designs.DefaultStyleAsync(ct), ct);
    }

    /// <summary>One paycheck's stub as a PDF.</summary>
    public async Task<RenderedForm> RenderAsync(Guid paycheckId, CancellationToken ct = default)
    {
        var company = await companies.GetRequiredCompanyAsync(ct);
        using var region = CompanyRegion.Use(company);
        var form = await FormAsync(paycheckId, ct);
        var number = form.Number.ToString(CultureInfo.InvariantCulture);
        return new RenderedForm(FormService.FileName(company, "Pay stub", number), renderer.Render([form]), Guid.Empty, $"Pay stub {number}");
    }

    /// <summary>The stubs of a pay run's approved paychecks, by employee, in one PDF to print.</summary>
    public async Task<RenderedForm> RenderRunAsync(Guid runId, CancellationToken ct = default)
    {
        var run = await store.GetRunAsync(runId, ct) ?? throw new EntityNotFoundException(PayRunService.EntityType, runId);
        var company = await companies.GetRequiredCompanyAsync(ct);
        using var region = CompanyRegion.Use(company);
        var style = await designs.DefaultStyleAsync(ct);
        var forms = new List<PayStubForm>();
        foreach (var paycheck in await ApprovedOnAsync(run.Id, ct))
            forms.Add(await FormAsync(paycheck, company, style, ct));
        if (forms.Count == 0)
            throw new DomainException("payrun.not_approved", "This pay run has no approved paychecks yet.");
        return new RenderedForm(FormService.FileName(company, "Pay stubs", run.PayDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), renderer.Render(forms), Guid.Empty,
            $"Pay stubs for {run.PayDate.ToString("d", CultureInfo.CurrentCulture)}");
    }

    /// <summary>The approved paychecks of a run, by employee: what its Print checks and Email pay stubs take.</summary>
    public async Task<IReadOnlyList<Paycheck>> ApprovedOnAsync(Guid runId, CancellationToken ct = default)
    {
        var names = (await store.ListEmployeesAsync(ct)).ToDictionary(e => e.Id, e => e.SortName);
        return [.. (await store.ListRunPaychecksAsync(runId, ct)).Where(p => p.Status == PaycheckStatus.Approved)
            .OrderBy(p => names.GetValueOrDefault(p.EmployeeId), StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>One more than the highest check number on the bank account (other checks and paychecks alike), or null.</summary>
    public Task<string?> SuggestCheckNumberAsync(Guid bankAccountId, CancellationToken ct = default) => banking.SuggestCheckNumberAsync(bankAccountId, ct);

    /// <summary>
    /// Prints paychecks as checks, one a page in the order given, the pay stub on both stubs. Those without a check number
    /// get one from <paramref name="firstNumber"/> on, counting up (digits only, keeping leading zeros); each is marked printed.
    /// </summary>
    public async Task<PrintedPaychecks> PrintChecksAsync(IReadOnlyList<Guid> paycheckIds, string? firstNumber, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(paycheckIds);
        if (paycheckIds.Count == 0)
            throw new DomainException("check.none", "Choose at least one paycheck to print.");
        long? next = firstNumber?.Trim() is { Length: > 0 } first
            ? first.Length <= 15 && long.TryParse(first, NumberStyles.None, CultureInfo.InvariantCulture, out var n)
                ? n : throw new DomainException("check.first_number_invalid", "The first check number is digits only.")
            : null;
        var width = firstNumber?.Trim().Length ?? 0;

        var company = await companies.GetRequiredCompanyAsync(ct);
        using var region = CompanyRegion.Use(company);
        var chart = await accounts.GetChartAsync(ct);
        var style = await designs.DefaultStyleAsync(ct);
        var employees = (await store.ListEmployeesAsync(ct)).ToDictionary(e => e.Id);
        var forms = new List<CheckForm>();
        var now = clock.UtcNow;
        foreach (var id in paycheckIds.Distinct())
        {
            var paycheck = await store.GetPaycheckAsync(id, ct) ?? throw new EntityNotFoundException(PayrollService.PaycheckEntity, id);
            if (paycheck.Status != PaycheckStatus.Approved || paycheck.IsHistory || paycheck.BankAccountId is not { } bank)
                throw new DomainException("paycheck.not_printable", "Only an approved paycheck that was posted can be printed as a check.");
            var employee = employees[paycheck.EmployeeId];
            var before = PayrollService.Snapshot(paycheck, employee.Name);
            string? assigned = null;
            if (paycheck.CheckNumber is null && next is { } number)
            {
                assigned = number.ToString(CultureInfo.InvariantCulture).PadLeft(width, '0');
                next = number + 1;
            }

            paycheck.Printed(assigned, now);
            var stub = await FormAsync(paycheck, company, style, ct);
            forms.Add(new CheckForm(FormService.CompanyParty(company), chart.Get(bank).Name, paycheck.CheckNumber, paycheck.PayDate,
                new FormParty(employee.Name, employee.Address), paycheck.Net, AmountInWords.ForCheck(paycheck.Net),
                $"Pay {D(paycheck.PeriodStart)} to {D(paycheck.PeriodEnd)}", [], stub));
            store.Add(AuditRecord.Create(now, user.Actor, AuditAction.Updated, PayrollService.PaycheckEntity, paycheck.Id, before, PayrollService.Snapshot(paycheck, employee.Name)));
        }

        var pdf = renderer.Render(forms);
        await store.SaveChangesAsync(ct);
        return new PrintedPaychecks(FormService.FileName(company, "Paychecks", now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), pdf, forms.Count);
    }

    private async Task<PayStubForm> FormAsync(Paycheck paycheck, Domain.Companies.Company company, FormStyle style, CancellationToken ct)
    {
        if (paycheck.Status != PaycheckStatus.Approved)
            throw new DomainException("paycheck.not_approved", paycheck.Status == PaycheckStatus.Voided ? "This paycheck is voided." : "A pay stub is made once the paycheck is approved.");
        var employee = await store.GetEmployeeAsync(paycheck.EmployeeId, ct) ?? throw new EntityNotFoundException(PayrollService.EmployeeEntity, paycheck.EmployeeId);
        var year = YearToDate(paycheck, await store.ReadPaychecksAsync(PaycheckFilter.Year(paycheck.PayDate.Year, employee.Id), ct));
        List<PayStubLine> Lines(Func<PayLineKind, bool> which) =>
        [
            .. Enum.GetValues<PayLineKind>().Where(which)
                .Where(k => paycheck.Lines.Any(l => l.Kind == k) || year.Any(p => p.Lines.Any(l => l.Kind == k && l.Amount != 0m)))
                .Select(k =>
                {
                    var mine = paycheck.Lines.Where(l => l.Kind == k).ToList();
                    var hours = mine.Sum(l => l.Hours ?? 0m);
                    return new PayStubLine(PayLineKinds.Label(k), hours == 0m ? null : hours, mine.FirstOrDefault(l => l.Rate is not null)?.Rate,
                        paycheck.Amount(k), year.Sum(p => p.Amount(k)));
                }),
        ];

        return new PayStubForm(
            FormService.CompanyParty(company), new FormParty(employee.Name, employee.Address), employee.SsnLast4, paycheck.Number, paycheck.CheckNumber,
            paycheck.PeriodStart, paycheck.PeriodEnd, paycheck.PayDate, Lines(PayLineKinds.IsEarning), Lines(PayLineKinds.IsEmployeeTax),
            paycheck.Gross, year.Sum(p => p.Gross), paycheck.Net, year.Sum(p => p.Net), company.HomeCurrency.Code, style,
            paycheck.IsHistory ? "From before OpenBook: kept for the year's totals." : DepositNote(paycheck),
            [.. Lines(PayLineKinds.IsDeduction), .. CashTipsLine(paycheck, year)], await TimeOffAsync(paycheck, employee, ct));
    }

    /// <summary>The employee's sick leave and vacation as they stood with this paycheck; none for one from before OpenBook.</summary>
    private async Task<IReadOnlyList<PayStubTimeOff>> TimeOffAsync(Paycheck paycheck, Employee employee, CancellationToken ct)
    {
        if (paycheck.IsHistory)
            return [];
        // Paychecks of the same day with a later number came after it.
        return [.. (await payroll.TimeOffAccountsAsync([employee], null, ct)).Where(a => a.Place.StartsOn <= paycheck.PayDate)
            .Select(a => a with { Pays = [.. a.Pays.Where(p => p.PayDate < paycheck.PayDate || p.PayDate == paycheck.PayDate && p.Number <= paycheck.Number)] })
            .Select(a => (a, balance: a.Balance(paycheck.PayDate)))
            .Select(x => new PayStubTimeOff(x.a.Policy.Name, paycheck.Earned(x.a.Place.Kind), paycheck.TimeOff.For(x.a.Place.Kind), x.balance.UsedThisYear, x.balance.Hours))];
    }

    /// <summary>Reported cash tips are in the gross but already the employee's: a line takes them back out before the net pay.</summary>
    private static IEnumerable<PayStubLine> CashTipsLine(Paycheck paycheck, List<Paycheck> year)
    {
        var total = year.Sum(p => p.CashTips);
        if (paycheck.CashTips != 0m || total != 0m)
            yield return new PayStubLine("Cash tips already received", null, null, paycheck.CashTips, total);
    }

    /// <summary>Where a direct deposit went, account by account (last four only), or null for a check.</summary>
    internal static string? DepositNote(Paycheck paycheck) =>
        paycheck.ByDirectDeposit
            ? "Direct deposit: " + string.Join("; ", paycheck.Deposits.Select(d =>
                $"{(d.Kind == Domain.Purchases.BankAccountKind.Savings ? "savings" : "checking")} •••• {d.Last4}, {d.Amount.ToString("N2", CultureInfo.CurrentCulture)}"))
            : null;

    /// <summary>The employee's approved paychecks paid in the same calendar year up to and including this one.</summary>
    internal static List<Paycheck> YearToDate(Paycheck paycheck, IEnumerable<Paycheck> theirs) =>
    [
        .. theirs.Where(p => p.Counts && p.EmployeeId == paycheck.EmployeeId && p.PayDate.Year == paycheck.PayDate.Year
            && (p.Id == paycheck.Id || p.PayDate < paycheck.PayDate || (p.PayDate == paycheck.PayDate && p.Number < paycheck.Number))),
    ];

    private static string D(DateOnly date) => date.ToString("d", CultureInfo.CurrentCulture);
}

/// <summary>Pay stubs, to the employee: only for an approved paycheck, the PDF attached and never a link.</summary>
internal sealed class PayStubEmailSource(IPayrollStore store, ICompanyStore companies, PayStubs stubs) : IEmailSource
{
    public IReadOnlyCollection<EmailKind> Kinds { get; } = [EmailKind.PayStub];

    public async Task<EmailContext> ContextAsync(EmailSource source, CancellationToken ct)
    {
        var paycheck = await store.GetPaycheckAsync(source.Id, ct) ?? throw new EntityNotFoundException(PayrollService.PaycheckEntity, source.Id);
        var employee = await store.GetEmployeeAsync(paycheck.EmployeeId, ct) ?? throw new EntityNotFoundException(PayrollService.EmployeeEntity, paycheck.EmployeeId);
        var company = await companies.GetRequiredCompanyAsync(ct);
        var number = paycheck.Number.ToString(CultureInfo.InvariantCulture);
        return new EmailContext(PayrollService.PaycheckEntity, paycheck.Id, employee.Name, $"Pay stub {number}", FormService.FileName(company, "Pay stub", number), employee.Email,
            new Dictionary<string, string>
            {
                ["employee"] = employee.FirstName, ["pay_date"] = EmailService.D(paycheck.PayDate),
                ["period"] = $"{EmailService.D(paycheck.PeriodStart)} to {EmailService.D(paycheck.PeriodEnd)}", ["net"] = EmailService.M(paycheck.Net), ["company"] = company.Name,
            },
            Refusal: paycheck.Status == PaycheckStatus.Voided ? ("paycheck.voided", "This paycheck is voided.")
                : paycheck.Status != PaycheckStatus.Approved ? ("paycheck.not_approved", "A pay stub is emailed once the paycheck is approved.")
                : paycheck.IsHistory ? ("paycheck.history", "This paycheck is from before OpenBook, so its stub came from your old payroll service.") : null);
    }

    public Task<RenderedForm> RenderAsync(EmailSource source, Guid? designId, CancellationToken ct) => stubs.RenderAsync(source.Id, ct);

    public Task<string?> PayLinkAsync(EmailSource source, CancellationToken ct) => Task.FromResult<string?>(null);

    public Task<AuditRecord?> SentAsync(EmailSource source, string recipients, string title, CancellationToken ct) => Task.FromResult<AuditRecord?>(null);
}
