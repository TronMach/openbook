using System.Globalization;
using System.IO.Compression;
using System.Text;
using OpenBook.Domain.Common;

namespace OpenBook.Domain.SalesTax;

/// <summary>What a jurisdiction in a state's files is.</summary>
public enum TaxAreaKind
{
    State,
    County,

    /// <summary>A city, town, village or township.</summary>
    Place,

    /// <summary>A transit, school, hospital or other district of its own.</summary>
    District,
}

/// <summary>One jurisdiction in a state's files, by its code there (FIPS for states, counties and places).</summary>
/// <param name="Type">The files' type of taxing authority (X12 element 1721); only districts need it.</param>
public sealed record TaxArea(TaxAreaKind Kind, string Code, string Type = "")
{
    /// <summary>How a tax rate remembers which jurisdiction it's for: "GA:C:121".</summary>
    public string Key(string state) => Kind switch
    {
        TaxAreaKind.State => $"{state}:S",
        TaxAreaKind.County => $"{state}:C:{Code}",
        TaxAreaKind.Place => $"{state}:P:{Code}",
        _ => $"{state}:D:{Type}:{Code}",
    };
}

/// <summary>A jurisdiction's general rate over a span of days, in percent.</summary>
/// <param name="Within">On sales from inside the state.</param>
/// <param name="Into">On sales shipped in from another state.</param>
public sealed record TaxAreaRate(TaxArea Area, decimal Within, decimal Into, DateOnly From, DateOnly To);

/// <summary>What applies at an address.</summary>
/// <param name="ByPlus4">Found by the ZIP+4; false when only the five-digit ZIP was used, whose rate is the lowest in it.</param>
/// <param name="Lowest">The lowest total among the ZIP's parts.</param>
/// <param name="Highest">The highest total among the ZIP's parts: more than <see cref="Lowest"/> when the ZIP alone doesn't settle it.</param>
/// <param name="ReportingCode">The code the state asks for on its return, in states that report one combined code.</param>
public sealed record TaxAreaMatch(string State, bool ByPlus4, IReadOnlyList<(TaxArea Area, decimal Percent)> Areas, decimal Lowest, decimal Highest, string? ReportingCode)
{
    public decimal Total => Areas.Sum(a => a.Percent);

    /// <summary>The ZIP has more than one rate and the address has no ZIP+4 to choose by.</summary>
    public bool NeedsPlus4 => !ByPlus4 && Lowest != Highest;
}

/// <summary>
/// A state's sales tax rates and boundaries, read from the two files Streamlined Sales Tax states publish each quarter
/// (its Technology Guide, chapter 5, read 2026-12-26): the rate of every jurisdiction, and which jurisdictions each ZIP+4
/// range and five-digit ZIP is in. Rows by street address aren't used. OpenBook ships no rates: the user downloads the
/// files and brings them in. Kept packed (<see cref="Pack"/>) as one value, since a state has up to a million rows.
/// </summary>
public sealed class TaxAreas
{
    /// <summary>The most rows read from one file, and the most kept: the largest state files are a few million rows, nearly all by street address.</summary>
    public const int MaxRows = 30_000_000;
    public const int MaxKept = 3_000_000;
    public const int MaxLineLength = 2_000;

    private readonly record struct Span(int Low, int High, DateOnly From, DateOnly To, int Set);

    private readonly List<TaxAreaRate> _rates;
    private readonly List<(string? Reporting, IReadOnlyList<TaxArea> Areas)> _sets;
    private readonly List<Span> _plus4;
    private readonly List<Span> _zips;

    private TaxAreas(string state, List<TaxAreaRate> rates, List<(string?, IReadOnlyList<TaxArea>)> sets, List<Span> plus4, List<Span> zips, int byAddress)
    {
        (State, _rates, _sets, _plus4, _zips, ByAddress) = (state, rates, sets, plus4, zips, byAddress);
    }

    /// <summary>The state's postal code.</summary>
    public string State { get; }

    /// <summary>How many of the boundary file's rows were by street address, which aren't used.</summary>
    public int ByAddress { get; }

    public int Plus4Ranges => _plus4.Count;
    public int Zips => _zips.Count;
    public IReadOnlyList<TaxAreaRate> Rates => _rates;

