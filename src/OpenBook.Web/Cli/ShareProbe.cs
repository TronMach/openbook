using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OpenBook.Web.Cli;

/// <summary>What <see cref="ShareProbe"/> noticed, one line of its log.</summary>
internal sealed record ProbeEvent(DateTimeOffset At, string Kind, string From, long Seq, double? DelaySeconds, string Detail);

/// <summary>
/// The measuring half of <c>share-probe</c> (<see cref="ShareProbeCommand"/>): before OpenBook Desktop shares a company
/// through a Google Drive folder (the check-out plan, M0), how that folder really behaves between two computers on two
/// Google accounts. Two probes, one on each computer, write into the same shared folder and watch what the other one wrote:
/// <list type="bullet">
/// <item>small notes, written to a temporary name and renamed (the way the plan's notes will be): how long until the other
/// side sees them, whether one is ever unreadable or half there when first seen, and which ones never arrive;</item>
/// <item>deletions of older notes: how long until the other side sees them gone;</item>
/// <item>one file deleted and created again under the same name each time (<c>…-latest.json</c>): whether the other side ever
/// sees an older copy after a newer one, or a conflict copy such as <c>… (1).json</c>;</item>
/// <item>a large file now and then (written as <c>.part</c>, renamed, then a manifest with its size and SHA-256): when it shows,
/// whether the final name ever holds partial or wrong content, whether the <c>.part</c> name ever shows, and how long reading
/// it takes (streaming mode downloads on first read);</item>
/// <item>anything else that turns up in the folder (Drive's own temporary or conflict files).</item>
/// </list>
/// Each side measures with its own clock against the time the other wrote down, so every delay also holds the difference
/// between the two clocks: half the difference between the two sides' median note delays is that difference. Nothing here
/// touches a company file, settings or the network; it reads and writes only under <c>openbook-probe</c> in the folder given.
/// </summary>
internal sealed partial class ShareProbe
{
    public const string FolderName = "openbook-probe";

    /// <summary>Notes each side keeps; older ones are deleted, which tests deletions.</summary>
    public const int NotesKept = 5;

    /// <summary>Large files each side keeps.</summary>
    public const int BigKept = 2;

    /// <summary>The largest note read; a note is tiny, anything bigger isn't one of ours.</summary>
    private const int MaxNoteBytes = 64 * 1024;

    private readonly string root;
    private readonly string notes;
    private readonly string big;
    private readonly string name;
    private readonly Func<DateTimeOffset> clock;
    private readonly Action<ProbeEvent> report;

    private long seq;
    private long bigSeq;
    private readonly List<(long Seq, DateTimeOffset Utc)> deletedSinceLastNote = [];

    // What this side has seen of the others, by "<name>/<seq>".
    private readonly Dictionary<string, DateTimeOffset> notesSeen = [];
    private readonly HashSet<string> notesUnreadable = [];
    private readonly Dictionary<string, DateTimeOffset> notesGone = [];
    private readonly Dictionary<string, DateTimeOffset> deletionTimes = [];
    private readonly Dictionary<string, SortedSet<long>> seqsSeen = [];
    private readonly Dictionary<string, long> latestSeen = [];
    private readonly HashSet<string> latestWentBack = [];
    private readonly Dictionary<string, BigFile> bigFiles = [];
    private readonly HashSet<string> unexpected = new(StringComparer.OrdinalIgnoreCase);

    public ShareProbe(string folder, string name, Func<DateTimeOffset> clock, Action<ProbeEvent> report)
    {
        if (!ValidName().IsMatch(name))
            throw new ArgumentException("The name is 1 to 20 letters or digits, different on each computer (for example A and B).", nameof(name));
        this.name = name;
        this.clock = clock;
        this.report = report;
        root = Path.Combine(folder, FolderName);
        notes = Path.Combine(root, "notes");
        big = Path.Combine(root, "big");
    }

    public string Root => root;

    public string Name => name;

