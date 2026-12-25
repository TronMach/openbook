using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Data.Sqlite;
using OpenBook.Application;
using OpenBook.Application.Companies;

namespace OpenBook.Web.Hosting;

/// <summary>
/// What <c>Program</c>'s loop needs to open one company after another in the same process (L19, 2026-12-17): the
/// <c>--company</c> argument, the Windows service's own host, putting a backup in place for a company started from one, and
/// forgetting what the last company left in the process before the next opens.
/// </summary>
public static partial class CompanyRun
{
    public const string Argument = "--company";

    /// <summary>Takes <c>--company &lt;name&gt;</c> (or <c>--company=&lt;name&gt;</c>) out of <paramref name="args"/>; null when it isn't there.</summary>
    public static string? TakeCompanyArgument(ref string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        string? company = null;
        var kept = new List<string>(args.Length);
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (string.Equals(arg, Argument, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                company = args[++i];
            else if (arg.StartsWith(Argument + "=", StringComparison.OrdinalIgnoreCase))
                company = arg[(Argument.Length + 1)..];
            else
                kept.Add(arg);
        }

        args = [.. kept];
        return string.IsNullOrWhiteSpace(company) ? null : company.Trim();
    }

    /// <summary>What a command says when <c>--company</c> names no company the install keeps.</summary>
    public static string NoSuchCompany(string name, CompanyList companies)
    {
        ArgumentNullException.ThrowIfNull(companies);
        var names = string.Join(", ", companies.All.Select(c => $"\"{c.DisplayName}\" ({c.Id})"));
        return $"There's no company called \"{name}\". This install keeps: {names}.";
    }

    /// <summary>What the company that opens again says when the one asked for couldn't be opened.</summary>
    public static string CouldNotOpen(CompanyEntry company, Exception error)
    {
        ArgumentNullException.ThrowIfNull(company);
        ArgumentNullException.ThrowIfNull(error);
        var why = error is Domain.Common.DomainException domain ? domain.Message : "Its file couldn't be opened or updated.";
        return $"{company.DisplayName} couldn't be opened, so this company opened again. {why} The log has the details.";
    }

    /// <summary>
    /// A company started from a backup (Settings > Companies): puts the backup in place as its file before it opens, and
    /// pauses its outgoing work (<see cref="OutgoingWork"/>) until an admin turns its connections on, since it's a copy of
    /// another company's books. Returns a problem to show when the backup can't be used (the company then opens empty,
    /// ready to set up).
    /// </summary>
    /// <param name="companyId">The company being opened.</param>
    public static async Task<string?> RestoreAsync(IServiceProvider services, CompanySwitch companies, string? companyId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(companies);
        if (companies.TakeRestore() is not { } backup)
            return null;
        try
        {
            using var scope = services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IBackupService>().RestoreAsync(backup, Path.GetFileName(backup), ct);
            // Kept in the list, so it stays paused when the company is opened again later.
            if (companyId is not null)
                companies.Companies?.SetOutgoingPaused(companyId, true);
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogRestoreFailed(services.GetRequiredService<ILogger<CompanySwitch>>(), ex);
            return ex is Domain.Common.DomainException domain
                ? $"The backup couldn't be used: {domain.Message} The new company is empty, ready to set up or to restore another backup."
                : "The backup couldn't be used. The new company is empty, ready to set up or to restore another backup.";
        }
        finally
        {
            TryDelete(backup);
        }
    }

    /// <summary>Pauses the opening company's outgoing work when its entry says so (started from a backup, not turned on yet).</summary>
    public static void PauseOutgoingIfAsked(IServiceProvider services, CompanySwitch companies, string? companyId)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(companies);
        if (companyId is not null && companies.Companies?.All.FirstOrDefault(c => c.Id == companyId) is { OutgoingPaused: true })
            services.GetRequiredService<OutgoingWork>().Pause();
    }

    /// <summary>The port the company is answering on (Desktop), so the next company answers at the same address.</summary>
    public static int? BoundPort(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var addresses = services.GetService<IServer>()?.Features.Get<IServerAddressesFeature>()?.Addresses;
        foreach (var address in addresses ?? [])
        {
            if (Uri.TryCreate(address.Replace("://+", "://localhost", StringComparison.Ordinal), UriKind.Absolute, out var uri) && uri.Port > 0)
                return uri.Port;
        }

        return null;
    }

    /// <summary>
    /// Forgets what the company that closed left in the process, before the next one opens. Everything else a company holds
    /// is in its own services, which closed with it; <c>CompanyStateTests</c> lists every static that stays, and why.
    /// </summary>
    public static void ResetForNextCompany()
    {
        // The next company's time zone is read when it opens; until then, the server's.
        CompanyTime.Use(null);
        // Pooled connections would keep the closed company's file open (and locked against a copy or a move).
        SqliteConnection.ClearAllPools();
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "{Company} couldn't be opened, so the company that was open opened again.")]
    public static partial void LogCouldNotOpen(ILogger logger, string company, Exception error);

    [LoggerMessage(Level = LogLevel.Critical, Message = "OpenBook stopped: {Reason}")]
    public static partial void LogRefused(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "A new company's backup couldn't be put in place.")]
    private static partial void LogRestoreFailed(ILogger logger, Exception error);

    [LoggerMessage(Level = LogLevel.Critical, Message = "OpenBook couldn't open or update the company file, so it stopped.")]
    private static partial void LogFailed(ILogger logger, Exception error);

    /// <summary>
    /// Runs the loop as a Windows service: this host tells Windows the service has started and when it's asked to stop, and
    /// each company opened in turn runs inside it with <see cref="QuietLifetime"/>. When the loop fails (a company file that
    /// can't be opened), the process ends with an error so Windows' recovery settings start it again.
    /// </summary>
    public static async Task<int> AsWindowsServiceAsync(string[] args, Func<CancellationToken, Task<int>> serve)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            Args = args,
            ContentRootPath = AppContext.BaseDirectory,
        });
        builder.Services.AddWindowsService(o => o.ServiceName = WindowsServerHost.ServiceName);
        // An update of a company file under way is let finish. Everything else has ended well before this: each company's own host
        // gives its work 30 seconds.
        builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromMinutes(10));
        var loop = new Loop(serve);
        builder.Services.AddHostedService(sp =>
        {
            loop.ServiceProvider = sp;
            return loop;
        });
        using var host = builder.Build();
        await host.RunAsync();
        if (loop.Result != 0)
            Environment.Exit(loop.Result);
        return loop.Result;
    }

    private sealed class Loop(Func<CancellationToken, Task<int>> serve) : BackgroundService
    {
        public int Result { get; private set; }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            // Off the thread that tells Windows the service is starting.
            await Task.Yield();
            var lifetime = ServiceProvider?.GetRequiredService<IHostApplicationLifetime>();
            try
            {
                Result = await serve(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                Result = 0;
            }
            catch (Exception ex)
            {
                if (ServiceProvider?.GetService<ILogger<Loop>>() is { } logger)
                    LogFailed(logger, ex);
                Result = 1;
            }
            finally
            {
                lifetime?.StopApplication();
            }
        }

        // Set when the host makes its hosted services.
        public IServiceProvider? ServiceProvider { get; set; }
    }

    /// <summary>A company's lifetime inside the service's host: it neither answers Windows nor stops on Ctrl+C.</summary>
    public sealed class QuietLifetime : IHostLifetime
    {
        public Task WaitForStartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
