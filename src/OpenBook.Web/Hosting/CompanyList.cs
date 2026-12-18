using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenBook.Web.Hosting;

/// <summary>One company kept by this install: its own folder, file, backups, users and settings.</summary>
/// <param name="Id">Fixed once made: lower-case letters, digits and dashes (<c>main</c> for the first company).</param>
/// <param name="Name">The company's name as its own settings last gave it; shown in the list while it's closed.</param>
/// <param name="Folder">Inside <see cref="Installation.DataFolder"/>; empty for the first company, which is the data folder itself.</param>
/// <param name="Archived">Hidden from the list (never deleted): its folder stays as it was.</param>
/// <param name="LastOpened">When it was last opened, for the list.</param>
/// <param name="OutgoingPaused">
/// Started from a backup: its emails, card charges, syncs and webhooks wait (<see cref="OutgoingWork"/>) until an admin turns
/// its connections on, so a copy of the books doesn't act for the original.
/// </param>
public sealed record CompanyEntry(string Id, string? Name, string Folder, bool Archived = false, DateTimeOffset? LastOpened = null, bool OutgoingPaused = false)
{
    [JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? (Id == CompanyList.FirstId ? "Your first company" : Id) : Name;
}

/// <summary>
/// The companies an install of OpenBook Desktop or Server for Windows keeps (L19, 2026-12-17), and which one is open:
/// <c>companies.json</c> in <see cref="Installation.DataFolder"/>. Only one company is open at a time; opening another backs up
/// the open one, closes it and opens the other in the same process (<see cref="CompanySwitch"/>). The first company is the
/// data folder itself, as before there were several, so an install that never adds one has no file at all. New companies go
/// in <c>Companies\{name}</c> beside it.
/// </summary>
public sealed class CompanyList
{
    public const string FileName = "companies.json";
    public const string FirstId = "main";
    public const string Subfolder = "Companies";

    /// <summary>The most a name can be, as for a company's own name.</summary>
    public const int MaxName = 200;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly Lock _lock = new();
    private readonly string _folder;
    private List<CompanyEntry> _companies;
    private string _open;

    private CompanyList(string folder, List<CompanyEntry> companies, string open)
    {
        _folder = folder;
        _companies = companies;
        _open = open;
    }

    /// <summary>Where the list is kept.</summary>
    public string File => Path.Combine(_folder, FileName);

    public IReadOnlyList<CompanyEntry> All
    {
        get
        {
            lock (_lock)
                return [.. _companies];
        }
    }

    /// <summary>Those not archived, the open one first.</summary>
    public IReadOnlyList<CompanyEntry> Shown
    {
        get
        {
            lock (_lock)
                return [.. _companies.Where(c => !c.Archived).OrderBy(c => c.Id != _open).ThenBy(c => c.DisplayName, StringComparer.CurrentCultureIgnoreCase)];
        }
    }

    public CompanyEntry Open
    {
        get
        {
            lock (_lock)
                return _companies.First(c => c.Id == _open);
        }
    }

    /// <summary>The list in <paramref name="dataFolder"/>; just the first company when there's no file yet.</summary>
    /// <exception cref="InvalidOperationException">The file is there but can't be read as a list: said plainly rather than guessed at.</exception>
    public static CompanyList Load(string dataFolder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataFolder);
        var file = Path.Combine(dataFolder, FileName);
        if (!System.IO.File.Exists(file))
            return new CompanyList(dataFolder, [new CompanyEntry(FirstId, null, "")], FirstId);
        Stored? stored;
        try
        {
            stored = JsonSerializer.Deserialize<Stored>(System.IO.File.ReadAllText(file));
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"OpenBook's list of companies ({file}) isn't readable: {ex.Message} Put back a copy, or delete it to see the first company only.", ex);
        }

