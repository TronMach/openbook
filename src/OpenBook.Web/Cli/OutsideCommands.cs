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
/// </summary>
public static class OutsideCommands
{
    public const string Status = "outside-status";
    public const string Connect = "outside-connect";
    public const string Disconnect = "outside-disconnect";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static bool Handles(string[] args) => args is [Status or Connect or Disconnect, ..];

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

        var setup = new OutsideSetup(installation, new TailscaleRunner(), _ => OperatingSystem.IsWindows() ? RestartAsync(installation) : Task.CompletedTask);
        try
        {
            object answer = args[0] switch
            {
                Status => await setup.StatusAsync(CancellationToken.None),
                Connect => await setup.ConnectAsync(args.Contains("--customers", StringComparer.OrdinalIgnoreCase), CancellationToken.None),
                _ => await setup.DisconnectAsync(CancellationToken.None),
            };
            return WindowsServerCommands.Finish(result, null, JsonSerializer.Serialize(answer, answer.GetType(), Json));
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or Win32Exception
            or System.ServiceProcess.TimeoutException or JsonException)
        {
            return WindowsServerCommands.Finish(result, ex.Message);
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
