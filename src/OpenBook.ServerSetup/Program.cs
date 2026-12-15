namespace OpenBook.ServerSetup;

/// <summary>
/// OpenBook Server - Reach from outside, from the Start menu or the installer's last page (with <c>--customers</c> when the
/// installer was told customers open links too). Runs as administrator (its manifest), beside OpenBook.Web.exe.
/// </summary>
internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        using var form = new SetupForm(args.Contains("--customers", StringComparer.OrdinalIgnoreCase));
        Application.Run(form);
    }
}
