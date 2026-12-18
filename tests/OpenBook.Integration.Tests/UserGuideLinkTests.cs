using System.Text.RegularExpressions;
using OpenBook.Domain.Channels;
using OpenBook.Web.Components.Channels;
using OpenBook.Web.Help;

namespace OpenBook.Integration.Tests;

/// <summary>Links into the user guide (docs/user-guide): between chapters, and from the sales channel pages.</summary>
public sealed partial class UserGuideLinkTests
{
    private static readonly string Guide = GuideFolder();

    [Fact]
    public void Links_between_chapters_find_the_chapter_and_its_heading()
    {
        var headings = Directory.GetFiles(Guide, "*.md").ToDictionary(f => Path.GetFileName(f), f => Headings(f), StringComparer.Ordinal);
        var broken = new List<string>();
        foreach (var (file, _) in headings)
        {
            foreach (Match link in MarkdownLink().Matches(File.ReadAllText(Path.Combine(Guide, file))))
            {
                var url = link.Groups[1].Value;
                if (url.Contains("://", StringComparison.Ordinal) || url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
                    continue;
                var hash = url.IndexOf('#', StringComparison.Ordinal);
                var target = hash < 0 ? url : url[..hash];
                if (target.Length == 0)
                    target = file;
                if (target.Contains('/', StringComparison.Ordinal) || !target.EndsWith(".md", StringComparison.Ordinal))
                    continue; // outside the guide: the app sends those to GitHub
                if (!headings.TryGetValue(target, out var there))
                    broken.Add($"{file}: {url} (no such chapter)");
                else if (hash >= 0 && !there.Contains(url[(hash + 1)..]))
                    broken.Add($"{file}: {url} (no such heading)");
            }
        }

        Assert.Empty(broken);
    }

    [Fact]
    public void Every_kind_of_channel_links_to_its_own_part_of_the_export_guide()
    {
        var file = Path.Combine(Guide, ChannelLabels.ExportGuide + ".md");
        var headings = Headings(file);
        foreach (var kind in Enum.GetValues<ChannelKind>())
            Assert.Contains(ChannelLabels.ExportGuideSection(kind), headings);

        Assert.Contains($"({ChannelLabels.ExportGuide}.md)", File.ReadAllText(Path.Combine(Guide, "README.md")), StringComparison.Ordinal);
    }

    [Fact]
    public void The_export_guide_links_only_to_the_sites_own_help()
    {
        var hosts = MarkdownLink().Matches(File.ReadAllText(Path.Combine(Guide, ChannelLabels.ExportGuide + ".md")))
            .Select(m => m.Groups[1].Value)
            .Where(u => u.Contains("://", StringComparison.Ordinal))
            .Select(u => new Uri(u))
            .ToList();
        Assert.NotEmpty(hosts);
        string[] official =
        [
            "help.shopify.com", "developer-docs.amazon.com", "www.ebay.com", "help.etsy.com", "www.paypal.com",
            "docs.stripe.com", "support.stripe.com", "squareup.com",
        ];
        Assert.All(hosts, u =>
        {
            Assert.Equal("https", u.Scheme);
            Assert.Contains(u.Host, official);
        });
    }

    private static HashSet<string> Headings(string path) =>
        File.ReadLines(path).Where(l => l.StartsWith('#')).Select(l => HelpGuide.Slug(l.TrimStart('#').Trim())).ToHashSet(StringComparer.Ordinal);

    private static string GuideFolder()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "OpenBook.slnx")))
            root = Path.GetDirectoryName(root) ?? throw new InvalidOperationException("Repository root not found.");
        return Path.Combine(root, "docs", "user-guide");
    }

    [GeneratedRegex(@"\]\(([^)\s]+)\)")]
    private static partial Regex MarkdownLink();
}
