using System.Globalization;
using System.Text;
using OpenBook.Application.Payroll;
using OpenBook.Application.Purchases;
using OpenBook.Domain.Payroll;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;

namespace OpenBook.Infrastructure.Forms;

/// <summary>
/// Fills the IRS's own fillable Form 941 and Schedule B (embedded in <c>Forms/Irs</c>, one 941 per year since it's printed
/// "for 2026") with a quarter's figures. The IRS's files carry an XFA form and Reader rights that a filled copy would break,
/// so both are taken out and every field gets its own appearance (Helvetica, black), drawn here, so each viewer and
/// printer shows the same thing. Field names are mapped per revision; zero amounts are left blank except lines 1, 2 and
/// 12, as the instructions ask. The signature, Part 3 and 4 answers and line 15's refund choice are left to the person
/// filing. Form 940 and the employees' W-2 copies (B, C and 2) are filled the same way; the W-2's Copy A, which the IRS's
/// download can't be filed from, is never printed: the W-2 file goes to the SSA instead. The 1099s' Copy B is in
/// <c>Form1099Filler.cs</c>.
/// </summary>
public sealed partial class PayrollFormFiller : IPayrollFormFiller, IForm1099Filler
{
    private const string Page1 = "topmostSubform[0].Page1[0].";
    private const string Page2 = "topmostSubform[0].Page2[0].";
    private const string Page3 = "topmostSubform[0].Page3[0].";

    /// <summary>The 941s OpenBook has: the year printed on the form and its file.</summary>
    private static readonly Dictionary<int, string> Forms941 = new() { [2026] = "f941-2026.pdf" };

    private const string ScheduleB = "f941sb-2024-03.pdf";

    /// <summary>The 940s OpenBook has ("940 for 2026").</summary>
    private static readonly Dictionary<int, string> Forms940 = new() { [2026] = "f940-2026.pdf" };

    /// <summary>The W-2s OpenBook has, by the year printed on them (the IRS posts next year's in December; 2026's is under irs-prior).</summary>
    private static readonly Dictionary<int, string> FormsW2 = new() { [2026] = "fw2-2026.pdf" };

    /// <summary>The W-2 file's pages for the employee: Copy B, C and 2 (0-based), each followed by its back with the employee's instructions.</summary>
    private static readonly (string Copy, int Page)[] W2EmployeeCopies = [("CopyB", 3), ("CopyC", 5), ("Copy2", 7)];

    public bool Has941For(int year) => Forms941.ContainsKey(year);

    public bool Has940For(int year) => Forms940.ContainsKey(year);

    public bool HasW2For(int year) => FormsW2.ContainsKey(year);

    public byte[] Fill940(Form940 figures, PayrollEmployer employer)
    {
        ArgumentNullException.ThrowIfNull(figures);
        ArgumentNullException.ThrowIfNull(employer);
        if (!Forms940.TryGetValue(figures.Year, out var file))
            throw new Domain.Common.DomainException("form940.no_form", $"This version of OpenBook doesn't have the IRS's Form 940 for {figures.Year}.");
        var document = Fill(file, f => Fill940Fields(f, figures, employer));
        using var stream = new MemoryStream();
        document.Save(stream, closeStream: false);
        document.Dispose();
        return stream.ToArray();
    }

