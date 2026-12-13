using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using OpenBook.Domain.Common;
using OpenBook.Domain.Documents;

namespace OpenBook.Application.Documents;

/// <summary>
/// What a page of a check says, read on this server (L21 K6): its printed text (Tesseract, or the text a PDF holds) and,
/// only when trained data for the E-13B font is configured, the MICR line along the bottom. The MICR text holds the payer's
/// full account number, so <see cref="ToString"/> leaves it out and nothing keeps it.
/// </summary>
/// <param name="Method"><see cref="DocumentReadMethods.Ocr"/> or <see cref="DocumentReadMethods.Text"/>.</param>
public sealed record CheckText(string? Printed, string? Micr, string Method)
{
    public override string ToString() => $"Check text read by {Method}";
}

/// <summary>Reads checks on this server (L21 K6), when Claude isn't set up or fails. Implemented in Infrastructure.</summary>
public interface ICheckTextReader
{
    /// <summary>Whether photos and scans can be read (Tesseract is installed and configured); a PDF's own text is read either way.</summary>
    bool CanReadPictures { get; }

    /// <summary>Whether the MICR line is read (trained data for E-13B is configured); otherwise the routing and account numbers stay blank.</summary>
    bool ReadsMicr { get; }

    /// <summary>The page's text, or null when nothing could be read from it.</summary>
    Task<CheckText?> ReadAsync(string fileName, byte[] content, CancellationToken ct);
}

/// <summary>
/// The numbers along the bottom of a check as read (L21 K6). Holds the payer's full account number until the service turns
/// it into its last four digits and keyed hash, like <see cref="CheckReading"/>; <see cref="ToString"/> leaves it out.
/// </summary>
public sealed partial record MicrLine(string Routing, string? Account, string? CheckNumber)
{
    public override string ToString() => $"MICR line, routing {Routing}";

    /// <summary>Lines and characters looked at: a MICR line is one short line, and this bounds the work on any text.</summary>
    private const int MaxText = 4000;

    private const int MaxLine = 300;

    private const int MaxCheckDigits = 10;

    /// <summary>
    /// Finds the MICR line in what an E-13B reading gave: the routing number is 9 digits between two transit symbols; the
    /// account number the digits after it up to an on-us symbol; the check number the auxiliary on-us field before the
    /// routing number (business checks) or the digits after the account (personal checks). Trained data writes the four
    /// symbols as the Unicode MICR characters (⑆ ⑇ ⑈ ⑉) or as the letters A, B, C and D; both are taken. Null when no
    /// routing number is found; the last line with one wins, since the MICR line is at the bottom.
    /// </summary>
    public static MicrLine? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        if (text.Length > MaxText)
            text = text[^MaxText..];
        MicrLine? found = null;
        foreach (var line in text.Split('\n'))
        {
            if (Line(Symbols(line.Length > MaxLine ? line[..MaxLine] : line)) is { } read)
                found = read;
        }

