using System.ComponentModel;
using System.Text.Json;
using OpenBook.Web.Hosting;
using OpenBook.Web.Hosting.Outside;

namespace OpenBook.Web.Cli;

/// <summary>
/// What the setup helper (OpenBook Server - Reach from outside) runs, as administrator, on OpenBook Server for Windows
/// (L23, 2026-12-13): <c>outside-status</c>, <c>outside-connect [--customers]</c> and <c>outside-disconnect</c>, through
/// <see cref="OutsideSetup"/>. Each answers in the <c>--result</c> file as the installer's commands do: "ok" and one line
/// of JSON, or "error" and why.
/// <para><c>outside-cloudflare-connect [--customers] [--staff] [--domain name] [--name pay] [--staff-name books]</c> and <c>outside-cloudflare-disconnect [--here-only]</c> (L24,
/// <see cref="CloudflareSetup"/>) talk with the window while they run instead: a line of JSON each way on standard output
/// and input (<see cref="OutsideMessage"/>, <see cref="OutsideReply"/>). Closing the input stops them.</para>
/// <para><c>outside-connector-install --key-file file</c>, by hand: starts the connector with the key of a tunnel someone
/// made at Cloudflare themselves (and the installer's test uses it).</para>
/// </summary>
public static class OutsideCommands
{
    public const string Status = "outside-status";
    public const string Connect = "outside-connect";
    public const string Disconnect = "outside-disconnect";

    public const string CloudflareConnect = "outside-cloudflare-connect";
    public const string CloudflareDisconnect = "outside-cloudflare-disconnect";

    public const string ConnectorInstall = "outside-connector-install";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static bool Handles(string[] args) => args is [Status or Connect or Disconnect or CloudflareConnect or CloudflareDisconnect or ConnectorInstall, ..];

    public static async Task<int> RunAsync(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var result = MoveToPostgresCommand.Option(args, "--result");
        if (!OperatingSystem.IsWindows())
            return WindowsServerCommands.Finish(result, "This is for OpenBook Server for Windows; on other systems see docs/admin/remote-access.md.");
        if (!Environment.IsPrivilegedProcess)
            return WindowsServerCommands.Finish(result, "Only administrators can do this: start it with \"Run as administrator\".");

        var settings = new ConfigurationBuilder().AddEnvironmentVariables().AddCommandLine(args).Build();
        var installation = Installation.Read(settings);
        if (!installation.IsWindowsServer)
            return WindowsServerCommands.Finish(result, $"This copy isn't OpenBook Server for Windows: {Installation.InstallFile} beside it doesn't say \"WindowsServer\".");

        var fromFile = new ConfigurationBuilder().AddEnvironmentVariables();
        WindowsServerHost.AddSettings(fromFile, installation);
        using var http = Client();
        var setup = new OutsideSetup(installation, new TailscaleRunner(), _ => OperatingSystem.IsWindows() ? RestartAsync(installation) : Task.CompletedTask);
        try
        {
            var cloudflare = new CloudflareSetup(installation, CloudflareSetup.ClientId(fromFile.Build()), http, new ConnectorService(installation), _ => OperatingSystem.IsWindows() ? RestartAsync(installation) : Task.CompletedTask,
                cloudflared: new CloudflaredRunner());
            if (args[0] is CloudflareConnect or CloudflareDisconnect)
                return await TalkAsync(cloudflare, args);
            if (args[0] == ConnectorInstall)
            {
                var key = MoveToPostgresCommand.Option(args, "--key-file") is { } file ? Cloudflare.ParseKey((await File.ReadAllTextAsync(file)).Trim()) : null;
                if (key is null)
                    return WindowsServerCommands.Finish(result, "Give the tunnel's key in a file: --key-file <file>. It's the long text Cloudflare shows after --token.");
                new ConnectorService(installation).Install(key);
                return WindowsServerCommands.Finish(result, null, "The connector is running. Delete the key file you gave: it has its own copy.");
            }

            object answer = args[0] switch
            {
                Status => await setup.StatusAsync(CancellationToken.None) with { Cloudflare = cloudflare.Status() },
                Connect => await setup.ConnectAsync(args.Contains("--customers", StringComparer.OrdinalIgnoreCase), CancellationToken.None),
                _ => await setup.DisconnectAsync(CancellationToken.None),
            };
            return WindowsServerCommands.Finish(result, null, JsonSerializer.Serialize(answer, answer.GetType(), Json));
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or Win32Exception
            or System.ServiceProcess.TimeoutException or JsonException or InvalidDataException
            or System.Security.Principal.IdentityNotMappedException)
        {
            return WindowsServerCommands.Finish(result, ex.InnerException is null ? ex.Message : $"{ex.Message} {ex.InnerException.Message}");
        }
    }

