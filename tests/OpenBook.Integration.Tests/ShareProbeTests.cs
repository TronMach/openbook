using System.Security.Cryptography;
using System.Text.Json;
using OpenBook.Web.Cli;

namespace OpenBook.Integration.Tests;

/// <summary>
/// <c>share-probe</c>, the measuring tool for the Google Drive check-out plan (M0): two probes on one folder stand in for two
/// computers on one shared Drive folder, with a clock each test moves by hand.
/// </summary>
public sealed class ShareProbeTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("openbook-probe-test-").FullName;
    private DateTimeOffset now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
    private readonly List<ProbeEvent> seenByB = [];

    public void Dispose() => Directory.Delete(folder, recursive: true);

    private ShareProbe Probe(string name, List<ProbeEvent>? events = null)
    {
        var probe = new ShareProbe(folder, name, () => now, e => events?.Add(e));
        probe.Prepare();
        return probe;
    }

    private string Notes => Path.Combine(folder, ShareProbe.FolderName, "notes");

    private string Big => Path.Combine(folder, ShareProbe.FolderName, "big");

    [Fact]
    public void Notes_are_seen_with_their_delay_and_deletions_are_seen_too()
    {
        var a = Probe("A");
        var b = Probe("B", seenByB);

        a.WriteNote();
        now = now.AddSeconds(3);
        b.Observe();
        Assert.Equal([3.0], b.Delays["note"]);
        Assert.Equal([3.0], b.Delays["latest"]);

        // A keeps its last five notes: the sixth and seventh delete the first two, and the note after each says when.
        for (var i = 0; i < 7; i++)
        {
            now = now.AddSeconds(10);
            a.WriteNote();
            now = now.AddSeconds(2);
            b.Observe();
        }

        Assert.Equal(8, b.Delays["note"].Count);
        Assert.Equal(2, b.Delays["deleted"].Count);
        Assert.All(b.Delays["deleted"], d => Assert.Equal(2.0, d));
        Assert.Contains(seenByB, e => e.Kind == "deleted" && e.From == "A" && e.Seq == 1);
        Assert.Equal(ShareProbe.NotesKept, Directory.GetFiles(Notes, "A-0*.json").Length);
        Assert.Empty(b.Counts);
        Assert.Contains("Nothing odd seen.", b.Summary());
    }

    [Fact]
    public void Notes_never_seen_half_there_or_out_of_order_are_counted()
    {
        var a = Probe("A");
        var b = Probe("B", seenByB);

        a.WriteNote();
        b.Observe();
        a.WriteNote();
        a.WriteNote();
        File.Delete(Path.Combine(Notes, "A-000002.json"));
        b.Observe();

        // A note that reaches this side with nothing in it yet, then fills in.
        File.WriteAllText(Path.Combine(Notes, "A-000009.json"), "{\"name\":\"A\",\"se");
        b.Observe();
        Assert.Equal(1, b.Counts["note-unreadable-when-first-seen"]);
        File.WriteAllText(Path.Combine(Notes, "A-000009.json"), JsonSerializer.Serialize(new { name = "A", seq = 9, writtenUtc = now }));
        b.Observe();
        File.WriteAllText(Path.Combine(Notes, "A-000005.json"), JsonSerializer.Serialize(new { name = "A", seq = 5, writtenUtc = now }));
        b.Observe();

        Assert.Equal(1, b.Counts["notes-arrived-after-a-later-one"]);
        Assert.Contains(seenByB, e => e.Kind == "note" && e.Seq == 9 && e.Detail == "readable now");
        // Seen 1, 3, 5 and 9: 2, 4, 6, 7 and 8 never came.
        Assert.Contains("notes-never-seen: 5", b.Summary());
    }

    [Fact]
    public void A_same_name_file_going_back_and_drives_own_files_are_reported()
    {
        var a = Probe("A");
        var b = Probe("B", seenByB);
        a.WriteNote();
        var first = File.ReadAllBytes(Path.Combine(Notes, "A-latest.json"));
        a.WriteNote();
        b.Observe();

        // Drive put the older copy back, and kept a conflict copy beside it.
        File.WriteAllBytes(Path.Combine(Notes, "A-latest.json"), first);
        File.WriteAllBytes(Path.Combine(Notes, "A-latest (1).json"), first);
        Directory.CreateDirectory(Path.Combine(folder, ShareProbe.FolderName, ".tmp.drivedownload"));
        b.Observe();
        b.Observe();

        Assert.Equal(1, b.Counts["same-name-file-went-back-to-an-older-copy"]);
        Assert.Equal(2, b.Counts["unexpected-files"]);
        Assert.Contains(seenByB, e => e.Kind == "unexpected" && e.Detail.EndsWith("A-latest (1).json", StringComparison.Ordinal));
    }

    [Fact]
    public void A_large_file_partial_under_its_final_name_is_caught_then_checked_when_whole()
    {
        var a = Probe("A");
        var b = Probe("B", seenByB);
        a.WriteBig(1);
        var bin = Path.Combine(Big, "A-000001.bin");
        var whole = File.ReadAllBytes(bin);
        var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(Big, "A-000001.json"))).RootElement;
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(whole)), manifest.GetProperty("sha256").GetString());
        Assert.False(File.Exists(bin + ".part"));

        // What the other computer might see while Drive is still bringing it down: half of it, under the final name.
        File.WriteAllBytes(bin, whole[..(whole.Length / 2)]);
        File.WriteAllBytes(bin + ".part", []);
        now = now.AddSeconds(20);
        b.Observe();
        Assert.Equal(1, b.Counts["large-file-partial-under-its-final-name"]);
        Assert.Equal(1, b.Counts["large-file-seen-under-its-part-name"]);
        Assert.False(b.Delays.ContainsKey("big-complete"));

        // Full size but different bytes, then the right ones.
        File.WriteAllBytes(bin, new byte[whole.Length]);
        b.Observe();
        Assert.Equal(1, b.Counts["large-file-wrong-content-at-full-size"]);
        File.WriteAllBytes(bin, whole);
        now = now.AddSeconds(5);
        b.Observe();
        Assert.Equal([25.0], b.Delays["big-complete"]);

        // Each side keeps its last two.
        a.WriteBig(1);
        a.WriteBig(1);
        Assert.Equal(["A-000002.bin", "A-000002.json", "A-000003.bin", "A-000003.json"],
            Directory.GetFiles(Big, "A-*").Select(f => Path.GetFileName(f)).Where(f => !f.EndsWith(".part", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_probe_carries_on_numbering_after_a_restart_and_refuses_odd_names()
    {
        var a = Probe("A");
        a.WriteNote();
        a.WriteNote();
        var again = Probe("A");
        again.WriteNote();
        Assert.True(File.Exists(Path.Combine(Notes, "A-000003.json")));

        Assert.Throws<ArgumentException>(() => new ShareProbe(folder, "../x", () => now, _ => { }));
        Assert.False(ShareProbe.Parse<ShareProbe.Note>("{\"name\":\"\",\"seq\":1}"u8.ToArray(), out _, out _));
        Assert.False(ShareProbe.Parse<ShareProbe.Note>("[]"u8.ToArray(), out _, out _));
    }

    [Fact]
    public async Task Two_commands_on_one_folder_see_each_others_notes()
    {
        Assert.Equal(2, await ShareProbeCommand.RunAsync(["share-probe", folder]));
        Assert.Equal(2, await ShareProbeCommand.RunAsync(["share-probe", folder, "--name", "A", "--every", "0"]));

        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(7));
        using var outA = new StringWriter();
        using var outB = new StringWriter();
        var log = Path.Combine(folder, "b.csv");
        var runs = await Task.WhenAll(
            ShareProbeCommand.RunAsync(["share-probe", folder, "--name", "A", "--every", "1", "--big", "0"], outA, stop.Token),
            ShareProbeCommand.RunAsync(["share-probe", folder, "--name", "B", "--every", "1", "--big", "0", "--log", log], outB, stop.Token));

        Assert.Equal([0, 0], runs);
        Assert.Contains(" note ", outA.ToString(), StringComparison.Ordinal);
        Assert.Contains("A #1", outB.ToString(), StringComparison.Ordinal);
        Assert.Contains("share-probe B: what this computer saw", outB.ToString(), StringComparison.Ordinal);
        Assert.StartsWith("at_utc,kind,from,seq,delay_seconds,detail", await File.ReadAllTextAsync(log), StringComparison.Ordinal);
    }
}
