using System.Globalization;
using Microsoft.Net.Http.Headers;
using OpenBook.Application.Forms;
using OpenBook.Application.Payroll;
using OpenBook.Domain.Common;
using OpenBook.Domain.Payroll;

namespace OpenBook.Web.Endpoints;

/// <summary>
/// Form posts from the payroll pages (L10 P1/P2). Each binds the whole form, so the antiforgery check runs; who may post is
/// <c>AccessRules</c> (<c>/payroll</c>: accountant, in the payroll area).
/// </summary>
public static class PayrollEndpoints
{
    public static IEndpointRouteBuilder MapPayrollEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/payroll/turn-on", async (IFormCollection _, PayrollService payroll, CancellationToken ct) =>
        {
            await payroll.SetOnAsync(true, ct);
            return Results.Redirect("/payroll?on=1");
        }).RequireAuthorization();

        app.MapPost("/payroll/turn-off", async (IFormCollection _, PayrollService payroll, CancellationToken ct) =>
        {
            await payroll.SetOnAsync(false, ct);
            return Results.Redirect("/payroll");
        }).RequireAuthorization();

        // Fields: sutaPercent, sutaYear, workweekStart.
        app.MapPost("/payroll/settings", async (IFormCollection form, PayrollService payroll, CancellationToken ct) =>
        {
            try
            {
                // The workweek has a form of its own.
                if (!form.ContainsKey("sutaPercent") && form.ContainsKey("workweekStart"))
                {
                    await payroll.SetWorkweekAsync(Enum.TryParse<DayOfWeek>(form["workweekStart"], out var workweek) ? workweek : (DayOfWeek)(-1), ct);
                    return Results.Redirect("/payroll/settings?saved=1");
                }

                var percent = FormNumbers.Number(form["sutaPercent"]) ?? throw new DomainException("payroll.suta_rate", "Enter Georgia's unemployment rate from your DOL-626 notice.");
                await payroll.SetSutaAsync(percent, int.TryParse(form["sutaYear"], out var year) ? year : null, ct);
                return Results.Redirect("/payroll/settings?saved=1");
            }
            catch (DomainException ex)
            {
                return Back("/payroll/settings", ex.Message);
            }
        }).RequireAuthorization();

        // Fields: futaExempt, seasonal, wagesStoppedOn.
        app.MapPost("/payroll/settings/employer", async (IFormCollection form, PayrollService payroll, CancellationToken ct) =>
        {
            try
            {
                await payroll.SetEmployerFactsAsync(form["futaExempt"] == "true", form["seasonal"] == "true", Date(form["wagesStoppedOn"]), ct);
                return Results.Redirect("/payroll/settings?saved=1");
            }
            catch (DomainException ex)
            {
                return Back("/payroll/settings", ex.Message, "#employer");
            }
        }).RequireAuthorization();

        // Fields: accepted ("true", or "false" to take it back).
        app.MapPost("/payroll/compare", async (IFormCollection form, PayCompare compare, CancellationToken ct) =>
        {
            try
            {
                await compare.SetComparedAsync(form["accepted"] == "true", ct);
                return Results.Redirect("/payroll/compare?saved=1");
            }
            catch (DomainException ex)
            {
                return Back("/payroll/compare", ex.Message);
            }
        }).RequireAuthorization();

        app.MapPost("/payroll/employees", async (IFormCollection form, PayrollService payroll, CancellationToken ct) =>
        {
            try
            {
                var employee = await payroll.CreateEmployeeAsync(Details(form), form["ssn"], W4(form), G4(form), StateW4(form), ct);
                return Results.Redirect($"/payroll/employees/{employee.Id}?saved=1");
            }
            catch (DomainException ex)
            {
                return Back("/payroll/employees/new", ex.Message);
            }
        }).RequireAuthorization();

        app.MapPost("/payroll/employees/{id:guid}", async (Guid id, IFormCollection form, PayrollService payroll, CancellationToken ct) =>
        {
            try
            {
                await payroll.UpdateEmployeeAsync(id, Details(form), form["ssn"], W4(form), G4(form), StateW4(form), ct);
                return Results.Redirect($"/payroll/employees/{id}?saved=1");
            }
            catch (DomainException ex)
            {
                return Back($"/payroll/employees/{id}", ex.Message);
            }
        }).RequireAuthorization();

        app.MapPost("/payroll/paychecks", async (IFormCollection form, PayrollService payroll, CancellationToken ct) =>
        {
            var employeeId = Guid.TryParse(form["employeeId"], out var e) ? e : Guid.Empty;
            try
            {
                var paycheck = await payroll.CreateDraftAsync(Draft(form, employeeId), ct);
                return Results.Redirect($"/payroll/paychecks/{paycheck.Id}");
            }
            catch (DomainException ex)
            {
                return Back($"/payroll/paychecks/new?employee={employeeId}", ex.Message);
            }
        }).RequireAuthorization();

        app.MapPost("/payroll/paychecks/{id:guid}", async (Guid id, IFormCollection form, PayrollService payroll, CancellationToken ct) =>
        {
            try
            {
                var existing = await payroll.GetPaycheckAsync(id, ct) ?? throw new EntityNotFoundException(PayrollService.PaycheckEntity, id);
                await payroll.UpdateDraftAsync(id, Draft(form, existing.Paycheck.EmployeeId) with { IsHistory = existing.Paycheck.IsHistory }, ct);
                // A pay run's paycheck goes back to the run's review screen.
                return Results.Redirect(existing.Paycheck.PayRunId is { } run ? $"/payroll/runs/{run}?saved=1" : $"/payroll/paychecks/{id}?saved=1");
            }
            catch (DomainException ex)
            {
                return Back($"/payroll/paychecks/{id}", ex.Message, "#change");
            }
        }).RequireAuthorization();

        // Fields: bankAccountId, checkNumber.
        app.MapPost("/payroll/paychecks/{id:guid}/approve", async (Guid id, IFormCollection form, PayrollService payroll, CancellationToken ct) =>
        {
            try
            {
                await payroll.ApproveAsync(id, Guid.TryParse(form["bankAccountId"], out var bank) ? bank : null, form["checkNumber"], ct);
                return Results.Redirect($"/payroll/paychecks/{id}?approved=1");
            }
            catch (DomainException ex)
            {
                return Back($"/payroll/paychecks/{id}", ex.Message, "#approve");
            }
        }).RequireAuthorization();

        // Fields: reason.
        app.MapPost("/payroll/paychecks/{id:guid}/void", async (Guid id, IFormCollection form, PayrollService payroll, CancellationToken ct) =>
        {
            try
            {
                await payroll.VoidAsync(id, form["reason"], ct);
                return Results.Redirect($"/payroll/paychecks/{id}?voided=1");
            }
            catch (DomainException ex)
            {
                return Back($"/payroll/paychecks/{id}", ex.Message);
            }
        }).RequireAuthorization();

        MapRuns(app);
        MapStubs(app);
        return app;
    }

    /// <summary>Pay runs (L10 P3): start, work out again, discard and approve all; posts redirect to the run.</summary>
    private static void MapRuns(IEndpointRouteBuilder app)
    {
        // Fields: frequency, periodStart, periodEnd, payDate, memo.
        app.MapPost("/payroll/runs", async (IFormCollection form, PayRunService runs, CancellationToken ct) =>
        {
            var frequency = Enum.TryParse<PayFrequency>(form["frequency"], out var f) && Enum.IsDefined(f) ? f : (PayFrequency?)null;
            try
            {
                var run = await runs.StartAsync(new PayRunCommand(
                    frequency ?? throw new DomainException("payrun.frequency", "Choose the pay schedule."),
                    Date(form["periodStart"]) ?? throw new DomainException("payrun.period", "Enter the pay period's first day."),
                    Date(form["periodEnd"]) ?? throw new DomainException("payrun.period", "Enter the pay period's last day."),
                    Date(form["payDate"]) ?? throw new DomainException("payrun.pay_date", "Enter the pay date."),
                    form["memo"]), ct);
                return Results.Redirect($"/payroll/runs/{run.Id}");
            }
            catch (DomainException ex)
            {
                return Back($"/payroll/runs/new{(frequency is { } chosen ? $"?schedule={chosen}" : "")}", ex.Message);
            }
        }).RequireAuthorization();

        app.MapPost("/payroll/runs/{id:guid}/refresh", async (Guid id, IFormCollection _, PayRunService runs, CancellationToken ct) =>
        {
            try
            {
                await runs.RefreshAsync(id, ct);
                return Results.Redirect($"/payroll/runs/{id}?saved=1");
            }
            catch (DomainException ex)
            {
                return Back($"/payroll/runs/{id}", ex.Message);
            }
        }).RequireAuthorization();

        // Fields: paycheckId.
        app.MapPost("/payroll/runs/{id:guid}/remove", async (Guid id, IFormCollection form, PayRunService runs, CancellationToken ct) =>
        {
            try
            {
                await runs.RemoveLineAsync(id, Guid.TryParse(form["paycheckId"], out var paycheck) ? paycheck : Guid.Empty, ct);
                return Results.Redirect($"/payroll/runs/{id}?removed=1");
            }
            catch (DomainException ex)
            {
                return Back($"/payroll/runs/{id}", ex.Message);
            }
        }).RequireAuthorization();

        app.MapPost("/payroll/runs/{id:guid}/discard", async (Guid id, IFormCollection _, PayRunService runs, CancellationToken ct) =>
        {
            try
            {
                await runs.DiscardAsync(id, ct);
                return Results.Redirect("/payroll/runs?discarded=1");
            }
            catch (DomainException ex)
            {
                return Back($"/payroll/runs/{id}", ex.Message);
            }
        }).RequireAuthorization();

        // Fields: bankAccountId.
        app.MapPost("/payroll/runs/{id:guid}/approve", async (Guid id, IFormCollection form, PayRunService runs, CancellationToken ct) =>
        {
            try
            {
                await runs.ApproveAllAsync(id, Guid.TryParse(form["bankAccountId"], out var bank) ? bank : null, ct);
                return Results.Redirect($"/payroll/runs/{id}?approved=1");
            }
            catch (DomainException ex)
            {
                return Back($"/payroll/runs/{id}", ex.Message, "#approve");
            }
        }).RequireAuthorization();
    }

    /// <summary>Checks and pay stubs: printed as PDFs, and stubs emailed only when someone presses Email.</summary>
    private static void MapStubs(IEndpointRouteBuilder app)
    {
        // Fields: firstNumber. Every approved paycheck on the run paid by check, by employee.
        app.MapPost("/payroll/runs/{id:guid}/checks", async (Guid id, IFormCollection form, HttpContext http, PayStubs stubs, CancellationToken ct) =>
        {
            try
            {
                var paychecks = (await stubs.ApprovedOnAsync(id, ct)).Where(p => !p.IsHistory && !p.ByDirectDeposit).Select(p => p.Id).ToList();
                if (paychecks.Count == 0)
                    return Back($"/payroll/runs/{id}", "Every paycheck on this run is paid by direct deposit, so there are no checks to print.");
                return Pdf(http, await stubs.PrintChecksAsync(paychecks, form["firstNumber"], ct));
            }
            catch (DomainException ex)
            {
                return Back($"/payroll/runs/{id}", ex.Message);
            }
        }).RequireAuthorization();

        // Fields: firstNumber.
        app.MapPost("/payroll/paychecks/{id:guid}/check", async (Guid id, IFormCollection form, HttpContext http, PayStubs stubs, CancellationToken ct) =>
        {
            try
            {
                return Pdf(http, await stubs.PrintChecksAsync([id], form["firstNumber"], ct));
            }
            catch (DomainException ex)
            {
                return Back($"/payroll/paychecks/{id}", ex.Message);
            }
        }).RequireAuthorization();

        app.MapGet("/payroll/paychecks/{id:guid}/stub", async (Guid id, HttpContext http, PayStubs stubs, CancellationToken ct) =>
        {
            try
            {
                var stub = await stubs.RenderAsync(id, ct);
                return Pdf(http, new PrintedPaychecks(stub.FileName, stub.Pdf, 1));
            }
            catch (DomainException ex)
            {
                return Back($"/payroll/paychecks/{id}", ex.Message);
            }
        }).RequireAuthorization();

        app.MapGet("/payroll/runs/{id:guid}/stubs", async (Guid id, HttpContext http, PayStubs stubs, CancellationToken ct) =>
        {
            try
            {
                var printed = await stubs.RenderRunAsync(id, ct);
                return Pdf(http, new PrintedPaychecks(printed.FileName, printed.Pdf, 0));
            }
            catch (DomainException ex)
            {
                return Back($"/payroll/runs/{id}", ex.Message);
            }
        }).RequireAuthorization();

        // Emails each employee on the run with an address their stub, with the usual message; only on this press.
        app.MapPost("/payroll/runs/{id:guid}/email", async (Guid id, IFormCollection _, PayStubs stubs, EmailService email, CancellationToken ct) =>
        {
            try
            {
                var sources = (await stubs.ApprovedOnAsync(id, ct)).Where(p => !p.IsHistory).Select(p => new EmailSource(Domain.Email.EmailKind.PayStub, p.Id)).ToList();
                var result = await email.SendEachAsync(sources, ct);
                var summary = new List<string> { $"sent={result.Sent.Count}" };
                if (result.NoEmail.Count > 0)
                    summary.Add($"noEmail={Uri.EscapeDataString(string.Join(", ", result.NoEmail))}");
                if (result.Failed.Count > 0)
                    summary.Add($"failed={Uri.EscapeDataString(string.Join("; ", result.Failed.Select(f => $"{f.Name}: {f.Reason}")))}");
                if (result.AlreadySent is { Count: > 0 } already)
                    summary.Add($"already={Uri.EscapeDataString(string.Join(", ", already))}");
                return Results.Redirect($"/payroll/runs/{id}?{string.Join('&', summary)}#stubs");
            }
            catch (DomainException ex)
            {
                return Back($"/payroll/runs/{id}", ex.Message, "#stubs");
            }
        }).RequireAuthorization();
    }

    private static IResult Pdf(HttpContext http, PrintedPaychecks printed)
    {
        http.Response.Headers.ContentDisposition = new ContentDispositionHeaderValue("inline") { FileNameStar = printed.FileName }.ToString();
        return Results.File(printed.Pdf, "application/pdf");
    }

    /// <summary>The taxes a paycheck form can type over the calculation, by field name <c>typed:Kind</c>.</summary>
    internal static readonly PayLineKind[] TypedKinds =
    [
        PayLineKind.FederalIncomeTax, PayLineKind.SocialSecurity, PayLineKind.Medicare, PayLineKind.AdditionalMedicare, PayLineKind.GeorgiaIncomeTax,
        PayLineKind.StateIncomeTax, PayLineKind.EmployerSocialSecurity, PayLineKind.EmployerMedicare, PayLineKind.Futa, PayLineKind.GeorgiaSuta, PayLineKind.GeorgiaSutaAssessment,
    ];

    private static PaycheckDraft Draft(IFormCollection form, Guid employeeId)
    {
        var typed = new Dictionary<PayLineKind, decimal>();
        foreach (var kind in TypedKinds.Concat(Enum.GetValues<PayLineKind>().Where(PayLineKinds.IsBenefit)))
        {
            if (FormNumbers.Amount(form[$"typed:{kind}"]) is { } amount)
                typed[kind] = amount;
        }

        var periodStart = Date(form["periodStart"]) ?? throw new DomainException("paycheck.period", "Enter the pay period's first day.");
        var periodEnd = Date(form["periodEnd"]) ?? throw new DomainException("paycheck.period", "Enter the pay period's last day.");
        var payDate = Date(form["payDate"]) ?? throw new DomainException("paycheck.pay_date", "Enter the pay date.");
        // The usual salary the form filled in, left as it was, isn't typed: the one in force for the period is used.
        var salary = FormNumbers.Amount(form["salary"]);
        if (salary is not null && salary == FormNumbers.Amount(form["salaryFilledIn"]))
            salary = null;
        return new PaycheckDraft(employeeId, periodStart, periodEnd, payDate, FormNumbers.Number(form["regularHours"]), FormNumbers.Number(form["overtimeHours"]),
            salary, FormNumbers.Amount(form["bonus"]) ?? 0m, FormNumbers.Amount(form["commission"]) ?? 0m, typed,
            form["history"] == "true", form["memo"], FormNumbers.Amount(form["cashTips"]) ?? 0m, FormNumbers.Amount(form["chargedTips"]) ?? 0m,
            FormNumbers.Amount(form["regularPay"]), FormNumbers.Amount(form["overtimePay"]),
            new TimeOffHours(FormNumbers.Number(form["sickHours"]) ?? 0m, FormNumbers.Number(form["vacationHours"]) ?? 0m, FormNumbers.Number(form["holidayHours"]) ?? 0m));
    }

    private static EmployeeDetails Details(IFormCollection form) => new(
        form["firstName"].ToString(), form["lastName"].ToString(), form["address"],
        Date(form["hireDate"]) ?? throw new DomainException("employee.hire_date", "Enter the hire date."),
        Date(form["endDate"]),
        Enum.TryParse<PayType>(form["payType"], out var payType) ? payType : throw new DomainException("employee.pay_type", "Choose hourly or salary."),
        FormNumbers.Number(form["rate"]) ?? throw new DomainException("employee.rate", "Enter the rate of pay."),
        Enum.TryParse<PayFrequency>(form["frequency"], out var frequency) && Enum.IsDefined(frequency) ? frequency : throw new DomainException("employee.frequency", "Choose how often the employee is paid."),
        form["overtimeExempt"] == "true", FormNumbers.Number(form["defaultHours"]), form["workState"].ToString(), Date(form["birthDate"]),
        Guid.TryParse(form["classId"], out var classId) ? classId : null, form["memo"],
        Guid.TryParse(form["workerId"], out var workerId) ? workerId : null, form["email"], form["jobTitle"], form["caresExempt"] == "true", form["noDailyOvertime"] == "true");

    private static W4Details? W4(IFormCollection form) => form["hasW4"] != "true" ? null : new W4Details(
        Date(form["w4ReceivedOn"]),
        Enum.TryParse<W4Version>(form["w4Version"], out var version) ? version : W4Version.From2020,
        Enum.TryParse<FederalFilingStatus>(form["w4Status"], out var status) ? status : FederalFilingStatus.SingleOrSeparate,
        form["w4Step2"] == "true",
        FormNumbers.Amount(form["w4Step3"]) ?? 0m, FormNumbers.Amount(form["w4Step4a"]) ?? 0m, FormNumbers.Amount(form["w4Step4b"]) ?? 0m,
        FormNumbers.Amount(form["w4Extra"]) ?? 0m,
        int.TryParse(form["w4Allowances"], out var allowances) ? allowances : 0,
        form["w4Exempt"] == "true");

    private static G4Details? G4(IFormCollection form) => form["hasG4"] != "true" ? null : new G4Details(
        Date(form["g4ReceivedOn"]),
        Enum.TryParse<GeorgiaFilingStatus>(form["g4Status"], out var status) ? status : GeorgiaFilingStatus.SingleFiler,
        int.TryParse(form["g4Dependents"], out var dependents) ? dependents : 0,
        int.TryParse(form["g4Additional"], out var additional) ? additional : 0,
        FormNumbers.Amount(form["g4Extra"]) ?? 0m,
        form["g4Exempt"] == "true");

    // L10 P9: a work state with income tax other than Georgia's certificate (NC-4).
    private static StateW4Details? StateW4(IFormCollection form) => form["hasStateW4"] != "true" ? null : new StateW4Details(
        Date(form["stateW4ReceivedOn"]),
        Enum.TryParse<StateFilingStatus>(form["stateW4Status"], out var status) && Enum.IsDefined(status) ? status : StateFilingStatus.SingleFiler,
        int.TryParse(form["stateW4Allowances"], out var allowances) ? allowances : 0,
        FormNumbers.Amount(form["stateW4Extra"]) ?? 0m,
        form["stateW4Exempt"] == "true",
        int.TryParse(form["stateW4Other"], out var other) ? other : 0,
        decimal.TryParse(form["stateW4Percent"], NumberStyles.Number, CultureInfo.InvariantCulture, out var percent) ? percent : null);

    private static DateOnly? Date(string? value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    private static IResult Back(string path, string error, string fragment = "") =>
        Results.Redirect($"{path}{(path.Contains('?', StringComparison.Ordinal) ? '&' : '?')}error={Uri.EscapeDataString(error)}{fragment}");
}
