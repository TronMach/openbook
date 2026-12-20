using System.Globalization;
using System.Text;
using OpenBook.Application.Payroll;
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
/// filing.
/// </summary>
public sealed class PayrollFormFiller : IPayrollFormFiller
{
    private const string Page1 = "topmostSubform[0].Page1[0].";
    private const string Page2 = "topmostSubform[0].Page2[0].";
    private const string Page3 = "topmostSubform[0].Page3[0].";

    /// <summary>The 941s OpenBook has: the year printed on the form and its file.</summary>
    private static readonly Dictionary<int, string> Forms941 = new() { [2026] = "f941-2026.pdf" };

    private const string ScheduleB = "f941sb-2024-03.pdf";

    public bool Has941For(int year) => Forms941.ContainsKey(year);

    public byte[] Fill941(Form941 figures, PayrollEmployer employer)
    {
        ArgumentNullException.ThrowIfNull(figures);
        ArgumentNullException.ThrowIfNull(employer);
        if (!Forms941.TryGetValue(figures.Year, out var file))
            throw new Domain.Common.DomainException("form941.no_form", $"This version of OpenBook doesn't have the IRS's Form 941 for {figures.Year}.");

        var document = Fill(file, f => Fill941Fields(f, figures, employer));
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

    private static void Fill941Fields(Fields f, Form941 x, PayrollEmployer e)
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
        f.Amount(Page1, 25, x.MedicareWages);
        f.Amount(Page1, 27, x.MedicareTax);
        f.Amount(Page1, 29, x.AdditionalMedicareWages);
        f.Amount(Page1, 31, x.AdditionalMedicareTax);
        f.Amount(Page1, 33, x.SocialSecurityAndMedicare);
        f.Amount(Page1, 37, x.TaxesBeforeAdjustments);
        f.Amount(Page1, 39, x.FractionsOfCents);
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

    private static PdfDocument Fill(string file, Action<Fields> fill)
    {
        using var source = typeof(PayrollFormFiller).Assembly.GetManifestResourceStream($"OpenBook.Infrastructure.Forms.Irs.{file}")
            ?? throw new InvalidOperationException($"The IRS form {file} isn't in this build.");
        using var buffer = new MemoryStream();
        source.CopyTo(buffer);
        buffer.Position = 0;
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

        public void Text(string name, string? value)
        {
            if (!Find(name, out var widget) || string.IsNullOrWhiteSpace(value))
                return;
            value = Clean(value);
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
            var size = Math.Min(9.0, height - 4.0);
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