    /// <summary>Reads a state's two files, keeping what applies on or after <paramref name="keepFrom"/>.</summary>
    public static TaxAreas Read(TextReader rates, TextReader boundaries, DateOnly keepFrom)
    {
        ArgumentNullException.ThrowIfNull(rates);
        ArgumentNullException.ThrowIfNull(boundaries);
        var (state, rows) = ReadRates(rates, keepFrom);
        var sets = new List<(string?, IReadOnlyList<TaxArea>)>();
        var known = new Dictionary<string, int>(StringComparer.Ordinal);
        List<Span> plus4 = [], zips = [];
        var byAddress = 0;
        foreach (var (line, f) in Lines(boundaries, "boundary"))
        {
            var type = f[0].ToUpperInvariant();
            if (type == "A")
            {
                byAddress++;
                continue;
            }

            if (type is not ("4" or "Z") || f.Length < 26)
                throw NotTheFile("boundary", line);
            if (UsStates.ByFips(f[22]) != state)
                throw new DomainException("tax_areas.other_state", $"The boundary file is for {UsStates.ByFips(f[22]) ?? $"state code {f[22]}"} and the rate file for {state}. Choose the same state's two files.");
            var (from, to) = (Day(f[1], line), Day(f[2], line));
            if (to < keepFrom)
                continue;
            var areas = new List<TaxArea>();
            if (f[23] is not ("" or "00"))
                areas.Add(new TaxArea(TaxAreaKind.State, Pad(f[22], 2)));
            if (Pad(f[24], 3) is var county && county != "000")
                areas.Add(new TaxArea(TaxAreaKind.County, county));
            if (Pad(f[25], 5) is var place && place != "00000")
                areas.Add(new TaxArea(TaxAreaKind.Place, place));
            for (var i = 29; i + 2 < f.Length; i += 3)
            {
                if (f[i + 1].Length > 0 && Pad(f[i + 1], 5) is var district && district != "00000")
                    areas.Add(new TaxArea(TaxAreaKind.District, district, f[i + 2]));
            }

            var reporting = f[21].Length > 0 ? f[21] : null;
            var key = $"{reporting}|{string.Join(',', areas.Select(a => a.Key(state)))}";
            if (!known.TryGetValue(key, out var set))
            {
                known[key] = set = sets.Count;
                sets.Add((reporting, areas));
            }

            if (type == "Z")
                zips.Add(new Span(Zip(f[17], line), f[19].Length > 0 ? Zip(f[19], line) : Zip(f[17], line), from, to, set));
            else
                plus4.Add(new Span(Zip(f[17], line) * 10_000 + Extension(f[18], line), Zip(f[19].Length > 0 ? f[19] : f[17], line) * 10_000 + Extension(f[20], line), from, to, set));
            if (plus4.Count + zips.Count > MaxKept)
                throw new DomainException("tax_areas.too_big", $"The boundary file has more than {MaxKept:N0} rows by ZIP.");
        }

        if (zips.Count == 0 && plus4.Count == 0)
            throw new DomainException("tax_areas.nothing", byAddress > 0
                ? "The boundary file has only rows by street address, which OpenBook doesn't use. It needs the ones by ZIP code."
                : "The boundary file has no rows that apply now. Download this quarter's.");
        return new TaxAreas(state, rows, sets, Join(plus4), Join(zips), byAddress);
    }

    private static (string State, List<TaxAreaRate> Rates) ReadRates(TextReader reader, DateOnly keepFrom)
    {
        string? state = null;
        var rates = new List<TaxAreaRate>();
        foreach (var (line, f) in Lines(reader, "rate"))
        {
            if (f.Length < 9 || UsStates.ByFips(f[0]) is not { } row)
                throw NotTheFile("rate", line);
            state ??= row;
            if (row != state)
                throw new DomainException("tax_areas.other_state", $"The rate file has rows for {state} and {row}. Choose one state's file.");
            var (from, to) = (Day(f[7], line), Day(f[8], line));
            if (to < keepFrom)
                continue;
            var area = f[1].ToUpperInvariant() switch
            {
                "45" or "STA" => new TaxArea(TaxAreaKind.State, Pad(f[2], 2)),
                "00" or "0" or "CTY" => new TaxArea(TaxAreaKind.County, Pad(f[2], 3)),
                "01" or "02" or "03" or "04" or "05" or "06" or "07" or "08" or "09" or "1" or "2" or "3" or "4" or "5" or "6" or "7" or "8" or "9" or "CIT" => new TaxArea(TaxAreaKind.Place, Pad(f[2], 5)),
                var other => new TaxArea(TaxAreaKind.District, Pad(f[2], 5), other),
            };
            rates.Add(new TaxAreaRate(area, Percent(f[3], line), Percent(f[4], line), from, to));
            if (rates.Count > MaxKept)
                throw new DomainException("tax_areas.too_big", $"The rate file has more than {MaxKept:N0} rows.");
        }

        return state is null || rates.Count == 0 ? throw new DomainException("tax_areas.nothing", "The rate file has no rates that apply now. Download this quarter's.") : (state, rates);
    }

