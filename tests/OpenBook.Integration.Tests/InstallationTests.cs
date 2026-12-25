using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Companies;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Companies;
using OpenBook.Infrastructure.Persistence;
using OpenBook.Web.Endpoints;
using OpenBook.Web.Hosting;
using OpenBook.Web.Security;

namespace OpenBook.Integration.Tests;

/// <summary>OpenBook Desktop and Server (L13): where a desktop install keeps its files, its default backups and its pages.</summary>
public sealed partial class InstallationTests : IAsyncLifetime
{
    private const string Password = "correct horse battery";
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"openbook-desktop-{Guid.NewGuid():N}");
    private WebApplicationFactory<Program>? _app;

    private string DataFolder => Path.Combine(_folder, "Documents", "OpenBook");
    private string AppFolder => Path.Combine(_folder, "AppData", "OpenBook");

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(_folder);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        if (_app is not null)
            await _app.DisposeAsync();
        SqliteConnection.ClearAllPools();
        TestFolder.Delete(_folder);
    }

    private static IConfiguration Settings(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value)).Build();

    private async Task<WebApplicationFactory<Program>> DesktopAsync(params (string Key, string Value)[] settings)
    {
        _app = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            foreach (var (key, value) in settings)
                b.UseSetting(key, value);
            b.UseSetting("OpenBook:Install", "Desktop");
            b.UseSetting("OpenBook:Desktop:DataFolder", DataFolder);
            b.UseSetting("OpenBook:Desktop:AppFolder", AppFolder);
            b.UseSetting("OpenBook:Desktop:OpenBrowser", "false");
            // Ignored on the desktop: the company file is always in its data folder.
            b.UseSetting("ConnectionStrings:OpenBook", $"Data Source={Path.Combine(_folder, "elsewhere.db")}");
            b.UseEnvironment("Development");
        });
        _ = _app.Server;
        await InScope(sp => sp.GetRequiredService<CompanySetupService>().SetUpAsync(
            new SetUpCompanyCommand("Desk Co", BusinessType.SoleProprietorship, "USD", 1, "owner", Password)));
        return _app;
    }

    private async Task<T> InScope<T>(Func<IServiceProvider, Task<T>> work)
    {
        await using var scope = _app!.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")]
    private static partial Regex Token();

    private static async Task<HttpResponseMessage> SignInAsync(HttpClient browser, bool staySignedIn = false, string password = Password)
    {
        var page = await browser.GetStringAsync("/login");
        List<KeyValuePair<string, string>> fields =
        [
            new("_handler", "login"), new("__RequestVerificationToken", WebUtility.HtmlDecode(Token().Match(page).Groups[1].Value)),
            new("Input.Username", "owner"), new("Input.Password", password),
        ];
        if (staySignedIn)
            fields.Add(new("Input.StaySignedIn", "true"));
        var response = await browser.PostAsync("/login", new FormUrlEncodedContent(fields));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return response;
    }

    /// <summary>The value a response sets for <paramref name="name"/>: "" when it deletes it, null when it doesn't touch it.</summary>
    private static string? SetCookie(HttpResponseMessage response, string name)
    {
        if (!response.Headers.TryGetValues("Set-Cookie", out var cookies))
            return null;
        var cookie = cookies.FirstOrDefault(c => c.StartsWith(name + "=", StringComparison.Ordinal));
        if (cookie is null)
            return null;
        var value = cookie[(name.Length + 1)..].Split(';')[0];
        return cookie.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase) ? "" : value;
    }

    [Fact]
    public void The_install_is_server_unless_configured_or_shipped_as_desktop()
    {
        var server = Installation.Read(Settings());
        Assert.Equal(InstallKind.Server, server.Kind);
        Assert.Null(server.CompanyFile);
        Assert.Null(server.KeysFolder);

        var desktop = Installation.Read(Settings(("OpenBook:Install", "desktop"), ("OpenBook:Desktop:DataFolder", DataFolder), ("OpenBook:Desktop:AppFolder", AppFolder)));
        Assert.True(desktop.IsDesktop);
        Assert.Equal(Path.Combine(DataFolder, "openbook.db"), desktop.CompanyFile);
        Assert.Equal(Path.Combine(DataFolder, "Backups"), desktop.BackupFolder);
        Assert.Equal(Path.Combine(AppFolder, "keys"), desktop.KeysFolder);
        Assert.Equal(Path.Combine(AppFolder, "logs"), desktop.LogFolder);
        Assert.Equal(Path.Combine(AppFolder, "plugins"), desktop.PluginsFolder);
        Assert.Equal(Installation.DefaultPort, desktop.Port);
        Assert.True(desktop.OpenBrowser);

        // The file the desktop installer puts beside the app.
        var file = Path.Combine(_folder, Installation.InstallFile);
        File.WriteAllText(file, """{ "Install": "Desktop" }""");
        Assert.Equal("Desktop", Installation.FromFile(file));
        File.WriteAllText(file, "not json");
        Assert.Null(Installation.FromFile(file));
        Assert.Null(Installation.FromFile(Path.Combine(_folder, "missing.json")));
    }

    [Fact]
    public void A_taken_port_falls_back_to_a_free_one()
    {
        using var taken = new TcpListener(IPAddress.Loopback, 0);
        taken.Start();
        var port = ((IPEndPoint)taken.LocalEndpoint).Port;
        var other = DesktopHost.FreePort(port);
        Assert.NotEqual(port, other);
        Assert.InRange(other, 1, IPEndPoint.MaxPort);
    }

    [Fact]
    public async Task Desktop_keeps_the_company_in_its_data_folder_and_backs_up_by_default()
    {
        await DesktopAsync();

        var storage = _app!.Services.GetRequiredService<OpenBookStorage>();
        Assert.Equal(Path.Combine(DataFolder, "openbook.db"), new SqliteConnectionStringBuilder(storage.ConnectionString).DataSource);
        Assert.Equal(Path.Combine(DataFolder, "Backups"), storage.BackupDirectory);
        Assert.True(File.Exists(Path.Combine(DataFolder, "openbook.db")));
        Assert.False(File.Exists(Path.Combine(_folder, "elsewhere.db")));
        Assert.True(File.Exists(Path.Combine(AppFolder, "running.json")));

        // Saved once, switched on, to the backups folder; a schedule someone saved is never replaced.
        var backupFolder = Path.Combine(DataFolder, "Backups");
        Assert.True(await InScope(sp => sp.GetRequiredService<ScheduledBackupService>().SetUpDefaultAsync(backupFolder)));
        Assert.False(await InScope(sp => sp.GetRequiredService<ScheduledBackupService>().SetUpDefaultAsync(Path.Combine(_folder, "other"))));
        var schedule = await InScope(sp => sp.GetRequiredService<ScheduledBackupService>().GetAsync());
        Assert.True(schedule.Enabled);
        Assert.Equal(BackupFrequency.Daily, schedule.Frequency);
        Assert.Equal(BackupDestination.Folder, schedule.Destination);
        Assert.Equal(backupFolder, schedule.FolderPath);
        Assert.Equal(ScheduledBackupService.DefaultHour, schedule.Hour);
        Assert.Equal(BackupSchedule.DefaultKeep, schedule.Keep);
        var audit = await InScope(sp => sp.GetRequiredService<OpenBookDbContext>().AuditRecords.Where(a => a.EntityType == "backup_schedule").ToListAsync());
        Assert.Equal(AuditAction.Created, Assert.Single(audit).Action);

        var run = await InScope(sp => sp.GetRequiredService<ScheduledBackupService>().RunDueAsync(TimeZoneInfo.Utc));
        Assert.True(run is { Succeeded: true }, run?.Error);
        Assert.Single(Directory.GetFiles(backupFolder, ScheduledBackupService.NamePrefix + "*"));
    }

    [Fact]
    public async Task Desktop_pages_show_the_company_file_and_quit()
    {
        await DesktopAsync();
        var browser = _app!.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await SignInAsync(browser);

        var system = await browser.GetStringAsync("/settings/system");
        Assert.Contains("OpenBook Desktop", system, StringComparison.Ordinal);
        Assert.Contains(WebUtility.HtmlEncode(Path.Combine(DataFolder, "openbook.db")), system, StringComparison.Ordinal);
        Assert.Contains("action=\"/settings/system/quit\"", system, StringComparison.Ordinal);
        Assert.DoesNotContain("Data protection keys", system, StringComparison.Ordinal);

        // The support file: the set-up without the company's folders, and the log written so far.
        Assert.Contains("href=\"/settings/system/support-file\"", system, StringComparison.Ordinal);
        using var download = await browser.GetAsync("/settings/system/support-file");
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal("application/zip", download.Content.Headers.ContentType?.MediaType);
        Assert.StartsWith("openbook-support-", download.Content.Headers.ContentDisposition?.FileName?.Trim('"'), StringComparison.Ordinal);
        using var zip = new System.IO.Compression.ZipArchive(await download.Content.ReadAsStreamAsync());
        Assert.Contains(zip.Entries, e => e.FullName == "README.txt");
        using var about = new StreamReader(zip.GetEntry("about.txt")!.Open());
        var aboutText = await about.ReadToEndAsync();
        Assert.Contains("Install           Desktop", aboutText, StringComparison.Ordinal);
        Assert.DoesNotContain(DataFolder, aboutText, StringComparison.OrdinalIgnoreCase);

        var backup = await browser.GetStringAsync("/backup");
        Assert.Contains("OpenBook Desktop backs up every day", backup, StringComparison.Ordinal);
        Assert.Contains("/backup/download", backup, StringComparison.Ordinal);

        var users = await browser.GetStringAsync("/settings/users");
        Assert.Contains("can only be reached from this computer", users, StringComparison.Ordinal);
    }

    // First-day walkthrough of Desktop (2026-12-12): the pages a new owner reads speak about this computer, not a server.
    [Fact]
    public async Task Desktop_first_day_pages_speak_about_this_computer()
    {
        await DesktopAsync();
        var browser = _app!.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        // A forgotten password: the whole command to run, not just its name.
        var login = await browser.GetStringAsync("/login");
        Assert.Contains("Right-click OpenBook&#x27;s icon by the clock and choose Reset password", login, StringComparison.Ordinal);
        Assert.Contains("reset-password yourname</code>", login, StringComparison.Ordinal);
        Assert.Contains(WebUtility.HtmlEncode(Installation.CommandProgram), login, StringComparison.Ordinal);
        Assert.DoesNotContain("On the computer running OpenBook", login, StringComparison.Ordinal);
        await SignInAsync(browser);

        // The default backups beside the company file share its disk, so Getting started asks for somewhere else.
        var backupFolder = _app.Services.GetRequiredService<Installation>().BackupFolder!;
        await InScope(sp => sp.GetRequiredService<ScheduledBackupService>().SetUpDefaultAsync(backupFolder));
        Assert.False(StepDone(await browser.GetStringAsync("/"), "Keep backups off this computer"));
        await InScope(sp => sp.GetRequiredService<ScheduledBackupService>().UpdateAsync(new BackupScheduleDetails(true, BackupFrequency.Daily,
            DayOfWeek.Sunday, ScheduledBackupService.DefaultHour, BackupDestination.Folder, Path.Combine(_folder, "USB drive", "OpenBook")), null));
        var home = await browser.GetStringAsync("/");
        Assert.DoesNotContain("Schedule backups", home, StringComparison.Ordinal);
        Assert.True(StepDone(home, "Keep backups off this computer"));

        var company = await browser.GetStringAsync("/settings/company");
        Assert.Contains("This computer&#x27;s: ", company, StringComparison.Ordinal);
        Assert.DoesNotContain("((", company, StringComparison.Ordinal);

        // Email: no link address customers could never reach, and where the test folder is.
        var email = await browser.GetStringAsync("/settings/email");
        Assert.Contains("leave this empty: customers get the PDF attached instead", email, StringComparison.Ordinal);
        Assert.Contains(WebUtility.HtmlEncode(Path.Combine(DataFolder, "mail")), email, StringComparison.Ordinal);
    }

    // Desktop first day (2026-12-12): the session cookie ends with the browser, so the owner signed in every morning.
    [Fact]
    public async Task Desktop_can_keep_the_owner_signed_in_until_they_sign_out_or_the_password_changes()
    {
        await DesktopAsync();
        var browser = _app!.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        Assert.Contains("Keep me signed in on this computer", await browser.GetStringAsync("/login"), StringComparison.Ordinal);

        // Not ticked: nothing is kept.
        Assert.Null(SetCookie(await SignInAsync(browser), KeptSignIn.Cookie));

        var kept = SetCookie(await SignInAsync(_app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false }), staySignedIn: true), KeptSignIn.Cookie);
        Assert.False(string.IsNullOrEmpty(kept));

        // The browser was closed: a new one with only the kept cookie is signed in from the sign-in page.
        var reopened = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        async Task<HttpResponseMessage> OpenAsync(string path, string cookie)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Add("Cookie", cookie);
            return await reopened.SendAsync(request);
        }
        var signIn = await OpenAsync("/login", $"{KeptSignIn.Cookie}={kept}");
        Assert.Equal(HttpStatusCode.Redirect, signIn.StatusCode);
        var session = SetCookie(signIn, "OpenBook.Auth");
        Assert.False(string.IsNullOrEmpty(session));
        Assert.False(string.IsNullOrEmpty(SetCookie(signIn, KeptSignIn.Cookie)), "Each use starts the 30 days again.");
        Assert.Equal(HttpStatusCode.OK, (await OpenAsync("/", $"OpenBook.Auth={session}")).StatusCode);

        // A new password ends it: the cookie names the old security stamp.
        await InScope(sp => sp.GetRequiredService<AuthService>().ResetPasswordAsync("owner", "a brand new password", "test"));
        var refused = await OpenAsync("/login", $"{KeptSignIn.Cookie}={kept}");
        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        Assert.Equal("", SetCookie(refused, KeptSignIn.Cookie));
    }

    // Kept signed in, Desktop signs in by itself, so nobody sees a sign-in page: the page they come back to has to say
    // that what they sent wasn't saved.
    [Fact]
    public async Task Desktop_says_a_form_sent_after_the_session_ended_wasnt_saved()
    {
        await DesktopAsync();
        var kept = SetCookie(await SignInAsync(_app!.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false }), staySignedIn: true), KeptSignIn.Cookie);
        var browser = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        var cookies = $"{KeptSignIn.Cookie}={kept}";
        async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path)
        {
            using var request = new HttpRequestMessage(method, path);
            request.Headers.Add("Cookie", cookies);
            request.Headers.Referrer = new Uri("http://localhost/assets/new");
            if (method == HttpMethod.Post)
                request.Content = new FormUrlEncodedContent([new("name", "Delivery van")]);
            return await browser.SendAsync(request);
        }

        var signIn = await SendAsync(HttpMethod.Post, "/assets");
        var again = await SendAsync(HttpMethod.Get, signIn.Headers.Location!.OriginalString);
        Assert.Equal("/assets/new?lost=1", again.Headers.Location?.OriginalString.Replace("http://localhost", "", StringComparison.Ordinal));
        cookies = $"OpenBook.Auth={SetCookie(again, "OpenBook.Auth")}";
        Assert.Contains("wasn&#x27;t saved", await (await SendAsync(HttpMethod.Get, "/assets/new?lost=1")).Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Signing_out_forgets_the_kept_sign_in()
    {
        await DesktopAsync();
        var browser = _app!.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await SignInAsync(browser, staySignedIn: true);
        var page = await browser.GetStringAsync("/");
        var logout = await browser.PostAsync("/logout", new FormUrlEncodedContent(
            [new("__RequestVerificationToken", WebUtility.HtmlDecode(Token().Match(page).Groups[1].Value))]));
        Assert.Equal("", SetCookie(logout, KeptSignIn.Cookie));
    }

    // Security review, 2026-12-13: deleting the browser's cookie left any copy of it working.
    [Fact]
    public async Task Signing_out_ends_a_copy_of_the_kept_sign_in_too()
    {
        await DesktopAsync();
        var browser = _app!.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var copy = SetCookie(await SignInAsync(browser, staySignedIn: true), KeptSignIn.Cookie);
        Assert.False(string.IsNullOrEmpty(copy));

        var elsewhere = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        async Task<HttpResponseMessage> OpenAsync()
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/login");
            request.Headers.Add("Cookie", $"{KeptSignIn.Cookie}={copy}");
            return await elsewhere.SendAsync(request);
        }
        Assert.Equal(HttpStatusCode.Redirect, (await OpenAsync()).StatusCode);

        var page = await browser.GetStringAsync("/");
        var logout = await browser.PostAsync("/logout", new FormUrlEncodedContent(
            [new("__RequestVerificationToken", WebUtility.HtmlDecode(Token().Match(page).Groups[1].Value))]));
        Assert.Equal(HttpStatusCode.Redirect, logout.StatusCode);

        var refused = await OpenAsync();
        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        Assert.Null(SetCookie(refused, "OpenBook.Auth"));
        Assert.Equal("", SetCookie(refused, KeptSignIn.Cookie));
    }

    // The tray icon's Reset password item, so a forgotten password doesn't mean Command Prompt.
    [Fact]
    public async Task The_tray_icon_can_reset_a_password()
    {
        await DesktopAsync();
        var reset = _app!.Services.GetRequiredService<DesktopPasswordReset>();
        Assert.Equal(["owner"], await reset.UsersAsync());
        Assert.NotNull(await reset.ResetAsync("owner", "short"));
        Assert.NotNull(await reset.ResetAsync("nobody", "a brand new password"));
        Assert.Null(await reset.ResetAsync("owner", "a brand new password"));

        var browser = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await SignInAsync(browser, password: "a brand new password");
        var audit = await InScope(sp => sp.GetRequiredService<OpenBookDbContext>().AuditRecords.Where(a => a.EntityType == "user").ToListAsync());
        Assert.Contains(audit, a => a.Actor.StartsWith("tray:", StringComparison.Ordinal));
    }

    // One click instead of typing a full path: a cloud folder found on this computer.
    [Fact]
    public async Task Desktop_backs_up_to_a_cloud_folder_in_one_click()
    {
        var oneDrive = Path.Combine(_folder, "OneDrive");
        Directory.CreateDirectory(oneDrive);
        await DesktopAsync(("OpenBook:Desktop:CloudFolders:OneDrive", oneDrive), ("OpenBook:Desktop:CloudFolders:Dropbox", Path.Combine(_folder, "not there")));
        var installation = _app!.Services.GetRequiredService<Installation>();
        await InScope(sp => sp.GetRequiredService<ScheduledBackupService>().SetUpDefaultAsync(installation.BackupFolder!));
        var browser = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await SignInAsync(browser);

        var page = await browser.GetStringAsync("/backup");
        Assert.Contains("Back up to OneDrive", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Dropbox</button>", page, StringComparison.Ordinal);

        // Only a folder OpenBook found counts, never a path someone posts.
        var refused = await browser.PostAsync("/backup/schedule/cloud", Form(page, ("cloud", "Dropbox")));
        Assert.Contains("scheduleError", refused.Headers.Location?.ToString(), StringComparison.Ordinal);

        var saved = await browser.PostAsync("/backup/schedule/cloud", Form(page, ("cloud", "OneDrive")));
        Assert.Equal("/backup?scheduled=cloud", saved.Headers.Location?.ToString());
        var schedule = await InScope(sp => sp.GetRequiredService<ScheduledBackupService>().GetAsync());
        Assert.Equal(Path.Combine(oneDrive, CloudFolders.Subfolder), schedule.FolderPath);
        Assert.True(schedule.Enabled);
        Assert.Equal(ScheduledBackupService.DefaultHour, schedule.Hour);
        Assert.True(Directory.Exists(schedule.FolderPath));

        page = await browser.GetStringAsync("/backup");
        Assert.Contains("Backups go to OneDrive", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Back up to OneDrive", page, StringComparison.Ordinal);
        Assert.True(StepDone(await browser.GetStringAsync("/"), "Keep backups off this computer"));
    }

    // Most owners never set up SMTP: the email page still writes the email, for their own email program to send.
    [Fact]
    public async Task Without_email_set_up_an_invoice_email_opens_in_the_owners_email_program()
    {
        await DesktopAsync();
        var invoice = await InScope(async sp =>
        {
            var income = await sp.GetRequiredService<OpenBook.Application.Accounts.AccountService>().CreateAsync(
                new OpenBook.Application.Accounts.CreateAccountCommand("Consulting Income", OpenBook.Domain.Accounts.AccountType.Income, "4000"));
            var item = await sp.GetRequiredService<OpenBook.Application.Sales.ItemService>().CreateAsync(
                new OpenBook.Domain.Sales.ItemDetails("Consulting", OpenBook.Domain.Sales.ItemType.Service, income.Id, 100m, Taxable: false));
            var customer = await sp.GetRequiredService<OpenBook.Application.Sales.CustomerService>().CreateAsync(
                new OpenBook.Domain.Sales.CustomerDetails("Acme Corp", Email: "ap@acme.test"));
            return await sp.GetRequiredService<OpenBook.Application.Sales.InvoiceService>().CreateAsync(new OpenBook.Application.Sales.CreateInvoiceCommand(
                customer.Id, new DateOnly(2026, 3, 1), [new OpenBook.Domain.Sales.SalesLineDraft(item.Id, null, 2m, 100m)]));
        });
        var browser = _app!.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await SignInAsync(browser);

        var path = $"/sales/email/invoices/{invoice.Id}";
        var page = await browser.GetStringAsync(path);
        Assert.Contains("Email isn&#x27;t set up yet", page, StringComparison.Ordinal);
        Assert.Contains($"formaction=\"{path}/draft\"", page, StringComparison.Ordinal);
        Assert.Contains("Open in my email program", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Send a test to me", page, StringComparison.Ordinal);

        var draft = await browser.PostAsync(path + "/draft", Form(page, ("Input.To", "ap@acme.test"), ("Input.Subject", "Your invoice"), ("Input.Body", "Thanks!")));
        Assert.Equal(HttpStatusCode.OK, draft.StatusCode);
        Assert.Equal("message/rfc822", draft.Content.Headers.ContentType?.MediaType);
        Assert.EndsWith(".eml", draft.Content.Headers.ContentDisposition?.FileName?.Trim('"'), StringComparison.Ordinal);
        Assert.Contains("X-Unsent: 1", await draft.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    private static FormUrlEncodedContent Form(string page, params (string Key, string Value)[] fields)
    {
        var form = new List<KeyValuePair<string, string>> { new("__RequestVerificationToken", WebUtility.HtmlDecode(Token().Match(page).Groups[1].Value)) };
        form.AddRange(fields.Select(f => new KeyValuePair<string, string>(f.Key, f.Value)));
        return new FormUrlEncodedContent(form);
    }

    /// <summary>Whether the Getting started line holding <paramref name="text"/> is ticked.</summary>
    private static bool StepDone(string page, string text)
    {
        var at = page.IndexOf(text, StringComparison.Ordinal);
        Assert.True(at >= 0, $"No step \"{text}\".");
        var item = page.LastIndexOf("<li", at, StringComparison.Ordinal);
        return page[item..at].StartsWith("<li class=\"done\"", StringComparison.Ordinal);
    }

    [Fact]
    public async Task Settings_Companies_lists_the_install_s_companies_and_archives_a_closed_one()
    {
        await DesktopAsync();
        var list = _app!.Services.GetRequiredService<CompanySwitch>().Companies!;
        var other = list.Add("Other Co");
        var browser = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await SignInAsync(browser);

        var page = await browser.GetStringAsync(CompanyEndpoints.Page);
        Assert.Contains("Desk Co", page, StringComparison.Ordinal);
        Assert.Contains("Open now", page, StringComparison.Ordinal);
        Assert.Contains("Other Co", page, StringComparison.Ordinal);
        Assert.Equal("Desk Co", list.Open.Name);
        Assert.Contains(CompanyEndpoints.Page, await browser.GetStringAsync("/settings"), StringComparison.Ordinal);

        // The open company can't be archived; another can, and shows again when asked.
        var refused = await browser.PostAsync(CompanyEndpoints.Page + "/archive", Form(page, ("id", CompanyList.FirstId), ("archived", "true")));
        Assert.Contains("error=company.archive_open", refused.Headers.Location!.OriginalString, StringComparison.Ordinal);
        var archived = await browser.PostAsync(CompanyEndpoints.Page + "/archive", Form(page, ("id", other.Id), ("archived", "true")));
        Assert.Equal(HttpStatusCode.Redirect, archived.StatusCode);
        Assert.True(list.Find(other.Id)!.Archived);
        Assert.Contains("Archived companies", await browser.GetStringAsync(CompanyEndpoints.Page + "?archived=true"), StringComparison.Ordinal);
        await browser.PostAsync(CompanyEndpoints.Page + "/archive", Form(page, ("id", other.Id), ("archived", "false")));
        Assert.False(list.Find(other.Id)!.Archived);
    }

    [Fact]
    public async Task Opening_or_starting_a_company_takes_the_password_and_nothing_switches_without_it()
    {
        await DesktopAsync();
        var companies = _app!.Services.GetRequiredService<CompanySwitch>();
        var other = companies.Companies!.Add("Other Co");
        var browser = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await SignInAsync(browser);
        var page = await browser.GetStringAsync(CompanyEndpoints.Page);

        var open = await browser.PostAsync(CompanyEndpoints.Page + "/open", Form(page, ("id", other.Id), ("password", "wrong")));
        Assert.Contains("error=auth.wrong_password", open.Headers.Location!.OriginalString, StringComparison.Ordinal);
        var unknown = await browser.PostAsync(CompanyEndpoints.Page + "/open", Form(page, ("id", "nobody"), ("password", Password)));
        Assert.Contains("error=company.not_found", unknown.Headers.Location!.OriginalString, StringComparison.Ordinal);

        using var form = new MultipartFormDataContent
        {
            { new StringContent(WebUtility.HtmlDecode(Token().Match(page).Groups[1].Value)), "__RequestVerificationToken" },
            { new StringContent("Third Co"), "name" },
            { new StringContent("wrong"), "password" },
        };
        var started = await browser.PostAsync(CompanyEndpoints.Page + "/new", form);
        Assert.Contains("error=auth.wrong_password", started.Headers.Location!.OriginalString, StringComparison.Ordinal);

        Assert.False(companies.Switching);
        Assert.Equal(2, companies.Companies.All.Count);
        Assert.Equal(CompanyList.FirstId, companies.Companies.Open.Id);

        // The page a switching browser waits on answers anyone, and only "opening" until its company is open.
        var anonymous = _app.CreateClient();
        var waiting = await anonymous.GetAsync(CompanyEndpoints.ArrivedPath + "?t=nonsense");
        Assert.Equal(HttpStatusCode.Accepted, waiting.StatusCode);
    }

    [Fact]
    public async Task A_server_keeps_one_company()
    {
        _app = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:OpenBook", $"Data Source={Path.Combine(_folder, "server.db")}");
            b.UseSetting("OpenBook:DataProtectionKeys", Path.Combine(_folder, "keys"));
            b.UseEnvironment("Development");
        });
        await InScope(sp => sp.GetRequiredService<CompanySetupService>().SetUpAsync(
            new SetUpCompanyCommand("Server Co", BusinessType.SoleProprietorship, "USD", 1, "owner", Password)));
        Assert.False(_app.Services.GetRequiredService<CompanySwitch>().Available);
        var browser = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await SignInAsync(browser);

        Assert.Contains("keeps one company", await browser.GetStringAsync(CompanyEndpoints.Page), StringComparison.Ordinal);
        Assert.DoesNotContain(CompanyEndpoints.Page, await browser.GetStringAsync("/settings"), StringComparison.Ordinal);
    }

    // Elsewhere a named pipe is a socket, and a client can reach one that's closing after the command before.
    [WindowsFact]
    public async Task The_tray_icon_backs_up_and_quits_through_a_pipe_named_in_the_running_file()
    {
        await DesktopAsync();
        var installation = _app!.Services.GetRequiredService<Installation>();
        await InScope(sp => sp.GetRequiredService<ScheduledBackupService>().SetUpDefaultAsync(installation.BackupFolder!));
        using var running = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(installation.RunningFile!));
        var pipe = running.RootElement.GetProperty("Control").GetString()!;
        Assert.Equal(DesktopHost.ControlPipe(installation), pipe);

        var answer = await SendAsync(pipe, "backup");
        Assert.StartsWith("ok " + ScheduledBackupService.QuitPrefix, answer, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(installation.BackupFolder!, answer![3..])));
        Assert.Equal("unknown", await SendAsync(pipe, "dance"));

        var stopping = new TaskCompletionSource();
        _app.Services.GetRequiredService<Microsoft.Extensions.Hosting.IHostApplicationLifetime>().ApplicationStopping.Register(() => stopping.TrySetResult());
        Assert.Equal("bye", await SendAsync(pipe, "quit"));
        await stopping.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    private static async Task<string?> SendAsync(string pipe, string command)
    {
        await using var client = new System.IO.Pipes.NamedPipeClientStream(".", pipe, System.IO.Pipes.PipeDirection.InOut,
            System.IO.Pipes.PipeOptions.Asynchronous | System.IO.Pipes.PipeOptions.CurrentUserOnly);
        await client.ConnectAsync(10_000);
        using var reader = new StreamReader(client, leaveOpen: true);
        await using var writer = new StreamWriter(client, leaveOpen: true) { AutoFlush = true };
        await writer.WriteLineAsync(command);
        return await reader.ReadLineAsync();
    }

    [Fact]
    public async Task Quit_is_only_for_the_desktop()
    {
        _app = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:OpenBook", $"Data Source={Path.Combine(_folder, "server.db")}");
            b.UseSetting("OpenBook:DataProtectionKeys", Path.Combine(_folder, "keys"));
            b.UseEnvironment("Development");
        });
        await InScope(sp => sp.GetRequiredService<CompanySetupService>().SetUpAsync(
            new SetUpCompanyCommand("Server Co", BusinessType.SoleProprietorship, "USD", 1, "owner", Password)));
        Assert.False(_app.Services.GetRequiredService<Installation>().IsDesktop);
        var browser = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await SignInAsync(browser);

        var system = await browser.GetStringAsync("/settings/system");
        Assert.Contains("Data protection keys", system, StringComparison.Ordinal);
        Assert.DoesNotContain("/settings/system/quit", system, StringComparison.Ordinal);
        Assert.DoesNotContain("can only be reached from this computer", await browser.GetStringAsync("/settings/users"), StringComparison.Ordinal);

        // A server keeps its wording: whoever runs it resets passwords, and backups are scheduled like anything else.
        var serverLogin = await browser.GetStringAsync("/login");
        Assert.Contains("On the computer running OpenBook, run it with reset-password", serverLogin, StringComparison.Ordinal);
        Assert.DoesNotContain("Keep me signed in", serverLogin, StringComparison.Ordinal);
        Assert.DoesNotContain("Back up to", await browser.GetStringAsync("/backup"), StringComparison.Ordinal);
        var home = await browser.GetStringAsync("/");
        Assert.Contains("Schedule backups", home, StringComparison.Ordinal);
        Assert.DoesNotContain("Keep backups off this computer", home, StringComparison.Ordinal);
        Assert.Contains("The server&#x27;s: ", await browser.GetStringAsync("/settings/company"), StringComparison.Ordinal);
        Assert.DoesNotContain("leave this empty: customers get the PDF attached instead", await browser.GetStringAsync("/settings/email"), StringComparison.Ordinal);
    }
}
