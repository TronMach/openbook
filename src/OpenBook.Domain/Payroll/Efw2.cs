using System.Globalization;
using System.Text;
using OpenBook.Domain.Common;

namespace OpenBook.Domain.Payroll;

/// <summary>A street address split as the W-2 file wants it.</summary>
public sealed record Efw2Address(string Street, string City, string State, string Zip)
{
    public bool IsComplete => Street.Length > 0 && City.Length > 0 && State.Length == 2 && Zip.Length >= 5;
}

/// <summary>Who sends the file (RA) and the employer (RE): the same business here.</summary>
public sealed record Efw2Employer(
    string Ein, string Name, Efw2Address Address, string BsoUserId, string ContactName, string ContactPhone, string ContactEmail, char KindOfEmployer,
    string? GeorgiaWithholdingId);

/// <summary>One employee's W-2 with what the file needs to name them.</summary>
public sealed record Efw2Employee(string Ssn, string FirstName, string LastName, Efw2Address Address, W2Form W2);

/// <summary>
/// The W-2 file for the Social Security Administration's Business Services Online and the Georgia Tax Center (EFW2,
/// SSA Publication 42-007 for tax year 2026, dated 12/7/2026; Georgia's RS record from its "Federal Format" layout,
/// updated 11/13/2026). Fixed-width 512-character records, each ended with a carriage return and line feed (Georgia
/// requires an end of line): RA, RE, then each employee's RW and, with Georgia wages, RS; RT; RF. Upper case except the
/// email addresses; money in cents, right-justified and zero-filled; blanks where the layout says blank. No RO, RU or RV
/// records: OpenBook keeps none of the optional amounts. Software code 98 (written by the employer's own software), since
/// OpenBook has no vendor code from NACTP.
/// </summary>
public static class Efw2
{
    public const int RecordLength = 512;

    /// <summary>The numeric state code of Georgia (EFW2 Appendix F).</summary>
    public const string GeorgiaCode = "13";

    /// <summary>The largest amount an 11-digit money field takes: $999,999,999.99.</summary>
    public const decimal MaxEmployeeAmount = 999_999_999.99m;

    public static string Build(int year, Efw2Employer employer, IReadOnlyList<Efw2Employee> employees)
    {
        ArgumentNullException.ThrowIfNull(employer);
        ArgumentNullException.ThrowIfNull(employees);
        if (employees.Count == 0)
            throw new DomainException("efw2.empty", $"No W-2s for {year}.");
        var file = new StringBuilder();
        file.Append(Submitter(employer)).Append(Employer(year, employer));
        foreach (var e in employees)
        {
            file.Append(Employee(e));
            if (e.W2.HasGeorgia && employer.GeorgiaWithholdingId is not null)
                file.Append(State(year, employer, e));
        }

        file.Append(Total(employees.Select(e => e.W2).ToList())).Append(Final(employees.Count));
        return file.ToString();
    }

    /// <summary>The RA (submitter) record.</summary>
    internal static string Submitter(Efw2Employer e)
    {
        var r = new Record("RA");
        r.Put(3, 9, Digits(e.Ein));
        r.Put(12, 8, Upper(e.BsoUserId));
        r.Put(29, 1, "0");
        r.Put(36, 2, "98");
        r.Put(38, 57, Upper(e.Name));
        r.Put(117, 22, Upper(e.Address.Street));
        r.Put(139, 22, Upper(e.Address.City));
        r.Put(161, 2, Upper(e.Address.State));
        r.Put(163, 5, Zip(e.Address.Zip));
        r.Put(168, 4, ZipExtension(e.Address.Zip));
        r.Put(217, 57, Upper(e.Name));
        r.Put(296, 22, Upper(e.Address.Street));
        r.Put(318, 22, Upper(e.Address.City));
        r.Put(340, 2, Upper(e.Address.State));
        r.Put(342, 5, Zip(e.Address.Zip));
        r.Put(347, 4, ZipExtension(e.Address.Zip));
        r.Put(396, 27, Upper(e.ContactName));
        r.Put(423, 15, Digits(e.ContactPhone));
        r.Put(446, 40, Email(e.ContactEmail));
        r.Put(500, 1, "L");
        return r.ToString();
    }