    /// <summary>What applies at a ZIP code on a day, or null when the state's files don't have it.</summary>
    /// <param name="zip">Five digits, or nine with or without the dash.</param>
    /// <param name="withinState">Whether the seller is in the state: a few states tax sales shipped in at another rate.</param>
    public TaxAreaMatch? Find(string? zip, DateOnly on, bool withinState)
    {
        var digits = new string([.. (zip ?? "").Where(char.IsAsciiDigit)]);
        if (digits.Length is not (5 or 9))
            return null;
        var five = int.Parse(digits.AsSpan(0, 5), CultureInfo.InvariantCulture);
        var parts = Covering(_plus4, five * 10_000, five * 10_000 + 9_999, on).ToList();
        var totals = parts.Select(s => Total(s.Set, on, withinState)).Distinct().ToList();
        var nine = digits.Length == 9 ? int.Parse(digits, CultureInfo.InvariantCulture) : -1;
        var exact = parts.Where(s => s.Low <= nine && s.High >= nine).Select(s => (int?)s.Set).FirstOrDefault();
        int? Lowest(IEnumerable<Span> spans) => spans.Select(s => (int?)s.Set).MinBy(set => Total(set!.Value, on, withinState));
        if ((exact ?? Lowest(Covering(_zips, five, five, on)) ?? Lowest(parts)) is not { } found)
            return null;
        var areas = Charged(found, on, withinState);
        var total = areas.Sum(a => a.Percent);
        return new TaxAreaMatch(State, exact is not null, areas, totals.Append(total).Min(), totals.Append(total).Max(), _sets[found].Reporting);
    }

    /// <summary>A jurisdiction's percent on a day and from which day it holds; null when it has none then.</summary>
    public (decimal Percent, DateOnly From)? RateOn(TaxArea area, DateOnly on, bool withinState)
    {
        ArgumentNullException.ThrowIfNull(area);
        var rate = Of(area).Where(r => r.From <= on && r.To >= on).MaxBy(r => r.From);
        return rate is null ? null : (withinState ? rate.Within : rate.Into, rate.From);
    }

    /// <summary>The jurisdiction's percents that start after a day, in order.</summary>
    public IReadOnlyList<(DateOnly From, decimal Percent)> Coming(TaxArea area, DateOnly after, bool withinState) =>
        [.. Of(area).Where(r => r.From > after).OrderBy(r => r.From).Select(r => (r.From, withinState ? r.Within : r.Into))];

    /// <summary>The jurisdiction a tax rate's key names, when these files have it.</summary>
    public TaxArea? Area(string key) => _rates.Select(r => r.Area).FirstOrDefault(a => a.Key(State) == key);

    private IEnumerable<TaxAreaRate> Of(TaxArea area) =>
        _byKey.Value.TryGetValue(area.Key(State), out var rates) ? rates
            // A district's type can be written another way in the two files; its code is its own in the state.
            : area.Kind == TaxAreaKind.District ? _rates.Where(r => r.Area.Kind == TaxAreaKind.District && r.Area.Code == area.Code) : [];

