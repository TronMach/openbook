using System.Text.Json;

namespace OpenBook.Infrastructure.Persistence;

/// <summary>
/// <c>&lt;company file&gt;.updating</c>: there while a SQLite company file is being updated, and still there when that was cut
/// short (a crash, a power cut). EF can't rebuild a table inside a transaction on SQLite, so such a file can be half updated,
/// and the pre-upgrade copy named here is the way back: while the marker stands no other copy is made and none is deleted.
/// </summary>
/// <param name="Copy">The pre-upgrade copy's file name, in the backups folder (only the name, so the folder can move).</param>
/// <param name="From">The newest migration the file had when the copy was made.</param>
/// <param name="To">The newest migration of the version updating it: once the file has it, the update did finish.</param>
internal sealed record UpdateMarker(string Copy, string From, string To)
{
    public static string PathFor(string companyFile) => companyFile + ".updating";

    /// <summary>The marker beside a company file, or null. One that can't be read still says an update didn't finish.</summary>
    public static UpdateMarker? Read(string companyFile)
    {
        var path = PathFor(companyFile);
        if (!File.Exists(path))
            return null;
        try
        {
            // Only a file name, whatever the marker says: the copy is always looked for in the backups folder.
            return JsonSerializer.Deserialize<UpdateMarker>(File.ReadAllText(path)) is { } marker
                ? new UpdateMarker(Path.GetFileName(marker.Copy ?? ""), marker.From ?? "", marker.To ?? "")
                : new UpdateMarker("", "", "");
        }
        catch (JsonException)
        {
            return new UpdateMarker("", "", "");
        }
    }

    /// <summary>
    /// Whether the update it tells of is still unfinished in a file with these migrations. Not when the file has the last of
    /// them (only the marker was left), or hasn't even the ones it started with (an older file was put in its place).
    /// </summary>
    public bool Unfinished(IReadOnlyCollection<string> applied) =>
        (To.Length == 0 || !applied.Contains(To)) && (From.Length == 0 || applied.Contains(From));

    /// <summary>Written whole and to the disk under another name first, so a power cut leaves the marker or none.</summary>
    public void Write(string companyFile)
    {
        var path = PathFor(companyFile);
        var part = path + ".part";
        using (var file = new FileStream(part, FileMode.Create, FileAccess.Write))
        {
            JsonSerializer.Serialize(file, this);
            file.Flush(flushToDisk: true);
        }

        File.Move(part, path, overwrite: true);
    }

    /// <summary>False when it couldn't be deleted. It's then only a file in the way: <see cref="Unfinished"/> tells it's old.</summary>
    public static bool Delete(string companyFile)
    {
        try
        {
            if (File.Exists(PathFor(companyFile)))
                File.Delete(PathFor(companyFile));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
