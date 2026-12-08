using System.Runtime.CompilerServices;
using Microsoft.Data.Sqlite;

namespace OpenBook.Integration.Tests;

/// <summary>What the test process sets up before any test runs.</summary>
internal static class TestProcess
{
    /// <summary>
    /// Microsoft.Data.Sqlite's connection pools have one process-wide timer (pruning idle connections every 30 s), made at
    /// the first connection and kept for good, and a timer keeps the execution context it was made in. Made while a test's
    /// web app was starting, that context holds the app (WebApplicationFactory keeps it in an AsyncLocal while it builds
    /// the host), so the app stayed in memory for the whole run (<see cref="HostLeakTests"/>). Made here, with nothing
    /// flowing, it holds nothing.
    /// </summary>
    [ModuleInitializer]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2255", Justification = "Runs once, before any test.")]
    internal static void StartSqliteWithoutContext()
    {
        using (ExecutionContext.SuppressFlow())
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            connection.Open();
        }
    }
}
