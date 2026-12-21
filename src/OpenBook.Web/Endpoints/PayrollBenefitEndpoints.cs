using System.Globalization;
using OpenBook.Application.Payroll;
using OpenBook.Domain.Common;
using OpenBook.Domain.Payroll;

namespace OpenBook.Web.Endpoints;

/// <summary>
/// Posts from an employee's Deductions and tips page (L10 P6): their deductions and the employer's contributions, and
/// their tipped occupation code; and payroll settings' choice to show the cost of health coverage on W-2s. Who may post
/// is <c>AccessRules</c> (<c>/payroll</c>: accountant, in the payroll area).
/// </summary>
public static class PayrollBenefitEndpoints
{
    public static IEndpointRouteBuilder MapPayrollBenefitEndpoints(this IEndpointRouteBuilder app)
    {
        // Fields: benefitId (blank adds one), kind, method, value, matchUpTo, description, startsOn, endsOn, hsaFamily.
        app.MapPost("/payroll/employees/{id:guid}/deductions", async (Guid id, IFormCollection form, PayrollBenefitService benefits, CancellationToken ct) =>
        {
            var benefitId = Guid.TryParse(form["benefitId"], out var b) ? b : (Guid?)null;
            try
            {
                var kind = Enum.TryParse<PayLineKind>(form["kind"], out var k) && Enum.IsDefined(k) ? k
                    : throw new DomainException("benefit.kind", "Choose a deduction or an employer contribution.");
                var method = Enum.TryParse<BenefitMethod>(form["method"], out var m) && Enum.IsDefined(m) ? m
                    : throw new DomainException("benefit.method", "Choose how the amount is worked out.");
                var value = FormNumbers.Number(form["value"]) ?? throw new DomainException("benefit.amount", "Enter the amount or percent.");
                await benefits.SaveAsync(id, benefitId, new EmployeeBenefitCommand(kind, method, value,
                    method == BenefitMethod.MatchOfDeferral ? FormNumbers.Number(form["matchUpTo"]) : null, form["description"],
                    Date(form["startsOn"]), Date(form["endsOn"]), form["hsaFamily"] == "true"), ct);
                return Results.Redirect($"/payroll/employees/{id}/deductions?saved=1");
            }
            catch (DomainException ex)
            {
                return Back($"/payroll/employees/{id}/deductions{(benefitId is { } edit ? $"?edit={edit}" : "")}", ex.Message, "#benefit-form");
            }
        }).RequireAuthorization();

        app.MapPost("/payroll/deductions/{id:guid}/remove", async (Guid id, IFormCollection form, PayrollBenefitService benefits, CancellationToken ct) =>
        {
            var employeeId = (await benefits.GetAsync(id, ct))?.EmployeeId;
            try
            {
                await benefits.RemoveAsync(id, ct);
                return Results.Redirect($"/payroll/employees/{employeeId}/deductions?saved=1");
            }
            catch (DomainException ex)
            {
                return Back(employeeId is null ? "/payroll/employees" : $"/payroll/employees/{employeeId}/deductions", ex.Message);
            }
        }).RequireAuthorization();

        // Fields: code (blank clears it).
        app.MapPost("/payroll/employees/{id:guid}/tip-occupation", async (Guid id, IFormCollection form, PayrollBenefitService benefits, CancellationToken ct) =>
        {
            try
            {
                await benefits.SetTipOccupationAsync(id, form["code"], ct);
                return Results.Redirect($"/payroll/employees/{id}/deductions?saved=1#tips");
            }
            catch (DomainException ex)
            {
                return Back($"/payroll/employees/{id}/deductions", ex.Message, "#tips");
            }
        }).RequireAuthorization();

        // Fields: report (true shows box 12 DD).
        app.MapPost("/payroll/settings/health-coverage", async (IFormCollection form, PayrollBenefitService benefits, CancellationToken ct) =>
        {
            try
            {
                await benefits.SetReportHealthCoverageAsync(form["report"] == "true", ct);
                return Results.Redirect("/payroll/settings?saved=1#health-coverage");
            }
            catch (DomainException ex)
            {
                return Back("/payroll/settings", ex.Message, "#health-coverage");
            }
        }).RequireAuthorization();

        // L10 P7: the company's figures for a state with no income tax; L10 P9: and a state with income tax's withholding
        // (withholdingPayer: Monthly, Semiweekly or Quarterly; withholdingNumber).
        app.MapPost("/payroll/settings/state", async (IFormCollection form, PayrollService payroll, CancellationToken ct) =>
        {
            var state = form["state"].ToString();
            try
            {
                int? year = int.TryParse(form["rateYear"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var y) ? y : null;
                await payroll.SetStateAsync(state, FormNumbers.Number(form["ratePercent"]), year, FormNumbers.Number(form["assessmentPercent"]), form["accountNumber"],
                    form["largeEmployer"] == "true",
                    Enum.TryParse<StatePayer>(form["withholdingPayer"], out var payer) && Enum.IsDefined(payer) ? (payer, form["withholdingNumber"].ToString()) : null, ct);
                return Results.Redirect($"/payroll/settings?saved=1#state-{Uri.EscapeDataString(state)}");
            }
            catch (DomainException ex)
            {
                return Back("/payroll/settings", ex.Message, "#states");
            }
        }).RequireAuthorization();

        return app;
    }

    private static DateOnly? Date(string? value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    private static IResult Back(string path, string error, string fragment = "") =>
        Results.Redirect($"{path}{(path.Contains('?', StringComparison.Ordinal) ? '&' : '?')}error={Uri.EscapeDataString(error)}{fragment}");
}
