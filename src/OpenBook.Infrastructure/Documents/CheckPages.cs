using OpenBook.Application.Documents;
using OpenBook.Domain.Common;
using PdfSharp.Pdf.IO;

namespace OpenBook.Infrastructure.Documents;

/// <summary>
/// The pages of a scanned file of checks (L21 K4): a PDF from a scanner's feeder taken apart into one-page PDFs (PDFsharp),
/// and the picture a scanned page is made of (PdfPig), to draw a check's crop on. Nothing leaves the server here.
/// </summary>
public sealed class CheckPages : ICheckPages
{
    /// <summary>Pictures bigger than this aren't shown (a page scanned at 600 dpi is about 35 million).</summary>
    private const long MaxPixels = 60_000_000;

    public IReadOnlyList<byte[]> Split(string fileName, byte[] content, int maxPages)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (!Path.GetExtension(fileName).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            return [content];
        PdfSharp.Pdf.PdfDocument source;
        try
        {
            UploadedPdf.CheckTables(content);
            source = PdfReader.Open(new MemoryStream(content), PdfDocumentOpenMode.Import);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException and not PdfTooLargeException)
        {
            // Damaged or locked: read as it is, a check to type if Claude can't read it either.
            return [content];
        }

        using (source)
        {
            if (source.PageCount > maxPages)
                throw new DomainException("check.too_many_pages", $"A file of checks may have at most {maxPages} pages, and this one has {source.PageCount}. Split it and upload the parts.");
            if (source.PageCount <= 1)
                return [content];
            try
            {
                var pages = new List<byte[]>(source.PageCount);
                for (var i = 0; i < source.PageCount; i++)
                {
                    using var page = new PdfSharp.Pdf.PdfDocument();
                    page.AddPage(source.Pages[i]);
                    using var output = new MemoryStream();
                    page.Save(output, closeStream: false);
                    pages.Add(output.ToArray());
                }

                return pages;
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
            {
                return [content];
            }
        }
    }

    public (byte[] Content, string ContentType)? Picture(byte[] pdf)
    {
        ArgumentNullException.ThrowIfNull(pdf);
        try
        {
            using var document = UploadedPdf.Open(pdf);
            if (document.NumberOfPages < 1)
                return null;
            var image = document.GetPage(1).GetImages()
                .Where(i => i.WidthInSamples > 0 && i.HeightInSamples > 0 && (long)i.WidthInSamples * i.HeightInSamples <= MaxPixels)
                .OrderByDescending(i => (long)i.WidthInSamples * i.HeightInSamples).FirstOrDefault();
            if (image is null)
                return null;
            // A scanner's page is usually a JPEG as it is; anything else PdfPig can decode becomes a PNG.
            var raw = image.RawMemory.Span;
            if (raw.Length > 3 && raw[0] == 0xFF && raw[1] == 0xD8 && raw[2] == 0xFF)
                return (raw.ToArray(), "image/jpeg");
            return document.Picture(() => image.TryGetPng(out var drawn) ? drawn : null) is { } png ? (png, "image/png") : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            return null;
        }
    }
}