    private Lazy<Dictionary<string, List<TaxAreaRate>>> _byKey => _keys ??= new(() => _rates.GroupBy(r => r.Area.Key(State)).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal));

    private Lazy<Dictionary<string, List<TaxAreaRate>>>? _keys;

    private List<(TaxArea Area, decimal Percent)> Charged(int set, DateOnly on, bool withinState) =>
        [.. _sets[set].Areas.Select(a => (Area: a, Percent: RateOn(a, on, withinState)?.Percent ?? 0m)).Where(a => a.Percent > 0m)];

    private decimal Total(int set, DateOnly on, bool withinState) => Charged(set, on, withinState).Sum(a => a.Percent);

    /// <summary>The spans that touch a range and hold on a day. They're sorted by their low end; one state's overlap little.</summary>
    private static IEnumerable<Span> Covering(List<Span> spans, int low, int high, DateOnly on)
    {
        var (a, b) = (0, spans.Count);
        while (a < b)
        {
            var middle = (a + b) / 2;
            if (spans[middle].Low <= high)
                a = middle + 1;
            else
                b = middle;
        }

        // Back from the last that starts in time; a span is at most one ZIP wide for ZIP+4, a run of ZIPs otherwise.
        for (var i = a - 1; i >= 0 && spans[i].Low >= low - 1_000_000; i--)
        {
            if (spans[i].High >= low && spans[i].From <= on && spans[i].To >= on)
                yield return spans[i];
        }
    }

    /// <summary>Sorted, with neighbours in the same jurisdictions over the same days made one.</summary>
    private static List<Span> Join(List<Span> spans)
    {
        var joined = new List<Span>();
        foreach (var run in spans.GroupBy(s => (s.Set, s.From, s.To)))
        {
            Span? open = null;
            foreach (var next in run.OrderBy(s => s.Low))
            {
                if (open is { } o && next.Low <= o.High + 1 && next.High / 10_000 == o.Low / 10_000)
                    open = o with { High = Math.Max(o.High, next.High) };
                else
                {
                    if (open is { } done)
                        joined.Add(done);
                    open = next;
                }
            }

            if (open is { } last)
                joined.Add(last);
        }

        joined.Sort((x, y) => x.Low.CompareTo(y.Low));
        return joined;
    }

    /// <summary>The whole table in a few bytes a row, for the database.</summary>
    public byte[] Pack()
    {
        using var memory = new MemoryStream();
        using (var writer = new StreamWriter(new GZipStream(memory, CompressionLevel.Optimal), new UTF8Encoding(false)))
        {
            string D(DateOnly d) => d.DayNumber.ToString(CultureInfo.InvariantCulture);
            writer.WriteLine(FormattableString.Invariant($"1|{State}|{ByAddress}"));
            foreach (var r in _rates)
                writer.WriteLine(FormattableString.Invariant($"R|{(int)r.Area.Kind}|{r.Area.Code}|{r.Area.Type}|{r.Within}|{r.Into}|{D(r.From)}|{D(r.To)}"));
            foreach (var (reporting, areas) in _sets)
                writer.WriteLine($"S|{reporting}|{string.Join(',', areas.Select(a => $"{(int)a.Kind}:{a.Code}:{a.Type}"))}");
            foreach (var (mark, spans) in new[] { ('4', _plus4), ('Z', _zips) })
            {
                foreach (var s in spans)
                    writer.WriteLine(FormattableString.Invariant($"{mark}|{s.Low}|{s.High}|{D(s.From)}|{D(s.To)}|{s.Set}"));
            }
        }

        return memory.ToArray();
    }

    /// <summary>Reads back what <see cref="Pack"/> wrote.</summary>
    public static TaxAreas Unpack(byte[] packed)
    {
        ArgumentNullException.ThrowIfNull(packed);
        using var reader = new StreamReader(new GZipStream(new MemoryStream(packed), CompressionMode.Decompress), Encoding.UTF8);
        static int N(string text) => int.Parse(text, CultureInfo.InvariantCulture);
        static decimal P(string text) => decimal.Parse(text, CultureInfo.InvariantCulture);
        static DateOnly D(string text) => DateOnly.FromDayNumber(N(text));
        var head = (reader.ReadLine() ?? "").Split('|');
        if (head is not ["1", _, _])
            throw new InvalidOperationException("Sales tax areas were kept in a layout this version doesn't know.");
        var rates = new List<TaxAreaRate>();
        var sets = new List<(string?, IReadOnlyList<TaxArea>)>();
        List<Span> plus4 = [], zips = [];
        while (reader.ReadLine() is { } line)
        {
            var f = line.Split('|');
            switch (f[0])
            {
                case "R":
                    rates.Add(new TaxAreaRate(new TaxArea((TaxAreaKind)N(f[1]), f[2], f[3]), P(f[4]), P(f[5]), D(f[6]), D(f[7])));
                    break;
                case "S":
                    sets.Add((f[1].Length > 0 ? f[1] : null, [.. f[2].Split(',', StringSplitOptions.RemoveEmptyEntries).Select(a => a.Split(':')).Select(a => new TaxArea((TaxAreaKind)N(a[0]), a[1], a[2]))]));
                    break;
                default:
                    (f[0] == "4" ? plus4 : zips).Add(new Span(N(f[1]), N(f[2]), D(f[3]), D(f[4]), N(f[5])));
                    break;
            }
        }

        return new TaxAreas(head[1], rates, sets, plus4, zips, N(head[2]));
    }

    private static IEnumerable<(int Line, string[] Fields)> Lines(TextReader reader, string which)
    {
        var number = 0;
        while (reader.ReadLine() is { } line)
        {
            if (++number > MaxRows || line.Length > MaxLineLength)
                throw new DomainException("tax_areas.too_big", $"The {which} file is bigger than any state's. Check that it's the right file.");
            if (line.Trim(',', ' ', '\u001a').Length == 0)
                continue;
            var fields = line.Split(',');
            for (var i = 0; i < fields.Length; i++)
                fields[i] = fields[i].Trim().Trim('"').Trim();
            // Some files start with the column names.
            if (number == 1 && fields.Length >= 9 && fields[0].Length > 2 && !fields[0].All(char.IsAsciiDigit))
                continue;
            yield return (number, fields);
        }
    }

    private static DomainException NotTheFile(string which, int line) =>
        new("tax_areas.not_the_file", $"Line {line:N0} isn't laid out like a state's {which} file. Choose the {which} file (its name has {(which == "rate" ? "an R" : "a B")} after the state, like GA{(which == "rate" ? "R" : "B")}2027Q1), as a CSV or in its zip.");

    private static string Pad(string code, int length) => code.Length == 0 ? new string('0', length) : code.Length <= 10 ? code.PadLeft(length, '0') : throw new DomainException("tax_areas.code", $"The code {code[..10]}… is too long.");

    private static DateOnly Day(string text, int line) =>
        DateOnly.TryParseExact(text, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : throw new DomainException("tax_areas.date", $"Line {line:N0}: a date should be eight figures, year first.");

    private static int Zip(string text, int line) =>
        text.Length <= 5 && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var zip) ? zip : throw new DomainException("tax_areas.zip", $"Line {line:N0}: a ZIP code should be five figures.");

    private static int Extension(string text, int line) =>
        text.Length == 0 ? 0 : text.Length <= 4 && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var ext) ? ext : throw new DomainException("tax_areas.zip", $"Line {line:N0}: a ZIP+4 ends in four figures.");

    private static decimal Percent(string text, int line) =>
        decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var rate) && rate is >= 0m and < 1m
            ? decimal.Round(rate * 100m, TaxRate.Precision, MidpointRounding.AwayFromZero)
            : throw new DomainException("tax_areas.rate", $"Line {line:N0}: a rate should be a fraction, like 0.0400 for 4%.");
}

