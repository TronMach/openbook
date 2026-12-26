using System.Globalization;
using Microsoft.Net.Http.Headers;
using OpenBook.Application.Forms;
using OpenBook.Application.Payroll;
using OpenBook.Domain.Common;
using OpenBook.Domain.Payroll;

namespace OpenBook.Web.Endpoints;

/// <summary>
/// Posts and files from payroll's quarterly pages (L10 P4a): deposit schedules, payments to the agencies, filing notes, the
/// filled 941, its IRS e-file data and the DOL-4 wage file, and new hire reports. Who may post or download is <c>AccessRules</c> (<c>/payroll</c>:
/// accountant, in the payroll area).
/// </summary>
public static class PayrollQuarterEndpoints
{
    public static IEndpointRouteBuilder MapPayrollQuarterEndpoints(this IEndpointRouteBuilder app)
    {
        // Fields: federalSchedule, georgiaPayer, georgiaWithholdingId, georgiaDolAccount.
        app.MapPost("/payroll/settings/filing", async (IFormCollection form, PayrollQuarterService quarters, CancellationToken ct) =>
        {
            try
            {
                await quarters.SetFilingDetailsAsync(
                    Enum.TryParse<DepositSchedule>(form["federalSchedule"], out var federal) ? federal : (DepositSchedule)(-1),
                    Enum.TryParse<GeorgiaPayer>(form["georgiaPayer"], out var georgia) ? georgia : (GeorgiaPayer)(-1),
                    form["georgiaWithholdingId"], form["georgiaDolAccount"], ct);
                return Results.Redirect("/payroll/settings?saved=1#filing");
            }
            catch (DomainException ex)
            {
                return Back("/payroll/settings", ex.Message, "#filing");
            }
        }).RequireAuthorization();

        // IRS e-file details (L10 P8). Fields: nameControl, softwareId, signerName, signerTitle, signerPhone, efin, etin.
        app.MapPost("/payroll/settings/efile", async (IFormCollection form, PayrollEfileService efile, CancellationToken ct) =>
        {
            try
            {
                await efile.SetEfileDetailsAsync(form["nameControl"], form["softwareId"], form["signerName"], form["signerTitle"], form["signerPhone"], form["efin"], form["etin"], ct);
                return Results.Redirect("/payroll/settings?saved=1#efile");
            }
            catch (DomainException ex)
            {
                return Back("/payroll/settings", ex.Message, "#efile");
            }
        }).RequireAuthorization();

        // Fields: agency, periodStart, periodEnd, date, amount, bankAccountId, outside, reference, memo.
        app.MapPost("/payroll/payments", async (IFormCollection form, PayrollQuarterService quarters, CancellationToken ct) =>
        {
            try
            {
                var agency = Enum.TryParse<PayrollAgency>(form["agency"], out var a) && Enum.IsDefined(a)
                    ? a : throw new DomainException("payrollpayment.agency", "Choose who the payment went to.");
                await quarters.RecordPaymentAsync(new RecordPayrollPayment(agency,
                    Date(form["periodStart"]) ?? throw new DomainException("payrollpayment.period", "Enter the first payday the payment is for."),
                    Date(form["periodEnd"]) ?? throw new DomainException("payrollpayment.period", "Enter the last payday the payment is for."),
                    Date(form["date"]) ?? throw new DomainException("payrollpayment.date", "Enter the day it was paid."),
                    FormNumbers.Amount(form["amount"]) ?? throw new DomainException("payrollpayment.amount", "Enter the amount paid."),
                    Guid.TryParse(form["bankAccountId"], out var bank) ? bank : null,
                    form["outside"] == "true", form["reference"], form["memo"]), ct);
                return Results.Redirect("/payroll/liabilities?saved=1");
            }
            catch (DomainException ex)
            {
                return Back("/payroll/liabilities", ex.Message, "#record");
            }
        }).RequireAuthorization();

        app.MapPost("/payroll/payments/{id:guid}/void", async (Guid id, IFormCollection form, PayrollQuarterService quarters, CancellationToken ct) =>
        {
            try
            {
                await quarters.VoidPaymentAsync(id, form["reason"], ct);
                return Results.Redirect("/payroll/liabilities?voided=1#payments");
            }
            catch (DomainException ex)
            {
                return Back("/payroll/liabilities", ex.Message, "#payments");
            }
        }).RequireAuthorization();

        // Fields: form, filedOn, reference, outside, amountReported.
        app.MapPost("/payroll/quarters/{year:int}/{quarter:int}/filed", async (int year, int quarter, IFormCollection form, PayrollQuarterService quarters,
            CancellationToken ct) =>
        {
            var back = $"/payroll/quarters/{year}/{quarter}";
            try
            {
                var which = Enum.TryParse<PayrollForm>(form["form"], out var f) && Enum.IsDefined(f) ? f : throw new DomainException("payrollfiling.form", "Choose the form that was filed.");
                await quarters.MarkFiledAsync(year, quarter, which,
                    Date(form["filedOn"]) ?? throw new DomainException("payrollfiling.filed_on", "Enter the day it was filed."),
                    form["outside"] == "true", form["reference"], FormNumbers.Amount(form["amountReported"]), ct);
                return Results.Redirect($"{back}?filed=1");
            }
            catch (DomainException ex)
            {
                return Back(back, ex.Message);
            }
        }).RequireAuthorization();

        app.MapPost("/payroll/filings/{id:guid}/remove", async (Guid id, IFormCollection form, PayrollQuarterService quarters, CancellationToken ct) =>
        {
            var back = Back(form["back"]);
            try
            {
                await quarters.RemoveFilingAsync(id, ct);
                return Results.Redirect(back);
            }
            catch (DomainException ex)
            {
                return Back(back, ex.Message);
            }
        }).RequireAuthorization();

        app.MapGet("/payroll/quarters/{year:int}/{quarter:int}/941.pdf", async (int year, int quarter, HttpContext http, PayrollQuarterService quarters, CancellationToken ct) =>
        {
            try
            {
                var (name, content) = await quarters.Form941PdfAsync(year, quarter, ct);
                http.Response.Headers.ContentDisposition = new ContentDispositionHeaderValue("inline") { FileNameStar = name }.ToString();
                return Results.File(content, "application/pdf");
            }
            catch (DomainException ex)
            {
                return Back($"/payroll/quarters/{year}/{quarter}", ex.Message);
            }
        }).RequireAuthorization();

        // The 941 as IRS e-file data (L10 P8). Query: refund=true sends an overpayment back.
        app.MapGet("/payroll/quarters/{year:int}/{quarter:int}/941.xml", async (int year, int quarter, bool? refund, PayrollEfileService efile, CancellationToken ct) =>
        {
            try
            {
                var (name, content) = await efile.File941Async(year, quarter, refund == true, ct);
                return Results.File(content, "application/xml", name);
            }
            catch (DomainException ex)
            {
                return Back($"/payroll/quarters/{year}/{quarter}", ex.Message, "#efile");
            }
        }).RequireAuthorization();

        // The return packed for the IRS with its signed Form 8453-EMP. Fields: signed (a PDF), refund, file (package, or transmission: what the IRS's page takes).
        app.MapPost("/payroll/quarters/{year:int}/{quarter:int}/941-package", async (int year, int quarter, IFormCollection form, PayrollEfileService efile, CancellationToken ct) =>
        {
            try
            {
                if (form.Files["signed"] is not { Length: > 0 and <= OpenBook.Domain.Payroll.MefPackage.MaxSignatureBytes } file)
                    throw new DomainException("efile.signature_required", "Choose the signed Form 8453-EMP: a PDF of up to 10 MB.");
                using var memory = new MemoryStream();
                await file.CopyToAsync(memory, ct);
                var signed = memory.ToArray();
                var (name, content) = await efile.Package941Async(year, quarter, form["refund"] == "true", signed, form["file"] == "transmission", ct);
                return Results.File(content, "application/octet-stream", name);
            }
            catch (DomainException ex)
            {
                return Back($"/payroll/quarters/{year}/{quarter}", ex.Message, "#efile");
            }
        }).RequireAuthorization().WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(OpenBook.Domain.Payroll.MefPackage.MaxSignatureBytes * 2));

