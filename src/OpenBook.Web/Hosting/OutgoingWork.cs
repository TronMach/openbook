namespace OpenBook.Web.Hosting;

/// <summary>
/// Whether the open company's outgoing work waits (2026-12-18): a company started from a backup (Settings > Companies) is a
/// copy of another company's books, with the same customers' saved cards, the same payment, bank and channel connections,
/// mailbox and webhook subscribers. Until an admin turns its connections on (the banner on every page), the jobs that would
/// act for the original wait: scheduled emails and the closing of outdated payment links, bank and channel syncs, the bills
/// mailbox, webhooks, and in the hourly job automatic card payments, recurring invoices and gifts, late fees, reminders and
/// scheduled reports. Payment providers' calls are answered 503, so they come again. What a person does by hand (Send,
/// Charge) still goes. The flag is kept in <c>companies.json</c> (<see cref="CompanyEntry.OutgoingPaused"/>); one per
/// company, so one per process.
/// </summary>
public sealed partial class OutgoingWork
{
    private readonly Lock _lock = new();
    private TaskCompletionSource? _on;

    public OutgoingWork()
    {
    }

    /// <param name="paused">Paused from the start (tests).</param>
    public OutgoingWork(bool paused)
    {
        if (paused)
            Pause();
    }

    /// <summary>True while the company's connections are paused.</summary>
    public bool Paused
    {
        get
        {
            lock (_lock)
                return _on is not null;
        }
    }

    /// <summary>Pauses outgoing work (before the company's jobs start).</summary>
    public void Pause()
    {
        lock (_lock)
            _on ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>Turns outgoing work on; the jobs that waited run at once. False when it wasn't paused.</summary>
    public bool Resume()
    {
        TaskCompletionSource? on;
        lock (_lock)
        {
            on = _on;
            _on = null;
        }

        on?.TrySetResult();
        return on is not null;
    }

    /// <summary>Done when outgoing work is on (at once when it isn't paused).</summary>
    public Task WhenOnAsync(CancellationToken ct)
    {
        lock (_lock)
            return _on is null ? Task.CompletedTask : _on.Task.WaitAsync(ct);
    }

    /// <summary>A job that only sends or fetches: waits here while paused, saying so once in the log.</summary>
    public async Task WaitUntilOnAsync(string job, ILogger logger, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(logger);
        if (!Paused)
            return;
        LogPaused(logger, job);
        await WhenOnAsync(ct);
        LogResumed(logger, job);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Job} paused: this company was started from a backup, and an admin hasn't turned its connections on.")]
    private static partial void LogPaused(ILogger logger, string job);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Job} running again: connections were turned on.")]
    private static partial void LogResumed(ILogger logger, string job);
}

/// <summary>
/// A job's beat: its timer's ticks, and while outgoing work is paused also the moment it's turned on, so what waited
/// catches up at once rather than at the next tick.
/// </summary>
public sealed class JobBeat(TimeSpan period, OutgoingWork outgoing) : IDisposable
{
    private readonly PeriodicTimer _timer = new(period);
    private Task<bool>? _tick;

    /// <summary>False once the timer is stopped.</summary>
    public async Task<bool> NextAsync(CancellationToken ct)
    {
        // The tick asked for stays asked for when a resume comes first: a timer takes one waiter at a time.
        _tick ??= _timer.WaitForNextTickAsync(ct).AsTask();
        if (outgoing.Paused)
        {
            var on = outgoing.WhenOnAsync(ct);
            if (await Task.WhenAny(_tick, on) == on)
            {
                await on;
                return true;
            }
        }

        var more = await _tick;
        _tick = null;
        return more;
    }

    public void Dispose() => _timer.Dispose();
}