/// <summary>One state's sales tax files as brought in, packed; bringing in a newer quarter's replaces them.</summary>
public sealed class TaxAreaFile
{
    public const int MaxFileNameLength = 200;

    private TaxAreaFile()
    {
        (State, RateFileName, BoundaryFileName, ImportedBy, Packed) = ("", "", "", "", []);
    }

    public Guid Id { get; private set; }

    /// <summary>The state's postal code; one row a state.</summary>
    public string State { get; private set; }

    public string RateFileName { get; private set; }
    public string BoundaryFileName { get; private set; }

    /// <summary>The first day of the quarter the files are for, from the rate file's name (GAR2027Q1DEC10), else the day they were brought in.</summary>
    public DateOnly QuarterFrom { get; private set; }

    public DateTimeOffset ImportedAt { get; private set; }
    public string ImportedBy { get; private set; }
    public byte[] Packed { get; private set; }

    public static TaxAreaFile Create(string state) => new() { Id = Guid.CreateVersion7(), State = state };

    public void Replace(TaxAreas areas, string rateFileName, string boundaryFileName, DateOnly today, DateTimeOffset now, string actor)
    {
        ArgumentNullException.ThrowIfNull(areas);
        if (areas.State != State)
            throw new DomainException("tax_areas.other_state", $"Those files are for {areas.State}.");
        static string Name(string name) => name.Length <= MaxFileNameLength ? name : name[..MaxFileNameLength];
        (RateFileName, BoundaryFileName, QuarterFrom) = (Name(rateFileName), Name(boundaryFileName), Quarter(rateFileName) ?? QuarterStart(today));
        (ImportedAt, ImportedBy, Packed) = (now.ToUniversalTime(), actor, areas.Pack());
    }

    /// <summary>The first day of a day's quarter.</summary>
    public static DateOnly QuarterStart(DateOnly day) => new(day.Year, (day.Month - 1) / 3 * 3 + 1, 1);

    private static DateOnly? Quarter(string name)
    {
        var at = name.IndexOf('Q', StringComparison.OrdinalIgnoreCase);
        return at >= 4 && at + 1 < name.Length && name[at + 1] is >= '1' and <= '4' && int.TryParse(name.AsSpan(at - 4, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var year) && year is > 2000 and < 2100
            ? new DateOnly(year, (name[at + 1] - '1') * 3 + 1, 1) : null;
    }
}
