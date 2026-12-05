using System.Text.Json;
using OpenBook.Domain.Common;
using OpenBook.Domain.Documents;

namespace OpenBook.Application.Documents;

/// <summary>What a scanned page holds (L21 K4).</summary>
public enum CheckSide
{
    /// <summary>The front of one check or more (a flatbed scan may hold several).</summary>
    Front,

    /// <summary>The back of a check: only its endorsement, no payer or amount.</summary>
    Back,

    /// <summary>Nothing at all (the empty back of a page from a scanner's feeder).</summary>
    Blank,

    /// <summary>Something that isn't a check.</summary>
    Other,
}

/// <summary>One check found on a page, with where it is on it (null when the answer gave no usable position).</summary>
public sealed record CheckOnPage(CheckReading Reading, CheckCrop? Crop);

/// <summary>
/// A scanned page as read (L21 K4): which side it is and every check front on it, top to bottom and then left to right.
/// Each check holds the payer's full account number until <see cref="DocumentCaptureService"/> turns it into its last four
/// digits and keyed hash, like <see cref="CheckReading"/>.
/// </summary>
public sealed record CheckPageReading(CheckSide Side, IReadOnlyList<CheckOnPage> Checks)
{
    /// <summary>More checks than this on one page is a misreading: a flatbed holds a handful.</summary>
    public const int MaxChecks = 12;

    public static readonly CheckPageReading Nothing = new(CheckSide.Other, []);

    public override string ToString() => $"{Side} page with {Checks.Count} check(s)";

    /// <summary>
    /// Maps Claude's JSON answer for a page; anything malformed is a <see cref="DocumentReadException"/>. Each check goes
    /// through the same rules as <see cref="CheckReading.Parse"/>; its position is bounded to the page
    /// (<see cref="CheckCrop.Bounded"/>) or left out. A front with no check is something else; a back, blank or other page
    /// has none; at most <see cref="MaxChecks"/> are kept.
    /// </summary>
    public static CheckPageReading Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new DocumentReadException("the answer wasn't in the expected form");
            var side = CheckReading.ReadText(root, "side", 20)?.ToLowerInvariant() switch
            {
                "front" => CheckSide.Front,
                "back" => CheckSide.Back,
                "blank" => CheckSide.Blank,
                _ => CheckSide.Other,
            };
            if (side != CheckSide.Front)
                return new CheckPageReading(side, []);
            var checks = root.TryGetProperty("checks", out var array) && array.ValueKind == JsonValueKind.Array
                ? array.EnumerateArray().Where(c => c.ValueKind == JsonValueKind.Object).Take(MaxChecks)
                    .Select(c => new CheckOnPage(CheckReading.From(c), Crop(c))).ToList()
                : [];
            if (checks.Count == 0)
                return Nothing;
            // Reading order: rows top to bottom (checks whose tops are within a tenth of the page share a row), then left to right.
            var ordered = checks.Select((c, i) => (c, i))
                .OrderBy(x => x.c.Crop is { } crop ? crop.Top / 100 : int.MaxValue).ThenBy(x => x.c.Crop?.Left ?? int.MaxValue).ThenBy(x => x.i)
                .Select(x => x.c).ToList();
            return new CheckPageReading(CheckSide.Front, ordered);
        }
        catch (JsonException)
        {
            throw new DocumentReadException("the answer wasn't in the expected form");
        }
    }

    /// <summary>
    /// The check of this page that a check part stands for when it's read again: the one most over its crop, else (no
    /// crop, or none overlapping) the first; null when the page holds none.
    /// </summary>
    public CheckReading? Pick(CheckCrop? crop)
    {
        if (Checks.Count == 0)
            return null;
        if (crop is null)
            return Checks[0].Reading;
        var best = Checks.Where(c => c.Crop is not null).OrderByDescending(c => c.Crop!.Overlap(crop)).FirstOrDefault();
        return best is not null && best.Crop!.Overlap(crop) > 0m ? best.Reading : Checks[0].Reading;
    }

    private static CheckCrop? Crop(JsonElement check)
    {
        if (!check.TryGetProperty("box", out var box) || box.ValueKind != JsonValueKind.Object)
            return null;
        static decimal? Number(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var d) ? d : null;
        return CheckCrop.Bounded(Number(box, "left"), Number(box, "top"), Number(box, "width"), Number(box, "height"));
    }
}
