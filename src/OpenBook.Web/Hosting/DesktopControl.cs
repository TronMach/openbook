using System.IO.Pipes;
using System.Security.Claims;
using System.Text;
using OpenBook.Application;
using OpenBook.Application.Companies;
using OpenBook.Web.Security;

namespace OpenBook.Web.Hosting;

/// <summary>
/// Quitting OpenBook Desktop: a backup to the schedule's destination first (so closing always leaves a fresh copy), then
/// the server stops. Used by Settings > System's Quit button and by the tray icon through <see cref="DesktopControlService"/>.
/// </summary>
public sealed class DesktopQuit(IServiceScopeFactory scopes, SetupState setup, IHostApplicationLifetime lifetime, Installation installation)
{
    private static readonly ClaimsPrincipal SystemPrincipal = new(new ClaimsIdentity(
        [new Claim(ClaimTypes.Name, RecurringPostingService.Actor)], authenticationType: "system"));

    /// <summary>Null when there's nothing to back up yet (no company, or no backup schedule).</summary>
    public async Task<BackupRunResult?> BackUpAsync(CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        if (!await setup.CheckAsync(scope.ServiceProvider.GetRequiredService<CompanySetupService>(), ct))
            return null;
        scope.ServiceProvider.GetRequiredService<CircuitUser>().Principal = SystemPrincipal;
        var backups = scope.ServiceProvider.GetRequiredService<ScheduledBackupService>();
        // A company set up a moment ago has no schedule until the backup job's first minute: give it its folder now, so
        // quitting or switching straight after setup still leaves a copy.
        if (installation.BackupFolder is { } folder)
            await backups.SetUpDefaultAsync(folder, ct);
        return await backups.RunBeforeQuitAsync(ct);
    }

    public void Stop() => lifetime.StopApplication();

    /// <summary>How a backup before quitting went, in a sentence for people.</summary>
    public static string Describe(BackupRunResult? result) => result switch
    {
        null => "There was nothing to back up yet.",
        { Succeeded: true } => $"Your books were backed up first ({result.FileName}).",
        _ => $"The backup before quitting didn't work: {result.Error}",
    };
}

/// <summary>
/// "Reset password…" on OpenBook Desktop's tray icon (first-day walkthrough, 2026-12-12): the same reset as the
/// <c>reset-password</c> command (<see cref="AuthService.ResetPasswordAsync"/>: other sessions end, passkeys are removed,
/// audited), without quitting or a command prompt. Only the Windows user running OpenBook reaches it, through the pipe,
/// who could already read or replace the company file.
/// </summary>
public sealed class DesktopPasswordReset(IServiceScopeFactory scopes, SetupState setup)
{
    /// <summary>Active users' names, for the dialog to choose from; empty before setup.</summary>
    public async Task<IReadOnlyList<string>> UsersAsync(CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        if (!await setup.CheckAsync(scope.ServiceProvider.GetRequiredService<CompanySetupService>(), ct))
            return [];
        return [.. (await scope.ServiceProvider.GetRequiredService<ICompanyStore>().ListUsersAsync(ct))
            .Where(u => u.IsActive).Select(u => u.Username).Order(StringComparer.Ordinal)];
    }

    /// <summary>Null when the password was reset; otherwise why not, in a sentence.</summary>
    public async Task<string?> ResetAsync(string username, string password, CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        if (!await setup.CheckAsync(scope.ServiceProvider.GetRequiredService<CompanySetupService>(), ct))
            return "There's no company yet: set it up in the browser first.";
        try
        {
            await scope.ServiceProvider.GetRequiredService<AuthService>()
                .ResetPasswordAsync(username, password, $"tray:{Environment.UserName}", ct: ct);
            return null;
        }
        catch (OpenBook.Domain.Common.DomainException ex)
        {
            return ex.Message;
        }
    }
}

