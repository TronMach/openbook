using System.Diagnostics;
using System.Globalization;
using OpenBook.Web.Hosting;

namespace OpenBook.Web.Cli;

/// <summary>
/// <c>OpenBook.Web share-probe</c>: a hidden measuring tool for the Google Drive check-out plan (M0), not a feature. Two forms:
/// <list type="bullet">
/// <item><c>share-probe &lt;folder&gt; --name A [--minutes 30] [--every 10] [--big 300] [--big-every 10] [--log file.csv]</c>:
/// run on two computers at once, each with its own name, on a folder both Google accounts share (<see cref="ShareProbe"/>).
/// It writes a note every <c>--every</c> seconds, a large file of <c>--big</c> MB every <c>--big-every</c> minutes (0 for none),
/// looks at the other side's files every two seconds, prints what it sees, and at the end (or Ctrl+C) prints a summary.</item>
/// <item><c>share-probe --drives</c>: lists this computer's drives as Windows reports them, and which ones OpenBook takes for
/// Google Drive (<see cref="CloudFolders"/>), since Drive for desktop has been known to report a format other than "Google".</item>
/// </list>
/// Runs before anything else starts: no configuration, company file or logging, and it touches only <c>openbook-probe</c> in
/// the folder given.
/// </summary>
public static class ShareProbeCommand
{
    public const string Name = "share-probe";

    private const string Usage = """
        Usage:
          OpenBook.Web share-probe <shared folder> --name A [--minutes 30] [--every 10] [--big 300] [--big-every 10] [--log file.csv]
          OpenBook.Web share-probe --drives
        Run the first form on two computers at the same time, with a different --name on each (for example A and B), on a
        Google Drive folder both accounts share. It writes only inside "openbook-probe" in that folder.
        """;

