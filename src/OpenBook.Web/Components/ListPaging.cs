using System.Globalization;

namespace OpenBook.Web.Components;

/// <summary>
/// Lists drawn 100 rows at a time (L20 E7): which page of a list the address asks for (<c>page=</c>), and the search
/// (<c>q=</c>) every list applies to all its rows before cutting them to a page. <see cref="Pager"/> draws the links.
/// </summary>
public static class ListPaging
{
    /// <summary>Rows on a page.</summary>
    public const int PageSize = 100;

    /// <summary>The page asked for, kept between 1 and the last page.</summary>
    public static int PageOf(int? page, int total) =>
        Math.Clamp(page ?? 1, 1, Math.Max(1, (total + PageSize - 1) / PageSize));

    /// <summary>A list with no rows yet (before the page loads).</summary>
    public static ListPage<T> None<T>() => new([], 0, 1);

    /// <summary>How many rows to skip for the page asked for.</summary>
    public static int Skip(int? page, int total) => (PageOf(page, total) - 1) * PageSize;

    /// <summary>The rows of the page asked for, after the search: cut before anything is drawn.</summary>
    public static ListPage<T> Page<T>(IReadOnlyList<T> rows, int? page)
    {
        var current = PageOf(page, rows.Count);
        return new ListPage<T>(rows.Skip((current - 1) * PageSize).Take(PageSize).ToList(), rows.Count, current);
    }

    /// <summary>
    /// One page of a list the database pages (the newest documents first): without a search, only that page is read;
    /// with one, every document of the kind is read and searched, then cut to the page.
    /// </summary>
    public static async Task<ListPage<T>> LoadAsync<T>(
        Func<int, int, CancellationToken, Task<OpenBook.Application.RecentDocuments<T>>> load, int? page, string? query,
        Func<T, string?[]> texts, CancellationToken ct)
    {
        if (query is not null)
        {
            var all = await load(0, int.MaxValue, ct);
            return Page(all.Items.Where(row => Matches(query, texts(row))).ToList(), page);
        }
        var asked = Math.Max(1, page ?? 1);
        var rows = await load((asked - 1) * PageSize, PageSize, ct);
        var current = PageOf(asked, rows.Total);
        if (current != asked)
            rows = await load((current - 1) * PageSize, PageSize, ct);
        return new ListPage<T>(rows.Items, rows.Total, current);
    }

    /// <summary>
    /// Whether a row matches the search: every word of <paramref name="query"/> is in one of its texts (case and accents
    /// ignored). A blank search matches everything.
    /// </summary>
    public static bool Matches(string? query, params string?[] texts)
    {
        if (string.IsNullOrWhiteSpace(query))
            return true;
        var compare = CultureInfo.CurrentCulture.CompareInfo;
        const CompareOptions options = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
        foreach (var word in query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!texts.Any(t => t is not null && compare.IndexOf(t, word, options) >= 0))
                return false;
        }
        return true;
    }

    /// <summary>The search text as the list keeps it: trimmed, null when blank, at most 200 characters.</summary>
    public static string? Query(string? q) =>
        string.IsNullOrWhiteSpace(q) ? null : q.Trim() is { Length: > 200 } long_ ? long_[..200] : q.Trim();
}

/// <summary>One page of a list: its rows, how many rows the list has in all, and which page this is (from 1).</summary>
public sealed record ListPage<T>(IReadOnlyList<T> Rows, int Total, int Number)
{
    public int Count => Rows.Count;
}
