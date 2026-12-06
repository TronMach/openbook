using OpenBook.Application.Documents;
using OpenBook.Domain.Documents;

namespace OpenBook.Integration.Tests;

/// <summary>Reading checks on this server (L21 K6) with what Tesseract would read given instead; nothing is read until a test says.</summary>
public sealed class FakeCheckText : ICheckTextReader
{
    /// <summary>The printed text Tesseract would read; null when there's no OCR program.</summary>
    public string? Printed { get; set; }

    /// <summary>What the E-13B trained data would read; null when it isn't set up.</summary>
    public string? Micr { get; set; }

    /// <summary>The files read, by name.</summary>
    public List<string> Calls { get; } = [];

    public bool CanReadPictures => Printed is not null;

    public bool ReadsMicr => Micr is not null;

    public Task<CheckText?> ReadAsync(string fileName, byte[] content, CancellationToken ct)
    {
        lock (Calls)
            Calls.Add(fileName);
        return Task.FromResult(Printed is null && Micr is null ? null : new CheckText(Printed, Micr, DocumentReadMethods.Ocr));
    }
}
