using System.Runtime.InteropServices;

namespace OpenBook.Integration.Tests.Fuzz;

/// <summary>
/// The processor time one thread has used since <see cref="Start"/>, readable from any thread while it runs. Unlike a
/// stopwatch it doesn't count time the thread spent waiting for a processor, so a busy machine (a CI runner running the
/// rest of the suite) doesn't make a quick reader look slow. Windows (GetThreadTimes) and Linux (the thread's CPU-time
/// clock); null elsewhere, where callers fall back to a stopwatch.
/// </summary>
internal sealed class ThreadCpu : IDisposable
{
    private readonly nint _handle;
    private readonly int _clock;
    private readonly TimeSpan _start;

    private ThreadCpu(nint handle, int clock)
    {
        _handle = handle;
        _clock = clock;
        _start = Total() ?? TimeSpan.Zero;
    }

    /// <summary>Starts measuring the calling thread.</summary>
    public static ThreadCpu? Start()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var handle = OpenThread(ThreadQueryLimitedInformation, false, GetCurrentThreadId());
                return handle == 0 ? null : new ThreadCpu(handle, 0);
            }

            if (OperatingSystem.IsLinux())
                return pthread_getcpuclockid(pthread_self(), out var clock) == 0 ? new ThreadCpu(0, clock) : null;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
        }

        return null;
    }

    /// <summary>
    /// Processor time used since <see cref="Start"/>; null when it can't be read, as on Linux once the thread has ended
    /// (read it on the thread at the end).
    /// </summary>
    public TimeSpan? Elapsed => Total() - _start;

    private TimeSpan? Total()
    {
        if (_handle != 0)
            return GetThreadTimes(_handle, out _, out _, out var kernel, out var user) ? TimeSpan.FromTicks(kernel + user) : null;
        return clock_gettime(_clock, out var time) == 0 ? TimeSpan.FromTicks(time.Seconds * TimeSpan.TicksPerSecond + time.Nanoseconds / 100) : null;
    }

    public void Dispose()
    {
        if (_handle != 0)
            CloseHandle(_handle);
    }

    private const uint ThreadQueryLimitedInformation = 0x0800;

    [StructLayout(LayoutKind.Sequential)]
    private struct TimeSpec
    {
        public long Seconds;
        public long Nanoseconds;
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll")]
    private static extern nint OpenThread(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint threadId);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetThreadTimes(nint thread, out long creation, out long exit, out long kernel, out long user);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);

    [DllImport("libc.so.6")]
    private static extern nuint pthread_self();

    [DllImport("libc.so.6")]
    private static extern int pthread_getcpuclockid(nuint thread, out int clock);

    [DllImport("libc.so.6")]
    private static extern int clock_gettime(int clock, out TimeSpec time);
}