        // The payroll reports as CSV: report (Register, ByEmployee, ByItem), from, to (yyyy-MM-dd).
        app.MapGet("/payroll/reports.csv", async (string? report, string? from, string? to, PayrollReports reports, CancellationToken ct) =>
        {
            var today = OpenBook.Application.CompanyTime.Today;
            var kind = Enum.TryParse<PayrollReport>(report, out var r) && Enum.IsDefined(r) ? r : PayrollReport.Register;
            var start = DateOnly.TryParseExact(from, "yyyy-MM-dd", out var f) ? f : new DateOnly(today.Year, 1, 1);
            var end = DateOnly.TryParseExact(to, "yyyy-MM-dd", out var t) ? t : today;
            try
            {
                var table = await reports.RunAsync(kind, start, end, ct);
                return Results.File(OpenBook.Application.Reporting.ReportCsv.Write(table), "text/csv", $"{table.Title} {start:yyyy-MM-dd} to {end:yyyy-MM-dd}.csv");
            }
            catch (DomainException ex)
            {
                return Back("/payroll/reports", ex.Message);
            }
        }).RequireAuthorization();

        app.MapGet("/payroll/quarters/{year:int}/{quarter:int}/dol4.csv", async (int year, int quarter, PayrollQuarterService quarters, CancellationToken ct) =>
        {
            try
            {
                var (name, content) = await quarters.Dol4FileAsync(year, quarter, ct);
                return Results.File(content, "text/csv", name);
            }
            catch (DomainException ex)
            {
                return Back($"/payroll/quarters/{year}/{quarter}", ex.Message, "#dol4");
            }
        }).RequireAuthorization();

