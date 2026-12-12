using Npgsql;

namespace OpenBook.Infrastructure.Persistence;

/// <summary>
/// What the server's own database login may do, for Settings → System. Docker installs made before December 2026 sign
/// in to PostgreSQL as a superuser, which can run programs on the database server and read its files; the page warns
/// and points to the move in docs/admin/server.md.
/// </summary>
public static class DatabaseLogin
{
    /// <summary>
    /// True when OpenBook's PostgreSQL login is a superuser, false when it isn't, null for SQLite or when the server
    /// can't be asked just now (the page then says nothing rather than guess).
    /// </summary>
    public static async Task<bool?> IsSuperuserAsync(OpenBookStorage storage, CancellationToken ct = default)
    {
        if (storage.Provider != DatabaseProvider.Postgres)
            return null;
        try
        {
            await using var connection = new NpgsqlConnection(storage.ConnectionString);
            await connection.OpenAsync(ct);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT current_setting('is_superuser')";
            return await command.ExecuteScalarAsync(ct) is string answer && answer == "on";
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException or InvalidOperationException)
        {
            return null;
        }
    }
}
