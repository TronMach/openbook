using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace OpenBook.ServerSetup;

/// <summary>What <c>outside-status</c> answers (OpenBook.Web's <c>OutsideStatus</c>).</summary>
internal sealed record Status(
    bool Installed, string? Backend, string? Machine, string? Tailnet, string? DnsName, bool HttpsReady,
    int Port, int? PublicPort, bool LoopbackTrusted, string? Staff, string? Customers, string? Problem, bool SignedIn, CloudflareStatus? Cloudflare);

/// <summary>Reaching OpenBook through Cloudflare (OpenBook.Web's <c>CloudflareStatus</c>).</summary>
/// <param name="ByConnector">It signs in with Cloudflare's own sign-in for its connector, and the person types the web name.</param>
internal sealed record CloudflareStatus(bool Offered, string? Address, bool Unfinished, bool Connected, string? Staff, bool ByConnector = false, string? Domain = null);

/// <summary>A domain in the person's Cloudflare account.</summary>
internal sealed record Domain(string Name, string AccountName);

/// <summary>A line from a running Cloudflare set-up (OpenBook.Web's <c>OutsideMessage</c>), and the answer to one that asks.</summary>
internal sealed record Message(string Step, string? Text, string? Url, IReadOnlyList<Domain>? Domains, Outcome? Result, bool NeedsName, bool NeedsStaffName);

internal sealed record Reply(string? Domain, string? Name, bool Again = false, string? StaffName = null);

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

    /// <summary>
    /// Runs a Cloudflare command and talks with it while it runs: opens the pages it names, passes its progress on, and
    /// answers its one question through <paramref name="choose"/> (null closes it, which changes nothing more). The sign-in
    /// to Cloudflare stays inside that command.
    /// </summary>
    public static async Task<Outcome> TalkAsync(string[] arguments, Action<string> progress, Func<Message, Task<Reply?>> choose, CancellationToken stop)
    {
        using var process = Start(arguments, talk: true);
        using var stopping = stop.Register(() => CloseInput(process));
        // Read so a full pipe never holds it up; what went wrong comes as a message.
        process.ErrorDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
        while (await process.StandardOutput.ReadLineAsync(CancellationToken.None) is { } line)
        {
            Message? message;
            try
            {
                message = JsonSerializer.Deserialize<Message>(line, Json);
            }
            catch (JsonException)
            {
                continue;
            }

            switch (message?.Step)
            {
                case "open" when message.Url is { } url:
                    progress("Waiting for you in your browser: sign in to Cloudflare, choose your web name if it asks, and press Authorize (or Allow)…");
                    Open(url);
                    break;
                case "progress" when message.Text is { } text:
                    progress(text);
                    break;
                case "choose":
                    if (await choose(message) is { } reply)
                        await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(reply, Json));
                    else
                        CloseInput(process);
                    break;
                case "done" when message.Result is { } result:
                    return result;
                case "error":
                    throw new InvalidOperationException(message.Text ?? "It didn't work, and OpenBook didn't say why.");
            }
        }

        throw new InvalidOperationException("OpenBook stopped without an answer. Try again.");
    }

    private static void CloseInput(Process process)
    {
        try
        {
            process.StandardInput.Close();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            // It has already ended.
        }
    }

    private static Process Start(string[] arguments, bool talk = false)
    {
        if (!File.Exists(Program))
            throw new InvalidOperationException($"OpenBook isn't beside this program ({Program}). Run it from the Start menu: OpenBook Server - Reach from outside.");
        var start = new ProcessStartInfo(Program)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = AppContext.BaseDirectory,
            RedirectStandardInput = talk,
            RedirectStandardOutput = talk,
            RedirectStandardError = talk,
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        var process = Process.Start(start) ?? throw new InvalidOperationException("OpenBook couldn't be started.");
        if (talk)
            process.StandardInput.AutoFlush = true;
        return process;
    }

    private static async Task<T> RunAsync<T>(params string[] arguments)
    {
        var result = Path.Combine(Path.GetTempPath(), $"openbook-outside-{Guid.NewGuid():N}.txt");
        try
        {
            using var process = Start([.. arguments, "--result", result]);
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
    /// isn't either. Always in quotes: without them Explorer takes an address with "?" or "=" in it (Tailscale's page for
    /// allowing Funnel) for a folder, and opens Documents.
    /// </summary>
    public static void Open(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            return;
        Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
        {
            Arguments = $"\"{uri.AbsoluteUri.Replace("\"", "%22", StringComparison.Ordinal)}\"",
            UseShellExecute = false,
        })?.Dispose();
    }
}
