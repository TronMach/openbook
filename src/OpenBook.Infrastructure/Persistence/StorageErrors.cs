using Microsoft.Data.Sqlite;
using Npgsql;

namespace OpenBook.Infrastructure.Persistence;

/// <summary>Tells a full disk apart from other failures, so people are told to free space rather than to try again.</summary>
public static class StorageErrors
{
    private const int SqliteFull = 13;
    private const int SqliteReadOnly = 8;
    private const int SqliteCantOpen = 14;
    private const int WindowsDiskFull = unchecked((int)0x80070070);
    private const int WindowsHandleDiskFull = unchecked((int)0x80070027);

    // ENOSPC on Linux and macOS: .NET gives an IOException the raw errno as its HResult there.
    private const int UnixNoSpace = 28;

    // PostgreSQL's disk_full (class 53, insufficient resources).
    private const string PostgresDiskFull = "53100";

    /// <summary>True when the exception, or one it wraps, says the disk is full.</summary>
    public static bool IsDiskFull(Exception? error)
    {
        for (var ex = error; ex is not null; ex = ex.InnerException)
        {
            switch (ex)
            {
                case SqliteException { SqliteErrorCode: SqliteFull }:
                case PostgresException { SqlState: PostgresDiskFull }:
                    return true;
                case IOException io when io.HResult is WindowsDiskFull or WindowsHandleDiskFull
                    || (!OperatingSystem.IsWindows() && io.HResult == UnixNoSpace):
                    return true;
            }
        }

        return false;
    }

    /// <summary>True when the exception, or one it wraps, says a file or its folder may not be written to.</summary>
    public static bool IsReadOnly(Exception? error)
    {
        for (var ex = error; ex is not null; ex = ex.InnerException)
        {
            if (ex is SqliteException { SqliteErrorCode: SqliteReadOnly or SqliteCantOpen } or UnauthorizedAccessException)
                return true;
        }

        return false;
    }
}
