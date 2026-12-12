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
using OpenBook.Web.Hosting;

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

    private async Task<WebApplicationFactory<Program>> DesktopAsync()
    {
        _app = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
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

    private static async Task SignInAsync(HttpClient browser)
    {
        var page = await browser.GetStringAsync("/login");
        var response = await browser.PostAsync("/login", new FormUrlEncodedContent(
        [
            new("_handler", "login"), new("__RequestVerificationToken", WebUtility.HtmlDecode(Token().Match(page).Groups[1].Value)),
            new("Input.Username", "owner"), new("Input.Password", Password),
        ]));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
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
        Assert.Contains("Quit OpenBook from its icon by the clock", login, StringComparison.Ordinal);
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

    /// <summary>Whether the Getting started line holding <paramref name="text"/> is ticked.</summary>
    private static bool StepDone(string page, string text)
    {
        var at = page.IndexOf(text, StringComparison.Ordinal);
        Assert.True(at >= 0, $"No step \"{text}\".");
        var item = page.LastIndexOf("<li", at, StringComparison.Ordinal);
        return page[item..at].StartsWith("<li class=\"done\"", StringComparison.Ordinal);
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
        Assert.Contains("On the computer running OpenBook, run it with reset-password", await browser.GetStringAsync("/login"), StringComparison.Ordinal);
        var home = await browser.GetStringAsync("/");
        Assert.Contains("Schedule backups", home, StringComparison.Ordinal);
        Assert.DoesNotContain("Keep backups off this computer", home, StringComparison.Ordinal);
        Assert.Contains("The server&#x27;s: ", await browser.GetStringAsync("/settings/company"), StringComparison.Ordinal);
        Assert.DoesNotContain("leave this empty: customers get the PDF attached instead", await browser.GetStringAsync("/settings/email"), StringComparison.Ordinal);
    }
}
