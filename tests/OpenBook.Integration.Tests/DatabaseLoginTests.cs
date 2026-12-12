using Npgsql;
using OpenBook.Infrastructure;
using OpenBook.Infrastructure.Persistence;

namespace OpenBook.Integration.Tests;

/// <summary>Settings → System warns when the PostgreSQL login is a superuser (Docker installs made before December 2026).</summary>
public sealed class DatabaseLoginTests
{
    [Fact]
    public async Task A_SQLite_company_has_no_login_to_warn_about() =>
        Assert.Null(await DatabaseLogin.IsSuperuserAsync(new OpenBookStorage("Data Source=unused.db", Path.GetTempPath())));

    [Fact]
    public async Task A_server_that_cannot_be_reached_gets_no_warning() =>
        Assert.Null(await DatabaseLogin.IsSuperuserAsync(new OpenBookStorage(
            "Host=127.0.0.1;Port=1;Username=nobody;Password=x;Timeout=2", Path.GetTempPath(), Provider: DatabaseProvider.Postgres)));

    // The test server's login (tools/pgtest.ps1) isn't a superuser; tools/test-docker-install.sh sees the warning on a
    // server whose login is one.
    [PostgresFact]
    public async Task The_answer_is_the_servers_own()
    {
        var server = PostgresFactAttribute.ConnectionString!;
        await using var connection = new NpgsqlConnection(server);
        await connection.OpenAsync();
        var superuser = await Scalar<bool>(connection, "SELECT rolsuper FROM pg_roles WHERE rolname = current_user");
        Assert.Equal(superuser, await DatabaseLogin.IsSuperuserAsync(new OpenBookStorage(server, Path.GetTempPath(), Provider: DatabaseProvider.Postgres)));
    }

    private static async Task<T> Scalar<T>(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync())!;
    }
}