        var companies = (stored?.Companies ?? []).Where(c => IsId(c.Id) && c.Folder is not null && IsInside(dataFolder, c.Folder))
            .DistinctBy(c => c.Id).ToList();
        if (!companies.Any(c => c.Id == FirstId))
            companies.Insert(0, new CompanyEntry(FirstId, null, ""));
        var open = companies.FirstOrDefault(c => c.Id == stored?.Open && !c.Archived)?.Id ?? FirstId;
        return new CompanyList(dataFolder, companies, open);
    }

    /// <summary>A company by its id, or its name ignoring case (for <c>--company</c>); null when none is.</summary>
    public CompanyEntry? Find(string idOrName)
    {
        ArgumentNullException.ThrowIfNull(idOrName);
        var wanted = idOrName.Trim();
        lock (_lock)
        {
            return _companies.FirstOrDefault(c => c.Id.Equals(wanted, StringComparison.OrdinalIgnoreCase))
                ?? _companies.SingleOrDefault(c => string.Equals(c.Name?.Trim(), wanted, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>The folder a company's file and backups are in.</summary>
    public string FolderOf(CompanyEntry company)
    {
        ArgumentNullException.ThrowIfNull(company);
        return company.Folder.Length == 0 ? _folder : Path.GetFullPath(company.Folder, _folder);
    }

    /// <summary>Adds a company with a folder of its own (made empty here), and returns it. It isn't opened.</summary>
    /// <exception cref="ArgumentException">No name, or too long.</exception>
    public CompanyEntry Add(string name)
    {
        var clean = (name ?? "").Trim();
        if (clean.Length == 0)
            throw new ArgumentException("Give the company a name.", nameof(name));
        if (clean.Length > MaxName)
            throw new ArgumentException($"A company name can be at most {MaxName} characters.", nameof(name));
        lock (_lock)
        {
            var id = Unique(Slug(clean), c => _companies.Any(e => e.Id == c));
            var baseFolder = Path.Combine(Subfolder, FolderName(clean));
            var folder = Unique(baseFolder, f => _companies.Any(e => e.Folder.Equals(f, StringComparison.OrdinalIgnoreCase))
                || Directory.Exists(Path.Combine(_folder, f)), " ({0})");
            Directory.CreateDirectory(Path.Combine(_folder, folder));
            var entry = new CompanyEntry(id, clean, folder);
            _companies.Add(entry);
            Save();
            return entry;
        }
    }

    /// <summary>Hides a closed company from the list, or shows it again. The open company can't be archived.</summary>
    public CompanyEntry SetArchived(string id, bool archived)
    {
        lock (_lock)
        {
            var entry = Required(id);
            if (archived && entry.Id == _open)
                throw new InvalidOperationException("The company that's open can't be archived. Open another company first.");
            return Replace(entry with { Archived = archived });
        }
    }

    /// <summary>Notes which company is open now, and its name as its settings give it (shown while it's closed).</summary>
    public void Opened(string id, string? name, DateTimeOffset at)
    {
        lock (_lock)
        {
            var entry = Required(id);
            _open = id;
            Replace(entry with { Name = string.IsNullOrWhiteSpace(name) ? entry.Name : name.Trim(), Archived = false, LastOpened = at });
        }
    }

    /// <summary>
    /// Pauses a company's outgoing work (a company just started from a backup), or turns it back on (its admin, from the banner).
    /// </summary>
    public CompanyEntry SetOutgoingPaused(string id, bool paused)
    {
        lock (_lock)
        {
            var entry = Required(id);
            return entry.OutgoingPaused == paused ? entry : Replace(entry with { OutgoingPaused = paused });
        }
    }

    /// <summary>The open company's name changed (Settings > Company): kept for the list.</summary>
    public void Renamed(string? name)
    {
        lock (_lock)
        {
            var entry = Required(_open);
            if (!string.IsNullOrWhiteSpace(name) && name.Trim() != entry.Name)
                Replace(entry with { Name = name.Trim() });
        }
    }

    private CompanyEntry Required(string id) =>
        _companies.FirstOrDefault(c => c.Id == id) ?? throw new KeyNotFoundException($"There's no company {id}.");

    private CompanyEntry Replace(CompanyEntry entry)
    {
        var at = _companies.FindIndex(c => c.Id == entry.Id);
        _companies[at] = entry;
        Save();
        return entry;
    }

    // Written whole to a file beside it, then moved over it: a crash never leaves half a list.
    private void Save()
    {
        // An install that never added a second company keeps no list: nothing for a one-company owner to copy or lose.
        if (_companies.Count == 1 && !System.IO.File.Exists(File))
            return;
        Directory.CreateDirectory(_folder);
        var temp = File + ".tmp";
        System.IO.File.WriteAllText(temp, JsonSerializer.Serialize(new Stored(_open, _companies), Json));
        System.IO.File.Move(temp, File, overwrite: true);
    }

    private sealed record Stored(string? Open, List<CompanyEntry>? Companies);

    internal static bool IsId(string? id) =>
        id is { Length: > 0 and <= 60 } && id.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-');

    // A folder named in the file stays inside the data folder, whatever the file says.
    private static bool IsInside(string dataFolder, string folder)
    {
        if (folder.Length == 0)
            return true;
        if (Path.IsPathRooted(folder))
            return false;
        var root = Path.GetFullPath(dataFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(folder, dataFolder).StartsWith(root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    /// <summary>"Acme Hardware, LLC" → "acme-hardware-llc": accents dropped, anything else a dash.</summary>
    internal static string Slug(string name)
    {
        var plain = new StringBuilder();
        foreach (var c in name.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                continue;
            var lower = char.ToLowerInvariant(c);
            plain.Append(lower is (>= 'a' and <= 'z') or (>= '0' and <= '9') ? lower : '-');
        }

        var slug = string.Join('-', plain.ToString().Split('-', StringSplitOptions.RemoveEmptyEntries));
        if (slug.Length > 40)
            slug = slug[..40].TrimEnd('-');
        return slug.Length == 0 || slug == FirstId ? "company" : slug;
    }

    /// <summary>A folder name Windows takes: the name without characters it refuses, no dots or spaces at the end, not a device name.</summary>
    internal static string FolderName(string name)
    {
        var refused = Path.GetInvalidFileNameChars().Concat(['<', '>', ':', '"', '/', '\\', '|', '?', '*']).ToHashSet();
        var kept = new string([.. name.Select(c => refused.Contains(c) || char.IsControl(c) ? ' ' : c)]);
        kept = string.Join(' ', kept.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (kept.Length > 60)
            kept = kept[..60];
        kept = kept.TrimEnd('.', ' ');
        string[] devices = ["CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"];
        if (kept.Length == 0 || devices.Contains(kept.Split('.')[0], StringComparer.OrdinalIgnoreCase))
            kept = "Company" + (kept.Length == 0 ? "" : " " + kept);
        return kept;
    }

    private static string Unique(string wanted, Func<string, bool> taken, string format = "-{0}")
    {
        if (!taken(wanted))
            return wanted;
        for (var n = 2; ; n++)
        {
            var next = wanted + string.Format(CultureInfo.InvariantCulture, format, n);
            if (!taken(next))
                return next;
        }
    }
}
