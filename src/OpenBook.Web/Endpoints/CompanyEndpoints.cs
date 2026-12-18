using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using OpenBook.Application;
using OpenBook.Application.Companies;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Companies;
using OpenBook.Web.Hosting;
using OpenBook.Web.Security;

namespace OpenBook.Web.Endpoints;

/// <summary>
/// Several companies on OpenBook Desktop and Server for Windows (L19, 2026-12-17; Settings > Companies, admins). One company
/// is open at a time: opening another backs up the open one, closes it and opens the other in the same process
/// (<see cref="CompanySwitch"/>), while the browser that asked waits on a page of its own and is signed in there when that
/// company has the same user with the same password.
/// </summary>
public static class CompanyEndpoints
{
    public const string Page = "/settings/companies";

    /// <summary>The opening page asks this until the company it waits for answers (anonymous: the closed company's cookie doesn't count there).</summary>
    public const string ArrivedPath = "/companies/arrived";

    /// <summary>The opening page posts its token here once the company answers: signed in, or sent to sign in or set up.</summary>
    public const string ArrivePath = "/companies/arrive";

    /// <summary>Turns on the connections of a company started from a backup (admins, with their password; the banner's form).</summary>
    public const string ConnectionsOnPath = Page + "/connections-on";

    /// <summary>Who counts as still signed in elsewhere: seen within this long.</summary>
    public static readonly TimeSpan RecentlySeen = TimeSpan.FromMinutes(15);

    public static IEndpointRouteBuilder MapCompanyEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost(Page + "/open", async (IFormCollection form, HttpContext http, CompanySwitch companies, AuthService auth, DesktopQuit quit, CancellationToken ct) =>
        {
            if (companies.Companies is not { } list)
                return Results.NotFound();
            if (list.Find(form["id"].ToString()) is not { Archived: false } target)
                return Back("company.not_found");
            if (target.Id == list.Open.Id)
                return Results.Redirect(Page);
            return await SwitchAsync(http, companies, auth, quit, target, form["password"].ToString(), form["anyway"] == "true", null, ct);
        }).RequireAuthorization();

        app.MapPost(Page + "/new", async (
            [FromForm] string? name,
            [FromForm] string? password,
            [FromForm] string? anyway,
            IFormFile? file,
            HttpContext http,
            CompanySwitch companies,
            AuthService auth,
            DesktopQuit quit,
            CancellationToken ct) =>
        {
            if (companies.Companies is not { } list)
                return Results.NotFound();
            var trimmed = name?.Trim() ?? "";
            if (trimmed.Length == 0)
                return Back("company.name_required");
            if (trimmed.Length > CompanyList.MaxName)
                return Back("company.name_too_long");
            if (!await auth.VerifyPasswordAsync(http.User.GetUserId(), password ?? "", ct))
                return Back("auth.wrong_password");

            // A backup to start from waits beside the install until the new company opens and puts it in place.
            string? upload = null;
            if (file is { Length: > 0 })
            {
                upload = Path.Combine(Path.GetTempPath(), $"openbook-new-company-{Guid.NewGuid():N}.db");
                await using var target = File.Create(upload);
                await file.CopyToAsync(target, ct);
            }

            CompanyEntry entry;
            try
            {
                entry = list.Add(trimmed);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                if (upload is not null)
                    File.Delete(upload);
                return Back("company.folder_failed");
            }

            return await SwitchAsync(http, companies, auth, quit, entry, password ?? "", anyway == "true", upload, ct, passwordChecked: true);
        })
        .RequireAuthorization()
        .WithMetadata(new RequestSizeLimitAttribute(AccountEndpoints.MaxBackupUploadBytes));

        app.MapPost(Page + "/archive", (IFormCollection form, CompanySwitch companies) =>
        {
            if (companies.Companies is not { } list)
                return Results.NotFound();
            var archive = form["archived"] != "false";
            try
            {
                list.SetArchived(form["id"].ToString(), archive);
            }
            catch (InvalidOperationException)
            {
                return Back("company.archive_open");
            }
            catch (KeyNotFoundException)
            {
                return Back("company.not_found");
            }

            return Results.Redirect(archive ? Page + "?archived=true" : Page);
        }).RequireAuthorization();

