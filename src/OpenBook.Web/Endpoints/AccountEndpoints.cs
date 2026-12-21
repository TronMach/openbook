using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using OpenBook.Application.Companies;
using OpenBook.Domain.Common;
using OpenBook.Domain.Companies;
using Microsoft.Extensions.Localization;
using OpenBook.Web.Components;
using OpenBook.Web.Localization;
using OpenBook.Web.Security;

namespace OpenBook.Web.Endpoints;

/// <summary>Plain HTTP endpoints for things a static page can't do itself: sign-out and file transfer.</summary>
public static class AccountEndpoints
{
    public const long MaxBackupUploadBytes = 512L * 1024 * 1024;

    public static IEndpointRouteBuilder MapAccountEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/logout", async (HttpContext http, IAntiforgery antiforgery, AuthService auth) =>
        {
            if (!await antiforgery.IsRequestValidAsync(http))
                return OpenBook.Web.Diagnostics.OutOfDateFormMiddleware.Refuse(http);
            if (http.User.GetSessionId() is { } sessionId)
                await auth.EndSessionAsync(http.User.GetUserId(), sessionId, audit: false, http.RequestAborted);
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            // Signing out means it: "Keep me signed in" would sign straight back in.
            http.RequestServices.GetRequiredService<KeptSignIn>().Forget(http);
            return Results.Redirect("/login");
        }).RequireAuthorization();

        // Signs out one of the user's own sessions; signing out this one is the same as signing out.
        app.MapPost("/account/sessions/{id:guid}/end", async (Guid id, HttpContext http, IAntiforgery antiforgery, AuthService auth) =>
        {
            if (!await antiforgery.IsRequestValidAsync(http))
                return OpenBook.Web.Diagnostics.OutOfDateFormMiddleware.Refuse(http);
            await auth.EndSessionAsync(http.User.GetUserId(), id, ct: http.RequestAborted);
            if (http.User.GetSessionId() == id)
            {
                await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                http.RequestServices.GetRequiredService<KeptSignIn>().Forget(http);
                return Results.Redirect("/login");
            }

            return Results.Redirect("/account/password?ended=true");
        }).RequireAuthorization();

        // Switches the signed-in person between the simple and full views, then goes back to the page they were on.
        // Form-bound, so the antiforgery token is validated automatically.
        app.MapPost("/account/view", async (IFormCollection form, ViewModeService views, CancellationToken ct) =>
        {
            if (!Enum.TryParse<ViewMode>(form["view"], ignoreCase: true, out var mode) || !Enum.IsDefined(mode))
                return Results.BadRequest();
            await views.SetAsync(mode, ct);
            return Results.Redirect(WebSecurity.SafeReturnUrl(form["returnUrl"]));
        }).RequireAuthorization();

        // A star on a report puts it on the person's Reports front page (first-look review, 2026-12-21). Only reports in the
        // catalog; the page it came from is where it goes back to.
        app.MapPost("/account/starred-reports", async (IFormCollection form, ViewModeService views, OpenBook.Application.Reporting.ReportCatalog catalog, CancellationToken ct) =>
        {
            var key = form["report"].ToString();
            if (catalog.Find(key) is null)
                return Results.BadRequest();
            var back = WebSecurity.SafeReturnUrl(form["returnUrl"]);
            try
            {
                await views.StarReportAsync(key, form["star"] == "on", ct);
                return Results.Redirect(back);
            }
            catch (DomainException ex)
            {
                return Results.Redirect(back + (back.Contains('?', StringComparison.Ordinal) ? "&" : "?") + "starError=" + Uri.EscapeDataString(ex.Message));
            }
        }).RequireAuthorization();

        // The full view's menu as a bar of areas or as drop-downs: the signed-in person's own choice.
        app.MapPost("/account/menu", async (IFormCollection form, ViewModeService views, CancellationToken ct) =>
        {
            if (!Enum.TryParse<MenuStyle>(form["menu"], ignoreCase: true, out var menu) || !Enum.IsDefined(menu))
                return Results.BadRequest();
            await views.SetMenuAsync(menu, ct);
            return Results.Redirect(WebSecurity.SafeReturnUrl(form["returnUrl"]));
        }).RequireAuthorization();

        // Each area's picture beside its name in the menus ("show", the default) or names only ("hide").
        app.MapPost("/account/icons", async (IFormCollection form, ViewModeService views, CancellationToken ct) =>
        {
            bool? show = form["icons"].ToString() switch
            {
                "show" => true,
                "hide" => false,
                _ => null,
            };
            if (show is null)
                return Results.BadRequest();
            await views.SetIconsAsync(show.Value, ct);
            return Results.Redirect(WebSecurity.SafeReturnUrl(form["returnUrl"]));
        }).RequireAuthorization();

        // The home page's "Work faster with the keyboard" card ("show", the default) or not ("hide").
        app.MapPost("/account/shortcuts-card", async (IFormCollection form, ViewModeService views, CancellationToken ct) =>
        {
            bool? show = form["card"].ToString() switch
            {
                "show" => true,
                "hide" => false,
                _ => null,
            };
            if (show is null)
                return Results.BadRequest();
            await views.SetShortcutsCardAsync(show.Value, ct);
            return Results.Redirect(WebSecurity.SafeReturnUrl(form["returnUrl"]));
        }).RequireAuthorization();

        // The person's own top bar (2026-12-13): pin, unpin, move, rename and reset, each back to where they were.
        app.MapPost("/account/top-bar/pin", async (IFormCollection form, HttpContext http, ViewModeService views, IStringLocalizer<SharedResource> L, CancellationToken ct) =>
        {
            var path = form["path"].ToString().Trim();
            if (!PageCatalog.CanPin(path) || !http.User.CanReach(path))
                return BackToTopBar("topbar.cant_pin");
            var view = await views.CurrentAsync(ct);
            // A page the menus name keeps its usual name (in the person's language); any other keeps the name it had
            // when pinned: its title, sent by the page's script, else one made from the path.
            var catalog = new PageCatalog(L);
            string? name = null;
            if (catalog.Label(path, view.Edition) is null)
            {
                var posted = form["name"].ToString().Trim();
                name = posted.Length == 0 ? PageCatalog.Humanize(path) : posted[..Math.Min(posted.Length, TopBar.MaxNameLength)];
            }

            return await ChangeBar(() => views.PinAsync(path, name, UsualBar(view), ct), form);
        }).RequireAuthorization();

        app.MapPost("/account/top-bar/unpin", async (IFormCollection form, ViewModeService views, CancellationToken ct) =>
        {
            var view = await views.CurrentAsync(ct);
            return await ChangeBar(() => views.UnpinAsync(form["path"].ToString(), UsualBar(view), ct), form);
        }).RequireAuthorization();

        app.MapPost("/account/top-bar/move", async (IFormCollection form, ViewModeService views, CancellationToken ct) =>
        {
            int? by = form["by"].ToString() switch
            {
                "up" => -1,
                "down" => 1,
                _ => null,
            };
            if (by is null)
                return Results.BadRequest();
            var view = await views.CurrentAsync(ct);
            return await ChangeBar(() => views.MovePinAsync(form["path"].ToString(), by.Value, UsualBar(view), ct), form);
        }).RequireAuthorization();

        app.MapPost("/account/top-bar/rename", async (IFormCollection form, ViewModeService views, CancellationToken ct) =>
        {
            var view = await views.CurrentAsync(ct);
            return await ChangeBar(() => views.RenamePinAsync(form["path"].ToString(), form["name"].ToString(), UsualBar(view), ct), form);
        }).RequireAuthorization();

        // How many rows of links the bar may take on a wide screen (2026-12-21): 1, 2 (the usual) or 3.
        app.MapPost("/account/top-bar/rows", async (IFormCollection form, ViewModeService views, CancellationToken ct) =>
        {
            if (!int.TryParse(form["rows"], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var rows))
                return Results.BadRequest();
            return await ChangeBar(() => views.SetBarRowsAsync(rows, ct), form);
        }).RequireAuthorization();

        app.MapPost("/account/top-bar/reset", async (IFormCollection form, ViewModeService views, CancellationToken ct) =>
            await ChangeBar(() => views.ResetBarAsync(ct), form)).RequireAuthorization();

        // The person's bar as a file, to load into another copy of OpenBook or another company (2026-12-14).
        app.MapGet("/account/top-bar/export", async (ViewModeService views, CancellationToken ct) =>
        {
            var view = await views.CurrentAsync(ct);
            var bar = view.Bar ?? [.. UsualBar(view).Where(p => !TopBar.Fixed.Contains(p, StringComparer.OrdinalIgnoreCase)).Select(p => new BarEntry(p, null))];
            return Results.File(TopBarFile.Write(bar), "application/json", TopBarFile.FileName);
        }).RequireAuthorization();

        // Form-bound (the file), so the page's antiforgery token is checked automatically. The file's pages become the
        // whole bar; one this person can't open here, or that isn't a page of this OpenBook, is left off and counted.
        app.MapPost("/account/top-bar/import", async (IFormFile? file, HttpContext http, ViewModeService views, CancellationToken ct) =>
        {
            if (file is null || file.Length == 0)
                return BackToTopBar("topbar.file_missing");
            if (file.Length > TopBarFile.MaxBytes)
                return BackToTopBar("topbar.file_invalid");
            using var memory = new MemoryStream();
            await file.CopyToAsync(memory, ct);

            IReadOnlyList<BarEntry> pages;
            int total;
            try
            {
                pages = TopBarFile.Read(memory.ToArray(), out total);
            }
            catch (DomainException ex)
            {
                return BackToTopBar(ex.Code);
            }

            var kept = new List<BarEntry>();
            foreach (var page in pages)
            {
                string path;
                try
                {
                    path = TopBar.Normalize(page.Path);
                }
                catch (DomainException)
                {
                    continue;
                }

                if (kept.Count < TopBar.MaxPins && PageCatalog.CanPin(path) && http.User.CanReach(path)
                    && !kept.Exists(k => string.Equals(k.Path, path, StringComparison.OrdinalIgnoreCase)))
                    kept.Add(new BarEntry(path, page.Name));
            }

            if (kept.Count == 0 && total > 0)
                return BackToTopBar("topbar.import_none");
            try
            {
                await views.ReplaceBarAsync(kept, ct);
            }
            catch (DomainException ex) when (ex.Code.StartsWith("topbar.", StringComparison.Ordinal))
            {
                return BackToTopBar(ex.Code);
            }

            return Results.Redirect($"/account/top-bar?imported={kept.Count}&skipped={total - kept.Count}");
        }).RequireAuthorization().WithMetadata(new RequestSizeLimitAttribute(TopBarFile.MaxBytes * 2));

        app.MapGet("/backup/download",async (IBackupService backups, CancellationToken ct) =>
        {
            BackupFile file;
            try
            {
                file = await backups.CreateAsync(ct);
            }
            catch (DomainException ex)
            {
                return BackToBackupPage(ex.Code);
            }

            var stream = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.Delete, 81920, FileOptions.DeleteOnClose | FileOptions.Asynchronous);
            return Results.File(stream, "application/vnd.sqlite3", file.FileName);
        }).RequireAuthorization();

        // Form-bound, so the antiforgery token from the page is validated automatically.
        app.MapPost("/backup/schedule", async (IFormCollection form, OpenBook.Application.IRecordVersions versions, ScheduledBackupService schedules, CancellationToken ct) =>
        {
            try
            {
                await Components.SettingsVersions.EnsureUnchangedAsync<BackupSchedule>(versions, form, ct);
                var details = new BackupScheduleDetails(
                    form["enabled"] == "true",
                    Enum.TryParse<BackupFrequency>(form["frequency"], out var frequency) ? frequency : BackupFrequency.Daily,
                    Enum.TryParse<DayOfWeek>(form["weekday"], out var weekday) ? weekday : DayOfWeek.Sunday,
                    int.TryParse(form["hour"], System.Globalization.CultureInfo.InvariantCulture, out var hour) ? hour : 2,
                    Enum.TryParse<BackupDestination>(form["destination"], out var destination) ? destination : BackupDestination.Folder,
                    form["folderPath"], form["serviceUrl"], form["region"], form["bucket"], form["prefix"], form["accessKeyId"],
                    int.TryParse(form["keep"], System.Globalization.CultureInfo.InvariantCulture, out var keep) ? keep : BackupSchedule.DefaultKeep);
                var secret = form["secretKey"].ToString();
                await schedules.UpdateAsync(details, secret.Length == 0 ? null : secret, ct);
                return Results.Redirect("/backup?scheduled=saved");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"/backup?scheduleError={Uri.EscapeDataString(ex.Message)}");
            }
        }).RequireAuthorization();

        // OpenBook Desktop: one click backs up to a OneDrive, Dropbox or Google Drive folder found on this computer. Only a
        // folder CloudFolders found is taken (by name), never a path from the form; the rest of the schedule stays as it was.
        app.MapPost("/backup/schedule/cloud", async (IFormCollection form, OpenBook.Application.IRecordVersions versions, ScheduledBackupService schedules,
            Hosting.CloudFolders clouds, CancellationToken ct) =>
        {
            try
            {
                await Components.SettingsVersions.EnsureUnchangedAsync<BackupSchedule>(versions, form, ct);
                var name = form["cloud"].ToString();
                if (clouds.Find().FirstOrDefault(f => f.Name == name) is not { } cloud)
                    return Results.Redirect($"/backup?scheduleError={Uri.EscapeDataString("That folder isn't on this computer any more.")}");
                Directory.CreateDirectory(cloud.BackupFolder);
                var current = await schedules.GetAsync(ct);
                await schedules.UpdateAsync(new BackupScheduleDetails(true, current.Frequency, current.Weekday, current.Hour, BackupDestination.Folder,
                    cloud.BackupFolder, current.ServiceUrl, current.Region, current.Bucket, current.Prefix, current.AccessKeyId, current.Keep), null, ct);
                return Results.Redirect("/backup?scheduled=cloud");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"/backup?scheduleError={Uri.EscapeDataString(ex.Message)}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Results.Redirect($"/backup?scheduleError={Uri.EscapeDataString("OpenBook couldn't make its folder there: " + ex.Message)}");
            }
        }).RequireAuthorization();

        app.MapPost("/backup/schedule/run", async (IFormCollection form, ScheduledBackupService schedules, CancellationToken ct) =>
        {
            try
            {
                var result = await schedules.RunNowAsync(ct);
                return Results.Redirect(result.Succeeded ? "/backup?scheduled=ran" : $"/backup?scheduleError={Uri.EscapeDataString(result.Error ?? "The backup failed.")}");
            }
            catch (DomainException ex)
            {
                return Results.Redirect($"/backup?scheduleError={Uri.EscapeDataString(ex.Message)}");
            }
        }).RequireAuthorization();

        app.MapPost("/backup/restore", async (
            IFormFile? file,
            [FromForm] string? password,
            [FromForm] bool? confirm,
            HttpContext http,
            AuthService auth,
            IBackupService backups,
            CancellationToken ct) =>
        {
            if (file is null || file.Length == 0)
                return BackToBackupPage("backup.file_required");
            if (confirm != true)
                return BackToBackupPage("backup.confirm_required");
            if (!await auth.VerifyPasswordAsync(http.User.GetUserId(), password ?? string.Empty, ct))
                return BackToBackupPage("auth.wrong_password");

            var upload = Path.Combine(Path.GetTempPath(), $"openbook-restore-{Guid.NewGuid():N}.db");
            try
            {
                await using (var target = File.Create(upload))
                    await file.CopyToAsync(target, ct);
                await backups.RestoreAsync(upload, file.FileName, ct);
            }
            catch (DomainException ex)
            {
                return BackToBackupPage(ex.Code);
            }
            catch (IOException)
            {
                return BackToBackupPage("backup.restore_failed");
            }
            finally
            {
                File.Delete(upload);
            }

            // What's held in memory came from the old file.
            http.RequestServices.GetRequiredService<OpenBook.Application.Companies.ISingleSignOnHost>().SettingsChanged();
            http.RequestServices.GetRequiredService<Diagnostics.BooksCheckStatus>().Clear();
            OpenBook.Application.CompanyTime.Use(await http.RequestServices.GetRequiredService<OpenBook.Application.Companies.ICompanyStore>().GetCompanyAsync(CancellationToken.None));

            // The restored file has its own users and security stamps.
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.Redirect("/login?restored=true");
        })
        .RequireAuthorization()
        .WithMetadata(new RequestSizeLimitAttribute(MaxBackupUploadBytes));

        return app;
    }

    private static IResult BackToBackupPage(string errorCode) => Results.Redirect($"/backup?error={Uri.EscapeDataString(errorCode)}");

    // The edition's usual bar, which a person's first change to theirs starts from.
    private static IReadOnlyList<string> UsualBar(ViewState view) => Editions.Menu(view.Edition, view.Settlements, view.Dispatch, view.Payroll);

    // Makes a change to the person's top bar and goes back to the page they were on; a refused change goes to the
    // Customize the top bar page, which says why.
    private static async Task<IResult> ChangeBar(Func<Task> change, IFormCollection form)
    {
        try
        {
            await change();
        }
        catch (DomainException ex) when (ex.Code.StartsWith("topbar.", StringComparison.Ordinal))
        {
            return BackToTopBar(ex.Code);
        }

        return Results.Redirect(WebSecurity.SafeReturnUrl(form["returnUrl"].ToString() is { Length: > 0 } back ? back : "/account/top-bar"));
    }

    private static IResult BackToTopBar(string code) => Results.Redirect("/account/top-bar?error=" + Uri.EscapeDataString(code));
}
