namespace OpenBook.Web.Components.Lines;

/// <summary>
/// The line grids' list rules (L20 E3): a blank line always waits at the end, and lines are moved and copied without
/// passing it. Each editor says what a blank line of its own is.
/// </summary>
public static class LineGrid
{
    /// <summary>Adds a blank line at the end when the last one has something in it; true when one was added.</summary>
    public static bool EnsureBlank<T>(List<T> lines, Func<T, bool> isBlank, Func<T> blank)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(isBlank);
        ArgumentNullException.ThrowIfNull(blank);
        if (lines.Count > 0 && isBlank(lines[^1]))
            return false;
        lines.Add(blank());
        return true;
    }

    /// <summary>Whether the line is the blank one waiting at the end (no remove button, not moved, not saved).</summary>
    public static bool IsWaiting<T>(List<T> lines, T line, Func<T, bool> isBlank) where T : class
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(isBlank);
        return lines.Count > 0 && ReferenceEquals(lines[^1], line) && isBlank(line);
    }

    /// <summary>Moves a line one place up (-1) or down (+1); never past the blank line at the end. True when it moved.</summary>
    public static bool Move<T>(List<T> lines, T line, int step, Func<T, bool> isBlank) where T : class
    {
        ArgumentNullException.ThrowIfNull(lines);
        var at = lines.IndexOf(line);
        var to = at + Math.Sign(step);
        if (at < 0 || step == 0 || to < 0 || to >= lines.Count || IsWaiting(lines, line, isBlank) || IsWaiting(lines, lines[to], isBlank))
            return false;
        (lines[at], lines[to]) = (lines[to], lines[at]);
        return true;
    }

    /// <summary>Puts a copy of the line under it; the blank line at the end isn't copied.</summary>
    public static T? Duplicate<T>(List<T> lines, T line, Func<T, bool> isBlank, Func<T, T> copy) where T : class
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(copy);
        var at = lines.IndexOf(line);
        if (at < 0 || IsWaiting(lines, line, isBlank))
            return null;
        var copied = copy(line);
        lines.Insert(at + 1, copied);
        return copied;
    }
}