    public static async Task<int> RunAsync(string[] args, TextWriter? output = null, CancellationToken stopping = default)
    {
        output ??= Console.Out;
        if (args.Contains("--drives", StringComparer.OrdinalIgnoreCase))
        {
            WriteDrives(output);
            return 0;
        }

        if (args.Length < 2 || args[1].StartsWith("--", StringComparison.Ordinal) || Option(args, "--name") is not { } name)
        {
            await Console.Error.WriteLineAsync(Usage);
            return 2;
        }
        var folder = args[1];
        if (!Directory.Exists(folder))
        {
            await Console.Error.WriteLineAsync($"No folder at {folder}.");
            return 2;
        }
        if (!Number(args, "--minutes", 30, 0, 7 * 24 * 60, out var minutes) || !Number(args, "--every", 10, 1, 3600, out var every)
            || !Number(args, "--big", 300, 0, 4096, out var bigMegabytes) || !Number(args, "--big-every", 10, 0, 24 * 60, out var bigEvery))
        {
            await Console.Error.WriteLineAsync(Usage);
            return 2;
        }

        StreamWriter? log = null;
        ShareProbe probe;
        try
        {
            probe = new ShareProbe(folder, name, () => DateTimeOffset.UtcNow, e =>
            {
                output.WriteLine(Line(e));
                log?.WriteLine(Csv(e));
            });
            probe.Prepare();
            if (Option(args, "--log") is { } logFile)
            {
                var exists = File.Exists(logFile);
                log = new StreamWriter(logFile, append: true) { AutoFlush = true };
                if (!exists)
                    await log.WriteLineAsync("at_utc,kind,from,seq,delay_seconds,detail");
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            await Console.Error.WriteLineAsync(ex.Message);
            return 2;
        }

        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        ConsoleCancelEventHandler onCancel = (_, e) =>
        {
            e.Cancel = true;
            cancel.Cancel();
        };
        Console.CancelKeyPress += onCancel;
        try
        {
            await output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture,
                $"share-probe {name} in {probe.Root}: a note every {every}s, {(bigMegabytes > 0 && bigEvery > 0 ? $"{bigMegabytes} MB every {bigEvery} min" : "no large files")}, for {(minutes > 0 ? $"{minutes} min" : "until Ctrl+C")}."));
            var clock = Stopwatch.StartNew();
            var nextNote = TimeSpan.Zero;
            var nextBig = TimeSpan.FromSeconds(30);
            var end = minutes > 0 ? TimeSpan.FromMinutes(minutes) : TimeSpan.MaxValue;
            while (!cancel.IsCancellationRequested && clock.Elapsed < end)
            {
                try
                {
                    if (clock.Elapsed >= nextNote)
                    {
                        probe.WriteNote();
                        nextNote = clock.Elapsed + TimeSpan.FromSeconds(every);
                    }
                    if (bigMegabytes > 0 && bigEvery > 0 && clock.Elapsed >= nextBig)
                    {
                        await output.WriteLineAsync($"Writing a {bigMegabytes} MB file…");
                        probe.WriteBig(bigMegabytes);
                        nextBig = clock.Elapsed + TimeSpan.FromMinutes(bigEvery);
                    }
                    probe.Observe();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Drive busy with a file, or the folder away for a moment: say so and carry on.
                    await output.WriteLineAsync($"{DateTimeOffset.UtcNow:HH:mm:ss} could not write or read just now: {ex.Message}");
                }
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(2), cancel.Token);
                }
                catch (OperationCanceledException)
                {
                }
            }
            await output.WriteLineAsync();
            await output.WriteLineAsync(probe.Summary());
            if (log is not null)
                foreach (var line in probe.Summary().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries))
                    await log.WriteLineAsync($"{DateTimeOffset.UtcNow:O},summary,,,,\"{line.Trim().Replace("\"", "\"\"", StringComparison.Ordinal)}\"");
            return 0;
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
            if (log is not null)
                await log.DisposeAsync();
        }
    }

    internal static string Line(ProbeEvent e) => string.Create(CultureInfo.InvariantCulture,
        $"{e.At:HH:mm:ss} {e.Kind,-18} {(e.From.Length > 0 ? $"{e.From} #{e.Seq}" : ""),-12} {(e.DelaySeconds is { } d ? $"{d:0.0}s" : ""),8} {e.Detail}").TrimEnd();

    internal static string Csv(ProbeEvent e) => string.Create(CultureInfo.InvariantCulture,
        $"{e.At:O},{e.Kind},{e.From},{(e.From.Length > 0 ? e.Seq.ToString(CultureInfo.InvariantCulture) : "")},{(e.DelaySeconds is { } d ? d.ToString("0.000", CultureInfo.InvariantCulture) : "")},\"{e.Detail.Replace("\"", "\"\"", StringComparison.Ordinal)}\"");

    private static void WriteDrives(TextWriter output)
    {
        output.WriteLine("Drives on this computer (letter, type, format, ready, folders, taken for Google Drive):");
        foreach (var drive in DriveInfo.GetDrives())
        {
            string format = "?", ready = "no";
            var type = drive.DriveType;
            var google = false;
            try
            {
                ready = drive.IsReady ? "yes" : "no";
                if (drive.IsReady)
                {
                    format = drive.DriveFormat;
                    google = CloudFolders.IsGoogleDriveDrive(type, true, format);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                format = "(" + ex.Message + ")";
            }
            var folders = DriveFolders.Where(f => drive.IsReady && Directory.Exists(Path.Combine(drive.RootDirectory.FullName, f)));
            output.WriteLine($"  {drive.Name,-6} {type,-10} {format,-10} ready {ready,-4} {string.Join(", ", folders),-30} {(google ? "Google Drive" : "")}".TrimEnd());
        }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var folder in new[] { "My Drive", "Google Drive" })
            if (home.Length > 0 && Directory.Exists(Path.Combine(home, folder)))
                output.WriteLine($"  Folder {Path.Combine(home, folder)} exists (Drive mirroring or the older Backup and Sync).");
    }

    private static readonly string[] DriveFolders = ["My Drive", "Shared drives", "Other computers"];

    private static bool Number(string[] args, string name, int fallback, int min, int max, out int value)
    {
        value = fallback;
        if (Option(args, name) is not { } text)
            return Array.FindIndex(args, a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase)) < 0;
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value >= min && value <= max;
    }

    private static string? Option(string[] args, string name)
    {
        var at = Array.FindIndex(args, a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
        return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
    }
}
