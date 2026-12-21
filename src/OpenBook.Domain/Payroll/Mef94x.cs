using System.Globalization;
using System.Text;
using System.Xml.Linq;
using OpenBook.Domain.Common;

namespace OpenBook.Domain.Payroll;

/// <summary>The business as the IRS e-file return header names it (L10 P8).</summary>
/// <param name="NameControl">The first four characters the IRS keeps with the EIN (on its EIN letter, CP 575).</param>
public sealed record Mef94xFiler(string Ein, string Name, string? TradeName, string? NameControl, string Street, string City, string State, string Zip);

/// <summary>Who signs the paper Form 8453-EMP that goes with the e-filed return as a scanned PDF (the signature method that needs no IRS PIN).</summary>
public sealed record Mef94xSigner(string? Name, string? Title, string? Phone, DateOnly SignedOn);

/// <summary>One problem the IRS would reject the e-file data for, or that leaves it unfinished. <see cref="Stops"/> ones stop the download.</summary>
public sealed record Mef94xProblem(string Text, bool Stops = false);

/// <summary>
/// Forms 941 (with Schedule B) and 940 as IRS Modernized e-File return data (L10 P8): the <c>Return</c> document that
/// <c>Return941.xsd</c> and <c>Return940.xsd</c> describe, with its <c>ReturnHeader</c> and <c>ReturnData</c>.
/// <para>
/// The IRS gives the 94x schemas only to registered e-file software developers, so this is written from what it publishes:
/// the element names of <c>IRS941</c>, <c>IRS941ScheduleB</c> and <c>IRS940</c> and the header paths its tax year 2026
/// display stylesheets read (irs.gov/pub/irs-schema/py2027r1.zip, <c>Stylesheets/2026</c>), in the order of the form's
/// lines, and Publication 4164 (Rev. 12-2025) for the rest. The header elements no public file names (<c>ReturnTs</c>,
/// <c>SoftwareId</c>, <c>ReturnTypeCd</c>, <c>BusinessNameControlTxt</c>, <c>TaxYr</c>'s place) follow the other MeF
/// headers. Until the file is checked against the schema (<c>IIrsSchemas</c>) it is a draft: element order and the
/// header are what that check settles.
/// </para>
/// </summary>
public static class Mef94x
{
    public const string Namespace = "http://www.irs.gov/efile";

    /// <summary>Publication 4164 section 8.14.10: the perjury statement every 94x e-filed return carries.</summary>
    public const string PerjuryStatement =
        "Under penalties of perjury, I declare that I have examined a copy of my electronic return and accompanying schedules and statements for the period shown above and to the best of my knowledge and belief, they are true, correct, and complete.";

    /// <summary>The signature option for a scanned Form 8453-EMP (Publication 4164's rule R0000-183 asks for that attachment when it's set).</summary>
    public const string Form8453Option = "Binary Attachment 8453 Signature Document";

    /// <summary>The description the 8453-EMP's PDF goes in with (Publication 4164, R0000-183).</summary>
    public const string Form8453Description = "8453-EMP Signature Document";

    private static readonly XNamespace Ns = Namespace;

    /// <summary>
    /// The schema version each tax year's returns are written for (irs.gov's "Tax year 2026 schemas and business rules for
    /// employment tax" page, read 2026-12-20): 941 TY2026Q1-Q4v4.0 in production from January 13, 2026; 940 2026v3.0,
    /// the latest for tax year 2026, its production start not yet given.
    /// </summary>
    public static string? Version941(int year) => year switch { 2026 => "2026Q1-Q4v4.0", _ => null };

    public static string? Version940(int year) => year switch { 2026 => "2026v3.0", _ => null };

    /// <summary>
    /// The name control the IRS most likely keeps for a corporation's name (Publication 4164, Exhibits 1 and 4): the first
    /// four letters, digits, ampersands and hyphens, leaving out a leading "The" followed by more than one word. A sole
    /// proprietor's is their last name's; the EIN letter (CP 575) shows the real one.
    /// </summary>
    public static string? SuggestNameControl(string? name)
    {
        var words = (name ?? "").ToUpperInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (words.Count > 0 && words[0] == "DBA")
            words.RemoveAt(0);
        if (words.Count > 2 && words[0] == "THE")
            words.RemoveAt(0);
        var kept = new string([.. Plain(string.Concat(words)).Where(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c is '&' or '-')]);
        return kept.Length == 0 ? null : kept[..Math.Min(4, kept.Length)];
    }

