using System.Globalization;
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

        // Fields: sutaPercent, sutaYear.
        app.MapPost("/payroll/settings", async (IFormCollection form, PayrollService payroll, CancellationToken ct) =>
        {
            try
            {
                var percent = FormNumbers.Number(form["sutaPercent"]) ?? throw new DomainException("payroll.suta_rate", "Enter Georgia's unemployment rate from your DOL-626 notice.");
                await payroll.SetSutaAsync(percent, int.TryParse(form["sutaYear"], out var year) ? year : null, ct);
                return Results.Redirect("/payroll/settings?saved=1");
            }
            catch (DomainException ex)
            {
                return Back("/payroll/settings", ex.Message);
            }
        }).RequireAuthorization();

        app.MapPost("/payroll/employees", async (IFormCollection form, PayrollService payroll, CancellationToken ct) =>
        {
            try
            {
                var employee = await payroll.CreateEmployeeAsync(Details(form), form["ssn"], W4(form), G4(form), ct);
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
                await payroll.UpdateEmployeeAsync(id, Details(form), form["ssn"], W4(form), G4(form), ct);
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
                return Results.Redirect($"/payroll/paychecks/{id}?saved=1");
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

        return app;
    }

    /// <summary>The taxes a paycheck form can type over the calculation, by field name <c>typed:Kind</c>.</summary>
    internal static readonly PayLineKind[] TypedKinds =
    [
        PayLineKind.FederalIncomeTax, PayLineKind.SocialSecurity, PayLineKind.Medicare, PayLineKind.AdditionalMedicare, PayLineKind.GeorgiaIncomeTax,
        PayLineKind.EmployerSocialSecurity, PayLineKind.EmployerMedicare, PayLineKind.Futa, PayLineKind.GeorgiaSuta, PayLineKind.GeorgiaSutaAssessment,
    ];

    private static PaycheckDraft Draft(IFormCollection form, Guid employeeId)
    {
        var typed = new Dictionary<PayLineKind, decimal>();
        foreach (var kind in TypedKinds)
        {
            if (FormNumbers.Amount(form[$"typed:{kind}"]) is { } amount)
                typed[kind] = amount;
        }

        var periodStart = Date(form["periodStart"]) ?? throw new DomainException("paycheck.period", "Enter the pay period's first day.");
        var periodEnd = Date(form["periodEnd"]) ?? throw new DomainException("paycheck.period", "Enter the pay period's last day.");
        var payDate = Date(form["payDate"]) ?? throw new DomainException("paycheck.pay_date", "Enter the pay date.");
        return new PaycheckDraft(employeeId, periodStart, periodEnd, payDate, FormNumbers.Number(form["regularHours"]), FormNumbers.Number(form["overtimeHours"]),
            FormNumbers.Amount(form["salary"]), FormNumbers.Amount(form["bonus"]) ?? 0m, FormNumbers.Amount(form["commission"]) ?? 0m, typed,
            form["history"] == "true", form["memo"]);
    }

    private static EmployeeDetails Details(IFormCollection form) => new(
        form["firstName"].ToString(), form["lastName"].ToString(), form["address"],
        Date(form["hireDate"]) ?? throw new DomainException("employee.hire_date", "Enter the hire date."),
        Date(form["endDate"]),
        Enum.TryParse<PayType>(form["payType"], out var payType) ? payType : throw new DomainException("employee.pay_type", "Choose hourly or salary."),
        FormNumbers.Number(form["rate"]) ?? throw new DomainException("employee.rate", "Enter the rate of pay."),
        Enum.TryParse<PayFrequency>(form["frequency"], out var frequency) && Enum.IsDefined(frequency) ? frequency : throw new DomainException("employee.frequency", "Choose how often the employee is paid."),
        form["overtimeExempt"] == "true", FormNumbers.Number(form["defaultHours"]), form["workState"].ToString(), Date(form["birthDate"]),
        Guid.TryParse(form["classId"], out var classId) ? classId : null, form["memo"]);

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

    private static DateOnly? Date(string? value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    private static IResult Back(string path, string error, string fragment = "") =>
        Results.Redirect($"{path}{(path.Contains('?', StringComparison.Ordinal) ? '&' : '?')}error={Uri.EscapeDataString(error)}{fragment}");
}
