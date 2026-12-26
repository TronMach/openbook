using System.Text.RegularExpressions;

namespace OpenBook.Integration.Tests;

/// <summary>Rules every page follows, checked in the pages' own code. No database.</summary>
public sealed partial class PageScriptRulesTests
{
    /// <summary>A link to a part of a page with nothing before the #, written out or in an expression.</summary>
    [GeneratedRegex("""\bhref\s*=\s*(?:"|')(?:@\(\$?")?#""", RegexOptions.IgnoreCase)]
    private static partial Regex BareHash();

    /// <summary>A box's name, or the name its binding gives it.</summary>
    [GeneratedRegex("""(?:\bname="|@bind-Value=")([A-Za-z][A-Za-z.:]*)""")]
    private static partial Regex BoxName();

    /// <summary>Names that say a box holds something typed.js must never keep, however they're put together.</summary>
    [GeneratedRegex("ssn|socialsecurity|taxid|taxpayer|^ein|ein$|routing|accountn(o|um)|cardn(o|um)|secret|token|apikey|authkey|accesskey|signaturekey|password|passphrase|withholding(id|n)|dolaccount|setupcode", RegexOptions.IgnoreCase)]
    private static partial Regex HoldsASecret();

    [GeneratedRegex("([a-z0-9])([A-Z])")]
    private static partial Regex WordStart();

    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex NotAWord();

    [Fact]
    public void No_link_is_a_bare_hash_which_leads_to_the_home_page()
    {
        Assert.Matches(BareHash(), "<a class=\"x\" href=\"#void\">");
        Assert.Matches(BareHash(), "<ActionLink Href=\"@($\"#line-{n}\")\">");
        Assert.DoesNotMatch(BareHash(), "<a href=\"/settings#tax\">");
        Assert.Empty(Pages().SelectMany(p => p.Text.Split('\n').Where(line => BareHash().IsMatch(line)).Select(line => $"{p.Name}: {line.Trim()} (use OnThisPage.Part)")));
    }

    [Fact]
    public void Typing_kept_through_a_refused_save_leaves_out_every_box_named_for_a_secret()
    {
        // typed.js's own list, read from the script.
        var script = File.ReadAllText(Path.Combine(Root(), "src", "OpenBook.Web", "wwwroot", "typed.js"));
        var list = Regex.Match(script, @"const secretNames = new RegExp\(\[(.*?)\]\.join", RegexOptions.Singleline).Groups[1].Value;
        var secret = new Regex(string.Join('|', Regex.Matches(list, "'([^']+)'").Select(m => m.Groups[1].Value.Replace(@"\\", @"\", StringComparison.Ordinal))));
        string Words(string name) => NotAWord().Replace(WordStart().Replace(name, "$1 $2"), " ").Trim().ToLowerInvariant();

        var names = Pages().SelectMany(p => BoxName().Matches(p.Text).Select(m => m.Groups[1].Value)).Distinct().Where(n => HoldsASecret().IsMatch(n)).ToList();
        Assert.Contains("ssn", names);
        Assert.Contains("Input.TaxId", names);
        Assert.Contains("accountNumber", names);
        Assert.DoesNotContain(names, n => !secret.IsMatch(Words(n)));
        Assert.DoesNotMatch(secret, Words("shipping"));
        Assert.DoesNotMatch(secret, Words("accountId"));
    }

    /// <summary>The browser's own OK box can open under a resting pointer or gaze: data-confirm on the button asks in OpenBook's bar.</summary>
    [Fact]
    public void Nothing_asks_with_the_browsers_own_box()
    {
        Assert.Empty(Pages().Where(p => Regex.IsMatch(p.Text, @"\bconfirm\(")).Select(p => p.Name));
        var scripts = Directory.GetFiles(Path.Combine(Root(), "src", "OpenBook.Web", "wwwroot"), "*.js");
        Assert.Equal(["confirm.js"], scripts.Where(f => Regex.IsMatch(File.ReadAllText(f), @"(?<!function )\bconfirm\(")).Select(f => Path.GetFileName(f)));
    }

    private static List<(string Name, string Text)> Pages()
    {
        var folder = Path.Combine(Root(), "src", "OpenBook.Web", "Components");
        var pages = Directory.GetFiles(folder, "*.*", SearchOption.AllDirectories).Where(f => f.EndsWith(".razor", StringComparison.Ordinal) || f.EndsWith(".cs", StringComparison.Ordinal))
            .Select(f => (Path.GetRelativePath(folder, f), File.ReadAllText(f))).ToList();
        Assert.True(pages.Count > 200);
        return pages;
    }

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "OpenBook.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("The checkout's root wasn't found.");
    }
}
