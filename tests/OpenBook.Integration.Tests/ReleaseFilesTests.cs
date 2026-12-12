using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace OpenBook.Integration.Tests;

/// <summary>
/// docker-compose.yml names the image published with this version (release.yml checks it again when a tag is pushed),
/// so a version change that misses it fails here, in the pull request.
/// </summary>
public sealed partial class ReleaseFilesTests
{
    [Fact]
    public void The_compose_file_names_the_image_of_this_version()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "OpenBook.slnx")))
            root = Path.GetDirectoryName(root) ?? throw new InvalidOperationException("Repository root not found.");
        var version = XDocument.Load(Path.Combine(root, "Directory.Build.props")).Descendants("Version").First().Value;
        var image = ComposeImage().Match(File.ReadAllText(Path.Combine(root, "docker-compose.yml")));
        Assert.True(image.Success, "docker-compose.yml names no ghcr.io/…/openbook image.");
        Assert.Equal(version, image.Groups[1].Value);
    }

    [GeneratedRegex(@"^\s*image: ghcr\.io/tronmach/openbook:(\S+)\s*$", RegexOptions.Multiline)]
    private static partial Regex ComposeImage();
}