        return found;
    }

    /// <summary>The line as transit 'T', amount '$', on-us 'U', dash '-', digits and spaces.</summary>
    private static string Symbols(string line)
    {
        var s = new StringBuilder(line.Length);
        foreach (var ch in line)
        {
            s.Append(ch switch
            {
                '⑆' or 'A' or 'a' => 'T',
                '⑇' or 'B' or 'b' => '$',
                '⑈' or 'C' or 'c' => 'U',
                '⑉' or 'D' or 'd' or '-' => '-',
                _ when char.IsAsciiDigit(ch) => ch,
                _ => ' ',
            });
        }

        return s.ToString();
    }

    private static MicrLine? Line(string symbols)
    {
        var routing = RoutingField().Match(symbols);
        if (!routing.Success)
            return null;
        var number = Digits(routing.Groups["digits"].Value);
        if (number.Length != 9)
            return null;
        var before = symbols[..routing.Index];
        var after = symbols[(routing.Index + routing.Length)..];
        // The amount field ($…$, printed by the bank of first deposit) ends what's ours to read.
        if (after.IndexOf('$') is >= 0 and var amount)
            after = after[..amount];

        // The on-us field: digit runs, each noted as ending at an on-us symbol or not.
        var runs = new List<(string Digits, bool OnUs)>();
        foreach (Match run in OnUsRun().Matches(after))
            runs.Add((Digits(run.Groups["digits"].Value), run.Groups["onus"].Success));
        var account = runs.Where(r => r.OnUs && r.Digits.Length is >= PayerAccounts.MinAccountDigits and <= PayerAccounts.MaxAccountDigits)
            .Select(r => r.Digits).FirstOrDefault();

        // Business checks put the check number in an auxiliary on-us field before the routing number.
        string? check = AuxField().Match(before) is { Success: true } aux ? Digits(aux.Groups["digits"].Value) : null;
        if (string.IsNullOrEmpty(check))
        {
            var at = account is null ? -1 : runs.FindIndex(r => r.Digits == account && r.OnUs);
            check = runs.Skip(at + 1).Where(r => r.Digits != account).Select(r => r.Digits).FirstOrDefault(d => d.Length is >= 1 and <= MaxCheckDigits);
        }

        check = check is { Length: > 0 } c ? (c.TrimStart('0') is { Length: > 0 } t ? t : "0") : null;
        // An auxiliary field can hold up to 15 digits; a check number has at most 10, so a longer one is a misread, not a number.
        if (check is { Length: > MaxCheckDigits })
            check = null;
        return new MicrLine(number, account, check);
    }

    private static string Digits(string value) => new(value.Where(char.IsAsciiDigit).ToArray());

    [GeneratedRegex(@"T(?<digits>(?:[ -]{0,2}\d){9})[ -]{0,2}T", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex RoutingField();

    [GeneratedRegex(@"(?<digits>\d(?:[ -]{0,2}\d){0,19})[ ]{0,2}(?<onus>U)?", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex OnUsRun();

    [GeneratedRegex(@"U[ ]{0,2}(?<digits>\d(?:[ -]{0,2}\d){0,14})[ ]{0,2}U", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex AuxField();
}

/// <summary>
/// Reads a check's fields from its text read on this server (L21 K6). Printed parts only, as well as Tesseract reads them:
/// the payer and address from the top left, the check number, the date, the amount in figures and in words, the memo and
/// the bank's name; the routing and account numbers only from a MICR reading. Everything is a starting point to check, and
/// the amount is never recorded from it (<see cref="CapturedDocument.AmountTypedAfter"/>).
/// </summary>
public static partial class CheckTextReading
{
    /// <summary>Text looked at: a check is short, and this bounds the work on any file.</summary>
    public const int MaxText = 20_000;

    private const int MaxLines = 120;

    /// <summary>Characters of a line looked at (a check is a few inches wide), which keeps every pattern quick.</summary>
    private const int MaxLine = 300;

    /// <summary>
    /// The page as a check's front (one check: a page with several isn't told apart on this server), a check's back (an
    /// endorsement and no MICR line or "pay to the order of"), or null when nothing was read.
    /// </summary>
    public static CheckPageReading? Page(string? printed, string? micr)
    {
        var lines = Lines(printed);
        var micrLine = MicrLine.Parse(micr);
        if (lines.Count == 0 && micrLine is null)
            return null;
        var all = string.Join('\n', lines);
        if (micrLine is null && Endorsement().IsMatch(all) && !PayTo().IsMatch(all) && Amount(lines) is null)
            return new CheckPageReading(CheckSide.Back, []);
        return new CheckPageReading(CheckSide.Front, [new CheckOnPage(Parse(lines, micrLine), null)]);
    }

    /// <summary>The fields of one check from its printed text and MICR reading (either may be missing).</summary>
    public static CheckReading Parse(string? printed, string? micr) => Parse(Lines(printed), MicrLine.Parse(micr));

    private static CheckReading Parse(IReadOnlyList<string> lines, MicrLine? micr)
    {
        var (payer, address) = Payer(lines);
        return new CheckReading(
            payer,
            address,
            micr?.CheckNumber ?? Number(lines),
            Date(lines),
            Amount(lines),
            Words(lines),
            Memo(lines),
            Bank(lines),
            micr?.Routing,
            micr?.Account);
    }

    private static List<string> Lines(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return [];
        if (text.Length > MaxText)
            text = text[..MaxText];
        return [.. TextCleaning.Clean(text).Split('\n')
            .Select(l => Spaces().Replace((l.Length > MaxLine ? l[..MaxLine] : l).Replace('_', ' ').Replace('|', ' '), " ").Trim())
            .Where(l => l.Any(char.IsLetterOrDigit))
            .Take(MaxLines)];
    }

    /// <summary>The first lines that look like a name and then an address, before anything a check prints for its own use.</summary>
    private static (string? Payer, string? Address) Payer(IReadOnlyList<string> lines)
    {
        string? payer = null;
        var address = new List<string>();
        foreach (var line in lines.Take(8))
        {
            if (Label().IsMatch(line) || BankWords().IsMatch(line) || line.Contains('$', StringComparison.Ordinal))
            {
                if (payer is not null)
                    break;
                continue;
            }

            // The check number printed at the end of the first line belongs to the corner, not the name.
            var text = payer is null ? TrailingNumber().Replace(line, "").Trim() : line;
            if (payer is null)
            {
                if (text.Count(char.IsLetter) >= 2 && !text.Any(char.IsAsciiDigit) && text.Length <= 200)
                    payer = text;
                continue;
            }

            if (!text.Any(char.IsLetterOrDigit) || address.Count >= 3)
                break;
            address.Add(text);
            if (Zip().IsMatch(text))
                break;
        }

        var joined = address.Count == 0 ? null : string.Join(", ", address);
        return (payer, joined is null ? null : Cut(joined, CapturedDocument.MaxPayerAddress));
    }

    /// <summary>The check number: after "No."/"Check"/"#", a line that is only a number, or the number ending the first line.</summary>
    private static string? Number(IReadOnlyList<string> lines)
    {
        // Not from the memo line, where "Invoice No. 1043" names what the check pays.
        foreach (var line in lines.Where(l => !MemoLabel().IsMatch(l)))
        {
            if (NumberLabel().Match(line) is { Success: true } labelled)
                return labelled.Groups["n"].Value;
        }

        foreach (var line in lines.Take(6))
        {
            if (line.All(c => char.IsAsciiDigit(c) || c == ' ') && line.Replace(" ", "", StringComparison.Ordinal) is { Length: >= 3 and <= 8 } alone)
                return alone;
        }

        return lines.Count > 0 && TrailingNumber().Match(lines[0]) is { Success: true } end && !Zip().IsMatch(lines[0]) ? end.Groups["n"].Value : null;
    }

    private static DateOnly? Date(IReadOnlyList<string> lines)
    {
        // A line labelled "Date" first, then any date on the check.
        foreach (var line in lines.Where(l => l.Contains("date", StringComparison.OrdinalIgnoreCase)).Concat(lines))
        {
            if (DateIn(line) is { } date)
                return date;
        }

        return null;
    }

    private static readonly string[] Months = ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];

    private static DateOnly? DateIn(string line)
    {
        if (IsoDate().Match(line) is { Success: true } iso && Make(iso.Groups["y"].Value, iso.Groups["m"].Value, iso.Groups["d"].Value) is { } a)
            return a;
        if (UsDate().Match(line) is { Success: true } us && Make(us.Groups["y"].Value, us.Groups["m"].Value, us.Groups["d"].Value) is { } b)
            return b;
        if (WordDate().Match(line) is { Success: true } words)
        {
            var month = Array.IndexOf(Months, words.Groups["m"].Value[..3].ToLowerInvariant()) + 1;
            if (month > 0 && Make(words.Groups["y"].Value, month.ToString(CultureInfo.InvariantCulture), words.Groups["d"].Value) is { } c)
                return c;
        }

        return null;
    }

    private static DateOnly? Make(string year, string month, string day)
    {
        if (!int.TryParse(year, NumberStyles.None, CultureInfo.InvariantCulture, out var y)
            || !int.TryParse(month, NumberStyles.None, CultureInfo.InvariantCulture, out var m)
            || !int.TryParse(day, NumberStyles.None, CultureInfo.InvariantCulture, out var d))
            return null;
        if (year.Length == 2)
            y += 2000;
        return y is >= 1990 and <= 2100 && m is >= 1 and <= 12 && d >= 1 && d <= DateTime.DaysInMonth(y, m) ? new DateOnly(y, m, d) : null;
    }

    /// <summary>The amount in figures: after a dollar sign or a row of stars, as the box prints it.</summary>
    private static decimal? Amount(IReadOnlyList<string> lines)
    {
        foreach (var line in lines)
        {
            if (Figures().Match(line) is { Success: true } m
                && decimal.TryParse(m.Groups["a"].Value.Replace(",", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount)
                && amount >= 0m && amount <= Money.MaxAmount)
                return amount;
        }

        return null;
    }

    /// <summary>The amount in words: the line that ends in "dollars" or holds a fraction of a hundred.</summary>
    private static string? Words(IReadOnlyList<string> lines)
    {
        foreach (var line in lines)
        {
            if (!WordsLine().IsMatch(line) || line.Contains('$', StringComparison.Ordinal) || !DollarWord().Replace(line, "").Any(char.IsLetter))
                continue;
            var text = line.Trim('*', ' ', '-', '=', '~');
            return text.Length == 0 ? null : Cut(text, CapturedDocument.MaxAmountInWords);
        }

        return null;
    }

    private static string? Memo(IReadOnlyList<string> lines)
    {
        // "Memo" anywhere on a line, else a line starting "For" (not inside a name like "Friends for Animals").
        foreach (var label in new[] { MemoLabel(), ForLabel() })
        {
            foreach (var line in lines)
            {
                if (label.Match(line) is { Success: true } m && m.Groups["memo"].Value.Trim() is { Length: > 0 } memo && memo.Any(char.IsLetterOrDigit)
                    && !Endorsement().IsMatch(line))
                    return Cut(memo, CapturedDocument.MaxMemo);
            }
        }

        return null;
    }

    private static string? Bank(IReadOnlyList<string> lines) =>
        lines.FirstOrDefault(l => BankWords().IsMatch(l) && !PayTo().IsMatch(l) && !l.Contains('$', StringComparison.Ordinal)) is { } bank
            ? Cut(bank, CapturedDocument.MaxBankName)
            : null;

    private static string Cut(string text, int max) => text.Length > max ? text[..max].Trim() : text;

    [GeneratedRegex(@"[ \t]+", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Spaces();

    // What a check prints for itself rather than the payer: the lines to skip when looking for the name.
    [GeneratedRegex(@"\b(pay|order|date|dollars|memo|for|void|security|signature|authorized|endorse)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Label();

    [GeneratedRegex(@"\b(bank|credit union|savings|bancorp|trust company|federal|n\.\s?a\.)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex BankWords();

    [GeneratedRegex(@"pay\s+to\s+the|to\s+the\s+order\s+of", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex PayTo();

    [GeneratedRegex(@"endorse|for\s+deposit\s+only|do\s+not\s+write|financial\s+institution\s+use", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Endorsement();

    [GeneratedRegex(@"\b[A-Z]{2}\s+\d{5}(?:-\d{4})?\b|\b\d{5}-\d{4}\b", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Zip();

    [GeneratedRegex(@"(?<![\d,.])\s(?<n>\d{3,8})$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex TrailingNumber();

    [GeneratedRegex(@"(?:\bno\.?|\bcheck\s*(?:no\.?|number|#)|^#)\s*(?<n>\d{3,8})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex NumberLabel();

    [GeneratedRegex(@"\b(?<y>\d{4})-(?<m>\d{1,2})-(?<d>\d{1,2})\b", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex IsoDate();

    [GeneratedRegex(@"\b(?<m>\d{1,2})\s?[/.-]\s?(?<d>\d{1,2})\s?[/.-]\s?(?<y>\d{4}|\d{2})\b", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex UsDate();

    [GeneratedRegex(@"\b(?<m>jan|feb|mar|apr|may|jun|jul|aug|sep|sept|oct|nov|dec)[a-z]*\.?\s+(?<d>\d{1,2})(?:st|nd|rd|th)?,?\s+(?<y>\d{4})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex WordDate();

    [GeneratedRegex(@"(?:\$|\*{2,})\s*\**\s*(?<a>\d{1,3}(?:[, ]?\d{3})*\.\d{2})(?!\d)", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Figures();

    [GeneratedRegex(@"\bdollars?\b|\d{1,2}\s*/\s*100|xx\s*/\s*100", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex WordsLine();

    [GeneratedRegex(@"\bmemo\b\s*:?\s*(?<memo>.*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex MemoLabel();

    [GeneratedRegex(@"^for\b\s*:?\s*(?<memo>.*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ForLabel();

    [GeneratedRegex(@"\bdollars?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex DollarWord();
}
