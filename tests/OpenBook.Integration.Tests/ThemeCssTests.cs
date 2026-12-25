using System.Text.RegularExpressions;

namespace OpenBook.Integration.Tests;

/// <summary>
/// The dark colours are written twice in app.css: for a system that prefers dark (unless light was chosen) and for
/// someone who chose dark. The accessibility checks test the second, so the first must say the same. No database.
/// </summary>
public sealed partial class ThemeCssTests
{
    [GeneratedRegex("""@media \(prefers-color-scheme: dark\) \{\s*:root:not\(\[data-theme="light"\]\) \{([^}]*)\}""")]
    private static partial Regex SystemDark();

    [GeneratedRegex("""^:root\[data-theme="dark"\] \{([^}]*)\}""", RegexOptions.Multiline)]
    private static partial Regex ChosenDark();

    [Fact]
    public void The_systems_dark_colours_match_the_chosen_dark_theme()
    {
        var css = File.ReadAllText(Path.Combine(Root(), "src", "OpenBook.Web", "wwwroot", "app.css"));
        var system = Declarations(SystemDark(), css);
        var chosen = Declarations(ChosenDark(), css);

        Assert.NotEmpty(system);
        Assert.Equal(system, chosen);
    }

    [GeneratedRegex("""^:root \{\s*--bg([^}]*)\}""", RegexOptions.Multiline)]
    private static partial Regex Light();

    // WCAG 1.4.3 and 1.4.11: words 4.5 to 1, and the edge of a box you type in or tick 3 to 1, on a card and on the page.
    [Fact]
    public void Words_and_the_edges_of_boxes_stand_out_in_both_themes()
    {
        var css = File.ReadAllText(Path.Combine(Root(), "src", "OpenBook.Web", "wwwroot", "app.css"));
        var light = Light().Match(css).Value;
        Assert.NotEmpty(light);
        Dictionary<string, string> Colours(string block) => Regex.Matches(block, "(--[a-z-]+): (#[0-9a-f]{6});").ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);
        foreach (var colours in new[] { Colours(light), Colours(ChosenDark().Match(css).Value) })
        {
            foreach (var behind in new[] { "--surface", "--bg" })
            {
                Assert.InRange(Contrast(colours["--control-border"], colours[behind]), 3, 21);
                foreach (var words in new[] { "--text", "--muted", "--danger", "--accent" })
                    Assert.InRange(Contrast(colours[words], colours[behind]), 4.5, 21);
            }
        }

        // The box and what a refused one says use those colours, and a link that needs more access isn't faded.
        Assert.Contains("border: 1px solid var(--control-border);", css, StringComparison.Ordinal);
        Assert.Matches(@"\.validation-message \{\s*color: var\(--danger\);", css);
        Assert.DoesNotMatch(@"a\.unavailable \{[^}]*opacity", css);
    }

    private static double Contrast(string one, string other)
    {
        static double Light(string hex)
        {
            double Part(int at)
            {
                var c = Convert.ToInt32(hex.Substring(at, 2), 16) / 255d;
                return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Part(1) + 0.7152 * Part(3) + 0.0722 * Part(5);
        }
        var (a, b) = (Light(one), Light(other));
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    private static SortedDictionary<string, string> Declarations(Regex blocks, string css)
    {
        var found = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (Match block in blocks.Matches(css))
            foreach (var declaration in block.Groups[1].Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var colon = declaration.IndexOf(':', StringComparison.Ordinal);
                found[declaration[..colon].Trim()] = declaration[(colon + 1)..].Trim();
            }

        return found;
    }

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "OpenBook.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("The checkout's root wasn't found.");
    }
}
