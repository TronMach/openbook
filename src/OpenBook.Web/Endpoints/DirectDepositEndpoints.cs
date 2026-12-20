using System.Globalization;
using System.Text;
using OpenBook.Application.Forms;
using OpenBook.Application.Payroll;
using OpenBook.Domain.Common;
using OpenBook.Domain.Payroll;
using OpenBook.Domain.Purchases;

namespace OpenBook.Web.Endpoints;

/// <summary>
/// Posts and files from payroll's direct deposit pages (L10 P5): employees' accounts, returns, paying by check this
/// time, the bank files of pay and prenotes, and their downloads. Who may post or download is <c>AccessRules</c>
/// (<c>/payroll</c>: accountant, in the payroll area).
/// </summary>
public static class DirectDepositEndpoints
{
    public static IEndpointRouteBuilder MapDirectDepositEndpoints(this IEndpointRouteBuilder app)
    {
        // Fields: accountId (blank adds one), routing, accountNumber (blank keeps it), kind, split, splitValue, prenote.
        app.MapPost("/payroll/employees/{id:guid}/direct-deposit", async (Guid id, IFormCollection form, DirectDepositService deposits, CancellationToken ct) =>
        {
            var accountId = Guid.TryParse(form["accountId"], out var a) ? a : (Guid?)null;
            try
            {
                var split = Enum.TryParse<DepositSplit>(form["split"], out var s) && Enum.IsDefined(s) ? s : throw new DomainException("deposit.split", "Choose how much goes to the account.");
                var kind = Enum.TryParse<BankAccountKind>(form["kind"], out var k) && Enum.IsDefined(k) ? k : throw new DomainException("ach.account_kind_invalid", "Choose checking or savings.");
                await deposits.SaveAccountAsync(id, accountId, new EmployeeBankAccountCommand(form["routing"].ToString(), form["accountNumber"], kind, split,
                    split == DepositSplit.Rest ? null : FormNumbers.Amount(form["splitValue"]), form["prenote"] == "true"), ct);
                return Results.Redirect($"/payroll/employees/{id}/direct-deposit?saved=1");
            }
            catch (DomainException ex)
            {
                return Back($"/payroll/employees/{id}/direct-deposit{(accountId is { } edit ? $"?edit={edit}" : "")}", ex.Message, "#account-form");
            }
        }).RequireAuthorization();

        app.MapPost("/payroll/direct-deposit/accounts/{id:guid}/remove", async (Guid id, IFormCollection form, DirectDepositService deposits, CancellationToken ct) =>
        {
            var employeeId = (await deposits.GetAccountAsync(id, ct))?.EmployeeId;
            try
            {
                await deposits.RemoveAccountAsync(id, ct);
                return Results.Redirect($"/payroll/employees/{employeeId}/direct-deposit?saved=1");
            }
            catch (DomainException ex)
            {
                return Back(employeeId is null ? "/payroll/direct-deposit" : $"/payroll/employees/{employeeId}/direct-deposit", ex.Message);
            }
        }).RequireAuthorization();

        // Fields: employeeId, accountId, date, reason.
        app.MapPost("/payroll/direct-deposit/returned", async (IFormCollection form, DirectDepositService deposits, CancellationToken ct) =>
        {
            var employeeId = Guid.TryParse(form["employeeId"], out var e) ? e : Guid.Empty;
            try
            {
                var accountId = Guid.TryParse(form["accountId"], out var a) ? a : throw new DomainException("deposit.account", "Choose the account.");
                await deposits.StopAccountAsync(accountId, Date(form["date"]) ?? throw new DomainException("deposit.date", "Enter the day it came back."), form["reason"], ct);
                return Results.Redirect($"/payroll/employees/{employeeId}/direct-deposit?saved=1");
            }
            catch (DomainException ex)
            {
                return Back($"/payroll/employees/{employeeId}/direct-deposit", ex.Message, "#returned");
            }
        }).RequireAuthorization();

        // Fields: check (true pays this draft by check, anything else by direct deposit again).
        app.MapPost("/payroll/paychecks/{id:guid}/pay-by", async (Guid id, IFormCollection form, DirectDepositService deposits, CancellationToken ct) =>
        {
            try
            {
                await deposits.SetCheckThisTimeAsync(id, form["check"] == "true", ct);
                return Results.Redirect($"/payroll/paychecks/{id}?saved=1");
            }
            catch (DomainException ex)
            {
                return Back($"/payroll/paychecks/{id}", ex.Message);
            }
        }).RequireAuthorization();

        // Fields: bankAccountId, effectiveDate, pick (paycheck ids).
        app.MapPost("/payroll/direct-deposit/file", async (IFormCollection form, DirectDepositService deposits, CancellationToken ct) =>
        {
            try
            {
                await deposits.CreatePayFileAsync(Guid.TryParse(form["bankAccountId"], out var bank) ? bank : Guid.Empty,
                    Date(form["effectiveDate"]) ?? throw new DomainException("ach.date", "Enter the effective date."), Picks(form), ct);
                return Results.Redirect("/payroll/direct-deposit?done=file#files");
            }
            catch (DomainException ex)
            {
                return Back("/payroll/direct-deposit", ex.Message, "#send");
            }
        }).RequireAuthorization();

        // Fields: bankAccountId, effectiveDate, pick (employee account ids).
        app.MapPost("/payroll/direct-deposit/prenotes", async (IFormCollection form, DirectDepositService deposits, CancellationToken ct) =>
        {
            try
            {
                await deposits.CreatePrenoteFileAsync(Guid.TryParse(form["bankAccountId"], out var bank) ? bank : Guid.Empty,
                    Date(form["effectiveDate"]) ?? throw new DomainException("ach.date", "Enter the effective date."), Picks(form), ct);
                return Results.Redirect("/payroll/direct-deposit?done=file#files");
            }
            catch (DomainException ex)
            {
                return Back("/payroll/direct-deposit", ex.Message, "#prenotes");
            }
        }).RequireAuthorization();

        // Fields: reason.
        app.MapPost("/payroll/direct-deposit/files/{id:guid}/withdraw", async (Guid id, IFormCollection form, DirectDepositService deposits, CancellationToken ct) =>
        {
            try
            {
                await deposits.WithdrawFileAsync(id, form["reason"], ct);
                return Results.Redirect("/payroll/direct-deposit?done=withdrawn#files");
            }
            catch (DomainException ex)
            {
                return Back("/payroll/direct-deposit", ex.Message, "#files");
            }
        }).RequireAuthorization();

        app.MapGet("/payroll/direct-deposit/files/{id:guid}", async (Guid id, DirectDepositService deposits, CancellationToken ct) =>
        {
            try
            {
                var (name, text) = await deposits.DownloadAsync(id, ct);
                return Results.File(Encoding.ASCII.GetBytes(text), "text/plain", name);
            }
            catch (DomainException ex)
            {
                return Back("/payroll/direct-deposit", ex.Message, "#files");
            }
        }).RequireAuthorization();

        return app;
    }

    private static List<Guid> Picks(IFormCollection form) =>
        [.. form["pick"].Select(v => Guid.TryParse(v, out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty)];

    private static DateOnly? Date(string? value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    private static IResult Back(string path, string error, string fragment = "") =>
        Results.Redirect($"{path}{(path.Contains('?', StringComparison.Ordinal) ? '&' : '?')}error={Uri.EscapeDataString(error)}{fragment}");
}
