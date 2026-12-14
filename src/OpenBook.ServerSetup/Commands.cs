using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace OpenBook.ServerSetup;

/// <summary>What <c>outside-status</c> answers (OpenBook.Web's <c>OutsideStatus</c>).</summary>
internal sealed record Status(
    bool Installed, string? Backend, string? Machine, string? Tailnet, string? DnsName, bool HttpsReady,
    int Port, int? PublicPort, bool LoopbackTrusted, string? Staff, string? Customers, string? Problem, bool SignedIn);

/// <summary>What <c>outside-connect</c> and <c>outside-disconnect</c> answer (OpenBook.Web's <c>OutsideResult</c>).</summary>
internal sealed record Outcome(bool Done, string Message, string? PageToOpen, string? Staff, string? Customers, IReadOnlyList<string>? Notes);

/// <summary>
/// Runs OpenBook's own commands (<c>OpenBook.Web.exe</c> beside this program, never one from elsewhere) and reads their
/// answer from a result file: "ok" and a line of JSON, or "error" and why.
/// </summary>
internal static class Commands
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // Connecting may wait for a first certificate, and restarting OpenBook for a large company's upgrade.
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(20);

    public static string Program => Path.Combine(AppContext.BaseDirectory, "OpenBook.Web.exe");

    public static Task<Status> StatusAsync() => RunAsync<Status>("outside-status");

    public static Task<Outcome> ConnectAsync(bool customers) => customers ? RunAsync<Outcome>("outside-connect", "--customers") : RunAsync<Outcome>("outside-connect");

    public static Task<Outcome> DisconnectAsync() => RunAsync<Outcome>("outside-disconnect");

    private static async Task<T> RunAsync<T>(params string[] arguments)
    {
        if (!File.Exists(Program))
            throw new InvalidOperationException($"OpenBook isn't beside this program ({Program}). Run it from the Start menu: OpenBook Server - Reach from outside.");

        var result = Path.Combine(Path.GetTempPath(), $"openbook-outside-{Guid.NewGuid():N}.txt");
        var start = new ProcessStartInfo(Program) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = AppContext.BaseDirectory };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        start.ArgumentList.Add("--result");
        start.ArgumentList.Add(result);
        try
        {
            using var process = Process.Start(start) ?? throw new InvalidOperationException("OpenBook couldn't be started.");
            using var limit = new CancellationTokenSource(Limit);
            try
            {
                await process.WaitForExitAsync(limit.Token);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                throw new InvalidOperationException("OpenBook took too long to answer. Try again; if it keeps happening, restart this computer.");
            }

            var lines = File.Exists(result) ? await File.ReadAllLinesAsync(result, Encoding.UTF8) : [];
            if (lines.Length < 2)
                throw new InvalidOperationException($"OpenBook stopped without an answer (code {process.ExitCode}).");
            if (lines[0] != "ok")
                throw new InvalidOperationException(lines[1]);
            return JsonSerializer.Deserialize<T>(lines[1], Json) ?? throw new InvalidOperationException("OpenBook's answer couldn't be read.");
        }
        finally
        {
            File.Delete(result);
        }
    }

    /// <summary>
    /// Opens a web page in the person's own browser. Through Explorer, which isn't running as administrator, so the browser
    /// isn't either.
    /// </summary>
    public static void Open(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            return;
        Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
        {
            ArgumentList = { uri.AbsoluteUri },
            UseShellExecute = false,
        })?.Dispose();
    }
}
