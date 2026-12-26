using System.Globalization;
using OpenBook.Application.Payroll;
using OpenBook.Domain.Common;
using OpenBook.Domain.Payroll;

namespace OpenBook.Web.Endpoints;

/// <summary>
/// Posts from the Time off page and an employee's (2026-12-26): days off, a holiday for everyone, policies, who is on
/// which, and corrections. Who may post is <c>AccessRules</c> (<c>/payroll</c>: accountant, in the payroll area).
/// </summary>
public static class TimeOffEndpoints
{
    public static IEndpointRouteBuilder MapTimeOffEndpoints(this IEndpointRouteBuilder app)
    {
        // Fields: employeeId, kind, from, to (blank for one day), hours, note.
        app.MapPost("/payroll/time-off", async (IFormCollection form, TimeOffService timeOff, CancellationToken ct) =>
        {
            var employee = Guid.TryParse(form["employeeId"], out var id) ? id : (Guid?)null;
            try
            {
                var from = Date(form["from"]) ?? throw new DomainException("time_off.days", "Enter the first day off.");
                await timeOff.RecordAsync(employee ?? throw new DomainException("time_off.employee", "Choose the employee."), Kind(form), from, Date(form["to"]) ?? from,
                    FormNumbers.Number(form["hours"]) ?? throw new DomainException("time_off.hours", "Enter the hours taken."), form["note"], ct);
                return Results.Redirect("/payroll/time-off?saved=1#waiting");
            }
            catch (DomainException ex)
            {
                return Back($"/payroll/time-off{(employee is null ? "" : $"?employee={employee}")}", ex.Message, "#record");
            }
        }).RequireAuthorization();

        // Fields: date, hours, note.
        app.MapPost("/payroll/time-off/holiday", async (IFormCollection form, TimeOffService timeOff, CancellationToken ct) =>
        {
            try
            {
                var count = await timeOff.RecordHolidayAsync(Date(form["date"]) ?? throw new DomainException("time_off.days", "Enter the holiday's date."),
                    FormNumbers.Number(form["hours"]) ?? throw new DomainException("time_off.hours", "Enter the hours paid."), form["note"], ct);
                return Results.Redirect($"/payroll/time-off?holiday={count.ToString(CultureInfo.InvariantCulture)}#waiting");
            }
            catch (DomainException ex)
            {
                return Back("/payroll/time-off", ex.Message, "#holiday");
            }
        }).RequireAuthorization();

        app.MapPost("/payroll/time-off/{id:guid}/remove", async (Guid id, IFormCollection _, TimeOffService timeOff, CancellationToken ct) =>
        {
            try
            {
                await timeOff.RemoveAsync(id, ct);
                return Results.Redirect("/payroll/time-off?saved=1#waiting");
            }
            catch (DomainException ex)
            {
                return Back("/payroll/time-off", ex.Message);
            }
        }).RequireAuthorization();

        // Fields: policyId (blank adds one), name, kind, earning, hoursWorkedFor, hoursGiven, yearlyMax, carryoverMax, balanceMax, waitingDays, everyone, retired.
        app.MapPost("/payroll/time-off/policies", async (IFormCollection form, TimeOffService timeOff, CancellationToken ct) =>
        {
            var policyId = Guid.TryParse(form["policyId"], out var p) ? p : (Guid?)null;
            try
            {
                var earning = Enum.TryParse<TimeOffEarning>(form["earning"], out var e) && Enum.IsDefined(e) ? e : throw new DomainException("time_off.earning", "Choose how the hours are earned.");
                var waiting = form["waitingDays"].ToString().Trim() is { Length: > 0 } days
                    ? int.TryParse(days, NumberStyles.None, CultureInfo.InvariantCulture, out var w) ? w : throw new DomainException("time_off.waiting", "The wait before it can be used is 0 to 366 days.") : 0;
                await timeOff.SavePolicyAsync(policyId, new TimeOffPolicyCommand(form["name"], Kind(form), earning, FormNumbers.Number(form["hoursWorkedFor"]),
                    FormNumbers.Number(form["hoursGiven"]), FormNumbers.Number(form["yearlyMax"]), FormNumbers.Number(form["carryoverMax"]), FormNumbers.Number(form["balanceMax"]),
                    waiting, form["retired"] != "true"), form["everyone"] == "true", ct);
                return Results.Redirect("/payroll/time-off?saved=1#policies");
            }
            catch (DomainException ex)
            {
                return Back($"/payroll/time-off{(policyId is null ? "" : $"?edit={policyId}")}", ex.Message, "#policy-form");
            }
        }).RequireAuthorization();

        // Fields: kind, policyId (blank for none), startsOn, opening.
        app.MapPost("/payroll/employees/{id:guid}/time-off", async (Guid id, IFormCollection form, TimeOffService timeOff, CancellationToken ct) =>
        {
            try
            {
                await timeOff.SetPlaceAsync(id, Kind(form), Guid.TryParse(form["policyId"], out var policy) ? policy : null,
                    Date(form["startsOn"]) ?? throw new DomainException("time_off.starts", "Enter the day the balance starts from."), FormNumbers.Number(form["opening"]) ?? 0m, ct);
                return Results.Redirect($"/payroll/employees/{id}/time-off?saved=1");
            }
            catch (DomainException ex)
            {
                return Back($"/payroll/employees/{id}/time-off", ex.Message);
            }
        }).RequireAuthorization();

        // Fields: kind, way (add or take), hours, date, note.
        app.MapPost("/payroll/employees/{id:guid}/time-off/correct", async (Guid id, IFormCollection form, TimeOffService timeOff, CancellationToken ct) =>
        {
            try
            {
                var hours = FormNumbers.Number(form["hours"]) is > 0m and { } typed ? typed : throw new DomainException("time_off.correction", "Enter the hours to add or take off.");
                await timeOff.CorrectAsync(id, Kind(form), Date(form["date"]) ?? throw new DomainException("time_off.correction_date", "Enter the correction's date."),
                    form["way"] == "take" ? -hours : hours, form["note"], ct);
                return Results.Redirect($"/payroll/employees/{id}/time-off?saved=1");
            }
            catch (DomainException ex)
            {
                return Back($"/payroll/employees/{id}/time-off", ex.Message);
            }
        }).RequireAuthorization();

        return app;
    }

    private static TimeOffKind Kind(IFormCollection form) =>
        Enum.TryParse<TimeOffKind>(form["kind"], out var kind) && Enum.IsDefined(kind) ? kind : throw new DomainException("time_off.kind", "Choose the kind of time off.");

    private static DateOnly? Date(string? value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    private static IResult Back(string path, string error, string fragment = "") =>
        Results.Redirect($"{path}{(path.Contains('?', StringComparison.Ordinal) ? '&' : '?')}error={Uri.EscapeDataString(error)}{fragment}");
}
