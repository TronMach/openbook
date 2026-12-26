using System.Globalization;
using Microsoft.Net.Http.Headers;
using OpenBook.Application.Payroll;
using OpenBook.Domain.Common;
using OpenBook.Domain.Payroll;

namespace OpenBook.Web.Endpoints;

/// <summary>
/// Posts and files from payroll's year-end page (L10 P4b): the W-2 file's details, employees' consent to electronic W-2s,
/// filing notes, the filled 940 and W-2 copies, the W-2 file and the G-1003 line, and emailing W-2s. Who may post or
/// download is <c>AccessRules</c> (<c>/payroll</c>: accountant, in the payroll area).
/// </summary>
public static class PayrollYearEndpoints
{
    public static IEndpointRouteBuilder MapPayrollYearEndpoints(this IEndpointRouteBuilder app)
    {
        // Fields: contactName, contactPhone, contactEmail, bsoUserId, kindOfEmployer, back (a year page).
        app.MapPost("/payroll/settings/w2", async (IFormCollection form, PayrollYearService years, CancellationToken ct) =>
        {
            var back = Back(form["back"], "/payroll/settings");
            try
            {
                var kind = form["kindOfEmployer"].ToString();
                await years.SetW2DetailsAsync(form["contactName"], form["contactPhone"], form["contactEmail"], form["bsoUserId"], kind.Length == 1 ? kind[0] : '?', ct);
                return Results.Redirect($"{back}?saved=1#w2-file");
            }
            catch (DomainException ex)
            {
                return Error(back, ex.Message, "#w2-file");
            }
        }).RequireAuthorization();

        // Fields: consentOn (blank clears it).
        app.MapPost("/payroll/employees/{id:guid}/w2-consent", async (Guid id, IFormCollection form, PayrollYearService years, CancellationToken ct) =>
        {
            try
            {
                await years.SetW2ConsentAsync(id, Date(form["consentOn"]), ct);
                return Results.Redirect($"/payroll/employees/{id}?saved=1#w2-consent");
            }
            catch (DomainException ex)
            {
                return Error($"/payroll/employees/{id}", ex.Message, "#w2-consent");
            }
        }).RequireAuthorization();

        // Fields: form, filedOn, reference, outside, amountReported.
        app.MapPost("/payroll/years/{year:int}/filed", async (int year, IFormCollection form, PayrollYearService years, CancellationToken ct) =>
        {
            var back = $"/payroll/years/{year}";
            try
            {
                var which = Enum.TryParse<PayrollForm>(form["form"], out var f) && Enum.IsDefined(f) ? f : throw new DomainException("payrollfiling.form", "Choose the form that was filed.");
                await years.MarkFiledAsync(year, which,
                    Date(form["filedOn"]) ?? throw new DomainException("payrollfiling.filed_on", "Enter the day it was filed."),
                    form["outside"] == "true", form["reference"], FormNumbers.Amount(form["amountReported"]), ct);
                return Results.Redirect($"{back}?filed=1");
            }
            catch (DomainException ex)
            {
                return Error(back, ex.Message);
            }
        }).RequireAuthorization();

        // A post that takes nothing from its form still binds it, so the antiforgery token is checked.
        app.MapPost("/payroll/years/{year:int}/email-w2s", async (int year, IFormCollection _, PayrollYearService years, CancellationToken ct) =>
        {
            var back = $"/payroll/years/{year}";
            try
            {
                var run = await years.EmailW2sAsync(year, ct);
                var query = $"?emailed={run.Sent}&paper={run.OnPaper.Count}&noemail={Uri.EscapeDataString(string.Join(", ", run.NoEmail))}" +
                    $"&failed={Uri.EscapeDataString(string.Join("; ", run.Failed))}";
                return Results.Redirect($"{back}{query}#copies");
            }
            catch (DomainException ex)
            {
                return Error(back, ex.Message, "#copies");
            }
        }).RequireAuthorization();

        app.MapGet("/payroll/years/{year:int}/940.pdf", (int year, HttpContext http, PayrollYearService years, CancellationToken ct) =>
            Pdf(http, $"/payroll/years/{year}", "#940", () => years.Form940PdfAsync(year, ct))).RequireAuthorization();

        app.MapGet("/payroll/years/{year:int}/w2-copies.pdf", (int year, HttpContext http, PayrollYearService years, CancellationToken ct) =>
            Pdf(http, $"/payroll/years/{year}", "#copies", () => years.W2CopiesAsync(year, null, ct))).RequireAuthorization();

        app.MapGet("/payroll/years/{year:int}/w2/{employeeId:guid}.pdf", (int year, Guid employeeId, HttpContext http, PayrollYearService years, CancellationToken ct) =>
            Pdf(http, $"/payroll/years/{year}", "#copies", () => years.W2CopiesAsync(year, employeeId, ct))).RequireAuthorization();

        app.MapGet("/payroll/years/{year:int}/w2.txt", async (int year, PayrollYearService years, CancellationToken ct) =>
        {
            try
            {
                var (name, content) = await years.W2FileAsync(year, ct);
                return Results.File(content, "text/plain", name);
            }
            catch (DomainException ex)
            {
                return Error($"/payroll/years/{year}", ex.Message, "#w2-file");
            }
        }).RequireAuthorization();

        // The 940 as IRS e-file data (L10 P8). Query: refund=true sends an overpayment back.
        app.MapGet("/payroll/years/{year:int}/940.xml", async (int year, bool? refund, PayrollEfileService efile, CancellationToken ct) =>
        {
            try
            {
                var (name, content) = await efile.File940Async(year, refund == true, ct);
                return Results.File(content, "application/xml", name);
            }
            catch (DomainException ex)
            {
                return Error($"/payroll/years/{year}", ex.Message, "#efile");
            }
        }).RequireAuthorization();

        // The return packed for the IRS with its signed Form 8453-EMP. Fields: signed (a PDF), refund, file (package, or transmission: what the IRS's page takes).
        app.MapPost("/payroll/years/{year:int}/940-package", async (int year, IFormCollection form, PayrollEfileService efile, CancellationToken ct) =>
        {
            try
            {
                if (form.Files["signed"] is not { Length: > 0 and <= OpenBook.Domain.Payroll.MefPackage.MaxSignatureBytes } file)
                    throw new DomainException("efile.signature_required", "Choose the signed Form 8453-EMP: a PDF of up to 10 MB.");
                using var memory = new MemoryStream();
                await file.CopyToAsync(memory, ct);
                var signed = memory.ToArray();
                var (name, content) = await efile.Package940Async(year, form["refund"] == "true", signed, form["file"] == "transmission", ct);
                return Results.File(content, "application/octet-stream", name);
            }
            catch (DomainException ex)
            {
                return Error($"/payroll/years/{year}", ex.Message, "#efile");
            }
        }).RequireAuthorization().WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(OpenBook.Domain.Payroll.MefPackage.MaxSignatureBytes * 2));

