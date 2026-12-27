using System.Diagnostics;
using System.Text;
using OpenBook.Application.Documents;
using OpenBook.Domain.Common;
using OpenBook.Domain.Documents;

namespace OpenBook.Infrastructure.Documents;

/// <summary>
/// Reads a page of a check on this server (L21 K6), when Claude isn't set up or fails: the text a PDF holds, else the page's
/// picture (or the photo) through the Tesseract program (<c>OpenBook:Ocr:TesseractPath</c>) for the printed parts; and the
/// MICR line only with trained data for the E-13B font (<c>OpenBook:Ocr:MicrTrainedData</c>, a <c>micr_e13b.traineddata</c>
/// file), which Tesseract's own languages read badly. OpenBook ships no such model. Nothing leaves the server; the picture
/// is written to a temporary file for Tesseract and deleted straight after, and the text is never kept or logged.
/// </summary>
public sealed class CheckTextReader(string? tesseractPath, string? micrTrainedData) : ICheckTextReader
{
    private static readonly HashSet<string> Images = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".gif", ".webp", ".tif", ".tiff", ".bmp" };

    private static readonly TimeSpan OcrTimeout = TimeSpan.FromSeconds(60);

    public bool CanReadPictures => tesseractPath is not null && File.Exists(tesseractPath);

    public bool ReadsMicr => CanReadPictures && micrTrainedData is not null && File.Exists(micrTrainedData)
                             && Path.GetExtension(micrTrainedData).Equals(".traineddata", StringComparison.OrdinalIgnoreCase);

    public async Task<CheckText?> ReadAsync(string fileName, byte[] content, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(content);
        var extension = Path.GetExtension(fileName);
        string? printed = null, method = null;
        (byte[] Content, string Extension)? picture = null;
        if (extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            (printed, picture) = Pdf(content);
            if (printed is not null)
                method = DocumentReadMethods.Text;
        }
        else if (Images.Contains(extension))
        {
            picture = (content, extension.ToLowerInvariant());
        }

        if (picture is { } pic && CanReadPictures)
        {
            if (printed is null && await TesseractAsync(pic.Content, pic.Extension, ["--psm", "6"], ct) is { } read)
                (printed, method) = (read, DocumentReadMethods.Ocr);
            var micr = ReadsMicr
                ? await TesseractAsync(pic.Content, pic.Extension, ["--tessdata-dir", Path.GetDirectoryName(Path.GetFullPath(micrTrainedData!))!, "-l", Path.GetFileNameWithoutExtension(micrTrainedData!), "--psm", "6"], ct)
                : null;
            if (printed is not null || micr is not null)
                return new CheckText(printed, micr, method ?? DocumentReadMethods.Ocr);
        }

        return printed is null ? null : new CheckText(printed, null, method!);
    }

    /// <summary>A one-page PDF's own text (a scanner may add it), and the picture it's made of, enlarged for Tesseract.</summary>
    private static (string? Text, (byte[], string)? Picture) Pdf(byte[] content)
    {
        try
        {
            using var document = UploadedPdf.Open(content);
            if (document.NumberOfPages < 1)
                return (null, null);
            var page = document.GetPage(1);
            var text = new StringBuilder();
            foreach (var line in page.GetWords().GroupBy(w => Math.Round(w.BoundingBox.Bottom)).OrderByDescending(g => g.Key))
                text.AppendLine(string.Join(' ', line.OrderBy(w => w.BoundingBox.Left).Select(w => w.Text)));
            var gray = page.GetImages().OrderByDescending(i => (long)i.WidthInSamples * i.HeightInSamples)
                .Select(i => document.Picture(() => StatementPages.Gray.From(i))).FirstOrDefault(g => g is not null);
            return (text.Length == 0 ? null : TextCleaning.Clean(text.ToString()), gray is null ? null : (gray.Enlarged().ToPng(), ".png"));
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            // Damaged or locked: a check to type.
            return (null, null);
        }
    }

    private async Task<string?> TesseractAsync(byte[] picture, string extension, IReadOnlyList<string> options, CancellationToken ct)
    {
        var input = Path.Combine(Path.GetTempPath(), $"openbook-check-{Guid.NewGuid():N}{extension}");
        try
        {
            await File.WriteAllBytesAsync(input, picture, ct);
            var start = new ProcessStartInfo(tesseractPath!)
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8,
            };
            start.ArgumentList.Add(input);
            start.ArgumentList.Add("stdout");
            foreach (var option in options)
                start.ArgumentList.Add(option);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Tesseract didn't start.");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(OcrTimeout);
            try
            {
                var errors = process.StandardError.ReadToEndAsync(timeout.Token);
                var output = await process.StandardOutput.ReadToEndAsync(timeout.Token);
                await errors;
                await process.WaitForExitAsync(timeout.Token);
                return process.ExitCode == 0 && output.Trim().Length > 0 ? TextCleaning.Clean(output) : null;
            }
            catch (OperationCanceledException)
            {
                // Stopped, not abandoned: it would go on using a core, and hold the file.
                process.Kill(entireProcessTree: true);
                throw;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException
                                       || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return null;
        }
        finally
        {
            File.Delete(input);
        }
    }
}