/// <summary>
/// The tray icon's line to the server it belongs to: a named pipe only the Windows user running OpenBook can open
/// (<see cref="PipeOptions.CurrentUserOnly"/>), named in <see cref="Installation.RunningFile"/>. One command per
/// connection, a line each way: <c>backup</c> answers <c>ok {file}</c>, <c>none</c> or <c>failed {reason}</c>;
/// <c>quit</c> answers <c>bye</c> and stops the server (the tray backs up first); <c>update</c> answers
/// <c>ready {version}</c> (downloaded and checked), <c>available {version}</c> or <c>none</c>; <c>install</c> (or
/// <c>install-anyway</c>, past a failed backup) backs up, starts the installer and stops, answering <c>installing</c> or
/// <c>failed {reason}</c>; <c>users</c> answers <c>users</c> and the active usernames, tab-separated;
/// <c>reset-password</c>, followed by a line with the username and one with the new password, answers <c>ok</c> or
/// <c>failed {reason}</c> (<see cref="DesktopPasswordReset"/>).
/// </summary>
internal sealed partial class DesktopControlService(
    Installation installation, DesktopQuit quit, UpdateService updates, DesktopPasswordReset passwords, CompanySwitch companies,
    ILogger<DesktopControlService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var name = DesktopHost.ControlPipe(installation);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(stoppingToken);
                await AnswerAsync(pipe, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Whatever one command does, the tray keeps working: an exception here would stop the whole app.
                LogFailed(ex);
                await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
            }
        }
    }

    private async Task AnswerAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
        await using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
        var command = (await reader.ReadLineAsync(ct))?.Trim();
        switch (command)
        {
            case "backup":
                var result = await quit.BackUpAsync(ct);
                await writer.WriteLineAsync(result switch
                {
                    null => "none",
                    { Succeeded: true } => $"ok {result.FileName}",
                    _ => $"failed {OneLine(result.Error)}",
                });
                break;
            case "quit":
                LogQuit();
                await writer.WriteLineAsync("bye");
                quit.Stop();
                break;
            case "update":
                await writer.WriteLineAsync(updates.Status switch
                {
                    { Ready: not null, Available: { } ready } => $"ready {ready.Version}",
                    { Available: { } available } => $"available {available.Version}",
                    _ => "none",
                });
                break;
            case "install" or "install-anyway":
                var refusal = await updates.InstallAsync(command == "install-anyway", ct);
                await writer.WriteLineAsync(refusal is null ? "installing" : $"failed {OneLine(refusal)}");
                break;
            case "users":
                await writer.WriteLineAsync(string.Join('\t', ["users", .. await passwords.UsersAsync(ct)]));
                break;
            case "reset-password":
                var username = (await reader.ReadLineAsync(ct))?.Trim() ?? "";
                var password = await reader.ReadLineAsync(ct) ?? "";
                var problem = await passwords.ResetAsync(username, password, ct);
                var who = SignInLog.Name(username);
                if (problem is null)
                    LogReset(who);
                await writer.WriteLineAsync(problem is null ? "ok" : $"failed {OneLine(problem)}");
                break;
            case "companies":
                // Each company the list shows as its id and name, the open one's id marked with a star.
                var list = companies.Companies;
                await writer.WriteLineAsync(string.Join('\t', ["companies", .. list is null ? [] : list.Shown.SelectMany(c =>
                    new[] { (c.Id == list.Open.Id ? "*" : "") + c.Id, OneLine(c.DisplayName).Replace('\t', ' ') })]));
                break;
            case "open":
                var id = (await reader.ReadLineAsync(ct))?.Trim() ?? "";
                var anyway = (await reader.ReadLineAsync(ct))?.Trim() == "anyway";
                await writer.WriteLineAsync(await OpenCompanyAsync(id, anyway, ct));
                break;
            default:
                await writer.WriteLineAsync("unknown");
                break;
        }
    }

    private static string OneLine(string? text) => (text ?? "unknown error").ReplaceLineEndings(" ");

    // Companies on the tray icon (L19): the one picked opens once this one is backed up, in a new browser tab. Only the
    // Windows user running OpenBook reaches the pipe, who could open either company's file anyway.
    private async Task<string> OpenCompanyAsync(string id, bool anyway, CancellationToken ct)
    {
        if (companies.Companies?.Find(id) is not { Archived: false } target)
            return "unknown";
        if (target.Id == companies.Companies.Open.Id)
            return "same";
        if (companies.Switching)
            return "busy";
        var backup = await quit.BackUpAsync(ct);
        if (backup is { Succeeded: false } && !anyway)
            return $"failed {OneLine(backup.Error)}";
        LogOpen(target.Id);
        _ = Task.Run(async () =>
        {
            // After the answer has gone down the pipe.
            await Task.Delay(200, CancellationToken.None);
            companies.Open(target, openBrowser: true);
        }, CancellationToken.None);
        return "opening";
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Company {Company} opened from the tray icon.")]
    private partial void LogOpen(string company);

    [LoggerMessage(Level = LogLevel.Information, Message = "Quit from the tray icon.")]
    private partial void LogQuit();

    [LoggerMessage(Level = LogLevel.Information, Message = "Password reset for {Username} from the tray icon.")]
    private partial void LogReset(string username);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The tray icon's connection failed.")]
    private partial void LogFailed(Exception ex);
}