    /// <summary>Every delay measured, by kind, for <see cref="Summary"/>.</summary>
    public Dictionary<string, List<double>> Delays { get; } = [];

    /// <summary>Counts of things that went wrong or looked odd, by kind.</summary>
    public Dictionary<string, int> Counts { get; } = [];

    /// <summary>Makes the probe's folders, and refuses a name another probe is already writing under.</summary>
    public void Prepare()
    {
        Directory.CreateDirectory(notes);
        Directory.CreateDirectory(big);
        // Carry on after the last note of an earlier run under this name, so the other side doesn't see numbers go back.
        foreach (var file in Directory.EnumerateFiles(notes, $"{name}-*.json"))
            if (NoteFile().Match(Path.GetFileName(file)) is { Success: true } m && m.Groups["name"].Value == name)
                seq = Math.Max(seq, long.Parse(m.Groups["seq"].Value, CultureInfo.InvariantCulture));
        foreach (var file in Directory.EnumerateFiles(big, $"{name}-*"))
            if (BigName().Match(Path.GetFileName(file)) is { Success: true } m && m.Groups["name"].Value == name)
                bigSeq = Math.Max(bigSeq, long.Parse(m.Groups["seq"].Value, CultureInfo.InvariantCulture));
    }

    /// <summary>Writes the next note (and the "latest" file), then deletes this side's notes past <see cref="NotesKept"/>.</summary>
    public void WriteNote()
    {
        seq++;
        var now = clock();
        var note = new Note(name, seq, now, [.. deletedSinceLastNote.Select(d => new Deletion(d.Seq, d.Utc))]);
        var json = JsonSerializer.SerializeToUtf8Bytes(note, NoteJson);
        var final = Path.Combine(notes, $"{name}-{seq:000000}.json");
        var temp = final + ".tmp";
        File.WriteAllBytes(temp, json);
        File.Move(temp, final);
        deletedSinceLastNote.Clear();

        // Deleted and created again under one name, as a test of what Drive does with that.
        var latest = Path.Combine(notes, $"{name}-latest.json");
        if (File.Exists(latest))
            File.Delete(latest);
        File.WriteAllBytes(latest, json);

        foreach (var (old, oldSeq) in OwnNotes().Where(n => n.Seq <= seq - NotesKept))
        {
            try
            {
                File.Delete(old);
                deletedSinceLastNote.Add((oldSeq, clock()));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Bump("own-delete-failed");
                report(new ProbeEvent(clock(), "own-delete-failed", name, oldSeq, null, ex.Message));
            }
        }
    }

    /// <summary>Writes a large file of random bytes as <c>.part</c>, renames it, then writes its manifest; keeps <see cref="BigKept"/>.</summary>
    public void WriteBig(int megabytes)
    {
        bigSeq++;
        var final = Path.Combine(big, $"{name}-{bigSeq:000000}.bin");
        var part = final + ".part";
        var buffer = new byte[1024 * 1024];
        using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
        {
            using (var stream = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 1024))
            {
                for (var i = 0; i < megabytes; i++)
                {
                    RandomNumberGenerator.Fill(buffer);
                    stream.Write(buffer);
                    hash.AppendData(buffer);
                }
            }
            File.Move(part, final);
            var manifest = new BigManifest(name, bigSeq, (long)megabytes * buffer.Length, Convert.ToHexStringLower(hash.GetHashAndReset()), clock());
            var manifestPath = Path.Combine(big, $"{name}-{bigSeq:000000}.json");
            File.WriteAllBytes(manifestPath + ".tmp", JsonSerializer.SerializeToUtf8Bytes(manifest, NoteJson));
            File.Move(manifestPath + ".tmp", manifestPath);
        }

