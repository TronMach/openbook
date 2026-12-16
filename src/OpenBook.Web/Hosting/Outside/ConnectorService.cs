using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using OpenBook.Web.Cli;

namespace OpenBook.Web.Hosting.Outside;

public enum ConnectorState { None, Stopped, Running }

/// <summary>Cloudflare's connector on this computer; tests give a pretend one.</summary>
public interface IConnector
{
    /// <summary>The connector came with this copy of OpenBook.</summary>
    bool Present { get; }

    ConnectorState State { get; }

    /// <summary>Puts the key in place and starts the connector, now and whenever Windows starts. Again is fine: the new key is used.</summary>
    void Install(string key);

    /// <summary>The tunnel whose credentials the connector keeps (made with Cloudflare's own sign-in); null when there are none.</summary>
    string? LocalTunnel { get; }

    /// <summary>
    /// Starts the connector for a tunnel made with Cloudflare's own sign-in: its credentials (null keeps the ones it has) and
    /// each address to its port on this computer. Again is fine.
    /// </summary>
    void Install(string tunnel, string? credentials, IReadOnlyList<(string Host, int Port)> addresses);

    /// <summary>Stops it for good and deletes the key. Nothing there is fine.</summary>
    void Remove();
}

/// <summary>
/// <c>cloudflared.exe</c>, installed beside OpenBook, as a Windows service of OpenBook's own (<see cref="ServiceName"/>; a
/// <c>cloudflared</c> service someone else set up is never touched). It runs as a virtual account that can read its key
/// file and nothing else of OpenBook's. The key is never on a command line, where other programs could see it.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ConnectorService(Installation installation) : IConnector
{
    public const string ServiceName = "OpenBookConnector";
    public const string KeyFileName = "connector-key.txt";
    public const string CredentialsFileName = "connector-tunnel.json";
    public const string ConfigFileName = "connector.yml";

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    public static string Program => Path.Combine(AppContext.BaseDirectory, "cloudflared.exe");

    private string KeyFile => InData(KeyFileName);

    private string CredentialsFile => InData(CredentialsFileName);

    private string ConfigFile => InData(ConfigFileName);

    private string InData(string name) => Path.Combine(installation.DataFolder ?? throw new InvalidOperationException("This is for OpenBook Server for Windows."), name);

    public string? LocalTunnel => File.Exists(CredentialsFile) ? Cloudflared.ParseCredentials(File.ReadAllText(CredentialsFile))?.Tunnel : null;

    public bool Present => File.Exists(Program);

    public ConnectorState State => StateNow();

    /// <summary>Whoever asks: the settings page too, since every account may ask Windows how a service is.</summary>
    public static ConnectorState StateNow()
    {
        using var service = WindowsServerCommands.Service(ServiceName);
        return service is null ? ConnectorState.None : service.Status == ServiceControllerStatus.Running ? ConnectorState.Running : ConnectorState.Stopped;
    }

    public void Install(string key)
    {
        Prepare($"\"{Program}\" tunnel --no-autoupdate run --token-file \"{KeyFile}\"");
        File.Delete(CredentialsFile);
        File.Delete(ConfigFile);
        WriteSecret(KeyFile, key);
        Start();
    }

    public void Install(string tunnel, string? credentials, IReadOnlyList<(string Host, int Port)> addresses)
    {
        var config = Cloudflared.Config(tunnel, CredentialsFile, addresses);
        if (credentials is null && LocalTunnel != tunnel)
            throw new InvalidOperationException("The connector doesn't have this tunnel's credentials any more. Press Stop using Cloudflare, then connect again.");
        Prepare($"\"{Program}\" tunnel --config \"{ConfigFile}\" --no-autoupdate run");
        File.Delete(KeyFile);
        if (credentials is not null)
            WriteSecret(CredentialsFile, credentials);
        WriteSecret(ConfigFile, config);
        Start();
    }

    /// <summary>Stopped, and set to run <paramref name="command"/> whenever Windows starts.</summary>
    private void Prepare(string command)
    {
        if (!Present)
            throw new InvalidOperationException($"Cloudflare's connector isn't beside OpenBook ({Program}). Run the OpenBook installer again, then try once more.");
        Stop();
        if (StateNow() == ConnectorState.None)
        {
            WindowsServerCommands.Run("sc.exe", "create", ServiceName, "binPath=", command, "start=", "auto",
                "obj=", $@"NT SERVICE\{ServiceName}", "DisplayName=", "OpenBook Server - customers' links");
        }
        else
        {
            WindowsServerCommands.Run("sc.exe", "config", ServiceName, "binPath=", command, "start=", "auto");
        }

        WindowsServerCommands.Run("sc.exe", "description", ServiceName, "Connects customers' links to OpenBook through Cloudflare. Set up with OpenBook Server - Reach from outside.");
        // The internet may be away for a while: it keeps trying, and is started again should it give up.
        WindowsServerCommands.Run("sc.exe", "failure", ServiceName, "reset=", "86400", "actions=", "restart/10000/restart/30000/restart/60000");
        WindowsServerCommands.Run("sc.exe", "failureflag", ServiceName, "1");
    }

    public void Remove()
    {
        Stop();
        if (StateNow() != ConnectorState.None)
            WindowsServerCommands.Run("sc.exe", "delete", ServiceName);
        File.Delete(KeyFile);
        File.Delete(CredentialsFile);
        File.Delete(ConfigFile);
    }

    /// <summary>Before its program is replaced by an update.</summary>
    public static void Stop()
    {
        using var service = WindowsServerCommands.Service(ServiceName);
        if (service is null || service.Status == ServiceControllerStatus.Stopped)
            return;
        if (service.Status != ServiceControllerStatus.StopPending)
            service.Stop();
        service.WaitForStatus(ServiceControllerStatus.Stopped, Limit);
    }

    /// <summary>After an update, or a new key. Nothing installed is fine.</summary>
    public static void Start()
    {
        using var service = WindowsServerCommands.Service(ServiceName);
        if (service is null)
            return;
        if (service.Status is ServiceControllerStatus.Stopped or ServiceControllerStatus.StopPending)
            service.Start();
        service.WaitForStatus(ServiceControllerStatus.Running, Limit);
    }

    /// <summary>
    /// Closed to everyone else from its first moment. Accounts are given by their SIDs: on a computer named like its user, a
    /// bare name can mean the computer, and then the connector can't read its key (found in the trial, 2026-12-15).
    /// </summary>
    private static void WriteSecret(string path, string text)
    {
        var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.SetOwner(administrators);
        security.AddAccessRule(new FileSystemAccessRule(administrators, FileSystemRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(new NTAccount("NT SERVICE", ServiceName).Translate(typeof(SecurityIdentifier)), FileSystemRights.Read, AccessControlType.Allow));

        File.Delete(path);
        using var file = new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.Write, FileShare.None, 4096, FileOptions.None, security);
        file.Write(System.Text.Encoding.UTF8.GetBytes(text));
    }
}
