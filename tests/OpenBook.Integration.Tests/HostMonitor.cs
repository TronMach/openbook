using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.AspNetCore.Http;

namespace OpenBook.Integration.Tests;

/// <summary>
/// Watches the test host from a thread of its own, so a run that slows to a crawl says why (2026-12-08: on GitHub's
/// Linux runner web tests stalled for minutes at a time and failed with nothing but a cancelled request). Every
/// <see cref="Every"/> it notes how late its own clock ticked (the whole process paused), garbage collection pauses and
/// heap, the thread pool's queue and progress, the process's processor time, and on Linux the machine's free memory,
/// swapping, load and stolen processor time; and, through the hosts' diagnostic events, which web requests every test
/// app in the process is still answering. A line goes in the log every <see cref="Heartbeat"/>, and one for every tick
/// that looks wrong, with the requests that have waited longest. The log is the file <c>OPENBOOK_TEST_MONITOR</c> names,
/// or <c>artifacts/test-monitor/&lt;provider&gt;-&lt;time&gt;-&lt;process&gt;.log</c>; <see cref="Describe"/> gives a
/// failing test the last minutes of it.
/// </summary>
public static class HostMonitor
{
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan LongRequest = TimeSpan.FromSeconds(20);

    private static readonly ConcurrentDictionary<HttpContext, Request> Requests = new();
    // One per web host that answered a request (its IHostApplicationLifetime, which goes with the host's services; not its
    // DiagnosticListener, which ASP.NET Core registers as an instance, so it's never disposed and stays listed for good).
    // More alive than tests running at once, after full collections, means hosts that outlive their tests.
    private static readonly ConcurrentQueue<WeakReference<object>> Hosts = new();
    private static int _hostsStarted;
    private static readonly ConcurrentQueue<string> Recent = new();
    private static readonly object Writing = new();
    private static StreamWriter? _log;
    private static int _started;