    private static void Fill940Fields(Fields f, Form940 x, PayrollEmployer e)
    {
        const string Entity = Page1 + "EntityArea[0].";
        f.Text(Entity + "f1_1[0]", Part(e.Ein, 0, 2));
        f.Text(Entity + "f1_2[0]", Part(e.Ein, 2, 7));
        f.Text(Entity + "f1_3[0]", e.Name);
        f.Text(Entity + "f1_4[0]", e.TradeName);
        f.Text(Entity + "f1_5[0]", e.Street);
        f.Text(Entity + "f1_6[0]", e.City);
        f.Text(Entity + "f1_7[0]", e.State);
        f.Text(Entity + "f1_8[0]", e.Zip);
        f.Text(Page2 + "f2_1[0]", e.Name);
        f.Text(Page2 + "f2_2[0]", Part(e.Ein, 0, 2));
        f.Text(Page2 + "f2_3[0]", Part(e.Ein, 2, 7));

        // Part 1: line 1a's two letters, or 1b.
        if (x.MultiState)
            f.Check(Page1 + "c1_6[0]");
        else if (x.State is { Length: 2 } state)
        {
            f.Text(Page1 + "f1_12[0]", state[..1]);
            f.Text(Page1 + "f1_13[0]", state[1..]);
        }

        // Part 2.
        f.Amount(Page1, 14, x.TotalPayments, always: true);
        f.Amount(Page1, 16, x.ExemptPayments);
        f.Amount(Page1, 18, x.OverWageBase);
        f.Amount(Page1, 20, x.Subtotal);
        f.Amount(Page1, 22, x.TaxableWages, always: true);
        f.Amount(Page1, 24, x.Tax, always: true);

        // Part 4 (Part 3's lines 9 to 11 are left to the filer).
        f.Amount(Page1, 32, x.Tax, always: true);
        f.Amount(Page1, 34, x.Deposits);
        f.Amount(Page1, 36, x.BalanceDue);
        f.Amount(Page1, 38, x.Overpayment);

        // Part 5, when line 12 is over $500.
        if (x.HasPart5)
        {
            for (var q = 0; q < 4; q++)
                f.Amount(Page2, 4 + 2 * q, x.QuarterLiability[q], prefix: "f2_");
            f.Amount(Page2, 12, x.QuarterLiability.Sum(), prefix: "f2_", always: true);
        }

        // The payment voucher.
        if (x.BalanceDue > 0m)
        {
            f.Text(Page3 + "Line1ReadOrder[0].f3_1[0]", Part(e.Ein, 0, 2));
            f.Text(Page3 + "Line1ReadOrder[0].f3_2[0]", Part(e.Ein, 2, 7));
            f.Amount(Page3, 3, x.BalanceDue, prefix: "f3_");
            f.Text(Page3 + "f3_5[0]", e.Name);
            f.Text(Page3 + "f3_6[0]", e.Street);
            f.Text(Page3 + "f3_7[0]", $"{e.City}, {e.State} {e.Zip}");
        }
    }

    public byte[] FillW2(int year, IReadOnlyList<W2Copy> copies, PayrollEmployer employer, IReadOnlyDictionary<string, string?> stateIds)
    {
        ArgumentNullException.ThrowIfNull(copies);
        ArgumentNullException.ThrowIfNull(employer);
        if (!FormsW2.TryGetValue(year, out var file))
            throw new Domain.Common.DomainException("formw2.no_form", $"This version of OpenBook doesn't have the IRS's Form W-2 for {year}.");
        if (copies.Count == 0)
            throw new Domain.Common.DomainException("formw2.none", $"No W-2s for {year}.");
        // Box 12 holds four codes; an employee with more gets a second W-2 with only the rest in box 12 (the W-2 instructions).
        copies = [.. copies.SelectMany(c => c.W2.Codes.Count <= 4 ? [c] : new[]
        {
            c with { W2 = c.W2 with { Box12 = [.. c.W2.Codes.Take(4)] } },
            c with { W2 = new W2Form(c.W2.EmployeeId, c.W2.Year, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, Box12: [.. c.W2.Codes.Skip(4)]), TipOccupationCode = null },
        })];
        using var output = new PdfDocument();
        // Only the employee's copies and their backs: a third of the whole file.
        var template = OnlyCopies(file, [.. W2EmployeeCopies.SelectMany(c => new[] { c.Page, c.Page + 1 })], [.. W2EmployeeCopies.Select(c => c.Copy)]);
        // The backs are the same for everyone: from one open copy, each is in the file once however many sheets there are.
        using var backs = Reopen(template);
        // Two employees to a sheet: the top form and the bottom one, as the IRS's own page has them.
        for (var i = 0; i < copies.Count; i += 2)
        {
            var (top, bottom) = (copies[i], i + 1 < copies.Count ? copies[i + 1] : null);
            using var filled = Reopen(Fill(file, template, f =>
            {
                foreach (var (copy, _) in W2EmployeeCopies)
                {
                    FillW2Fields(f, $"topmostSubform[0].{copy}[0].{copy}_Top[0].", 0, top, employer, stateIds);
                    if (bottom is not null)
                        FillW2Fields(f, $"topmostSubform[0].{copy}[0].{copy}_Bottom[0].", 1, bottom, employer, stateIds);
                }
            }), PdfDocumentOpenMode.Import);
            for (var copy = 0; copy < W2EmployeeCopies.Length; copy++)
            {
                output.AddPage(filled.Pages[2 * copy]);
                output.AddPage(backs.Pages[2 * copy + 1]);
            }
        }

        DrawFields(output);
        ShareFonts(output);
        using var stream = new MemoryStream();
        output.Save(stream, closeStream: false);
        return stream.ToArray();
    }

