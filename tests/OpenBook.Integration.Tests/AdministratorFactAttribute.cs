using System.Security.Principal;

namespace OpenBook.Integration.Tests;

/// <summary>
/// A test that makes a folder owned by Administrators, which Windows only allows someone running as administrator: skipped
/// in an ordinary session. It runs on CI and on other systems, where the folder is an ordinary one.
/// </summary>
public sealed class AdministratorFactAttribute : FactAttribute
{
    public AdministratorFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var me = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(me).IsInRole(WindowsBuiltInRole.Administrator))
            Skip = "Needs Windows administrator rights: run the tests from an elevated terminal.";
    }
}
