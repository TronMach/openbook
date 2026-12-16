using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace OpenBook.Integration.Tests;

/// <summary>
/// docker-compose.yml names the image published with this version (release.yml checks it again when a tag is pushed),
/// so a version change that misses it fails here, in the pull request. And what the installer's script must keep.
/// </summary>
public sealed partial class ReleaseFilesTests
{
    [Fact]
    public void The_compose_file_names_the_image_of_this_version()
    {
        var root = Root();
        var version = XDocument.Load(Path.Combine(root, "Directory.Build.props")).Descendants("Version").First().Value;
        var image = ComposeImage().Match(File.ReadAllText(Path.Combine(root, "docker-compose.yml")));
        Assert.True(image.Success, "docker-compose.yml names no ghcr.io/…/openbook image.");
        Assert.Equal(version, image.Groups[1].Value);
    }

    /// <summary>
    /// The server's helper asks for an administrator, and the installer's last page starts programs as the person who opened
    /// it unless told otherwise: Windows then refuses with error 740. Silent installs skip that page, so the install check in
    /// CI doesn't see it.
    /// </summary>
    [Fact]
    public void The_installer_starts_the_servers_helper_as_administrator()
    {
        var lines = File.ReadAllLines(Path.Combine(Root(), "packaging", "windows", "OpenBook.iss"))
            .Where(l => l.StartsWith("Filename:", StringComparison.Ordinal) && l.Contains("OpenBook.ServerSetup.exe", StringComparison.Ordinal))
            .ToList();
        Assert.NotEmpty(lines);
        Assert.All(lines, l => Assert.Contains(" runascurrentuser", l, StringComparison.Ordinal));
    }

    private static string Root()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "OpenBook.slnx")))
            root = Path.GetDirectoryName(root) ?? throw new InvalidOperationException("Repository root not found.");
        return root;
    }

    [GeneratedRegex(@"^\s*image: ghcr\.io/tronmach/openbook:(\S+)\s*$", RegexOptions.Multiline)]
    private static partial Regex ComposeImage();
}
