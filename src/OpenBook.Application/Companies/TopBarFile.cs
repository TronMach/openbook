using System.Text.Json;
using OpenBook.Domain.Common;
using OpenBook.Domain.Companies;

namespace OpenBook.Application.Companies;

/// <summary>
/// A person's top bar as a file (2026-12-14), so they can save it and load it into another copy of OpenBook or another
/// company instead of setting it up again. JSON: <c>{"format":"openbook-top-bar","version":1,"pages":[{"path":…,"name":…}]}</c>.
/// <see cref="Read"/> only checks the file's shape; whether each page may go on the bar is decided where it's imported.
/// </summary>
public static class TopBarFile
{
    public const string Format = "openbook-top-bar";

    public const int Version = 1;

    public const string FileName = "openbook-top-bar.json";

    /// <summary>A bar of twenty pages is under 4 KB, so anything larger isn't one.</summary>
    public const int MaxBytes = 64 * 1024;

    /// <summary>Pages read from a file at most; the rest are counted as left off.</summary>
    public const int MaxPages = 200;

    public static byte[] Write(IReadOnlyList<BarEntry> pages) =>
        JsonSerializer.SerializeToUtf8Bytes(new
        {
            format = Format,
            version = Version,
            pages = pages.Select(p => new { path = p.Path, name = p.Name }),
        }, Indented);

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>The pages in the file, in order, with <paramref name="total"/> the number the file lists. Throws
    /// <c>topbar.file_invalid</c> when it isn't such a file, and <c>topbar.file_newer</c> when a later OpenBook wrote it.</summary>
    public static IReadOnlyList<BarEntry> Read(ReadOnlySpan<byte> bytes, out int total)
    {
        try
        {
            return ReadJson(bytes, out total);
        }
        catch (InvalidOperationException)
        {
            // A string that isn't valid UTF-8 is only found when it's read.
            throw Invalid();
        }
    }

    private static List<BarEntry> ReadJson(ReadOnlySpan<byte> bytes, out int total)
    {
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
            bytes = bytes[3..];
        if (bytes.Length is 0 or > MaxBytes)
            throw Invalid();

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(bytes.ToArray(), new JsonDocumentOptions { MaxDepth = 8 });
        }
        catch (JsonException)
        {
            throw Invalid();
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("format", out var format) || format.ValueKind != JsonValueKind.String || format.GetString() != Format
                || !root.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var number) || number < 1
                || !root.TryGetProperty("pages", out var list) || list.ValueKind != JsonValueKind.Array)
                throw Invalid();
            if (number > Version)
                throw new DomainException("topbar.file_newer", "A newer OpenBook saved that top bar. Update OpenBook, then import it.");

            total = list.GetArrayLength();
            var pages = new List<BarEntry>();
            foreach (var page in list.EnumerateArray().Take(MaxPages))
            {
                if (page.ValueKind != JsonValueKind.Object || !page.TryGetProperty("path", out var path) || path.ValueKind != JsonValueKind.String)
                    throw Invalid();
                string? name = null;
                if (page.TryGetProperty("name", out var named))
                {
                    if (named.ValueKind == JsonValueKind.String)
                        name = named.GetString()!.Trim() is { Length: > 0 } text ? text[..Math.Min(text.Length, TopBar.MaxNameLength)].Trim() : null;
                    else if (named.ValueKind != JsonValueKind.Null)
                        throw Invalid();
                }

                pages.Add(new BarEntry(path.GetString()!, name));
            }

            return pages;
        }
    }

    private static DomainException Invalid() =>
        new("topbar.file_invalid", "That file isn't a top bar saved by OpenBook.");
}