    /// <summary>
    /// Draws each field's appearance into its page and takes the field out. Pages put together from several copies have no
    /// form of their own, and without one Chrome, Edge and other viewers leave the fields out: every box would look empty.
    /// The same names repeat on every sheet too, which a single form couldn't tell apart.
    /// </summary>
    private static void DrawFields(PdfDocument document)
    {
        foreach (var page in document.Pages)
        {
            if (page.Elements.GetArray("/Annots") is not { } annots)
                continue;
            var content = new StringBuilder("\nQ\n");
            var drawn = 0;
            foreach (var item in annots.Elements)
            {
                if ((item as PdfReference)?.Value is not PdfDictionary widget || widget.Elements.GetName("/Subtype") != "/Widget"
                    || widget.Elements.GetDictionary("/AP")?.Elements.GetDictionary("/N") is not { } appearance)
                    continue;
                // A check box has an appearance for each state, and shows the one it's in.
                if (appearance.Stream is null)
                {
                    if (widget.Elements.GetName("/AS") is not { Length: > 0 } state || appearance.Elements.GetDictionary(state) is not { Stream: not null } shown)
                        continue;
                    appearance = shown;
                }

                if (appearance.Reference is null || appearance.Elements.GetArray("/BBox") is not { Elements.Count: 4 } box)
                    continue;
                var rect = widget.Elements.GetRectangle("/Rect");
                var (width, height) = (box.Elements.GetReal(2) - box.Elements.GetReal(0), box.Elements.GetReal(3) - box.Elements.GetReal(1));
                if (width <= 0 || height <= 0)
                    continue;
                var (sx, sy) = (Math.Abs(rect.X2 - rect.X1) / width, Math.Abs(rect.Y2 - rect.Y1) / height);
                var (x, y) = (Math.Min(rect.X1, rect.X2) - box.Elements.GetReal(0) * sx, Math.Min(rect.Y1, rect.Y2) - box.Elements.GetReal(1) * sy);
                var name = $"/OpenBookField{++drawn}";
                var resources = page.Elements.GetDictionary("/Resources") ?? throw new InvalidOperationException("The IRS form's page has no resources.");
                if (resources.Elements.GetDictionary("/XObject") is not { } objects)
                    resources.Elements["/XObject"] = objects = new PdfDictionary(document);
                objects.Elements[name] = appearance.Reference;
                content.Append(CultureInfo.InvariantCulture, $"q {sx:0.####} 0 0 {sy:0.####} {x:0.###} {y:0.###} cm {name} Do Q\n");
            }

            page.Elements.Remove("/Annots");
            if (drawn == 0)
                continue;
            // The page's own drawing may leave its state changed, so it's put between a save and a restore.
            page.Contents.PrependContent().CreateStream("q\n"u8.ToArray());
            page.Contents.AppendContent().CreateStream(Encoding.Latin1.GetBytes(content.ToString()));
        }
    }

    /// <summary>
    /// An IRS file with only the pages of <paramref name="kept"/> (0-based) and only the fields of <paramref name="copies"/>
    /// ("CopyB"): the whole file would otherwise be read and written again for every sheet.
    /// </summary>
    private static byte[] OnlyCopies(string file, HashSet<int> kept, IReadOnlyList<string> copies)
    {
        using var document = PdfReader.Open(new MemoryStream(Embedded(file)), PdfDocumentOpenMode.Modify);
        for (var page = document.PageCount - 1; page >= 0; page--)
        {
            if (!kept.Contains(page))
                document.Pages.RemoveAt(page);
        }

        document.Internals.Catalog.Elements.Remove("/StructTreeRoot");
        document.Internals.Catalog.Elements.Remove("/Outlines");
        document.Internals.Catalog.Elements.Remove("/Names");
        if (document.Internals.Catalog.Elements.GetDictionary("/AcroForm") is { } acroForm)
        {
            acroForm.Elements.Remove("/XFA");
            if (acroForm.Elements.GetArray("/Fields") is { Elements.Count: > 0 } top && (top.Elements[0] as PdfReference)?.Value is PdfDictionary form
                && form.Elements.GetArray("/Kids") is { } kids)
            {
                for (var i = kids.Elements.Count - 1; i >= 0; i--)
                {
                    if ((kids.Elements[i] as PdfReference)?.Value is PdfDictionary kid
                        && !copies.Any(c => kid.Elements.GetString("/T").StartsWith(c + "[", StringComparison.Ordinal)))
                        kids.Elements.RemoveAt(i);
                }
            }
        }

        using var saved = new MemoryStream();
        document.Save(saved, closeStream: false);
        return saved.ToArray();
    }

