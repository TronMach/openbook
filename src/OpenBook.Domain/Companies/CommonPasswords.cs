namespace OpenBook.Domain.Companies;

/// <summary>
/// Passwords too common to allow (NIST SP 800-63B: new passwords are checked against values known to be commonly used):
/// the 8-character-and-longer ones of a list of the 10,000 most common (CommonPasswords.txt), the same with digits or
/// symbols added at the end ("password123!"), and the app's own name.
/// </summary>
public static class CommonPasswords
{
    private static readonly Lazy<HashSet<string>> List = new(Load);

    public static bool Contains(string password)
    {
        ArgumentNullException.ThrowIfNull(password);
        var lower = password.Trim().ToLowerInvariant();
        var stem = lower.TrimEnd("0123456789!@#$%^&*()-_=+.,?~ ".ToCharArray());
        return List.Value.Contains(lower) || List.Value.Contains(stem) || stem is "openbook" or "open book";
    }

    private static HashSet<string> Load()
    {
        using var stream = typeof(CommonPasswords).Assembly.GetManifestResourceStream("OpenBook.Domain.Companies.CommonPasswords.txt")
            ?? throw new InvalidOperationException("CommonPasswords.txt isn't embedded.");
        using var reader = new StreamReader(stream);
        var list = new HashSet<string>(StringComparer.Ordinal);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length > 0 && line[0] != '#')
                list.Add(line);
        }

        return list;
    }
}