        // Fields: reportedOn (blank clears it).
        app.MapPost("/payroll/employees/{id:guid}/new-hire", async (Guid id, IFormCollection form, PayrollQuarterService quarters, CancellationToken ct) =>
        {
            try
            {
                await quarters.SetNewHireReportedAsync(id, Date(form["reportedOn"]), ct);
                return Results.Redirect($"/payroll/employees/{id}?saved=1#new-hire");
            }
            catch (DomainException ex)
            {
                return Back($"/payroll/employees/{id}", ex.Message, "#new-hire");
            }
        }).RequireAuthorization();

        // A change of pay from a date (fields: from, rate), and taking back the latest one.
        app.MapPost("/payroll/employees/{id:guid}/rate", async (Guid id, IFormCollection form, PayrollService payroll, CancellationToken ct) =>
        {
            try
            {
                var from = Date(form["from"]) ?? throw new DomainException("employee.rate_date", "Enter the day the new rate starts.");
                var rate = FormNumbers.Number(form["rate"]) ?? throw new DomainException("employee.rate", "Enter the new rate.");
                await payroll.ChangeRateAsync(id, from, rate, ct);
                return Results.Redirect($"/payroll/employees/{id}?saved=1#rate-changes");
            }
            catch (DomainException ex)
            {
                return Back($"/payroll/employees/{id}", ex.Message, "#rate-changes");
            }
        }).RequireAuthorization();

        app.MapPost("/payroll/employees/{id:guid}/rate/undo", async (Guid id, IFormCollection form, PayrollService payroll, CancellationToken ct) =>
        {
            _ = form; // a form post, so the antiforgery token is checked
            try
            {
                await payroll.UndoRateChangeAsync(id, ct);
                return Results.Redirect($"/payroll/employees/{id}?saved=1#rate-changes");
            }
            catch (DomainException ex)
            {
                return Back($"/payroll/employees/{id}", ex.Message, "#rate-changes");
            }
        }).RequireAuthorization();

        return app;
    }

    private static string Back(string? path) =>
        Security.AccessRules.LocalPath(path) is { } local && local.StartsWith("/payroll", StringComparison.Ordinal) ? local : "/payroll/quarters";

    private static DateOnly? Date(string? value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    private static IResult Back(string path, string error, string fragment = "") =>
        Results.Redirect($"{path}{(path.Contains('?', StringComparison.Ordinal) ? '&' : '?')}error={Uri.EscapeDataString(error)}{fragment}");
}
