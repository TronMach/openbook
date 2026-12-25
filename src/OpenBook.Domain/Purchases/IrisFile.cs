using System.Globalization;
using System.Text;
using OpenBook.Domain.Common;

namespace OpenBook.Domain.Purchases;

/// <summary>A payer or recipient as the IRS's IRIS portal takes them: only the characters and lengths its layout allows.</summary>
/// <param name="TinType">"EIN" or "SSN"; blank with no tax ID.</param>
/// <param name="Tin">The full tax ID, with its dashes.</param>
/// <param name="IsPerson">Filed under a first and last name (name type "I"); otherwise a business name (type "B").</param>
/// <param name="Name1">The business name; blank for a person.</param>
/// <param name="Name2">The rest of a business name longer than 40 characters.</param>
/// <param name="First">A person's first name.</param>
/// <param name="Middle">A person's middle names.</param>
/// <param name="Last">A person's last name.</param>
/// <param name="Suffix">Jr, III and the like.</param>
/// <param name="Address1">The street.</param>
/// <param name="Address2">The rest of the street address.</param>
/// <param name="City">The city.</param>
/// <param name="State">Its two letters.</param>
/// <param name="Zip">Five or nine digits.</param>
/// <param name="Phone">Ten digits; blank when there's none.</param>
public sealed record IrisParty(
    string TinType, string Tin, bool IsPerson, string Name1, string Name2, string First, string Middle, string Last, string Suffix,
    string Address1, string Address2, string City, string State, string Zip, string Phone = "")
{
    private const int NameLength = 40, PartLength = 20, AddressLength = 35;

    /// <summary>The two-letter codes a domestic address may have: states, territories and military mail.</summary>
    private static readonly HashSet<string> States = new(
        "AL AK AZ AR CA CO CT DE DC FL GA HI ID IL IN IA KS KY LA ME MD MA MI MN MS MO MT NE NV NH NJ NM NY NC ND OH OK OR PA RI SC SD TN TX UT VT VA WA WV WI WY AS GU MP PR VI FM MH PW AA AE AP"
            .Split(' '), StringComparer.Ordinal);

    private static readonly HashSet<string> Suffixes = new(["JR", "SR", "II", "III", "IV"], StringComparer.OrdinalIgnoreCase);

    /// <summary>Small words that begin a last name ("de la Cruz", "van Dyke").</summary>
    private static readonly HashSet<string> Particles = new(["DE", "DEL", "DELA", "LA", "VAN", "VON", "DER", "DEN", "ST", "DI", "DA", "DOS", "BIN", "EL", "AL"], StringComparer.OrdinalIgnoreCase);

    /// <summary>The name as it goes in, for a person to check.</summary>
    public string ShownName => IsPerson ? string.Join(' ', new[] { First, Middle, Last, Suffix }.Where(p => p.Length > 0)) : string.Join(' ', new[] { Name1, Name2 }.Where(p => p.Length > 0));

    /// <summary>
    /// Takes a name, tax ID and address apart for the file. What the portal would refuse is added to <paramref name="problems"/>.
    /// Someone with a Social Security number goes in as a person, when the name reads as one.
    /// </summary>
    public static IrisParty Read(string name, string? companyName, string? taxId, string? address, string? phone, ICollection<string> problems)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(problems);
        var tin = taxId ?? string.Empty;
        var type = tin.Length == 10 && tin[2] == '-' ? "EIN" : tin.Length == 11 && tin[3] == '-' ? "SSN" : string.Empty;
        if (tin.Length > 0 && type.Length == 0)
            problems.Add("The tax ID isn't 12-3456789 or 123-45-6789.");

        var person = type == "SSN" ? Person(name) ?? (companyName is null ? null : Person(companyName)) : null;
        var (name1, name2) = person is null ? Wrap(Letters(companyName ?? name, "-()&'"), NameLength) : (string.Empty, string.Empty);
        if (person is null && name1.Length == 0)
            problems.Add("The name has none of the letters the IRS's file takes.");
        if (name2.Length > NameLength)
            problems.Add($"The name is longer than {2 * NameLength} characters.");

        var lines = (address ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var parts = AddressParts.Parse(address);
        var street = lines.Length > 1 ? lines[..^1].Select(l => Letters(l, "-/")).Where(l => l.Length > 0).ToArray() : [];
        var (address1, address2) = street is [var one, .. var more] && one.Length <= AddressLength
            ? (one, string.Join(' ', more))
            : Wrap(string.Join(' ', street), AddressLength);
        if (lines.Length == 0)
            problems.Add("There's no address.");
        else if (parts.Zip.Length == 0 || !States.Contains(parts.State))
            problems.Add("The address needs a last line like Springfield, IL 62701. For an address abroad, enter the form in the IRS's portal.");
        else if (address1.Length == 0)
            problems.Add("The address has no street.");
        else if (address1.Length > AddressLength || address2.Length > AddressLength)
            problems.Add($"The street address is too long: the IRS takes two lines of {AddressLength} characters.");
        var city = new string([.. Letters(parts.City, "").Where(c => c == ' ' || char.IsAsciiLetter(c))]);

        var digits = new string([.. (phone ?? string.Empty).Where(char.IsAsciiDigit)]);
        if (digits is ['1', ..] && digits.Length == 11)
            digits = digits[1..];
        return new IrisParty(type, tin, person is not null, name1, name2, person?.First ?? "", person?.Middle ?? "", person?.Last ?? "", person?.Suffix ?? "",
            address1, address2, city, parts.State, parts.Zip.Replace("-", "", StringComparison.Ordinal), digits.Length == 10 ? digits : string.Empty);
    }

    /// <summary>A person's name taken apart: "Ana M. Ruiz Jr", "Ruiz, Ana"; null when it doesn't read as a first and a last name.</summary>
    private static (string First, string Middle, string Last, string Suffix)? Person(string name)
    {
        if (name.Any(c => char.IsDigit(c) || c is '&' or '/' or '(' or ')'))
            return null;
        // "Ruiz, Ana M." the other way round, but not "Ana Ruiz, Jr."
        if (name.Split(',', 2, StringSplitOptions.TrimEntries) is [{ Length: > 0 } last, { Length: > 0 } rest] && !Suffixes.Contains(rest.TrimEnd('.')))
            name = $"{rest} {last}";
        var words = Letters(name, "-").Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        var suffix = string.Empty;
        if (words.Count > 2 && Suffixes.Contains(words[^1]))
        {
            suffix = words[^1];
            words.RemoveAt(words.Count - 1);
        }

        if (words.Count is < 2 or > 6)
            return null;
        var lastFrom = words.Count - 1;
        while (lastFrom > 1 && Particles.Contains(words[lastFrom - 1]))
            lastFrom--;
        var result = (First: words[0], Middle: string.Join(' ', words[1..lastFrom]), Last: string.Join(' ', words[lastFrom..]), Suffix: suffix);
        return result.First.Length > PartLength || result.Middle.Length > PartLength || result.Last.Length > PartLength ? null : result;
    }

    /// <summary>Only letters without accents, digits, single spaces and <paramref name="allowed"/>; anything else becomes a space, an apostrophe or dot nothing.</summary>
    internal static string Letters(string? text, string allowed)
    {
        var kept = new StringBuilder();
        foreach (var c in (text ?? string.Empty).Replace('\u2019', '\'').Replace('\u2013', '-').Normalize(NormalizationForm.FormD))
        {
            if (char.IsAsciiLetterOrDigit(c) || allowed.Contains(c, StringComparison.Ordinal))
                kept.Append(c);
            else if (c is not ('.' or '\'') && CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                kept.Append(' ');
        }

        return string.Join(' ', kept.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim('-', ' ');
    }

    /// <summary>Two lines, broken between words; the second holds whatever is left, however long.</summary>
    private static (string, string) Wrap(string text, int length)
    {
        if (text.Length <= length)
            return (text, string.Empty);
        var at = text.LastIndexOf(' ', length);
        return at > 0 ? (text[..at], text[(at + 1)..]) : (text, string.Empty);
    }
}

/// <summary>One 1099 in the file: who paid, who was paid, and the one box OpenBook reports with any backup withholding.</summary>
public sealed record IrisReturn(int Year, IrisParty Payer, IrisParty Recipient, Form1099Box Box, decimal Amount, decimal Withheld);

/// <summary>
/// The CSV file the IRS's IRIS Taxpayer Portal takes 1099s in (Publication 5717, and the template formatting guidelines on
/// irs.gov). The columns are the guidelines' for tax year 2025. The portal only takes its own template, which changes with
/// the forms, so for any other year the file is written into the template downloaded from the portal: its columns are found
/// by name, and one that's needed and isn't there refuses it.
/// </summary>
public static class IrisFile
{
    /// <summary>The portal's limit for one file.</summary>
    public const int MaxReturns = 250;

    /// <summary>A template is a few rows; anything longer isn't one.</summary>
    public const int MaxTemplateBytes = 200_000;

    public const string Nec = "1099-NEC";
    public const string Misc = "1099-MISC";

    /// <summary>The year whose columns OpenBook has.</summary>
    public const int LayoutYear = 2025;

    /// <summary>A column: its name in the guidelines, what goes in it, and how a template's own heading is recognised.</summary>
    private sealed record Column(string Name, Func<IrisReturn, string>? Value = null, string? Contains = null);

    private static readonly Column[] Common =
    [
        new("Tax Year", r => r.Year.ToString(CultureInfo.InvariantCulture)),
        .. Party("Payer", r => r.Payer, number: "Payer Taxpayer ID Number"),
        new("Payer Phone Type", r => r.Payer.Phone.Length > 0 ? "D" : ""),
        new("Payer Phone", r => r.Payer.Phone),
        .. Party("Recipient", r => r.Recipient, number: "Recipient Taxpayer ID Number"),
        new("Office Code"),
        new("Form Account Number"),
    ];

    private static readonly Column[] StateColumns =
    [
        new("Combined Federal/State Filing"),
        .. new[] { "State 1", "State 2" }.SelectMany(s => new Column[]
        {
            new(s), new($"{s} - State Tax Withheld"), new($"{s} - State/Payer state number"), new($"{s} - State income"), new($"{s} - Local income tax withheld"),
            new($"{s} - Special Data Entries"),
        }),
    ];

    private static readonly Column[] NecColumns =
    [
        new("Form Type", _ => Nec),
        .. Common,
        new("2nd TIN Notice", _ => "N"),
        new("Box 1 - Nonemployee Compensation", r => Money(r.Amount), "nonemployeecompensation"),
        new("Box 2 - Payer made direct sales totaling $5,000 or more of consumer products to a recipient for resale", _ => "N", "directsales"),
        new("Box 3 - Excess golden parachute payments"),
        new("Box 4 - Federal income tax withheld", r => Money(r.Withheld), "federalincometaxwithheld"),
        .. StateColumns,
    ];

    private static readonly Column[] MiscColumns =
    [
        new("Form Type", _ => Misc),
        .. Common,
        new("FATCA Filing Requirements", _ => "N", "fatcafiling"),
        new("2nd TIN Notice", _ => "N"),
        new("Box 1 - Rents", r => Box(r, Form1099Box.MiscRents), "rents"),
        new("Box 2 - Royalties"),
        new("Box 3 - Other income", r => Box(r, Form1099Box.MiscOtherIncome), "otherincome"),
        new("Box 4 - Federal income tax withheld", r => Money(r.Withheld), "federalincometaxwithheld"),
        new("Box 5 - Fishing boat proceeds"),
        new("Box 6 - Medical and health care payments", r => Box(r, Form1099Box.MiscMedical), "medicalandhealthcare"),
        new("Box 7 - Direct sales of $5,000 or more of consumer products to a recipient for resale", _ => "N", "directsales"),
        new("Box 8 - Substitute payments in lieu of dividends or interest"),
        new("Box 9 - Crop insurance proceeds"),
        new("Box 10 - Gross proceeds paid to an attorney", r => Box(r, Form1099Box.MiscAttorney), "grossproceedspaidtoanattorney"),
        new("Box 11 - Fish purchased for resale"),
        new("Box 12 - Section 409A deferrals"),
        new("Box 15 - Nonqualified deferred compensation"),
        .. StateColumns,
    ];

    /// <summary>"1099-NEC" or "1099-MISC": the form a box is on.</summary>
    public static string FormOf(Form1099Box box) => box == Form1099Box.NecNonemployeeCompensation ? Nec : Misc;

    /// <summary>The file in the 2025 columns.</summary>
    public static string Write(string form, IReadOnlyList<IrisReturn> returns)
    {
        var columns = ColumnsOf(form);
        Check(form, returns);
        var file = new StringBuilder().AppendJoin(',', columns.Select(c => Quoted(c.Name))).Append("\r\n");
        foreach (var r in returns)
            file.AppendJoin(',', columns.Select(c => c.Value?.Invoke(r) ?? "")).Append("\r\n");
        return file.ToString();
    }

    /// <summary>
    /// The same returns under the headings of the IRS's own template, kept as they are: rows below them (an example, blank
    /// lines) are left out.
    /// </summary>
    public static string Fill(string template, string form, IReadOnlyList<IrisReturn> returns)
    {
        ArgumentNullException.ThrowIfNull(template);
        Check(form, returns);
        var text = template.TrimStart('\uFEFF');
        var (headings, end) = Headings(text)
            ?? throw new DomainException("iris.template_invalid", "That isn't the IRS's template: it has no Form Type column. Download it in the portal, under Upload CSV with Form Data.");
        var keys = headings.Select(Key).ToList();
        var other = form == Nec ? "rents" : "nonemployeecompensation";
        var mine = form == Nec ? "nonemployeecompensation" : "rents";
        if (!keys.Exists(k => k.Contains(mine, StringComparison.Ordinal)) && keys.Exists(k => k.Contains(other, StringComparison.Ordinal)))
            throw new DomainException("iris.template_form", $"That template is for another form. Choose the one for Form {form}.");

        var places = new Dictionary<int, Column>();
        foreach (var column in ColumnsOf(form).Where(c => c.Value is not null))
        {
            var key = Key(column.Name);
            var at = keys.FindIndex(k => k == key);
            if (at < 0 && column.Contains is { } part)
                at = keys.FindIndex(k => k.StartsWith("box", StringComparison.Ordinal) && k.Contains(part, StringComparison.Ordinal));
            if (at < 0 && column.Contains is { } loose)
                at = keys.FindIndex(k => k.Contains(loose, StringComparison.Ordinal));
            if (at >= 0 && places.TryAdd(at, column))
                continue;
            // A column with nothing to go in it for anyone can be missing.
            if (returns.Any(r => column.Value!(r) is { Length: > 0 } and not "N"))
                throw new DomainException("iris.template_column", $"The template has no column for {column.Name}, so OpenBook can't fill it. The IRS may have changed it: check for a newer OpenBook, or type the forms in the portal.");
        }

        var file = new StringBuilder(text[..end]).Append("\r\n");
        foreach (var r in returns)
            file.AppendJoin(',', headings.Select((_, i) => places.TryGetValue(i, out var c) ? c.Value!(r) : "")).Append("\r\n");
        return file.ToString();
    }

    private static void Check(string form, IReadOnlyList<IrisReturn> returns)
    {
        ArgumentNullException.ThrowIfNull(returns);
        if (returns.Count is 0 or > MaxReturns)
            throw new DomainException("iris.count", $"One file holds 1 to {MaxReturns} forms.");
        if (returns.Any(r => FormOf(r.Box) != form))
            throw new DomainException("iris.form", "One file holds one kind of form.");
    }

    private static Column[] ColumnsOf(string form) => form switch
    {
        Nec => NecColumns,
        Misc => MiscColumns,
        _ => throw new DomainException("iris.form", "Choose 1099-NEC or 1099-MISC."),
    };

    private static IEnumerable<Column> Party(string who, Func<IrisReturn, IrisParty> of, string number) =>
    [
        new($"{who} TIN Type", r => of(r).TinType),
        new(number, r => of(r).Tin),
        new($"{who} Name Type", r => of(r).IsPerson ? "I" : "B"),
        new($"{who} Business or Entity Name Line 1", r => of(r).Name1),
        new($"{who} Business or Entity Name Line 2", r => of(r).Name2),
        new($"{who} First Name", r => of(r).First),
        new($"{who} Middle Name", r => of(r).Middle),
        new($"{who} Last Name (Surname)", r => of(r).Last),
        new($"{who} Suffix", r => of(r).Suffix),
        new($"{who} Country", _ => "US"),
        new($"{who} Address Line 1", r => of(r).Address1),
        new($"{who} Address Line 2", r => of(r).Address2),
        new($"{who} City/Town", r => of(r).City),
        new($"{who} State/Province/Territory", r => of(r).State),
        new($"{who} ZIP/Postal Code", r => of(r).Zip),
    ];

    /// <summary>Two decimals, and blank for nothing: the portal refuses 0.00.</summary>
    private static string Money(decimal amount) => amount == 0m ? "" : amount.ToString("0.00", CultureInfo.InvariantCulture);

    private static string Box(IrisReturn r, Form1099Box box) => r.Box == box ? Money(r.Amount) : "";

    private static string Quoted(string text) => text.Contains(',', StringComparison.Ordinal) ? $"\"{text}\"" : text;

    /// <summary>A heading's letters and digits, small: "Payer ZIP/Postal Code*" and "Payer Zip Postal code" are one.</summary>
    private static string Key(string heading) => new([.. heading.Where(char.IsAsciiLetterOrDigit).Select(char.ToLowerInvariant)]);

    /// <summary>The first row with a "Form Type" cell: its cells and where the row ends in the text (quoted cells may hold line breaks).</summary>
    private static (List<string> Cells, int End)? Headings(string text)
    {
        var (row, cell, quoted) = (new List<string>(), new StringBuilder(), false);
        for (var i = 0; i <= text.Length; i++)
        {
            var c = i < text.Length ? text[i] : '\n';
            if (quoted && i < text.Length)
            {
                if (c != '"')
                    cell.Append(c);
                else if (i + 1 < text.Length && text[i + 1] == '"')
                    cell.Append(text[++i]);
                else
                    quoted = false;
            }
            else if (c == '"')
            {
                quoted = true;
            }
            else if (c is ',' or '\n' or '\r')
            {
                row.Add(cell.ToString());
                cell.Clear();
                if (c == ',')
                    continue;
                if (row.Exists(h => Key(h) == "formtype"))
                    return (row, i);
                row = [];
            }
            else
            {
                cell.Append(c);
            }
        }

        return null;
    }
}