        // L10 P9: a state with income tax other than Georgia's W-2 file (North Carolina's eNC3 W2REPORT.txt).
        app.MapGet("/payroll/years/{year:int}/w2-{state:alpha:length(2)}.txt", async (int year, string state, PayrollYearService years, CancellationToken ct) =>
        {
            try
            {
                var (name, content) = await years.StateW2FileAsync(year, state.ToUpperInvariant(), ct);
                return Results.File(content, "text/plain", name);
            }
            catch (DomainException ex)
            {
                return Error($"/payroll/years/{year}", ex.Message, $"#state-{state.ToUpperInvariant()}");
            }
        }).RequireAuthorization();

        app.MapGet("/payroll/years/{year:int}/g1003.csv", async (int year, PayrollYearService years, CancellationToken ct) =>
        {
            try
            {
                var (name, content) = await years.G1003FileAsync(year, ct);
                return Results.File(content, "text/csv", name);
            }
            catch (DomainException ex)
            {
                return Error($"/payroll/years/{year}", ex.Message, "#g1003");
            }
        }).RequireAuthorization();

        return app;
    }

    private static async Task<IResult> Pdf(HttpContext http, string back, string fragment, Func<Task<(string FileName, byte[] Content)>> make)
    {
        try
        {
            var (name, content) = await make();
            http.Response.Headers.ContentDisposition = new ContentDispositionHeaderValue("inline") { FileNameStar = name }.ToString();
            return Results.File(content, "application/pdf");
        }
        catch (DomainException ex)
        {
            return Error(back, ex.Message, fragment);
        }
    }

    private static string Back(string? path, string fallback) =>
        Security.AccessRules.LocalPath(path) is { } local && local.StartsWith("/payroll", StringComparison.Ordinal) && local.IndexOfAny(['?', '#']) < 0 ? local : fallback;

    private static DateOnly? Date(string? value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    private static IResult Error(string path, string error, string fragment = "") =>
        Results.Redirect($"{path}?error={Uri.EscapeDataString(error)}{fragment}");
}