    /// <summary>The RE (employer) record: a regular 941 employer, not an agent, not its last year.</summary>
    internal static string Employer(int year, Efw2Employer e)
    {
        var r = new Record("RE");
        r.Put(3, 4, year.ToString("0000", CultureInfo.InvariantCulture));
        r.Put(8, 9, Digits(e.Ein));
        r.Put(26, 1, "0");
        r.Put(40, 57, Upper(e.Name));
        r.Put(119, 22, Upper(e.Address.Street));
        r.Put(141, 22, Upper(e.Address.City));
        r.Put(163, 2, Upper(e.Address.State));
        r.Put(165, 5, Zip(e.Address.Zip));
        r.Put(170, 4, ZipExtension(e.Address.Zip));
        r.Put(174, 1, e.KindOfEmployer.ToString());
        r.Put(219, 1, "R");
        r.Put(221, 1, "0");
        r.Put(222, 27, Upper(e.ContactName));
        r.Put(249, 15, Digits(e.ContactPhone));
        r.Put(279, 40, Email(e.ContactEmail));
        return r.ToString();
    }

    /// <summary>The RW (employee) record.</summary>
    internal static string Employee(Efw2Employee e)
    {
        var r = new Record("RW");
        r.Put(3, 9, Digits(e.Ssn));
        r.Put(12, 15, Name(e.FirstName));
        r.Put(42, 20, Name(e.LastName));
        r.Put(88, 22, Upper(e.Address.Street));
        r.Put(110, 22, Upper(e.Address.City));
        r.Put(132, 2, Upper(e.Address.State));
        r.Put(134, 5, Zip(e.Address.Zip));
        r.Put(139, 4, ZipExtension(e.Address.Zip));
        var w = e.W2;
        r.Money(188, 11, w.Wages);
        r.Money(199, 11, w.FederalIncomeTax);
        r.Money(210, 11, w.SocialSecurityWages);
        r.Money(221, 11, w.SocialSecurityTax);
        r.Money(232, 11, w.MedicareWages);
        r.Money(243, 11, w.MedicareTax);
        r.Money(254, 11, 0m); // Social Security tips
        // Money fields OpenBook keeps nothing for: zeros (265-275, 342-352, 397-407 are blank).
        foreach (var start in new[] { 276, 287, 298, 309, 320, 331, 353, 364, 375, 386, 408, 419, 430, 441, 452, 463, 474 })
            r.Money(start, 11, 0m);
        r.Put(486, 1, "0"); // statutory employee
        r.Put(488, 1, "0"); // retirement plan
        r.Put(489, 1, "0"); // third-party sick pay
        return r.ToString();
    }

    /// <summary>Georgia's RS (state) record for one employee.</summary>
    internal static string State(int year, Efw2Employer employer, Efw2Employee e)
    {
        var r = new Record("RS");
        r.Put(3, 2, GeorgiaCode);
        r.Put(10, 9, Digits(e.Ssn));
        r.Put(19, 15, Name(e.FirstName));
        r.Put(49, 20, Name(e.LastName));
        r.Put(95, 22, Upper(e.Address.Street));
        r.Put(117, 22, Upper(e.Address.City));
        r.Put(139, 2, Upper(e.Address.State));
        r.Put(141, 5, Zip(e.Address.Zip));
        r.Put(146, 4, ZipExtension(e.Address.Zip));
        r.Put(274, 2, GeorgiaCode);
        r.Money(276, 11, e.W2.StateWages);
        r.Money(287, 11, e.W2.StateTax);
        r.Put(298, 10, $"12/31/{year:0000}");
        r.Put(331, 9, GeorgiaWithholdingId(employer.GeorgiaWithholdingId) ?? "");
        r.Put(340, 57, Upper(employer.Name));
        r.Put(397, 9, Digits(employer.Ein));
        r.Money(411, 11, 0m); // box 14a Georgia overtime: none kept yet
        return r.ToString();
    }

