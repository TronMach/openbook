using OpenBook.Infrastructure.Forms;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Annotations;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Tokens;

namespace OpenBook.Integration.Tests;

/// <summary>
/// What's drawn in each box of a filled IRS form, by the box's own field name: the places come from the blank form
/// OpenBook has, and the text from the page itself, so a value that a viewer wouldn't show isn't found.
/// </summary>
internal static class IrsFormText
{
    public static Dictionary<string, string> Read(Page filled, string blank, int blankPage)
    {
        using var source = typeof(PayrollFormFiller).Assembly.GetManifestResourceStream($"OpenBook.Infrastructure.Forms.Irs.{blank}")!;
        using var copy = new MemoryStream();
        source.CopyTo(copy);
        using var document = PdfDocument.Open(copy.ToArray());
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var field in document.GetPage(blankPage).GetAnnotations().Where(a => a.Type == AnnotationType.Widget))
        {
            if (!field.AnnotationDictionary.Data.TryGetValue("T", out var title) || Text(title) is not { } name)
                continue;
            var r = field.Rectangle;
            var lines = filled.Letters
                .Where(l => l.Location.X >= r.Left - 0.5 && l.Location.X <= r.Right && l.Location.Y >= r.Bottom - 0.5 && l.Location.Y <= r.Top)
                .GroupBy(l => Math.Round(l.Location.Y, 1)).OrderByDescending(g => g.Key)
                .Select(g => string.Concat(g.OrderBy(l => l.Location.X).Select(l => l.Value)).Trim());
            if (string.Join('\n', lines) is { Length: > 0 } text)
                values[name] = text;
        }

        return values;
    }

    private static string? Text(IToken token) => token switch
    {
        StringToken s => s.Data,
        HexToken h => h.Data,
        _ => null,
    };
}