    /// <summary>Each sheet brings its own copy of the form's fonts: points them all at the first, so the file has each font once.</summary>
    private static void ShareFonts(PdfDocument document)
    {
        var seen = new Dictionary<string, PdfReference>(StringComparer.Ordinal);
        foreach (var font in document.Internals.GetAllObjects().OfType<PdfDictionary>().ToList())
        {
            foreach (var key in new[] { "/FontFile", "/FontFile2", "/FontFile3" })
            {
                if (font.Elements.GetReference(key) is not { Value: PdfDictionary { Stream: { } stream } } reference)
                    continue;
                var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream.Value));
                if (!seen.TryAdd(hash, reference))
                    font.Elements[key] = seen[hash];
            }
        }
    }

    /// <summary>One W-2 on a copy's top (<paramref name="half"/> 0) or bottom form (1): the bottom's fields are numbered 44 on, its boxes 4 on.</summary>
    private static void FillW2Fields(Fields f, string scope, int half, W2Copy c, PayrollEmployer e, IReadOnlyDictionary<string, string?> stateIds)
    {
        void Text(int n, string? value) => f.TextIn(scope, $"f2_{n + 44 * half:00}[0]", value);
        void Money(int n, decimal amount)
        {
            if (amount != 0m)
                Text(n, amount.ToString("0.00", CultureInfo.InvariantCulture));
        }

        var w = c.W2;
        Text(1, c.SsnShown);
        Text(2, e.Ein.Length == 9 ? $"{e.Ein[..2]}-{e.Ein[2..]}" : null);
        Text(3, string.Join('\n', new[] { e.Name, e.Street, $"{e.City}, {e.State} {e.Zip}" }.Where(l => !string.IsNullOrWhiteSpace(l) && l.Trim() != ",")));
        Text(5, c.FirstName);
        Text(6, c.LastName);
        Text(8, c.Address);
        Money(9, w.Wages);
        Money(10, w.FederalIncomeTax);
        Money(11, w.SocialSecurityWages);
        Money(12, w.SocialSecurityTax);
        Money(13, w.MedicareWages);
        Money(14, w.MedicareTax);
        Money(15, w.SocialSecurityTips);
        for (var i = 0; i < Math.Min(4, w.Codes.Count); i++)
        {
            Text(20 + 2 * i, w.Codes[i].Code);
            Text(21 + 2 * i, w.Codes[i].Amount.ToString("0.00", CultureInfo.InvariantCulture));
        }

        if (w.RetirementPlan)
            f.CheckIn(scope, $"c2_{3 + 4 * half}[0]");
        // Box 14b: the Treasury tipped occupation code, once tips are reported (box 12 TP).
        if (w.Code("TP") > 0m)
            Text(29, c.TipOccupationCode);
        // Boxes 15 to 17: two state lines, Georgia's first (fields 31, 32, 35, 37 and 33, 34, 36, 38).
        var states = w.AllStates;
        for (var i = 0; i < Math.Min(2, states.Count); i++)
        {
            Text(31 + 2 * i, states[i].Code);
            Text(32 + 2 * i, stateIds.GetValueOrDefault(states[i].Code));
            Money(35 + i, states[i].Wages);
            Money(37 + i, states[i].Tax);
        }
    }

    public byte[] Fill941(Form941 figures, PayrollEmployer employer, Form941Part3? about = null)
    {
        ArgumentNullException.ThrowIfNull(figures);
        ArgumentNullException.ThrowIfNull(employer);
        if (!Forms941.TryGetValue(figures.Year, out var file))
            throw new Domain.Common.DomainException("form941.no_form", $"This version of OpenBook doesn't have the IRS's Form 941 for {figures.Year}.");

        var document = Fill(file, f => Fill941Fields(f, figures, employer, about));
        if (figures.Schedule == Form941Schedule.Semiweekly)
        {
            // Schedule B's pages go behind the 941's; its fields keep their filled appearance for printing.
            using var scheduleB = Reopen(Fill(ScheduleB, f => FillScheduleB(f, figures, employer)), PdfDocumentOpenMode.Import);
            foreach (var page in scheduleB.Pages)
                document.AddPage(page);
        }

        using var stream = new MemoryStream();
        document.Save(stream, closeStream: false);
        document.Dispose();
        return stream.ToArray();
    }

    private static void Fill941Fields(Fields f, Form941 x, PayrollEmployer e, Form941Part3? about)
    {
        var (ein2, ein7) = (Part(e.Ein, 0, 2), Part(e.Ein, 2, 7));
        foreach (var page in new[] { Page1 + "Header[0].EntityArea[0].", Page2 + "EIN_Number[0].", Page3 + "EIN_Number[0]." })
        {
            f.Text(page + "f1_1[0]", ein2);
            f.Text(page + "f1_2[0]", ein7);
        }

        f.Text(Page1 + "Header[0].EntityArea[0].f1_3[0]", e.Name);
        f.Text(Page1 + "Header[0].EntityArea[0].f1_4[0]", e.TradeName);
        f.Text(Page1 + "Header[0].EntityArea[0].f1_5[0]", e.Street);
        f.Text(Page1 + "Header[0].EntityArea[0].f1_6[0]", e.City);
        f.Text(Page1 + "Header[0].EntityArea[0].f1_7[0]", e.State);
        f.Text(Page1 + "Header[0].EntityArea[0].f1_8[0]", e.Zip);
        f.Check(Page1 + $"Header[0].ReportForQuarter[0].c1_1[{x.Quarter - 1}]");
        f.Text(Page2 + "Name_ReadOrder[0].f1_3[0]", e.Name);

        // Part 1.
        f.Text(Page1 + "f1_12[0]", x.Employees.ToString(CultureInfo.InvariantCulture));
        f.Amount(Page1, 13, x.Wages, always: true);
        f.Amount(Page1, 15, x.FederalIncomeTax);
        if (x.NoSocialSecurityOrMedicare)
            f.Check(Page1 + "c1_3[0]");
        f.Amount(Page1, 17, x.SocialSecurityWages);
        f.Amount(Page1, 19, x.SocialSecurityTax);
        f.Amount(Page1, 21, x.SocialSecurityTips);
        f.Amount(Page1, 23, x.SocialSecurityTipsTax);
        f.Amount(Page1, 25, x.MedicareWages);
        f.Amount(Page1, 27, x.MedicareTax);
        f.Amount(Page1, 29, x.AdditionalMedicareWages);
        f.Amount(Page1, 31, x.AdditionalMedicareTax);
        f.Amount(Page1, 33, x.SocialSecurityAndMedicare);
        f.Amount(Page1, 37, x.TaxesBeforeAdjustments);
        f.Amount(Page1, 39, x.FractionsOfCents);
        f.Amount(Page1, 43, x.TipsAdjustment);
        f.Amount(Page1, 45, x.TotalTaxes);
        f.Amount(Page1, 49, x.TotalTaxes, always: true);
        f.Amount(Page1, 51, x.Deposits);
        f.Amount(Page1, 53, x.BalanceDue);
        f.Amount(Page1, 55, x.Overpayment);

        // Part 2, line 16.
        switch (x.Schedule)
        {
            case Form941Schedule.UnderLimit:
                f.Check(Page2 + "c2_1[0]");
                break;
            case Form941Schedule.Monthly:
                f.Check(Page2 + "c2_1[1]");
                for (var m = 0; m < 3; m++)
                    f.Amount(Page2, 1 + 2 * m, x.MonthLiability[m], prefix: "f2_");
                f.Amount(Page2, 7, x.MonthLiability.Sum(), prefix: "f2_", always: true);
                break;
            default:
                f.Check(Page2 + "c2_1[2]");
                break;
        }

        // Part 3, lines 17 and 18.
        if (about?.WagesStoppedOn is { } last)
        {
            f.Check(Page2 + "c2_2[0]");
            // A box for each of the date's eight figures; the slashes are printed.
            f.Text(Page2 + "f2_9[0]", last.ToString("MMddyyyy", CultureInfo.InvariantCulture));
        }

        if (about?.Seasonal == true)
            f.Check(Page2 + "c2_3[0]");

        // The payment voucher, when there's a balance due.
        if (x.BalanceDue > 0m)
        {
            f.Amount(Page3, 2, x.BalanceDue, prefix: "f4_");
            f.Check(Page3 + $"Line3_ReadOrder[0].c4_1[{x.Quarter - 1}]");
            f.Text(Page3 + "f1_3[0]", e.Name);
            f.Text(Page3 + "f4_5[0]", e.Street);
            f.Text(Page3 + "f4_6[0]", $"{e.City}, {e.State} {e.Zip}");
        }
    }

    private static void FillScheduleB(Fields f, Form941 x, PayrollEmployer e)
    {
        const string Entity = Page1 + "Header-Entity[0].Entity[0].";
        for (var i = 0; i < 9; i++)
            f.Text(Entity + $"f1_{i + 1:00}[0]", e.Ein.Length == 9 ? e.Ein[i].ToString() : null);
        f.Text(Entity + "f1_10[0]", e.Name);
        var year = x.Year.ToString(CultureInfo.InvariantCulture);
        for (var i = 0; i < 4; i++)
            f.Text(Entity + $"f1_{11 + i}[0]", year[i].ToString());
        f.Check(Page1 + $"c1_1[{x.Quarter - 1}]");
        var firstMonth = PayrollCalendar.QuarterStart(x.Year, x.Quarter).Month;
        for (var m = 0; m < 3; m++)
        {
            var month = x.DayLiability.Where(d => d.Day.Month == firstMonth + m).ToList();
            foreach (var (day, amount) in month)
            {
                // Each month runs from field 15 + 64 × month: day 1's dollars, its cents, day 2's dollars...
                var number = 15 + 64 * m + 2 * (day.Day - 1);
                var group = day.Day switch { <= 8 => "Day1-8", <= 16 => "Day9-16", <= 24 => "Day17-24", _ => "Day25-31" };
                f.Amount(Page1 + $"{group}_Month{m + 1}[0].", number, amount);
            }

            f.Amount(Page1, 77 + 64 * m, month.Sum(d => d.Amount), always: true);
        }

        f.Amount(Page1, 207, x.DayLiability.Sum(d => d.Amount), always: true);
    }

    private static byte[] Embedded(string file)
    {
        using var source = typeof(PayrollFormFiller).Assembly.GetManifestResourceStream($"OpenBook.Infrastructure.Forms.Irs.{file}")
            ?? throw new InvalidOperationException($"The IRS form {file} isn't in this build.");
        using var buffer = new MemoryStream();
        source.CopyTo(buffer);
        return buffer.ToArray();
    }

    private static PdfDocument Fill(string file, Action<Fields> fill) => Fill(file, Embedded(file), fill);

    private static PdfDocument Fill(string file, byte[] form, Action<Fields> fill)
    {
        using var buffer = new MemoryStream(form);
        var document = PdfReader.Open(buffer, PdfDocumentOpenMode.Modify);
        // A filled copy would break the IRS's Reader rights, and an XFA form makes some viewers ignore the fields.
        document.Internals.Catalog.Elements.Remove("/Perms");
        var acroForm = document.Internals.Catalog.Elements.GetDictionary("/AcroForm")
            ?? throw new InvalidOperationException($"The IRS form {file} has no fields.");
        acroForm.Elements.Remove("/XFA");
        acroForm.Elements.Remove("/NeedAppearances");
        var fields = new Fields(document);
        fill(fields);
        fields.EnsureAllFound(file);
        return document;
    }

    private static PdfDocument Reopen(byte[] form) => PdfReader.Open(new MemoryStream(form), PdfDocumentOpenMode.Import);

    private static PdfDocument Reopen(PdfDocument document, PdfDocumentOpenMode mode)
    {
        using var saved = new MemoryStream();
        document.Save(saved, closeStream: false);
        document.Dispose();
        saved.Position = 0;
        return PdfReader.Open(saved, mode);
    }

    private static string? Part(string digits, int start, int length) => digits.Length == 9 ? digits.Substring(start, length) : null;

    /// <summary>The form's widgets by full field name, and the appearance each value gets.</summary>
    private sealed class Fields
    {
        private readonly PdfDocument _document;
        private readonly PdfDictionary _font;
        private readonly Dictionary<string, PdfDictionary> _widgets = new(StringComparer.Ordinal);
        private readonly List<string> _missing = [];

        public Fields(PdfDocument document)
        {
            _document = document;
            var font = new PdfDictionary(document);
            font.Elements.SetName("/Type", "/Font");
            font.Elements.SetName("/Subtype", "/Type1");
            font.Elements.SetName("/BaseFont", "/Helvetica");
            font.Elements.SetName("/Encoding", "/WinAnsiEncoding");
            document.Internals.AddObject(font);
            _font = font;
            foreach (var page in document.Pages)
            {
                if (page.Elements.GetArray("/Annots") is not { } annots)
                    continue;
                foreach (var item in annots.Elements)
                {
                    if ((item as PdfReference)?.Value is PdfDictionary widget && widget.Elements.GetName("/Subtype") == "/Widget")
                        _widgets[FullName(widget)] = widget;
                }
            }

        }

        /// <summary>A field found by its own name under <paramref name="scope"/>, whatever groups lie between (the W-2 nests boxes in reading-order groups).</summary>
        public void TextIn(string scope, string leaf, string? value)
        {
            var name = _widgets.Keys.FirstOrDefault(k => k.StartsWith(scope, StringComparison.Ordinal) && (k.EndsWith("." + leaf, StringComparison.Ordinal)));
            if (name is null)
            {
                _missing.Add(scope + leaf);
                return;
            }

            Text(name, value);
        }

        public void Text(string name, string? value)
        {
            if (!Find(name, out var widget) || string.IsNullOrWhiteSpace(value))
                return;
            var multiline = (FieldOf(widget).Elements.GetInteger("/Ff") & (1 << 12)) != 0;
            value = multiline ? string.Join('\n', value.Split('\n').Select(l => Clean(l).Trim()).Where(l => l.Length > 0)) : Clean(value);
            var field = FieldOf(widget);
            if (field.Elements.GetInteger("/MaxLen") is > 0 and var max && value.Length > max)
                value = value[..max];
            field.Elements.SetString("/V", value);
            Appearance(widget, field, value);
        }

        /// <summary>An amount split over a dollars field (<paramref name="number"/>) and a cents field (the next one).</summary>
        public void Amount(string page, int number, decimal amount, string prefix = "f1_", bool always = false)
        {
            if (amount == 0m && !always)
                return;
            var cents = decimal.Round(amount, 2, MidpointRounding.AwayFromZero);
            var whole = decimal.Truncate(Math.Abs(cents));
            var dollars = (cents < 0m ? "-" : "") + whole.ToString("#,##0", CultureInfo.InvariantCulture);
            var fraction = ((int)((Math.Abs(cents) - whole) * 100m)).ToString("00", CultureInfo.InvariantCulture);
            Text(page + $"{prefix}{number}[0]", dollars);
            Text(page + $"{prefix}{number + 1}[0]", fraction);
        }

        /// <summary>Ticks a check box found by its own name under <paramref name="scope"/>, as <see cref="TextIn"/> finds text.</summary>
        public void CheckIn(string scope, string leaf)
        {
            var name = _widgets.Keys.FirstOrDefault(k => k.StartsWith(scope, StringComparison.Ordinal) && k.EndsWith("." + leaf, StringComparison.Ordinal));
            if (name is null)
            {
                _missing.Add(scope + leaf);
                return;
            }

            Check(name);
        }

        /// <summary>Ticks a check box: its own "on" state is the one its appearance names other than Off.</summary>
        public void Check(string name)
        {
            if (!Find(name, out var widget))
                return;
            var normal = widget.Elements.GetDictionary("/AP")?.Elements.GetDictionary("/N");
            var on = normal?.Elements.Keys.FirstOrDefault(k => k != "/Off") ?? "/1";
            FieldOf(widget).Elements.SetName("/V", on);
            widget.Elements.SetName("/AS", on);
        }

        public void EnsureAllFound(string file)
        {
            if (_missing.Count > 0)
                throw new InvalidOperationException($"The IRS form {file} has no field {string.Join(", ", _missing)}: its field map needs updating for this revision.");
        }

        private bool Find(string name, out PdfDictionary widget)
        {
            if (_widgets.TryGetValue(name, out widget!))
                return true;
            // Schedule B (Rev. March 2024) names one field "f1_80_[0]".
            if (name.EndsWith("[0]", StringComparison.Ordinal) && _widgets.TryGetValue(name[..^3] + "_[0]", out widget!))
                return true;
            _missing.Add(name);
            return false;
        }

        private static PdfDictionary FieldOf(PdfDictionary widget) =>
            widget.Elements.ContainsKey("/FT") || widget.Elements.GetDictionary("/Parent") is not { } parent ? widget : parent;

        private static string FullName(PdfDictionary widget)
        {
            var parts = new List<string>();
            for (var node = widget; node is not null; node = node.Elements.GetDictionary("/Parent"))
            {
                if (node.Elements.GetString("/T") is { Length: > 0 } t)
                    parts.Add(t);
            }

            parts.Reverse();
            return string.Join('.', parts);
        }

        /// <summary>Draws the value in Helvetica: in cells for a comb field, right-aligned or centered as the field asks.</summary>
        private void Appearance(PdfDictionary widget, PdfDictionary field, string value)
        {
            var rect = widget.Elements.GetRectangle("/Rect");
            var (width, height) = (Math.Abs(rect.X2 - rect.X1), Math.Abs(rect.Y2 - rect.Y1));
            var flags = field.Elements.GetInteger("/Ff");
            var align = widget.Elements.ContainsKey("/Q") ? widget.Elements.GetInteger("/Q") : field.Elements.GetInteger("/Q");
            var maxLen = field.Elements.GetInteger("/MaxLen");
            var comb = (flags & (1 << 24)) != 0 && maxLen > 0;
            var lines = (flags & (1 << 12)) != 0 ? value.Split('\n') : [value];
            // A box under a line of its own (the 1099s' year) is only 9 points high.
            var size = Math.Min(9.0, lines.Length > 1 ? (height - 4.0) / lines.Length / 1.15 : Math.Max(height - 4.0, Math.Min(height - 1.5, 7.0)));
            while (!comb && size > 5.0 && TextWidth(value, size) > width - 4.0)
                size -= 0.5;
            var baseline = (height - size * 0.72) / 2.0;
            var content = new StringBuilder("/Tx BMC\nq\nBT\n");
            content.Append(CultureInfo.InvariantCulture, $"/Helv {size:0.##} Tf\n0 g\n");
            if (comb)
            {
                var cell = width / maxLen;
                for (var i = 0; i < value.Length; i++)
                {
                    var x = cell * i + (cell - TextWidth(value[i].ToString(), size)) / 2.0;
                    content.Append(CultureInfo.InvariantCulture, $"1 0 0 1 {x:0.###} {baseline:0.###} Tm ({Escape(value[i].ToString())}) Tj\n");
                }
            }
            else if (lines.Length > 1)
            {
                // A multi-line box (the W-2's addresses): lines from the top, left-aligned.
                while (size > 5.0 && lines.Any(l => TextWidth(l, size) > width - 4.0))
                    size -= 0.5;
                for (var i = 0; i < lines.Length; i++)
                {
                    var y = height - 2.0 - size * (0.85 + 1.15 * i);
                    content.Append(CultureInfo.InvariantCulture, $"1 0 0 1 2 {y:0.###} Tm ({Escape(lines[i])}) Tj\n");
                }
            }
            else
            {
                var textWidth = TextWidth(value, size);
                var x = align switch
                {
                    1 => (width - textWidth) / 2.0,
                    2 => width - 2.0 - textWidth,
                    _ => 2.0,
                };
                content.Append(CultureInfo.InvariantCulture, $"1 0 0 1 {Math.Max(1.0, x):0.###} {baseline:0.###} Tm ({Escape(value)}) Tj\n");
            }

            content.Append("ET\nQ\nEMC\n");
            var stream = new PdfDictionary(_document);
            stream.Elements.SetName("/Type", "/XObject");
            stream.Elements.SetName("/Subtype", "/Form");
            var box = new PdfArray(_document);
            foreach (var v in new[] { 0.0, 0.0, width, height })
                box.Elements.Add(new PdfReal(v));
            stream.Elements["/BBox"] = box;
            var fonts = new PdfDictionary(_document);
            fonts.Elements["/Helv"] = _font.Reference;
            var resources = new PdfDictionary(_document);
            resources.Elements["/Font"] = fonts;
            stream.Elements["/Resources"] = resources;
            stream.CreateStream(Encoding.Latin1.GetBytes(content.ToString()));
            _document.Internals.AddObject(stream);
            var appearance = new PdfDictionary(_document);
            appearance.Elements["/N"] = stream.Reference;
            widget.Elements["/AP"] = appearance;
        }

        private static string Clean(string value) =>
            new([.. value.Normalize(NormalizationForm.FormC).Select(c => c is >= ' ' and <= '~' or >= '\u00A0' and <= '\u00FF' ? c : c is '\n' or '\r' or '\t' ? ' ' : '?')]);

        private static string Escape(string value) => value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("(", "\\(", StringComparison.Ordinal).Replace(")", "\\)", StringComparison.Ordinal);

        private static double TextWidth(string value, double size) => value.Sum(c => c is >= ' ' and <= '~' ? HelveticaWidths[c - ' '] : 556) * size / 1000.0;

        // Helvetica's standard widths (AFM), space to tilde.
        private static readonly int[] HelveticaWidths =
        [
            278, 278, 355, 556, 556, 889, 667, 191, 333, 333, 389, 584, 278, 333, 278, 278, 556, 556, 556, 556, 556, 556, 556, 556, 556, 556, 278, 278, 584, 584, 584, 556,
            1015, 667, 667, 722, 722, 667, 611, 778, 722, 278, 500, 667, 556, 833, 722, 778, 667, 778, 722, 667, 611, 722, 667, 944, 667, 667, 611, 278, 278, 278, 469, 556,
            333, 556, 556, 500, 556, 556, 278, 556, 556, 222, 222, 500, 222, 833, 556, 556, 556, 556, 333, 500, 278, 556, 500, 722, 500, 500, 500, 334, 260, 334, 584,
        ];
    }
}