        // A company started from a backup waits to send anything (OutgoingWork) until an admin says it's the one to act.
        app.MapPost(ConnectionsOnPath, async (IFormCollection form, HttpContext http, OutgoingWork outgoing, CompanySwitch companies, AuthService auth,
            ICompanyStore store, IClock clock, ICurrentUser user, CancellationToken ct) =>
        {
            var back = WebSecurity.SafeReturnUrl(form["returnUrl"]);
            if (!outgoing.Paused)
                return Results.Redirect(back);
            if (!await auth.VerifyPasswordAsync(http.User.GetUserId(), form["password"].ToString(), ct))
                return Results.Redirect(WithQuery(back, "connections=wrong-password"));

            var company = await store.GetRequiredCompanyAsync(ct);
            store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, "company", company.Id,
                JsonSerializer.Serialize(new { ConnectionsPaused = true }), JsonSerializer.Serialize(new { ConnectionsPaused = false })));
            await store.SaveChangesAsync(ct);
            if (companies.Companies is { } list)
                list.SetOutgoingPaused(list.Open.Id, false);
            // The jobs that waited run now (JobBeat), not at their next tick.
            outgoing.Resume();
            return Results.Redirect(WithQuery(back, "connections=on"));
        }).RequireAuthorization();

        // Anonymous: the browser comes back from a company that has closed, whose sign-in this one doesn't know.
        app.MapGet(ArrivedPath, (string? t, CompanySwitch companies) =>
            companies.Arrived(t, DateTimeOffset.UtcNow) ? Results.Text("ready") : Results.Text("opening", statusCode: StatusCodes.Status202Accepted))
            .AllowAnonymous();

        // The token is the proof (one use, a few minutes, 256 bits), and nothing is signed in as anyone but the person who
        // switched; the closed company's antiforgery token can't be checked here, since it was made for its signed-in user.
        app.MapPost(ArrivePath, async (IFormCollection form, HttpContext http, CompanySwitch companies, AuthService auth, SetupState setup,
            CompanySetupService setupService, SetupCode setupCode, TwoFactorCookies twoFactor, CancellationToken ct) =>
        {
            // Without a good token nothing changes, not even the sign-in this browser already has: a stray or forged post
            // can't sign anyone out.
            if (companies.Take(form["t"].ToString(), DateTimeOffset.UtcNow) is not { } handoff)
                return Results.Redirect("/");
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            if (!await setup.CheckAsync(setupService, ct))
                return Results.Redirect(setupCode.Required ? $"/setup?code={Uri.EscapeDataString(setupCode.Display)}" : "/setup");

            var result = await auth.SignInAsync(handoff.Username, handoff.Password, http.Connection.RemoteIpAddress?.ToString(), http.CameFromOutside(), ct);
            switch (result.Status)
            {
                case SignInStatus.Succeeded:
                    return Results.Redirect(await WebSecurity.CompleteSignInAsync(http, result, "/"));
                case SignInStatus.TwoFactorRequired:
                    twoFactor.StartPending(http, result.User!, "/");
                    return Results.Redirect("/login/two-factor");
                default:
                    return Results.Redirect("/login?company=" + Uri.EscapeDataString(list(companies)));
            }

            static string list(CompanySwitch companies) => companies.Companies?.Open.DisplayName ?? "";
        })
        .AllowAnonymous()
        .DisableAntiforgery();

        return app;
    }

    /// <summary>
    /// Backs up the open company, keeps the sign-in for the next one, answers with the page that waits for it, and closes this
    /// company once that page has gone. A backup that doesn't work stops the switch unless the person said to go on anyway.
    /// </summary>
    private static async Task<IResult> SwitchAsync(HttpContext http, CompanySwitch companies, AuthService auth, DesktopQuit quit, CompanyEntry target,
        string password, bool anyway, string? restoreFrom, CancellationToken ct, bool passwordChecked = false)
    {
        if (!passwordChecked && !await auth.VerifyPasswordAsync(http.User.GetUserId(), password, ct))
            return Back("auth.wrong_password", target.Id);
        if (companies.Switching)
            return Back("company.switching");

        var backup = await quit.BackUpAsync(ct);
        if (backup is { Succeeded: false } && !anyway)
        {
            if (restoreFrom is not null)
                File.Delete(restoreFrom);
            return Results.Redirect($"{Page}?backupFailed={Uri.EscapeDataString(backup.Error ?? "")}&id={Uri.EscapeDataString(target.Id)}");
        }

        var token = companies.Hand(target.Id, http.User.Identity?.Name ?? "", password, DateTimeOffset.UtcNow);
        var said = DesktopQuit.Describe(backup).Replace("before quitting", "before switching", StringComparison.Ordinal);
        http.Response.OnCompleted(() =>
        {
            companies.Open(target, restoreFrom);
            return Task.CompletedTask;
        });
        return Results.Content(OpeningPage(target.DisplayName, said, token), "text/html");
    }

    /// <summary>
    /// The page the browser waits on while one company closes and the other opens: it asks every second whether the company has
    /// arrived, then posts its token to come in. The same page works without scripts through its button.
    /// </summary>
    internal static string OpeningPage(string company, string backupSaid, string token)
    {
        var name = WebUtility.HtmlEncode(company);
        var said = WebUtility.HtmlEncode(backupSaid);
        var t = WebUtility.HtmlEncode(token);
        return $$"""
            <!DOCTYPE html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
            <title>Opening {{name}} · OpenBook</title></head>
            <body style="font-family: system-ui, sans-serif; margin: 3rem auto; max-width: 32rem; padding: 0 1rem">
            <h1>Opening {{name}}</h1>
            <p>{{said}}</p>
            <p id="state" role="status">OpenBook is closing this company and opening {{name}}. This takes a few seconds.</p>
            <form id="arrive" method="post" action="{{ArrivePath}}">
            <input type="hidden" name="t" value="{{t}}">
            <button type="submit">Go to {{name}}</button>
            </form>
            <script>
            (function () {
              var tries = 0;
              function ask() {
                tries++;
                fetch('{{ArrivedPath}}?t={{t}}', { cache: 'no-store' })
                  .then(function (r) { if (r.status === 200) { document.getElementById('arrive').submit(); } else { later(); } })
                  .catch(later);
              }
              function later() {
                if (tries === 60) {
                  document.getElementById('state').textContent = 'This is taking longer than usual. Press the button to try, or wait a little longer.';
                }
                setTimeout(ask, 1000);
              }
              setTimeout(ask, 1000);
            })();
            </script>
            </body></html>
            """;
    }

    /// <summary>The people other than the one asking who were seen in the last <see cref="RecentlySeen"/>, by user name.</summary>
    public static async Task<IReadOnlyList<string>> OthersSignedInAsync(ICompanyStore store, AuthService auth, Guid me, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(auth);
        var others = new List<string>();
        foreach (var user in await store.ListUsersAsync(ct))
        {
            if (user.Id == me || !user.IsActive)
                continue;
            if ((await auth.ListSessionsAsync(user.Id, ct)).Any(s => now - s.LastSeenAt < RecentlySeen))
                others.Add(user.Username);
        }

        return [.. others.Order(StringComparer.CurrentCultureIgnoreCase)];
    }

    private static string WithQuery(string path, string query) => path + (path.Contains('?', StringComparison.Ordinal) ? "&" : "?") + query;

    private static IResult Back(string error, string? id = null) =>
        Results.Redirect($"{Page}?error={Uri.EscapeDataString(error)}" + (id is null ? "" : $"&id={Uri.EscapeDataString(id)}"));
}