    /// <summary>A name control as the IRS writes it: one to four of A-Z, 0-9, ampersand and hyphen.</summary>
    public static bool IsNameControl(string? value) =>
        value is { Length: >= 1 and <= 4 } && value.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c is '&' or '-');

    /// <summary>The IRS's software ID: eight digits, a new one each tax year for each package (Publication 5078 section 2.4).</summary>
    public static bool IsSoftwareId(string? value) => value is { Length: 8 } && value.All(char.IsAsciiDigit);

    /// <summary>A business name as MeF takes it: letters, digits, # - ( ) &amp; ' and single spaces, at most 75.</summary>
    public static string BusinessName(string? name) => Squeeze(Plain(name), c => char.IsAsciiLetterOrDigit(c) || c is '#' or '-' or '(' or ')' or '&' or '\'', 75);

    /// <summary>A street line as MeF takes it: letters, digits, hyphen and slash, at most 35.</summary>
    public static string Street(string? street) => Squeeze(Plain(street), c => char.IsAsciiLetterOrDigit(c) || c is '-' or '/', 35);

    /// <summary>A city as MeF takes it: letters and single spaces, at most 22.</summary>
    public static string City(string? city) => Squeeze(Plain(city), char.IsAsciiLetter, 22);

    /// <summary>What would stop the IRS taking the 941's data, or that's left to finish before it's sent.</summary>
    public static IReadOnlyList<Mef94xProblem> Problems941(Form941 form, Mef94xFiler filer, Mef94xSigner signer, string? softwareId, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(form);
        var problems = Common(filer, signer, softwareId);
        if (Version941(form.Year) is null)
            problems.Insert(0, new($"This version of OpenBook has no e-file layout for the 941 of {form.Year}. Update OpenBook.", true));
        if (PayrollCalendar.QuarterEnd(form.Year, form.Quarter) >= today)
            problems.Add(new("The quarter hasn't ended: the IRS takes a quarter's 941 once it's over."));
        return problems;
    }

    /// <summary>What would stop the IRS taking the 940's data, or that's left to finish before it's sent.</summary>
    public static IReadOnlyList<Mef94xProblem> Problems940(Form940 form, Mef94xFiler filer, Mef94xSigner signer, string? softwareId, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(form);
        var problems = Common(filer, signer, softwareId);
        if (Version940(form.Year) is null)
            problems.Insert(0, new($"This version of OpenBook has no e-file layout for the 940 of {form.Year}. Update OpenBook.", true));
        if (new DateOnly(form.Year, 12, 31) >= today)
            problems.Add(new("The year hasn't ended: the IRS takes the 940 once it's over."));
        if (form.MultiState)
            problems.Add(new("FUTA wages were paid in more than one state: the 940 then needs Schedule A, which OpenBook doesn't make. File this 940 on paper.", true));
        if (form.State is null && !form.MultiState)
            problems.Add(new("OpenBook can't tell which state unemployment tax was paid to (line 1a).", true));
        if (form.OtherExempt > 0m)
            problems.Add(new($"Line 4 has {form.OtherExempt:N2} of other payments that weren't FUTA wages; the file ticks 4e, other. Check that's the right box."));
        return problems;
    }

    /// <summary>The 941's return data, with Schedule B behind it for a semiweekly depositor.</summary>
    /// <param name="timestamp">When the return was made (ReturnTs), with its offset.</param>
    /// <param name="refund">Line 15b: send an overpayment back rather than apply it to the next return.</param>
    public static XDocument Return941(Form941 form, Mef94xFiler filer, Mef94xSigner signer, string? softwareId, DateTimeOffset timestamp, bool refund = false)
    {
        ArgumentNullException.ThrowIfNull(form);
        var version = Version941(form.Year) ?? throw new DomainException("efile.no_layout", $"This version of OpenBook has no e-file layout for the 941 of {form.Year}.");
        var header = Header(new XElement(Ns + "QuarterEndingDt", Date(PayrollCalendar.QuarterEnd(form.Year, form.Quarter))), "941", filer, signer, softwareId, timestamp);

        var irs941 = new XElement(Ns + "IRS941", new XAttribute("documentId", "IRS941"),
            new XElement(Ns + "EmployeeCnt", form.Employees.ToString(CultureInfo.InvariantCulture)),
            Amount("WagesAmt", form.Wages),
            Amount("FederalIncomeTaxWithheldAmt", form.FederalIncomeTax),
            form.NoSocialSecurityOrMedicare ? Check("WagesNotSubjToSSMedcrTaxInd") : null,
            Group("SocialSecurityWageAndTaxGrp", ("SocialSecurityTaxCashWagesAmt", form.SocialSecurityWages), ("SocialSecurityTaxAmt", form.SocialSecurityTax)),
            Group("SocialSecurityTipsAndTaxGrp", ("TaxableSocSecTipsAmt", form.SocialSecurityTips), ("TaxOnSocialSecurityTipsAmt", form.SocialSecurityTipsTax)),
            Group("MedicareWageTipsAndTaxGrp", ("TaxableMedicareWagesTipsAmt", form.MedicareWages), ("TaxOnMedicareWagesTipsAmt", form.MedicareTax)),
            Group("AddnlMedicareWageTipsAndTaxGrp", ("TxblWageTipsSubjAddnlMedcrAmt", form.AdditionalMedicareWages), ("TaxOnWageTipsSubjAddnlMedcrAmt", form.AdditionalMedicareTax)),
            Amount("TotalSSMdcrTaxAmt", form.SocialSecurityAndMedicare),
            Amount("TotalTaxBeforeAdjustmentAmt", form.TaxesBeforeAdjustments),
            NonZero("CurrentQtrFractionsCentsAmt", form.FractionsOfCents),
            NonZero("CurrQtrTipGrpTermLifeInsAdjAmt", form.TipsAdjustment),
            Amount("TotalTaxAfterAdjustmentAmt", form.TotalTaxes),
            Amount("TotalTaxAmt", form.TotalTaxes),
            Amount("TotalTaxDepositAmt", form.Deposits),
            form.BalanceDue > 0m || form.Overpayment == 0m ? Amount("BalanceDueAmt", form.BalanceDue) : null,
            Overpayment(form.Overpayment, refund),
            form.Schedule switch
            {
                Form941Schedule.UnderLimit => Check("TotalTaxLessThanLimitAmtInd"),
                Form941Schedule.Monthly => new XElement(Ns + "MonthlyScheduleDepositorGrp",
                    Check("MonthlyScheduleDepositorInd"),
                    Amount("TaxLiabilityMonth1Amt", Month(form, 0)),
                    Amount("TaxLiabilityMonth2Amt", Month(form, 1)),
                    Amount("TaxLiabilityMonth3Amt", Month(form, 2)),
                    Amount("TotalQuarterTaxLiabilityAmt", form.MonthLiability.Sum())),
                _ => Check("SemiweeklyScheduleDepositorInd"),
            });

        var documents = new List<XElement> { irs941 };
        if (form.Schedule == Form941Schedule.Semiweekly)
        {
            var start = PayrollCalendar.QuarterStart(form.Year, form.Quarter);
            var months = form.DayLiability.GroupBy(d => d.Day.Month - start.Month + 1).OrderBy(g => g.Key).ToList();
            documents.Add(new XElement(Ns + "IRS941ScheduleB", new XAttribute("documentId", "IRS941ScheduleB"),
                months.Select(m => new XElement(Ns + "TaxLiabilityQtrMonthlyDetail",
                    new XElement(Ns + "MonthOfQuarterCd", m.Key.ToString(CultureInfo.InvariantCulture)),
                    m.GroupBy(d => d.Day.Day).OrderBy(d => d.Key).Select(d => new XElement(Ns + "DailyTaxLiabilityDetail",
                        new XElement(Ns + "DayNum", d.Key.ToString(CultureInfo.InvariantCulture)),
                        Amount("TaxLiabilityAmt", d.Sum(x => x.Amount)))),
                    Amount("TotalTaxLiabilityAmt", m.Sum(d => d.Amount)))),
                Amount("TotalQuarterTaxLiabilityAmt", form.DayLiability.Sum(d => d.Amount))));
        }

        return Document(version, header, documents);
    }

    /// <summary>The 940's return data. Lines 9 to 11 (credit reductions and adjustments) are the filer's and aren't written.</summary>
    public static XDocument Return940(Form940 form, Mef94xFiler filer, Mef94xSigner signer, string? softwareId, DateTimeOffset timestamp, bool refund = false)
    {
        ArgumentNullException.ThrowIfNull(form);
        var version = Version940(form.Year) ?? throw new DomainException("efile.no_layout", $"This version of OpenBook has no e-file layout for the 940 of {form.Year}.");
        var header = Header(new XElement(Ns + "TaxYr", form.Year.ToString(CultureInfo.InvariantCulture)), "940", filer, signer, softwareId, timestamp);
        var irs940 = new XElement(Ns + "IRS940", new XAttribute("documentId", "IRS940"),
            form.MultiState ? Check("MultiStateInd") : new XElement(Ns + "FUTAStateCd", form.State),
            Amount("WagesAmt", form.TotalPayments),
            form.ExemptPayments > 0m ? Amount("ExemptWagesAmt", form.ExemptPayments) : null,
            form.FringeBenefits > 0m ? Check("FringeBenefitsInd") : null,
            form.RetirementPension > 0m ? Check("RetirementPensionInd") : null,
            form.OtherExempt > 0m ? Check("OtherInd") : null,
            NonZero("WagesOverLimitAmt", form.OverWageBase),
            NonZero("TotalExemptWagesAmt", form.Subtotal),
            Amount("TotalTaxableWagesAmt", form.TaxableWages),
            Amount("FUTATaxBeforeAdjustmentAmt", form.Tax),
            Amount("FUTATaxAfterAdjustmentAmt", form.Tax),
            Amount("TotalTaxDepositAmt", form.Deposits),
            form.BalanceDue > 0m || form.Overpayment == 0m ? Amount("BalanceDueAmt", form.BalanceDue) : null,
            Overpayment(form.Overpayment, refund),
            form.HasPart5
                ? new XElement[]
                {
                    Amount("FirstQuarterTaxLiabilityAmt", form.QuarterLiability[0]),
                    Amount("SecondQuarterTaxLiabilityAmt", form.QuarterLiability[1]),
                    Amount("ThirdQuarterTaxLiabilityAmt", form.QuarterLiability[2]),
                    Amount("FourthQuarterTaxLiabilityAmt", form.QuarterLiability[3]),
                    Amount("TotalTaxLiabilityAmt", form.QuarterLiability.Sum()),
                }
                : null);
        return Document(version, header, [irs940]);
    }

    /// <summary>The file's text: UTF-8 without a byte order mark, indented, with its XML declaration.</summary>
    public static byte[] Bytes(XDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        using var stream = new MemoryStream();
        using (var writer = System.Xml.XmlWriter.Create(stream, new System.Xml.XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true }))
            document.Save(writer);
        return stream.ToArray();
    }

    private static List<Mef94xProblem> Common(Mef94xFiler filer, Mef94xSigner signer, string? softwareId)
    {
        var problems = new List<Mef94xProblem>();
        if (filer.Ein.Length != 9 || !filer.Ein.All(char.IsAsciiDigit) || filer.Ein == "000000000")
            problems.Add(new("The company's EIN isn't set (Settings, Company details): every return needs it.", true));
        if (BusinessName(filer.Name).Length == 0)
            problems.Add(new("The company's legal name is empty (Settings, Company details).", true));
        if (!IsNameControl(filer.NameControl))
            problems.Add(new("Type the business's name control in Payroll settings, IRS e-file: the IRS checks it against the EIN. It's on the IRS's EIN letter (CP 575)."));
        if (Street(filer.Street).Length == 0 || City(filer.City).Length == 0 || filer.State.Length != 2 || filer.Zip.Length < 5)
            problems.Add(new("OpenBook couldn't read a street, city, two-letter state and ZIP code from the company's address (Settings, Company details)."));
        if (!IsSoftwareId(softwareId))
            problems.Add(new("There's no IRS software ID in Payroll settings. The IRS gives one each tax year to a registered e-file software developer once its tests pass; without it the IRS won't take the file."));
        if (string.IsNullOrWhiteSpace(signer.Name) || string.IsNullOrWhiteSpace(signer.Title) || Digits(signer.Phone).Length != 10)
            problems.Add(new("Type who signs the return, their title and a 10-digit daytime phone in Payroll settings, IRS e-file."));
        problems.Add(new("The signed Form 8453-EMP goes with the return as a PDF when it's sent; OpenBook doesn't make the sending package yet."));
        return problems;
    }

    private static XElement Header(XElement period, string type, Mef94xFiler filer, Mef94xSigner signer, string? softwareId, DateTimeOffset timestamp)
    {
        var trade = BusinessName(filer.TradeName);
        return new XElement(Ns + "ReturnHeader", new XAttribute("binaryAttachmentCnt", "1"),
            new XElement(Ns + "ReturnTs", timestamp.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture)),
            period,
            IsSoftwareId(softwareId) ? new XElement(Ns + "SoftwareId", softwareId) : null,
            new XElement(Ns + "ReturnTypeCd", type),
            new XElement(Ns + "Filer",
                new XElement(Ns + "EIN", filer.Ein),
                new XElement(Ns + "BusinessName", new XElement(Ns + "BusinessNameLine1Txt", BusinessName(filer.Name))),
                IsNameControl(filer.NameControl) ? new XElement(Ns + "BusinessNameControlTxt", filer.NameControl) : null,
                trade.Length > 0 && !string.Equals(trade, BusinessName(filer.Name), StringComparison.OrdinalIgnoreCase)
                    ? new XElement(Ns + "TradeName", new XElement(Ns + "BusinessNameLine1Txt", trade)) : null,
                new XElement(Ns + "USAddress",
                    new XElement(Ns + "AddressLine1Txt", Street(filer.Street)),
                    new XElement(Ns + "CityNm", City(filer.City)),
                    new XElement(Ns + "StateAbbreviationCd", filer.State.ToUpperInvariant()),
                    new XElement(Ns + "ZIPCd", Digits(filer.Zip)))),
            new XElement(Ns + "DiscussWithThirdPartyNoInd", "X"),
            new XElement(Ns + "SignatureDocumentGrp",
                new XElement(Ns + "SignatureOptionCd", Form8453Option),
                new XElement(Ns + "PersonNm", Squeeze(Plain(signer.Name), c => char.IsAsciiLetter(c) || c is '-' or '\'', 35)),
                new XElement(Ns + "Title", Squeeze(Plain(signer.Title), c => char.IsAsciiLetterOrDigit(c) || c is '-' or '\'', 35)),
                new XElement(Ns + "SignatureDt", Date(signer.SignedOn)),
                new XElement(Ns + "DaytimePhoneNum", Digits(signer.Phone))));
    }

    private static XDocument Document(string version, XElement header, List<XElement> documents) =>
        new(new XDeclaration("1.0", "UTF-8", null),
            new XElement(Ns + "Return", new XAttribute("returnVersion", version),
                header,
                new XElement(Ns + "ReturnData", new XAttribute("documentCnt", documents.Count.ToString(CultureInfo.InvariantCulture)), documents)));

    private static decimal Month(Form941 form, int index) => form.MonthLiability.Count > index ? form.MonthLiability[index] : 0m;

    private static XElement? Overpayment(decimal overpaid, bool refund) => overpaid <= 0m ? null
        : new XElement(Ns + "OverpaymentGrp", Amount("OverpaidAmt", overpaid), Check(refund ? "RefundOverpaymentInd" : "ApplyOverpaymentNextReturnInd"));

    /// <summary>A line with both columns, written only when there's an amount in it.</summary>
    private static XElement? Group(string name, (string Name, decimal Value) wages, (string Name, decimal Value) tax) =>
        wages.Value == 0m && tax.Value == 0m ? null : new XElement(Ns + name, Amount(wages.Name, wages.Value), Amount(tax.Name, tax.Value));

    private static XElement Amount(string name, decimal value) => new(Ns + name, decimal.Round(value, 2).ToString("0.00", CultureInfo.InvariantCulture));

    private static XElement? NonZero(string name, decimal value) => value == 0m ? null : Amount(name, value);

    private static XElement Check(string name) => new(Ns + name, "X");

    private static string Date(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Digits(string? value) => new([.. (value ?? "").Where(char.IsAsciiDigit)]);

    /// <summary>Accents off (é → e); everything else as it is.</summary>
    private static string Plain(string? value)
    {
        var decomposed = (value ?? "").Normalize(NormalizationForm.FormD);
        return new string([.. decomposed.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)]);
    }

    /// <summary>Only the characters <paramref name="keep"/> allows, single spaces between words, no more than <paramref name="max"/>.</summary>
    private static string Squeeze(string value, Func<char, bool> keep, int max)
    {
        var words = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(w => new string([.. w.Where(keep)])).Where(w => w.Length > 0);
        var joined = string.Join(' ', words);
        return joined.Length <= max ? joined : joined[..max].TrimEnd();
    }
}
