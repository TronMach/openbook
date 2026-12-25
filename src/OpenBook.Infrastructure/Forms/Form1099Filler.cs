using System.Globalization;
using OpenBook.Application.Purchases;
using OpenBook.Domain.Purchases;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace OpenBook.Infrastructure.Forms;

/// <summary>
/// The IRS's own Forms 1099-NEC and 1099-MISC (Rev. December 2026, for payments from 2026 on until the next revision):
/// Copy B filled for each recipient, with the form's instructions for them behind it. The IRS allows Copy B from its
/// website to be given to recipients; Copy A printed from it can't be filed, so it's never made.
/// </summary>
public sealed partial class PayrollFormFiller
{
    private const int First1099Year = 2026;
    private const string Form1099Nec = "f1099nec-2026-12.pdf", Form1099Misc = "f1099msc-2026-12.pdf";

    /// <summary>The pages kept from the IRS's file (0-based): Copy B and the instructions after it.</summary>
    private const int CopyBPage = 3;

    public bool Has1099For(int year) => year >= First1099Year;

    public byte[] Fill1099(IReadOnlyList<Copy1099> copies)
    {
        ArgumentNullException.ThrowIfNull(copies);
        if (copies.Count == 0 || copies.Any(c => !Has1099For(c.Year)))
            throw new Domain.Common.DomainException("form1099.no_form", "This version of OpenBook doesn't have the IRS's 1099 forms for that year.");
        using var output = new PdfDocument();
        var templates = copies.Select(c => FileOf(c.Box)).Distinct().ToDictionary(f => f, f => OnlyCopies(f, [CopyBPage, CopyBPage + 1], ["CopyB"]));
        // The instructions are the same for everyone: from one open copy, each form's are in the file once.
        var instructions = templates.ToDictionary(t => t.Key, t => Reopen(t.Value));
        try
        {
            foreach (var copy in copies)
            {
                var file = FileOf(copy.Box);
                using var filled = Reopen(Fill(file, templates[file], f => Fill1099Fields(f, copy)), PdfDocumentOpenMode.Import);
                output.AddPage(filled.Pages[0]);
                output.AddPage(instructions[file].Pages[1]);
            }

            DrawFields(output);
            ShareFonts(output);
            using var stream = new MemoryStream();
            output.Save(stream, closeStream: false);
            return stream.ToArray();
        }
        finally
        {
            foreach (var document in instructions.Values)
                document.Dispose();
        }
    }

    private static string FileOf(Form1099Box box) => box == Form1099Box.NecNonemployeeCompensation ? Form1099Nec : Form1099Misc;

    private static void Fill1099Fields(Fields f, Copy1099 c)
    {
        void Text(int n, string? value) => f.TextIn("topmostSubform[0].CopyB[0].", $"f2_{n}[0]", value);
        void Money(int n, decimal amount)
        {
            if (amount != 0m)
                Text(n, amount.ToString("#,##0.00", CultureInfo.InvariantCulture));
        }

        void Party(int first, Party1099 party, int phoneShift)
        {
            Text(first, party.Name);
            Text(first + 1, party.Street);
            Text(first + 3, party.City);
            Text(first + 4 + phoneShift, party.State);
            if (party.State.Length > 0)
                Text(first + 5 + phoneShift, "US");
            Text(first + 6 + phoneShift, party.Zip);
        }

        Text(1, c.Year.ToString(CultureInfo.InvariantCulture));
        // The payer's block has a telephone number beside the city; the recipient's doesn't.
        Party(2, c.Payer, 1);
        Text(6, c.Payer.Phone);
        Text(10, c.Payer.Tin);
        Text(11, c.Recipient.Tin);
        Party(12, c.Recipient, 0);
        if (c.Box == Form1099Box.NecNonemployeeCompensation)
        {
            Money(20, c.Amount); // Box 1a
            Money(26, c.Withheld); // Box 4
            return;
        }

        Money(c.Box switch
        {
            Form1099Box.MiscRents => 20,
            Form1099Box.MiscMedical => 25,
            Form1099Box.MiscAttorney => 28,
            _ => 22,
        }, c.Amount);
        Money(23, c.Withheld); // Box 4
    }
}
