namespace OpenBook.Web.Hosting;

/// <summary>
/// The Data Protection keys folder must be readable by the account OpenBook runs as. A key copied back from a backup
/// as another user (<c>docker compose cp</c> writes files as root) can't be read: sign-in then fails on every request
/// and stored secrets can't be opened, while the server still looks healthy. So a server doesn't start with one.
/// </summary>
public static class KeyFolderCheck
{
    /// <summary>Why OpenBook won't start with this keys folder; null when every key in it can be read (or there is none yet).</summary>
    public static string? Refusal(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            return null;

        string[] keys;
        try
        {
            keys = Directory.GetFiles(folder, "*.xml");
        }
        catch (UnauthorizedAccessException)
        {
            return Message(folder, null);
        }

        foreach (var key in keys)
        {
            try
            {
                using var stream = new FileStream(key, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            }
            catch (UnauthorizedAccessException)
            {
                return Message(folder, Path.GetFileName(key));
            }
            catch (IOException)
            {
                // Held open for a moment by another copy writing it: Data Protection reads it later.
            }
        }

        return null;
    }

    private static string Message(string folder, string? key) =>
        $"OpenBook can't read {(key is null ? "its keys folder" : $"the key {key} in its keys folder")} ({folder}). The keys "
        + "must belong to the account OpenBook runs as, or nobody can sign in and stored passwords and connections can't be read. "
        + "In Docker, a key put back with docker compose cp belongs to root: copy the keys in through the app instead, as "
        + "docs/admin/server.md shows under Backups, or give them to it: docker compose run --rm --no-deps --user root --cap-add CHOWN "
        + "--entrypoint chown openbook -R app:app /data/keys. On OpenBook Server for Windows, run OpenBook.Web.exe install-service "
        + "as an administrator, which gives the service its folder.";
}
