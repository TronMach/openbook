using OpenBook.Application.Webhooks;

namespace OpenBook.Web.Security;

/// <summary>Sends webhook deliveries every few seconds: new audit records become deliveries, then due ones are posted.</summary>
internal sealed partial class WebhookDispatchService(
    IServiceScopeFactory scopes, OpenBook.Application.IJobLeases leases, Diagnostics.JobStatus status, Hosting.OutgoingWork outgoing, ILogger<WebhookDispatchService> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var beat = new Hosting.JobBeat(Interval, outgoing);
        do
        {
            // A company started from a backup: nothing goes out until an admin turns its connections on.
            await outgoing.WaitUntilOnAsync("Webhooks", logger, stoppingToken);
            var started = DateTimeOffset.UtcNow;
            string? error = null;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var company = scope.ServiceProvider.GetRequiredService<OpenBook.Application.Companies.CompanySetupService>();
                // With several servers on one database, one of them sends (JobLeases).
                if (await company.IsSetUpAsync(stoppingToken) && await leases.TryAcquireAsync("webhooks", TimeSpan.FromMinutes(1), stoppingToken))
                    await scope.ServiceProvider.GetRequiredService<WebhookDispatcher>()
                        .RunOnceAsync(token => leases.TryAcquireAsync("webhooks", TimeSpan.FromMinutes(1), token), stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                // A database hiccup (or a restore in progress) mustn't stop the service; the next tick retries.
                LogFailed(ex);
                error = Diagnostics.JobStatus.Describe(ex);
            }

            status.Record("Webhooks", started, DateTimeOffset.UtcNow - started, error);
        }
        while (await beat.NextAsync(stoppingToken));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Webhook dispatch failed; retrying shortly.")]
    private partial void LogFailed(Exception ex);
}