    /// <summary>To Cloudflare, and to the new address for the check. Never follows a redirect: none of these answer with one.</summary>
    private static HttpClient Client()
    {
        var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, PooledConnectionLifetime = TimeSpan.FromSeconds(30) }) { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("OpenBook");
        return client;
    }

    private static async Task<int> TalkAsync(CloudflareSetup cloudflare, string[] args)
    {
        using var closed = new CancellationTokenSource();
        var window = new ConsoleConversation(closed);
        try
        {
            var outcome = args[0] == CloudflareConnect
                ? await cloudflare.ConnectAsync(window, args.Contains("--customers", StringComparer.OrdinalIgnoreCase), args.Contains("--staff", StringComparer.OrdinalIgnoreCase), closed.Token,
                    MoveToPostgresCommand.Option(args, "--domain"), MoveToPostgresCommand.Option(args, "--name"), MoveToPostgresCommand.Option(args, "--staff-name"))
                : await cloudflare.DisconnectAsync(window, args.Contains("--here-only", StringComparer.OrdinalIgnoreCase), closed.Token);
            await window.SayAsync(new OutsideMessage("done", Result: outcome), CancellationToken.None);
            return outcome.Done ? 0 : 1;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or Win32Exception
            or System.ServiceProcess.TimeoutException or System.Security.Principal.IdentityNotMappedException or OperationCanceledException)
        {
            await window.SayAsync(new OutsideMessage("error", ex is OperationCanceledException ? "Stopped." : ex.InnerException is null or HttpRequestException ? ex.Message : $"{ex.Message} {ex.InnerException.Message}"), CancellationToken.None);
            return 1;
        }
    }

    private sealed class ConsoleConversation : IOutsideConversation
    {
        private readonly System.Threading.Channels.Channel<string> _lines = System.Threading.Channels.Channel.CreateUnbounded<string>();

        public ConsoleConversation(CancellationTokenSource closed) =>
            // A thread of its own: reading the console can't be cancelled, and the process ends without it.
            new Thread(() =>
            {
                while (Console.In.ReadLine() is { } line)
                    _lines.Writer.TryWrite(line);
                try
                {
                    closed.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // Already finished.
                }
            }) { IsBackground = true }.Start();

        public Task SayAsync(OutsideMessage message, CancellationToken ct)
        {
            try
            {
                Console.Out.WriteLine(JsonSerializer.Serialize(message, Json));
                Console.Out.Flush();
            }
            catch (IOException)
            {
                // The window is gone; its closed input stops the work.
            }

            return Task.CompletedTask;
        }

        public async Task<OutsideReply> AskAsync(OutsideMessage message, CancellationToken ct)
        {
            await SayAsync(message, ct);
            try
            {
                return JsonSerializer.Deserialize<OutsideReply>(await _lines.Reader.ReadAsync(ct), Json) ?? new OutsideReply(null, null);
            }
            catch (JsonException)
            {
                return new OutsideReply(null, null);
            }
        }
    }

    /// <summary>After the settings file changes: OpenBook reads it only as it starts.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static async Task RestartAsync(Installation installation)
    {
        WindowsServerCommands.StopService();
        await WindowsServerCommands.StartAsync(installation);
    }
}
