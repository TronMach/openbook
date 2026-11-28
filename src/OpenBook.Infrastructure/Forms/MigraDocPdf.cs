using MigraDoc.DocumentObjectModel;
using MigraDoc.Rendering;

namespace OpenBook.Infrastructure.Forms;

/// <summary>
/// Turns MigraDoc documents into PDF one at a time. MigraDoc 6.2's <c>FontHandler</c> remembers the last font it turned
/// into a PDFsharp font in two static fields (<c>_lastFont</c>, <c>_lastXFont</c>) shared by the whole process and used
/// without a lock, so two documents laid out at once could be handed each other's font: text measured in the other's
/// font or size (so lines placed wrongly), or the other's font embedded. Every MigraDoc render in the process (forms and
/// report PDFs) goes through here. A form takes milliseconds, so waiting in turn costs little.
/// </summary>
internal static class MigraDocPdf
{
    private static readonly Lock Turn = new();

    public static byte[] Render(Document document)
    {
        lock (Turn)
        {
            var renderer = new PdfDocumentRenderer { Document = document };
            renderer.RenderDocument();
            using var stream = new MemoryStream();
            renderer.PdfDocument.Save(stream, closeStream: false);
            return stream.ToArray();
        }
    }
}
