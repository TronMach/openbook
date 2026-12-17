using Microsoft.Data.Sqlite;
using OpenBook.Domain.Common;
using OpenBook.Infrastructure;
using OpenBook.Infrastructure.Persistence;

namespace OpenBook.Web.Diagnostics;

/// <summary>
/// The hourly "Disk space" step: warns the admins (at once, <see cref="AdminAlerts"/>) while there's still room, because a
/// full disk stops every save and the backup, and an update can't make its copy first. The folders are the company file's
/// (SQLite) and the backups'; enough is 1 GB, or twice the company file when that's bigger (an update copies it once,
/// and a backup once more).
/// </summary>
public static class DiskSpace
{
    public const long Gigabyte = 1024L * 1024 * 1024;

    /// <summary>Throws <c>disk.low</c> naming each folder that's short; quiet when all have room or can't be measured.</summary>
    public static void Check(OpenBookStorage storage)
    {
        var companyFile = CompanyFile(storage);
        long companyBytes = companyFile is not null && File.Exists(companyFile) ? new FileInfo(companyFile).Length : 0;
        var folders = new List<(string Label, string Folder)>();
        if (companyFile is not null && Path.GetDirectoryName(companyFile) is { } folder)
            folders.Add(("company file", folder));
        if (!string.IsNullOrWhiteSpace(storage.BackupDirectory))
            folders.Add(("backups", Path.GetFullPath(storage.BackupDirectory)));

        var shortOf = ShortOfSpace(folders.Select(f => Measure(f.Label, f.Folder)), Needed(companyBytes));
        if (shortOf.Count > 0)
            throw new DomainException("disk.low", $"The disk is nearly full: {string.Join("; ", shortOf)}. When it fills up, nothing can be saved and backups stop. Free up space there.");
    }

    /// <summary>1 GB, or twice the company file when that's bigger.</summary>
    public static long Needed(long companyFileBytes) => Math.Max(Gigabyte, 2 * companyFileBytes);

    /// <summary>The folders with less free space than <paramref name="needed"/>, worded for the alert; one line per disk.</summary>
    public static IReadOnlyList<string> ShortOfSpace(IEnumerable<(string Label, string Folder, string? Disk, long? FreeBytes)> folders, long needed)
    {
        var lines = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (label, folder, disk, free) in folders)
        {
            // Two folders on the same disk share its free space; one line is enough.
            if (free is not { } bytes || bytes >= needed || disk is null || !seen.Add(disk))
                continue;
            lines.Add($"{Megabytes(bytes)} MB free on the disk with the {label} ({folder}), and OpenBook wants at least {Megabytes(needed)} MB");
        }
        return lines;
    }

    private static (string Label, string Folder, string? Disk, long? FreeBytes) Measure(string label, string folder)
    {
        try
        {
            if (!Directory.Exists(folder))
                return (label, folder, null, null);
            // The disk is the mount that holds the folder (the longest root that's a prefix): in Docker that's the /data
            // volume, not the container's own "/".
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var drive = DriveInfo.GetDrives()
                .Where(d => d.IsReady && full.StartsWith(Path.TrimEndingDirectorySeparator(d.RootDirectory.FullName) + Path.DirectorySeparatorChar, comparison)
                            || d.IsReady && d.RootDirectory.FullName == Path.GetPathRoot(full))
                .OrderByDescending(d => d.RootDirectory.FullName.Length)
                .FirstOrDefault();
            return drive is null ? (label, folder, null, null) : (label, folder, drive.RootDirectory.FullName, drive.AvailableFreeSpace);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            // A network share or an unusual mount: nothing to measure here, so no alert.
            return (label, folder, null, null);
        }
    }

    private static long Megabytes(long bytes) => (bytes + 1024 * 1024 - 1) / (1024 * 1024);

    private static string? CompanyFile(OpenBookStorage storage)
    {
        if (storage.Provider != DatabaseProvider.Sqlite)
            return null;
        var source = new SqliteConnectionStringBuilder(storage.ConnectionString).DataSource;
        return string.IsNullOrEmpty(source) || source == ":memory:" || source.StartsWith("file:", StringComparison.OrdinalIgnoreCase)
            ? null : Path.GetFullPath(source);
    }
}
