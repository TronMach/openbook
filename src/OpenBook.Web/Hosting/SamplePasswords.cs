namespace OpenBook.Web.Hosting;

/// <summary>
/// The sample database password that <c>docker-compose.yml</c> carried before December 2026: anyone who has read the file
/// knows it, so a server doesn't start with it.
/// </summary>
public static class SamplePasswords
{
    public const string Sample = "change-me";

    /// <summary>Why OpenBook won't start with this connection string; null when its password isn't the sample one.</summary>
    public static string? Refusal(string? connectionString)
    {
        foreach (var part in (connectionString ?? string.Empty).Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = part.Split('=', 2, StringSplitOptions.TrimEntries);
            if (pair.Length == 2 && pair[0].ToUpperInvariant() is "PASSWORD" or "PWD"
                && string.Equals(pair[1].Trim('"', '\''), Sample, StringComparison.OrdinalIgnoreCase))
                return "OpenBook won't start with the sample database password \"change-me\": anyone who has read docker-compose.yml knows it. "
                    + "Put a long random password of your own in OPENBOOK_DB_PASSWORD, and another in POSTGRES_PASSWORD, in the .env file beside "
                    + "docker-compose.yml. A database first started with the sample password keeps it, so change it there too: docker compose exec db "
                    + "psql -U openbook -c \"ALTER USER openbook PASSWORD 'your new password'\" (and the same for postgres, the administrator, if it "
                    + "has that password). See docs/admin/server.md.";
        }

        return null;
    }
}
