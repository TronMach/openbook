using System.Text.Json;

namespace OpenBook.Web.Hosting;

/// <summary>A folder a cloud storage app keeps in step with the internet, offered for backups (<see cref="CloudFolders"/>).</summary>
public sealed record CloudFolder(string Name, string Path)
{
    /// <summary>Where the backups go inside it, so they don't mix with the owner's own files.</summary>
    public string BackupFolder => System.IO.Path.Combine(Path, CloudFolders.Subfolder);
}

/// <summary>
/// OpenBook Desktop only: the OneDrive, Dropbox and Google Drive folders on this computer, so the Backup page can offer them
/// with one click instead of asking for a full path. Found on Windows from OneDrive's environment variables, Dropbox's own
/// <c>info.json</c> (else <c>%USERPROFILE%\Dropbox</c>) and Google Drive's <c>My Drive</c> folder (its drive letter, else in
/// the user's folder). <c>OpenBook:Desktop:CloudFolders:{name}</c> settings replace the search (tests, unusual setups).
/// Only folders that exist are listed; the result is worked out each time, since a sync app can be installed meanwhile.
/// </summary>
public sealed class CloudFolders(Installation install, IConfiguration configuration)
{
    public const string Subfolder = "OpenBook Backups";

    public IReadOnlyList<CloudFolder> Find()
    {
        if (!install.IsDesktop)
            return [];
        var configured = configuration.GetSection("OpenBook:Desktop:CloudFolders").GetChildren()
            .Where(c => !string.IsNullOrWhiteSpace(c.Value))
            .Select(c => new CloudFolder(c.Key, c.Value!))
            .ToList();
        var found = configured.Count > 0 ? configured : OperatingSystem.IsWindows() ? Search() : [];
        return [.. found
            .Where(f => Directory.Exists(f.Path))
            .DistinctBy(f => System.IO.Path.GetFullPath(f.Path).TrimEnd('\\', '/'), StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The cloud folder <paramref name="path"/> is inside, if any.</summary>
    public CloudFolder? Holding(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        string Full(string p) => System.IO.Path.GetFullPath(p).TrimEnd('\\', '/') + System.IO.Path.DirectorySeparatorChar;
        try
        {
            var full = Full(path);
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return Find().FirstOrDefault(f => full.StartsWith(Full(f.Path), comparison));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static List<CloudFolder> Search()
    {
        var found = new List<CloudFolder>();
        var personal = Environment.GetEnvironmentVariable("OneDriveConsumer") ?? Environment.GetEnvironmentVariable("OneDrive");
        var work = Environment.GetEnvironmentVariable("OneDriveCommercial");
        if (!string.IsNullOrWhiteSpace(personal))
            found.Add(new CloudFolder("OneDrive", personal));
        if (!string.IsNullOrWhiteSpace(work) && !string.Equals(work, personal, StringComparison.OrdinalIgnoreCase))
            found.Add(new CloudFolder(personal is null ? "OneDrive" : "OneDrive (work)", work));

        var dropbox = DropboxFolders();
        found.AddRange(dropbox);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (dropbox.Count == 0 && home.Length > 0)
            found.Add(new CloudFolder("Dropbox", System.IO.Path.Combine(home, "Dropbox")));

        found.AddRange(GoogleDrive(home));
        return found;
    }

    /// <summary>Dropbox writes where its folders are to <c>info.json</c> in local (or roaming) app data.</summary>
    private static List<CloudFolder> DropboxFolders()
    {
        var found = new List<CloudFolder>();
        foreach (var root in new[] { Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.ApplicationData })
        {
            var file = System.IO.Path.Combine(Environment.GetFolderPath(root), "Dropbox", "info.json");
            if (!File.Exists(file))
                continue;
            try
            {
                using var json = JsonDocument.Parse(File.ReadAllText(file));
                foreach (var (key, name) in new[] { ("personal", "Dropbox"), ("business", "Dropbox (work)") })
                    if (json.RootElement.TryGetProperty(key, out var account) && account.TryGetProperty("path", out var path)
                        && path.GetString() is { Length: > 0 } folder)
                        found.Add(new CloudFolder(name, folder));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
            {
                // A file Dropbox is rewriting, or an older layout: fall back to the usual folder.
            }
            if (found.Count > 0)
                break;
        }
        return found;
    }

    /// <summary>Whether a drive is Google Drive for desktop's own drive letter, as the search above decides (<c>share-probe --drives</c> shows it).</summary>
    internal static bool IsGoogleDriveDrive(DriveType type, bool ready, string format) =>
        type == DriveType.Fixed && ready && format.Contains("Google", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Google Drive for desktop shows Drive as its own drive letter (usually G:) holding <c>My Drive</c>; in mirroring mode, and
    /// the older Backup and Sync, it's a folder in the user's folder.
    /// </summary>
    private static IEnumerable<CloudFolder> GoogleDrive(string home)
    {
        foreach (var drive in DriveInfo.GetDrives())
        {
            string? myDrive = null;
            try
            {
                if (drive.IsReady && IsGoogleDriveDrive(drive.DriveType, true, drive.DriveFormat))
                    myDrive = System.IO.Path.Combine(drive.RootDirectory.FullName, "My Drive");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
            if (myDrive is not null)
                yield return new CloudFolder("Google Drive", myDrive);
        }
        if (home.Length > 0)
        {
            yield return new CloudFolder("Google Drive", System.IO.Path.Combine(home, "My Drive"));
            yield return new CloudFolder("Google Drive", System.IO.Path.Combine(home, "Google Drive"));
        }
    }
}