    [ModuleInitializer]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2255", Justification = "Starts the monitor once per test process.")]
    internal static void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) == 1 || Environment.GetEnvironmentVariable("OPENBOOK_TEST_MONITOR") == "0")
            return;
        try
        {
            var path = Environment.GetEnvironmentVariable("OPENBOOK_TEST_MONITOR");
            if (string.IsNullOrWhiteSpace(path))
            {
                var dir = new DirectoryInfo(AppContext.BaseDirectory);
                while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "OpenBook.slnx")))
                    dir = dir.Parent;
                path = Path.Combine(dir?.FullName ?? Path.GetTempPath(), "artifacts", "test-monitor",
                    $"{(LedgerDatabase.OnPostgres ? "postgres" : "sqlite")}-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Environment.ProcessId}.log");
            }
            else if (Directory.Exists(path) || path.EndsWith('/') || path.EndsWith('\\'))
            {
                path = Path.Combine(path, $"{(LedgerDatabase.OnPostgres ? "postgres" : "sqlite")}-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Environment.ProcessId}.log");
            }
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            _log = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log = null;
        }

        DiagnosticListener.AllListeners.Subscribe(new Listeners());
        new Thread(Watch) { IsBackground = true, Name = "OpenBook test monitor", Priority = ThreadPriority.AboveNormal }.Start();
    }

    /// <summary>The monitor's lines from the last few minutes, and the requests still being answered, for a failure message.</summary>
    public static string Describe()
    {
        var text = new StringBuilder();
        var waiting = Waiting();
        if (waiting.Length > 0)
            text.AppendLine(CultureInfo.InvariantCulture, $"Requests still being answered: {waiting}");
        var lines = Recent.ToArray();
        if (lines.Length > 0)
            text.AppendLine("The test host's monitor (newest last):").AppendJoin(Environment.NewLine, lines);
        return text.ToString();
    }

    private static void Watch()
    {
        var clock = Stopwatch.StartNew();
        var last = Sample.Take(clock.Elapsed);
        var lastLine = TimeSpan.Zero;
        Write($"started: {Environment.ProcessorCount} processors, server GC {System.Runtime.GCSettings.IsServerGC}, "
            + $"{Mb(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes)} MB available to the GC, thread pool minimum {MinThreads()}");
        while (true)
        {
            Thread.Sleep(Every);
            var now = Sample.Take(clock.Elapsed);
            var problems = now.Problems(last);
            if (problems.Count > 0 || now.At - lastLine >= Heartbeat)
            {
                var line = now.Describe(last);
                if (problems.Count > 0)
                    line = $"SLOW ({string.Join("; ", problems)}) {line}";
                var waiting = Waiting();
                if (waiting.Length > 0)
                    line += $" | waiting: {waiting}";
                Write(line);
                lastLine = now.At;
            }
            last = now;
        }
    }

    /// <summary>The web hosts still in memory (disposed ones go at the next full collection), dropping those gone.</summary>
    private static int HostsAlive()
    {
        var alive = 0;
        for (var i = Hosts.Count; i > 0 && Hosts.TryDequeue(out var host); i--)
        {
            if (host.TryGetTarget(out _))
            {
                alive++;
                Hosts.Enqueue(host);
            }
        }
        return alive;
    }

    private static string MinThreads()
    {
        ThreadPool.GetMinThreads(out var workers, out var io);
        return $"{workers}/{io}";
    }

    private static string Waiting()
    {
        var now = Stopwatch.GetTimestamp();
        var waiting = Requests.Values
            .Select(r => (Age: Stopwatch.GetElapsedTime(r.Started, now), r.What))
            .Where(r => r.Age >= LongRequest)
            .OrderByDescending(r => r.Age)
            .ToList();
        return waiting.Count == 0
            ? ""
            : string.Join(", ", waiting.Take(5).Select(r => $"{r.What} {r.Age.TotalSeconds:0}s")) + (waiting.Count > 5 ? $" and {waiting.Count - 5} more" : "")
                + $" ({Requests.Count} in flight)";
    }

    private static void Write(string line)
    {
        line = $"{DateTime.UtcNow:HH:mm:ss}Z {line}";
        Recent.Enqueue(line);
        while (Recent.Count > 20)
            Recent.TryDequeue(out _);
        lock (Writing)
        {
            try
            {
                _log?.WriteLine(line);
            }
            catch (IOException)
            {
                // The monitor never fails a run.
            }
        }
    }

    private static long Mb(long bytes) => bytes / (1024 * 1024);

    private sealed record Sample(
        TimeSpan At,
        TimeSpan GcPause,
        int Gen2,
        long Heap,
        long Committed,
        long Allocated,
        long WorkingSet,
        TimeSpan Cpu,
        int PoolThreads,
        long PoolQueued,
        long PoolDone,
        LinuxStats? Linux)
    {
        public static Sample Take(TimeSpan at)
        {
            using var process = Process.GetCurrentProcess();
            var gc = GC.GetGCMemoryInfo();
            return new Sample(at, GC.GetTotalPauseDuration(), GC.CollectionCount(2), gc.HeapSizeBytes, gc.TotalCommittedBytes,
                GC.GetTotalAllocatedBytes(), process.WorkingSet64, process.TotalProcessorTime, ThreadPool.ThreadCount,
                ThreadPool.PendingWorkItemCount, ThreadPool.CompletedWorkItemCount, LinuxStats.Read());
        }

        public List<string> Problems(Sample before)
        {
            var problems = new List<string>();
            var late = At - before.At - Every;
            if (late > TimeSpan.FromSeconds(1))
                problems.Add($"the monitor's own tick came {late.TotalSeconds:0.0}s late, so the whole process stood still");
            var pause = GcPause - before.GcPause;
            if (pause > TimeSpan.FromSeconds(1))
                problems.Add($"{pause.TotalSeconds:0.0}s in GC pauses");
            if (PoolQueued > 0 && PoolDone == before.PoolDone)
                problems.Add($"the thread pool finished nothing with {PoolQueued} items queued on {PoolThreads} threads");
            else if (PoolQueued > 50 && PoolThreads > before.PoolThreads)
                problems.Add($"the thread pool is short of threads ({PoolQueued} queued, grew to {PoolThreads})");
            if (Linux is { } l && before.Linux is { } b)
            {
                var swapped = l.PagesSwapped - b.PagesSwapped;
                if (swapped > 1000)
                    problems.Add($"{swapped} pages swapped");
                var steal = l.Steal - b.Steal;
                var total = l.Total - b.Total;
                if (total > 0 && steal * 100 / total >= 10)
                    problems.Add($"{steal * 100 / total}% of the processors' time stolen by the host");
                if (l.MemAvailable < 512L * 1024 * 1024)
                    problems.Add($"only {Mb(l.MemAvailable)} MB of memory free");
            }
            return problems;
        }

        public string Describe(Sample before)
        {
            var seconds = Math.Max((At - before.At).TotalSeconds, 0.001);
            var cpu = (Cpu - before.Cpu).TotalSeconds / seconds * 100 / Environment.ProcessorCount;
            var text = new StringBuilder();
            text.Append(CultureInfo.InvariantCulture, $"process cpu {cpu:0}%, heap {Mb(Heap)} MB, committed {Mb(Committed)} MB, ");
            text.Append(CultureInfo.InvariantCulture, $"working set {Mb(WorkingSet)} MB, allocating {Mb((long)((Allocated - before.Allocated) / seconds))} MB/s, ");
            text.Append(CultureInfo.InvariantCulture, $"gen2 GCs {Gen2}, GC paused {(GcPause - before.GcPause).TotalMilliseconds:0} ms, ");
            text.Append(CultureInfo.InvariantCulture, $"pool {PoolThreads} threads {PoolQueued} queued {(PoolDone - before.PoolDone) / seconds:0}/s done, requests {Requests.Count}, web hosts {HostsAlive()} alive of {Volatile.Read(ref _hostsStarted)} started");
            if (Linux is { } l)
            {
                text.Append(CultureInfo.InvariantCulture, $", machine: {Mb(l.MemAvailable)} MB free, swap used {Mb(l.SwapUsed)} MB, load {l.Load}");
                if (before.Linux is { } b && l.Total > b.Total)
                {
                    var total = (double)(l.Total - b.Total);
                    text.Append(CultureInfo.InvariantCulture, $", cpu busy {(l.Busy - b.Busy) * 100 / total:0}% iowait {(l.IoWait - b.IoWait) * 100 / total:0}% steal {(l.Steal - b.Steal) * 100 / total:0}%");
                }
                if (l.Pressure.Length > 0)
                    text.Append(", pressure ").Append(l.Pressure);
            }
            return text.ToString();
        }
    }

    /// <summary>What Linux says about the whole machine (the runner), from /proc.</summary>
    private sealed record LinuxStats(long MemAvailable, long SwapUsed, long PagesSwapped, string Load, long Busy, long IoWait, long Steal, long Total, string Pressure)
    {
        public static LinuxStats? Read()
        {
            if (!OperatingSystem.IsLinux())
                return null;
            try
            {
                long available = 0, swapTotal = 0, swapFree = 0;
                foreach (var line in File.ReadLines("/proc/meminfo"))
                {
                    if (line.StartsWith("MemAvailable:", StringComparison.Ordinal))
                        available = Kb(line);
                    else if (line.StartsWith("SwapTotal:", StringComparison.Ordinal))
                        swapTotal = Kb(line);
                    else if (line.StartsWith("SwapFree:", StringComparison.Ordinal))
                        swapFree = Kb(line);
                }
                long swapped = 0;
                foreach (var line in File.ReadLines("/proc/vmstat"))
                    if (line.StartsWith("pswpin ", StringComparison.Ordinal) || line.StartsWith("pswpout ", StringComparison.Ordinal))
                        swapped += long.Parse(line.Split(' ')[1], CultureInfo.InvariantCulture);
                // cpu  user nice system idle iowait irq softirq steal guest guest_nice
                var cpu = File.ReadLines("/proc/stat").First().Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1)
                    .Select(v => long.Parse(v, CultureInfo.InvariantCulture)).ToArray();
                var total = cpu.Take(8).Sum();
                var idle = cpu[3] + cpu[4];
                var load = string.Join(' ', File.ReadAllText("/proc/loadavg").Split(' ').Take(3));
                var pressure = new StringBuilder();
                foreach (var kind in new[] { "cpu", "memory", "io" })
                {
                    var file = $"/proc/pressure/{kind}";
                    if (!File.Exists(file))
                        continue;
                    // "some avg10=1.23 avg60=… avg300=… total=…": the share of the last 10 s some task waited for it.
                    var some = File.ReadLines(file).FirstOrDefault(l => l.StartsWith("some", StringComparison.Ordinal));
                    var avg10 = some?.Split(' ').FirstOrDefault(p => p.StartsWith("avg10=", StringComparison.Ordinal));
                    if (avg10 is not null)
                        pressure.Append(pressure.Length > 0 ? " " : "").Append(kind).Append(' ').Append(avg10["avg10=".Length..]).Append('%');
                }
                return new LinuxStats(available, (swapTotal - swapFree), swapped, load, total - idle, cpu[4], cpu.Length > 7 ? cpu[7] : 0, total, pressure.ToString());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or IndexOutOfRangeException)
            {
                return null;
            }

            static long Kb(string line) => long.Parse(line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1], CultureInfo.InvariantCulture) * 1024;
        }
    }

    private sealed record Request(long Started, string What)
    {
        public CancellationTokenRegistration Aborted { get; set; }
    }

    /// <summary>Hears every web host in the process begin and end its requests (ASP.NET Core's "Microsoft.AspNetCore" events).</summary>
    private sealed class Listeners : IObserver<DiagnosticListener>
    {
        public void OnNext(DiagnosticListener listener)
        {
            if (listener.Name != "Microsoft.AspNetCore")
                return;
            listener.Subscribe(new Events(), name => name is "Microsoft.AspNetCore.Hosting.BeginRequest" or "Microsoft.AspNetCore.Hosting.EndRequest");
        }

        public void OnCompleted() { }

        public void OnError(Exception error) { }
    }

    private sealed class Events : IObserver<KeyValuePair<string, object?>>
    {
        private int _counted;

        public void OnNext(KeyValuePair<string, object?> value)
        {
            // The payload is an anonymous { httpContext, timestamp }.
            if (value.Value?.GetType().GetProperty("httpContext")?.GetValue(value.Value) is not HttpContext context)
                return;
            if (value.Key.EndsWith("BeginRequest", StringComparison.Ordinal))
            {
                if (Interlocked.Exchange(ref _counted, 1) == 0
                    && context.RequestServices?.GetService(typeof(Microsoft.Extensions.Hosting.IHostApplicationLifetime)) is { } host)
                {
                    Interlocked.Increment(ref _hostsStarted);
                    Hosts.Enqueue(new WeakReference<object>(host));
                }
                // A circuit's connection lasts as long as its page, and the browser always drops it at the end.
                if (context.Request.Path.StartsWithSegments("/_blazor"))
                    return;
                var request = new Request(Stopwatch.GetTimestamp(), $"{context.Request.Method} {context.Request.Path}{context.Request.QueryString}");
                Requests[context] = request;
                // A test's client giving up (its timeout, or its own token) aborts the request on the server's side.
                request.Aborted = context.RequestAborted.Register(() =>
                {
                    if (Stopwatch.GetElapsedTime(request.Started) < TimeSpan.FromSeconds(5))
                        return;
                    Write($"GAVE UP: the client stopped waiting for {request.What} after {Stopwatch.GetElapsedTime(request.Started).TotalSeconds:0}s "
                        + $"({Requests.Count} requests in flight)");
                });
            }
            else if (Requests.TryRemove(context, out var request))
            {
                request.Aborted.Dispose();
            }
        }

        public void OnCompleted() { }

        public void OnError(Exception error) { }
    }
}