    /// <summary>The RT (total) record for the employer's RW records.</summary>
    internal static string Total(IReadOnlyList<W2Form> forms)
    {
        var r = new Record("RT");
        r.Put(3, 7, forms.Count.ToString("0000000", CultureInfo.InvariantCulture));
        r.Money(10, 15, forms.Sum(f => f.Wages));
        r.Money(25, 15, forms.Sum(f => f.FederalIncomeTax));
        r.Money(40, 15, forms.Sum(f => f.SocialSecurityWages));
        r.Money(55, 15, forms.Sum(f => f.SocialSecurityTax));
        r.Money(70, 15, forms.Sum(f => f.MedicareWages));
        r.Money(85, 15, forms.Sum(f => f.MedicareTax));
        r.Money(100, 15, 0m);
        // 115-129 and 220-234 are blank; the rest up to 414 are totals OpenBook keeps nothing for.
        for (var start = 130; start <= 400; start += 15)
        {
            if (start != 220)
                r.Money(start, 15, 0m);
        }

        return r.ToString();
    }

    /// <summary>The RF (final) record.</summary>
    internal static string Final(int employees)
    {
        var r = new Record("RF");
        r.Put(8, 9, employees.ToString("000000000", CultureInfo.InvariantCulture));
        return r.ToString();
    }

    /// <summary>A Georgia withholding number as the RS record and the G-1003 want it: seven digits and two capital letters, no dash.</summary>
    public static string? GeorgiaWithholdingId(string? value)
    {
        var id = new string([.. (value ?? "").Where(char.IsAsciiLetterOrDigit)]).ToUpperInvariant();
        return id.Length == 9 && id[..7].All(char.IsAsciiDigit) && id[7..].All(char.IsAsciiLetterUpper) ? id : null;
    }

    private static string Digits(string? value) => new([.. (value ?? "").Where(char.IsAsciiDigit)]);

    private static string Zip(string zip) => Digits(zip) is { Length: >= 5 } d ? d[..5] : "";

    private static string ZipExtension(string zip) => Digits(zip) is { Length: 9 } d ? d[5..] : "";

    /// <summary>Upper case, accents taken off, and only the characters the SSA takes in addresses and names (letters, digits, space and - ' . , &amp; / #).</summary>
    private static string Upper(string? value)
    {
        var plain = new string([.. (value ?? "").Normalize(NormalizationForm.FormD).Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)]);
        return new string([.. plain.ToUpperInvariant().Select(c => char.IsAsciiLetterOrDigit(c) || " -'.,&/#".Contains(c, StringComparison.Ordinal) ? c : ' ')]).Trim();
    }

    /// <summary>A name: letters, spaces, hyphens and apostrophes only.</summary>
    private static string Name(string value) =>
        new string([.. Upper(value).Where(c => char.IsAsciiLetter(c) || c is ' ' or '-' or '\'')]).Trim();

    private static string Email(string value) => new([.. value.Where(c => c is > ' ' and <= '~')]);

    private sealed class Record
    {
        private readonly char[] _chars = new string(' ', RecordLength).ToCharArray();

        public Record(string id) => Put(1, 2, id);

        /// <summary>Text at a 1-based position, left-justified, cut to the length.</summary>
        public void Put(int position, int length, string value)
        {
            var text = value.Length > length ? value[..length] : value;
            text.CopyTo(0, _chars, position - 1, text.Length);
        }

        /// <summary>An amount in cents, right-justified and zero-filled; never negative.</summary>
        public void Money(int position, int length, decimal amount)
        {
            if (amount < 0m)
                throw new DomainException("efw2.negative", "A W-2 amount is below zero. Check the employee's paychecks for the year.");
            var cents = decimal.Round(amount * 100m, 0, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture);
            if (cents.Length > length)
                throw new DomainException("efw2.too_large", "A W-2 amount is too large for the file.");
            Put(position, length, cents.PadLeft(length, '0'));
        }

        public override string ToString() => new string(_chars) + "\r\n";
    }
}