        foreach (var file in Directory.EnumerateFiles(big, $"{name}-*"))
            if (BigName().Match(Path.GetFileName(file)) is { Success: true } m && m.Groups["name"].Value == name
                && long.Parse(m.Groups["seq"].Value, CultureInfo.InvariantCulture) <= bigSeq - BigKept)
                TryDelete(file);
    }

    /// <summary>Looks at everything the other side wrote and reports what changed since the last look.</summary>
    public void Observe()
    {
        var now = clock();
        var present = new HashSet<string>();
        if (!TryList(notes, out var noteFiles))
            return;
        foreach (var file in noteFiles)
        {
            var fileName = Path.GetFileName(file);
            if (fileName.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) && fileName.StartsWith(name + "-", StringComparison.Ordinal))
                continue;
            if (NoteFile().Match(fileName) is { Success: true } m)
            {
                var from = m.Groups["name"].Value;
                if (from == name)
                    continue;
                var noteSeq = long.Parse(m.Groups["seq"].Value, CultureInfo.InvariantCulture);
                var key = $"{from}/{noteSeq}";
                present.Add(key);
                if (!notesSeen.ContainsKey(key))
                    ReadNote(file, from, noteSeq, key, now);
            }
            else if (LatestFile().Match(fileName) is { Success: true } l)
            {
                if (l.Groups["name"].Value != name)
                    ReadLatest(file, l.Groups["name"].Value, now);
            }
            else
                Unexpected(Path.Combine("notes", fileName), now);
        }

        // Notes seen before and gone now: deleted on the other side.
        foreach (var (key, _) in notesSeen.Where(n => !present.Contains(n.Key) && !notesGone.ContainsKey(n.Key)).ToList())
        {
            notesGone[key] = now;
            MeasureDeletion(key);
        }

        foreach (var file in SafeFiles(big))
            ObserveBig(file, now);
        foreach (var folder in SafeFolders(root).Concat(SafeFolders(notes)).Concat(SafeFolders(big)))
            Unexpected(Path.GetRelativePath(root, folder) + Path.DirectorySeparatorChar, now);
        foreach (var file in SafeFiles(root))
            Unexpected(Path.GetFileName(file), now);
    }

    /// <summary>What the probe found, for the end of a run.</summary>
    public string Summary()
    {
        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"share-probe {name}: what this computer saw of the other side's files");
        foreach (var (label, kind) in new[]
                 {
                     ("Notes (delay until seen)", "note"),
                     ("Same-name file replaced (delay until seen)", "latest"),
                     ("Notes deleted (delay until seen gone)", "deleted"),
                     ("Large files (delay until complete)", "big-complete"),
                     ("Large files (seconds to read)", "big-read"),
                 })
        {
            var values = Delays.TryGetValue(kind, out var list) ? list : [];
            text.AppendLine(CultureInfo.InvariantCulture, $"  {label}: {Describe(values)}");
        }
        var counts = new Dictionary<string, int>(Counts);
        // Numbers skipped: notes the other side wrote that this side never saw before they were deleted.
        var missed = seqsSeen.Values.Sum(s => (int)(s.Max - s.Min + 1 - s.Count));
        if (missed > 0)
            counts["notes-never-seen"] = missed;
        if (counts.Count == 0)
            text.AppendLine("  Nothing odd seen.");
        foreach (var (kind, count) in counts.OrderBy(c => c.Key, StringComparer.Ordinal))
            text.AppendLine(CultureInfo.InvariantCulture, $"  {kind}: {count}");
        text.AppendLine("  Every delay includes the gap between the two computers' clocks. Half the difference between");
        text.AppendLine("  this side's and the other side's median note delay is that gap; the true delay is the average.");
        return text.ToString();
    }

    private static string Describe(List<double> values)
    {
        if (values.Count == 0)
            return "none seen";
        var sorted = values.Order().ToList();
        string S(double v) => v.ToString("0.0", CultureInfo.InvariantCulture) + "s";
        double At(double p) => sorted[Math.Min(sorted.Count - 1, (int)Math.Ceiling(p * sorted.Count) - 1)];
        return $"{sorted.Count} seen, min {S(sorted[0])}, median {S(At(0.5))}, 90% within {S(At(0.9))}, max {S(sorted[^1])}";
    }

    private void ReadNote(string file, string from, long noteSeq, string key, DateTimeOffset now)
    {
        if (TryReadJson<Note>(file, out var note, out var problem) is false)
        {
            // Seen but not readable yet (still downloading, or half there): count it once and look again next time.
            if (notesUnreadable.Add(key))
            {
                Bump("note-unreadable-when-first-seen");
                report(new ProbeEvent(now, "note-unreadable", from, noteSeq, null, problem!));
            }
            return;
        }
        if (note!.Name != from || note.Seq != noteSeq)
        {
            Bump("note-content-differs-from-its-name");
            report(new ProbeEvent(now, "note-mismatch", from, noteSeq, null, $"holds {note.Name} {note.Seq}"));
        }
        notesSeen[key] = now;
        var delay = (now - note.WrittenUtc).TotalSeconds;
        Add("note", delay);
        report(new ProbeEvent(now, "note", from, noteSeq, delay, notesUnreadable.Contains(key) ? "readable now" : ""));

        if (!seqsSeen.TryGetValue(from, out var seqs))
            seqsSeen[from] = seqs = [];
        if (seqs.Count > 0 && seqs.Max > noteSeq)
        {
            Bump("notes-arrived-after-a-later-one");
            report(new ProbeEvent(now, "note-out-of-order", from, noteSeq, null, $"after {seqs.Max}"));
        }
        seqs.Add(noteSeq);

        foreach (var deletion in note.Deleted ?? [])
        {
            var deletedKey = $"{from}/{deletion.Seq}";
            if (deletionTimes.TryAdd(deletedKey, deletion.Utc))
                MeasureDeletion(deletedKey);
        }
    }

    /// <summary>A deletion is measured once both are known: when the other side deleted it, and when this side saw it gone.</summary>
    private void MeasureDeletion(string key)
    {
        if (!notesGone.TryGetValue(key, out var gone) || !deletionTimes.TryGetValue(key, out var deleted))
            return;
        var delay = (gone - deleted).TotalSeconds;
        Add("deleted", delay);
        var parts = key.Split('/');
        report(new ProbeEvent(gone, "deleted", parts[0], long.Parse(parts[1], CultureInfo.InvariantCulture), delay, ""));
    }

    private void ReadLatest(string file, string from, DateTimeOffset now)
    {
        if (!TryReadJson<Note>(file, out var note, out _) || note!.Name != from)
            return;
        var last = latestSeen.GetValueOrDefault(from);
        if (note.Seq < last)
        {
            if (!latestWentBack.Add($"{from}/{note.Seq}/{last}"))
                return;
            Bump("same-name-file-went-back-to-an-older-copy");
            report(new ProbeEvent(now, "latest-went-back", from, note.Seq, null, $"after {last}"));
        }
        else if (note.Seq > last)
        {
            latestSeen[from] = note.Seq;
            var delay = (now - note.WrittenUtc).TotalSeconds;
            Add("latest", delay);
            report(new ProbeEvent(now, "latest", from, note.Seq, delay, ""));
        }
    }

    private void ObserveBig(string file, DateTimeOffset now)
    {
        var fileName = Path.GetFileName(file);
        if (BigName().Match(fileName) is not { Success: true } m)
        {
            if (!(fileName.StartsWith(name + "-", StringComparison.Ordinal) && fileName.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)))
                Unexpected(Path.Combine("big", fileName), now);
            return;
        }
        var from = m.Groups["name"].Value;
        if (from == name)
            return;
        var fileSeq = long.Parse(m.Groups["seq"].Value, CultureInfo.InvariantCulture);
        var key = $"{from}/{fileSeq}";
        if (!bigFiles.TryGetValue(key, out var state))
            bigFiles[key] = state = new BigFile();
        if (state.Complete)
            return;
        var bin = Path.Combine(big, $"{from}-{fileSeq:000000}.bin");
        switch (m.Groups["ext"].Value)
        {
            case ".bin.part":
                if (!state.PartSeen)
                {
                    state.PartSeen = true;
                    Bump("large-file-seen-under-its-part-name");
                    report(new ProbeEvent(now, "big-part-seen", from, fileSeq, null, "the .part name reached this computer"));
                }
                break;
            case ".json":
                if (state.Manifest is null && TryReadJson<BigManifest>(file, out var manifest, out _) && manifest!.Name == from)
                {
                    state.Manifest = manifest;
                    report(new ProbeEvent(now, "big-manifest", from, fileSeq, (now - manifest.RenamedUtc).TotalSeconds,
                        state.BinSeenAt is null ? "manifest arrived before the file" : ""));
                    if (state.BinSeenAt is null)
                        Bump("large-file-manifest-before-the-file");
                    CheckBig(bin, from, fileSeq, state, now);
                }
                break;
            case ".bin":
                if (state.BinSeenAt is null)
                {
                    state.BinSeenAt = now;
                    var length = SafeLength(file);
                    report(new ProbeEvent(now, "big-seen", from, fileSeq, null, $"{length} bytes when first seen"));
                    if (state.Manifest is { } known && length != known.Size)
                    {
                        Bump("large-file-partial-under-its-final-name");
                        report(new ProbeEvent(now, "big-partial", from, fileSeq, null, $"{length} of {known.Size} bytes"));
                    }
                    else
                        state.FirstLength = length;
                }
                CheckBig(bin, from, fileSeq, state, now);
                break;
        }
    }

    /// <summary>Once the file and its manifest are both here and the size matches, reads it all and checks its hash.</summary>
    private void CheckBig(string bin, string from, long fileSeq, BigFile state, DateTimeOffset now)
    {
        if (state.Manifest is not { } manifest || state.BinSeenAt is null || state.Complete)
            return;
        // A first look before the manifest came can't be judged till now.
        if (state.FirstLength is { } first && first != manifest.Size)
        {
            Bump("large-file-partial-under-its-final-name");
            report(new ProbeEvent(now, "big-partial", from, fileSeq, null, $"{first} of {manifest.Size} bytes when first seen"));
        }
        state.FirstLength = null;
        var length = SafeLength(bin);
        if (length != manifest.Size)
            return;
        var started = clock();
        string? hash;
        try
        {
            using var stream = new FileStream(bin, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1024 * 1024);
            hash = Convert.ToHexStringLower(SHA256.HashData(stream));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!state.ReadFailed)
            {
                state.ReadFailed = true;
                Bump("large-file-unreadable-at-full-size");
                report(new ProbeEvent(now, "big-unreadable", from, fileSeq, null, ex.Message));
            }
            return;
        }
        var finished = clock();
        if (hash != manifest.Sha256)
        {
            if (!state.HashFailed)
            {
                state.HashFailed = true;
                Bump("large-file-wrong-content-at-full-size");
                report(new ProbeEvent(now, "big-wrong-content", from, fileSeq, null, "full size, but not what was written"));
            }
            return;
        }
        state.Complete = true;
        var delay = (finished - manifest.RenamedUtc).TotalSeconds;
        Add("big-complete", delay);
        Add("big-read", (finished - started).TotalSeconds);
        report(new ProbeEvent(finished, "big-complete", from, fileSeq, delay,
            $"read in {(finished - started).TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)}s{(state.HashFailed ? " after wrong content earlier" : "")}"));
    }

    private void Unexpected(string relative, DateTimeOffset now)
    {
        if (unexpected.Add(relative))
        {
            Bump("unexpected-files");
            report(new ProbeEvent(now, "unexpected", "", 0, null, relative));
        }
    }

    private void Add(string kind, double seconds)
    {
        if (!Delays.TryGetValue(kind, out var list))
            Delays[kind] = list = [];
        list.Add(seconds);
    }

    private void Bump(string kind) => Counts[kind] = Counts.GetValueOrDefault(kind) + 1;

    private IEnumerable<(string Path, long Seq)> OwnNotes()
    {
        foreach (var file in SafeFiles(notes))
            if (NoteFile().Match(Path.GetFileName(file)) is { Success: true } m && m.Groups["name"].Value == name)
                yield return (file, long.Parse(m.Groups["seq"].Value, CultureInfo.InvariantCulture));
    }

    /// <summary>Reads a small JSON file written by a probe; anything else (too big, half there, not JSON) is a reason, not an error.</summary>
    internal static bool TryReadJson<T>(string file, out T? value, out string? problem)
    {
        value = default;
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > MaxNoteBytes)
            {
                problem = $"{stream.Length} bytes, too large for a note";
                return false;
            }
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            return Parse(bytes, out value, out problem);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = ex.Message;
            return false;
        }
    }

    /// <summary>Reads a note or manifest from its bytes (also fuzzed).</summary>
    internal static bool Parse<T>(byte[] bytes, out T? value, out string? problem)
    {
        value = default;
        if (bytes.Length == 0)
        {
            problem = "empty";
            return false;
        }
        try
        {
            value = JsonSerializer.Deserialize<T>(bytes, NoteJson);
            if (value is null || value is Note { Name: null or "" } or Note { Seq: <= 0 } || value is BigManifest { Name: null or "" } or BigManifest { Sha256: null })
            {
                problem = "not a probe file";
                value = default;
                return false;
            }
            problem = null;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            problem = "half there or not a probe file: " + ex.Message;
            return false;
        }
    }

    private static long SafeLength(string file)
    {
        try
        {
            return new FileInfo(file).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return -1;
        }
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Tried again after the next large file.
        }
    }

    private static string[] SafeFiles(string folder) => TryList(folder, out var files) ? files : [];

    /// <summary>The files in a folder, or false when it can't be listed just now (so nothing looks deleted because of it).</summary>
    private static bool TryList(string folder, out string[] files)
    {
        try
        {
            files = Directory.GetFiles(folder);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            files = [];
            return false;
        }
    }

    private string[] SafeFolders(string folder)
    {
        try
        {
            if (!Directory.Exists(folder))
                return [];
            var expected = folder == root ? new[] { notes, big } : [];
            return [.. Directory.GetDirectories(folder).Where(d => !expected.Contains(d, StringComparer.OrdinalIgnoreCase))];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static readonly JsonSerializerOptions NoteJson = new(JsonSerializerDefaults.Web) { MaxDepth = 8 };

    internal sealed record Deletion(long Seq, DateTimeOffset Utc);

    internal sealed record Note(string Name, long Seq, DateTimeOffset WrittenUtc, Deletion[]? Deleted);

    internal sealed record BigManifest(string Name, long Seq, long Size, string Sha256, DateTimeOffset RenamedUtc);

    private sealed class BigFile
    {
        public bool PartSeen;
        public DateTimeOffset? BinSeenAt;
        public long? FirstLength;
        public BigManifest? Manifest;
        public bool ReadFailed;
        public bool HashFailed;
        public bool Complete;
    }

    [GeneratedRegex("^[A-Za-z0-9]{1,20}$")]
    private static partial Regex ValidName();

    [GeneratedRegex(@"^(?<name>[A-Za-z0-9]{1,20})-(?<seq>\d{6,18})\.json$")]
    private static partial Regex NoteFile();

    [GeneratedRegex(@"^(?<name>[A-Za-z0-9]{1,20})-latest\.json$")]
    private static partial Regex LatestFile();

    [GeneratedRegex(@"^(?<name>[A-Za-z0-9]{1,20})-(?<seq>\d{6,18})(?<ext>\.bin\.part|\.bin|\.json)$")]
    private static partial Regex BigName();
}
