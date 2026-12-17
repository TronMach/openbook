using System.Text.RegularExpressions;
using Microsoft.Extensions.Localization;
using OpenBook.Web.Components.Shortcuts;

namespace OpenBook.Integration.Tests;

/// <summary>
/// L20 E1: the shortcuts page (and the ? dialog, which shows the page's list) names every key the scripts handle.
/// Each group says which scripts' keys it lists; a key a script handles must be in one of that script's groups. No database.
/// </summary>
public sealed partial class ShortcutListTests
{
    /// <summary>A key compared with: <c>e.key === 'Enter'</c>, <c>e.key !== 'Escape'</c>.</summary>
    [GeneratedRegex(@"e\.key\s*[!=]==?\s*'([^']+)'")]
    private static partial Regex Compared();

    /// <summary>The keys of a lookup by key: <c>{ b: 'bold', i: 'italic' }[e.key.toLowerCase()]</c>.</summary>
    [GeneratedRegex(@"\{([^{}]*)\}\[e\.key")]
    private static partial Regex LookedUp();

    /// <summary>A case of a switch on the key.</summary>
    [GeneratedRegex(@"case\s+'([^']+)'\s*:")]
    private static partial Regex Cased();

    /// <summary>shortcuts.js's "g then a letter" and "n then a letter" maps.</summary>
    [GeneratedRegex(@"const (go|create) = \{([^}]*)\}")]
    private static partial Regex PairMaps();

    [GeneratedRegex(@"([A-Za-z0-9?/]+)\s*:")]
    private static partial Regex MapKeys();

    /// <summary>A digit range tested after g: <c>pending === 'g' &amp;&amp; /^[1-9]$/.test(e.key)</c>.</summary>
    [GeneratedRegex(@"pending === '([gn])' && /\^\[(\d)-(\d)\]\$/\.test\(e\.key\)")]
    private static partial Regex DigitRanges();

    private static readonly Dictionary<string, string> Spelled = new(StringComparer.Ordinal)
    {
        ["ArrowUp"] = "Up", ["ArrowDown"] = "Down", ["ArrowLeft"] = "Left", ["ArrowRight"] = "Right", ["Escape"] = "Esc",
    };

    private static IReadOnlyList<ShortcutGroup> Groups() => KeyboardShortcuts.Groups(new EnglishOnly());

    [Fact]
    public void Every_key_a_script_handles_is_on_the_shortcuts_page()
    {
        var groups = Groups();
        var scripts = groups.SelectMany(g => g.Scripts).Distinct().ToList();
        Assert.Contains("shortcuts.js", scripts);
        Assert.Contains("searchselect.js", scripts);
        Assert.Contains("email.js", scripts);

        var missing = new List<string>();
        foreach (var script in scripts)
        {
            var code = File.ReadAllText(Path.Combine(Root(), "src", "OpenBook.Web", "wwwroot", script));
            var listed = groups.Where(g => g.Scripts.Contains(script)).SelectMany(g => g.Shortcuts).ToList();
            var tokens = listed.SelectMany(s => s.Keys.Split('|', ' ', '+')).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var keys = Compared().Matches(code).Select(m => m.Groups[1].Value)
                .Concat(Cased().Matches(code).Select(m => m.Groups[1].Value))
                .Concat(LookedUp().Matches(code).SelectMany(m => MapKeys().Matches(m.Groups[1].Value).Select(k => k.Groups[1].Value)));
            foreach (var key in keys.Distinct())
            {
                if (!tokens.Contains(Spelled.GetValueOrDefault(key, key)))
                    missing.Add($"{script}: {key}");
            }

            foreach (Match range in DigitRanges().Matches(code))
            {
                for (var digit = range.Groups[2].Value[0]; digit <= range.Groups[3].Value[0]; digit++)
                {
                    if (!listed.Any(s => s.Keys == $"{range.Groups[1].Value} {digit}"))
                        missing.Add($"{script}: {range.Groups[1].Value} then {digit}");
                }
            }

            foreach (Match map in PairMaps().Matches(code))
            {
                var first = map.Groups[1].Value == "go" ? "g" : "n";
                foreach (Match letter in MapKeys().Matches(map.Groups[2].Value))
                {
                    if (!listed.Any(s => s.Keys == $"{first} {letter.Groups[1].Value}"))
                        missing.Add($"{script}: {first} then {letter.Groups[1].Value}");
                }
            }
        }

        Assert.Empty(missing);
        // The top bar's g then 1 to 9 (2026-12-17) is read as a range, so the check above must have found it.
        Assert.Matches(DigitRanges(), File.ReadAllText(Path.Combine(Root(), "src", "OpenBook.Web", "wwwroot", "shortcuts.js")));
    }

    [Fact]
    public void Every_script_that_reads_keys_has_its_keys_listed()
    {
        var listed = Groups().SelectMany(g => g.Scripts).ToHashSet(StringComparer.Ordinal);
        var folder = Path.Combine(Root(), "src", "OpenBook.Web", "wwwroot");
        var reading = Directory.GetFiles(folder, "*.js", SearchOption.AllDirectories)
            .Where(f => File.ReadAllText(f).Contains("'keydown'", StringComparison.Ordinal))
            .Select(f => Path.GetRelativePath(folder, f).Replace(Path.DirectorySeparatorChar, '/'))
            .ToList();
        Assert.NotEmpty(reading);
        Assert.All(reading, script => Assert.Contains(script, listed));
    }

    [Fact]
    public void Keys_are_written_with_known_names()
    {
        foreach (var shortcut in Groups().SelectMany(g => g.Shortcuts))
        {
            foreach (var key in shortcut.Keys.Split('|', ' ', '+'))
                Assert.True(key.Length == 1 || KeyboardShortcuts.Names.ContainsKey(key), $"\"{key}\" in \"{shortcut.Keys}\"");
        }

        Assert.InRange(Groups().SelectMany(g => g.Shortcuts).Count(s => s.Featured), 4, 6);
    }

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "OpenBook.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("The checkout's root wasn't found.");
    }

    private sealed class EnglishOnly : IStringLocalizer
    {
        public LocalizedString this[string name] => new(name, name);

        public LocalizedString this[string name, params object[] arguments] => new(name, string.Format(System.Globalization.CultureInfo.InvariantCulture, name, arguments));

        public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures) => [];
    }
}
