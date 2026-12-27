using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using OpenBook.Domain.Common;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Filters;
using UglyToad.PdfPig.Outline.Destinations;
using UglyToad.PdfPig.Parser.Parts;
using UglyToad.PdfPig.Tokenization.Scanner;
using UglyToad.PdfPig.Tokens;

namespace OpenBook.Infrastructure.Documents;

/// <summary>A PDF that would unpack to more than <see cref="UploadedPdf"/> takes.</summary>
public sealed class PdfTooLargeException() : DomainException("pdf.too_large",
    "This PDF unpacks to far more than a document of its kind holds, so OpenBook doesn't read it. Print the pages you need to a new PDF and use that, or type it in.");

/// <summary>
/// An uploaded (or mailed in) PDF, opened with limits on what it may unpack to. A PDF packs its content, and a page can draw
/// the same piece any number of times, so a file of a few kilobytes can ask for gigabytes of memory. Every reader of
/// people's PDFs opens them here; past a limit it's <see cref="PdfTooLargeException"/>, before the memory is taken.
/// </summary>
public sealed class UploadedPdf : IDisposable
{
    /// <summary>What a file's pages, fonts and tables may unpack to together; its pictures are counted apart.</summary>
    public const int MaxUnpackedBytes = 24 * 1024 * 1024;

    /// <summary>What one page's drawing may come to, pieces drawn again counted again: each step becomes an object in memory.</summary>
    public const int MaxPageBytes = 8 * 1024 * 1024;

    /// <summary>The letters on one page (a dense one has about ten thousand); each takes some 300 bytes.</summary>
    public const int MaxPageLetters = 250_000;

    /// <summary>One picture: 60 million dots in color (a page scanned at 600 dpi is about 35 million), as much as any reader looks at.</summary>
    public const int MaxPictureBytes = 181_000_000;

    /// <summary>All of a file's pictures that are looked at, one after another.</summary>
    public const long MaxPicturesBytes = 1536L * 1024 * 1024;

    private readonly PdfDocument _document;
    private readonly Limits _limits;

    private UploadedPdf(PdfDocument document, Limits limits)
    {
        (_document, _limits) = (document, limits);
        document.AddPageFactory(new Scale(document));
    }

    public int NumberOfPages => _document.NumberOfPages;

    public static UploadedPdf Open(byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var limits = new Limits();
        return limits.Within(() => new UploadedPdf(PdfDocument.Open(content, new ParsingOptions { FilterProvider = limits }), limits));
    }

    /// <summary>A page, weighed before it's drawn.</summary>
    public Page GetPage(int number)
    {
        var weight = _limits.Within(() => _document.GetPage<PageWeight>(number), Counted.Weighing);
        if (weight.Bytes > MaxPageBytes || weight.Letters > MaxPageLetters)
            throw new PdfTooLargeException();
        return _limits.Within(() => _document.GetPage(number));
    }

    /// <summary>The first pages, one at a time.</summary>
    public IEnumerable<Page> GetPages(int max) => Enumerable.Range(1, Math.Min(max, NumberOfPages)).Select(GetPage);

    /// <summary>What <paramref name="read"/> makes of a picture on a page; null when it unpacks to more than one may.</summary>
    public T? Picture<T>(Func<T?> read)
        where T : class
    {
        try
        {
            return _limits.Within(read, Counted.Pictures);
        }
        catch (PdfTooLargeException)
        {
            return null;
        }
    }

    public void Dispose() => _document.Dispose();

    /// <summary>
    /// Refuses a file whose own tables (its cross-reference and object streams) unpack to too much, for PDFsharp, which
    /// unpacks them all on opening and takes no limit. Pages are taken out by it as they are, still packed.
    /// </summary>
    public static void CheckTables(byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        ReadOnlySpan<byte> all = content;
        var total = 0L;
        for (var at = 0; all[at..].IndexOf("stream"u8) is >= 0 and var found; at += found + 6)
        {
            var start = at + found;
            if (start >= 3 && all[(start - 3)..start].SequenceEqual("end"u8))
                continue;
            // Which kind it is stands in the dictionary just before it.
            var before = all[Math.Max(0, start - 4096)..start];
            var dictionary = WithoutCodes(before[(before.LastIndexOf("obj"u8) + 1)..]);
            if (!dictionary.Contains("ObjStm", StringComparison.Ordinal) && !dictionary.Contains("XRef", StringComparison.Ordinal))
                continue;
            if (!dictionary.Contains("Filter", StringComparison.Ordinal))
                continue;
            // Tables are packed one way, once, by everything that writes PDFs; twice is somebody hiding their size.
            if (dictionary.Split("Decode").Length - dictionary.Split("DecodeParms").Length != 1 || !dictionary.Contains("FlateDecode", StringComparison.Ordinal))
                throw new PdfTooLargeException();
            var data = start + 6;
            data += all[data..].StartsWith("\r\n"u8) ? 2 : all[data..].StartsWith("\n"u8) || all[data..].StartsWith("\r"u8) ? 1 : 0;
            total += Unpacked.Flate(new ArraySegment<byte>(content, data, content.Length - data), MaxUnpackedBytes - total);
            if (total > MaxUnpackedBytes)
                throw new PdfTooLargeException();
        }
    }

    /// <summary>A PDF's text with the letters its names spell as codes (<c>#4F</c>) put in.</summary>
    private static string WithoutCodes(ReadOnlySpan<byte> written)
    {
        var text = new StringBuilder(written.Length);
        for (var i = 0; i < written.Length; i++)
        {
            if (written[i] == '#' && i + 2 < written.Length && char.IsAsciiHexDigit((char)written[i + 1]) && char.IsAsciiHexDigit((char)written[i + 2]))
            {
                text.Append((char)Convert.ToByte(Encoding.ASCII.GetString(written.Slice(i + 1, 2)), 16));
                i += 2;
            }
            else
            {
                text.Append((char)written[i]);
            }
        }

        return text.ToString();
    }

    private enum Counted
    {
        Reading,
        Weighing,
        Pictures,
    }

    private sealed record PageWeight(long Bytes, long Letters);

    /// <summary>
    /// Works out what drawing a page comes to without drawing it: the size of its content and the letters in it, and of
    /// each piece (form) it draws every time it's drawn, however deep.
    /// </summary>
    private sealed class Scale(PdfDocument document) : IPageFactory<PageWeight>
    {
        private static readonly PageWeight TooMuch = new(MaxPageBytes + 1L, MaxPageLetters + 1L);
        private static readonly PageWeight Nothing = new(0, 0);
        private const int MaxPieces = 5000;

        // Pieces weighed already, unless what they draw depends on where they're drawn; and those being weighed now.
        private readonly Dictionary<IndirectReference, PageWeight> _weighed = [];
        private readonly HashSet<IndirectReference> _open = [];
        private bool _looksOutside;
        private int _pieces;

        private IPdfTokenScanner Scanner => document.Structure.TokenScanner;

        public PageWeight Create(int number, DictionaryToken dictionary, PageTreeMembers pageTreeMembers, NamedDestinations annotationProvider)
        {
            _pieces = 0;
            if (!dictionary.TryGet(NameToken.Contents, out var contents))
                return Nothing;
            var streams = DirectObjectFinder.TryGet(contents, Scanner, out ArrayToken? array)
                ? array!.Data.Select(Stream).ToList()
                : [Stream(contents)];
            // What a page can draw is listed on it, or higher up in the file's tree of pages.
            var lists = new List<DictionaryToken>();
            for (var (at, depth) = (dictionary, 0); at is not null && depth < 100; depth++)
            {
                if (Pieces(at) is { } list)
                    lists.Add(list);
                at = at.TryGet(NameToken.Parent, Scanner, out DictionaryToken? parent) ? parent : null;
            }

            return Weigh([.. streams.OfType<StreamToken>().Select(Unpack)], lists);
        }

        private StreamToken? Stream(IToken token) => DirectObjectFinder.TryGet(token, Scanner, out StreamToken? stream) ? stream : null;

        /// <summary>What a stream holds; nothing when it's damaged, as PdfPig itself then goes on without it.</summary>
        private Memory<byte> Unpack(StreamToken stream)
        {
            try
            {
                return stream.Decode(document.Structure.FilterProvider, Scanner);
            }
            catch (Exception ex) when (ex is not PdfTooLargeException and not OutOfMemoryException)
            {
                return default;
            }
        }

        private DictionaryToken? Pieces(DictionaryToken of) =>
            of.TryGet(NameToken.Resources, Scanner, out DictionaryToken? resources) && resources is not null
            && resources.TryGet(NameToken.Xobject, Scanner, out DictionaryToken? pieces) ? pieces : null;

        /// <param name="contents">What's drawn, one after another.</param>
        /// <param name="lists">The named pieces it can draw, the nearest list first.</param>
        private PageWeight Weigh(IReadOnlyList<Memory<byte>> contents, IReadOnlyList<DictionaryToken> lists)
        {
            long bytes = 0, letters = 0;
            foreach (var content in contents)
            {
                bytes += content.Length;
                var drawn = new Dictionary<string, int>(StringComparer.Ordinal);
                letters += Letters(content.Span, drawn);
                foreach (var (name, times) in drawn)
                {
                    var piece = Piece(name, lists);
                    bytes += piece.Bytes * times;
                    letters += piece.Letters * times;
                    if (bytes > MaxPageBytes || letters > MaxPageLetters)
                        return TooMuch;
                }
            }

            return new PageWeight(bytes, letters);
        }

        private PageWeight Piece(string name, IReadOnlyList<DictionaryToken> lists)
        {
            var key = NameToken.Create(name);
            var place = 0;
            IToken? token = null;
            while (place < lists.Count && !lists[place].TryGet(key, out token))
                place++;
            // A name in letters we may read otherwise than PdfPig does: no telling what it draws.
            if (token is null)
                return name.All(char.IsAscii) ? Nothing : TooMuch;
            _looksOutside |= place > 0;
            if (token is not IndirectReferenceToken { Data: var reference } || Stream(token) is not { } stream
                || !stream.StreamDictionary.TryGet(NameToken.Subtype, Scanner, out NameToken? kind) || kind != NameToken.Form)
                return Nothing;
            if (_weighed.TryGetValue(reference, out var known))
                return known;
            // A piece that draws itself never ends, and no program writes one.
            if (++_pieces > MaxPieces || !_open.Add(reference))
                return TooMuch;
            var before = _looksOutside;
            _looksOutside = false;
            var weight = Weigh([Unpack(stream)], Pieces(stream.StreamDictionary) is { } own ? [own, .. lists] : lists);
            if (!_looksOutside && Pieces(stream.StreamDictionary) is not null)
                _weighed[reference] = weight;
            _looksOutside |= before;
            _open.Remove(reference);
            return weight;
        }

        /// <summary>
        /// The most letters a content stream can show (the bytes of its texts; what's in a small picture inside it counts
        /// too, since where one ends is anyone's guess), and how often it draws each named piece.
        /// </summary>
        private static long Letters(ReadOnlySpan<byte> content, Dictionary<string, int> drawn)
        {
            var letters = 0L;
            string? name = null;
            var i = 0;
            while (i < content.Length)
            {
                var c = content[i];
                if (c == '%')
                {
                    var end = content[i..].IndexOfAny((byte)'\r', (byte)'\n');
                    i = end < 0 ? content.Length : i + end;
                }
                else if (c == '(')
                {
                    // Every byte up to the bracket that closes it, which the count starts without.
                    var depth = 1;
                    letters--;
                    for (i++; i < content.Length && depth > 0; i++, letters++)
                    {
                        if (content[i] == '\\')
                            i++;
                        else if (content[i] == '(')
                            depth++;
                        else if (content[i] == ')')
                            depth--;
                    }
                }
                else if (c == '<' && i + 1 < content.Length && content[i + 1] != '<')
                {
                    var end = content[i..].IndexOf((byte)'>');
                    var length = end < 0 ? content.Length - i : end;
                    letters += (length + 1) / 2;
                    i += length;
                }
                else if (c == '/' || IsRegular(c))
                {
                    var start = i++;
                    while (i < content.Length && IsRegular(content[i]))
                        i++;
                    var word = content[start..i];
                    if (c == '/')
                    {
                        name = WithoutCodes(word[1..]);
                    }
                    else if (word.SequenceEqual("Do"u8) && name is not null)
                    {
                        drawn[name] = drawn.GetValueOrDefault(name) + 1;
                    }
                    else if (word.SequenceEqual("ID"u8))
                    {
                        var end = content[i..].IndexOf("EI"u8);
                        var length = end < 0 ? content.Length - i : end;
                        letters += length;
                        i += length;
                    }
                }
                else
                {
                    i += c == '<' ? 2 : 1;
                }
            }

            return letters;
        }

        private static bool IsRegular(byte c) => c > ' ' && c is not ((byte)'(' or (byte)')' or (byte)'<' or (byte)'>' or (byte)'[' or (byte)']' or (byte)'{' or (byte)'}' or (byte)'/' or (byte)'%');
    }

    /// <summary>PdfPig's own filters, each asked first how much it would unpack to.</summary>
    private sealed class Limits : IFilterProvider
    {
        private readonly long[] _left = [MaxUnpackedBytes, MaxUnpackedBytes, MaxPicturesBytes];
        private Counted _now;
        private bool _tooLarge;

        /// <summary>Runs a part of the reading; past the limit it's refused, also where PdfPig went on without the part that was too large.</summary>
        public T Within<T>(Func<T> read, Counted counted = Counted.Reading)
        {
            (var before, _now, _tooLarge) = (_now, counted, false);
            try
            {
                var result = read();
                return _tooLarge ? throw new PdfTooLargeException() : result;
            }
            catch (Exception ex) when (_tooLarge && ex is not PdfTooLargeException)
            {
                throw new PdfTooLargeException();
            }
            finally
            {
                _now = before;
            }
        }

        public IReadOnlyList<IFilter> GetFilters(DictionaryToken dictionary) => Limited(DefaultFilterProvider.Instance.GetFilters(dictionary));

        public IReadOnlyList<IFilter> GetNamedFilters(IReadOnlyList<NameToken> names) => Limited(DefaultFilterProvider.Instance.GetNamedFilters(names));

        public IReadOnlyList<IFilter> GetAllFilters() => Limited(DefaultFilterProvider.Instance.GetAllFilters());

        private IFilter[] Limited(IReadOnlyList<IFilter> filters) => [.. filters.Select(f => new LimitedFilter(f, this))];

        private sealed class LimitedFilter(IFilter filter, Limits limits) : IFilter
        {
            public bool IsSupported => filter.IsSupported;

            public Memory<byte> Decode(Memory<byte> input, DictionaryToken streamDictionary, IFilterProvider filterProvider, int filterIndex)
            {
                var left = limits._left[(int)limits._now];
                var most = limits._now == Counted.Pictures ? Math.Min(left, MaxPictureBytes) : left;
                if (limits._tooLarge || Unpacked.By(filter, input, streamDictionary, most) > most)
                {
                    limits._tooLarge = true;
                    throw new PdfTooLargeException();
                }

                var output = filter.Decode(input, streamDictionary, filterProvider, filterIndex);
                limits._left[(int)limits._now] -= output.Length;
                return output;
            }
        }
    }

    /// <summary>How much packed data comes to, counted without keeping it, and no further than just past <c>most</c>.</summary>
    private static class Unpacked
    {
        public static long By(IFilter filter, Memory<byte> input, DictionaryToken dictionary, long most) => filter switch
        {
            FlateFilter => Math.Max(Flate(MemoryMarshal.TryGetArray<byte>(input, out var data) ? data : new(input.ToArray()), most), Rows(dictionary)),
            LzwFilter => Math.Max(Lzw(input.Span, most), Rows(dictionary)),
            RunLengthFilter => RunLength(input.Span),
            CcittFaxDecodeFilter => Fax(dictionary),
            // The text filters write four bytes for a letter at most.
            _ => input.Length * 4L,
        };

        /// <summary>Usually with zlib's two bytes before it; damaged files leave them out.</summary>
        public static long Flate(ArraySegment<byte> data, long most) =>
            data.Count < 3 ? 0 : Math.Max(Inflate(data[2..], most), Inflate(data, most));

        private static long Inflate(ArraySegment<byte> data, long most)
        {
            var total = 0L;
            var buffer = new byte[64 * 1024];
            try
            {
                using var inflate = new DeflateStream(new MemoryStream(data.Array!, data.Offset, data.Count), CompressionMode.Decompress);
                int read;
                while (total <= most && (read = inflate.Read(buffer)) > 0)
                    total += read;
            }
            catch (InvalidDataException)
            {
                // Damaged from here on: what came out before still counts.
            }

            return total;
        }

        /// <summary>The length of each code's text is all that's needed to know how long the whole comes to.</summary>
        private static long Lzw(ReadOnlySpan<byte> input, long most)
        {
            var lengths = new int[4097];
            Array.Fill(lengths, 1, 0, 256);
            int next = 258, width = 9, bits = 0, held = 0, previous = -1;
            var total = 0L;
            foreach (var b in input)
            {
                held = (held << 8) | b;
                bits += 8;
                if (bits < width)
                    continue;
                bits -= width;
                var code = (held >> bits) & ((1 << width) - 1);
                held &= (1 << bits) - 1;
                if (code == 257)
                    break;
                if (code == 256)
                {
                    (next, width, previous) = (258, 9, -1);
                    continue;
                }

                var length = code < next && lengths[code] > 0 ? lengths[code] : previous + 1;
                total += length;
                if (total > most)
                    break;
                if (previous >= 0 && next < 4096)
                    lengths[next++] = previous + 1;
                previous = length;
                width = next >= 2047 ? 12 : next >= 1023 ? 11 : next >= 511 ? 10 : 9;
            }

            return total;
        }

        private static long RunLength(ReadOnlySpan<byte> input)
        {
            var total = 0L;
            for (var i = 0; i < input.Length && input[i] != 128;)
            {
                total += input[i] < 128 ? input[i] + 1 : 257 - input[i];
                i += input[i] < 128 ? input[i] + 2 : 2;
            }

            return total;
        }

        /// <summary>A fax picture is as big as it says it is, however little there is of it.</summary>
        private static long Fax(DictionaryToken dictionary)
        {
            var columns = Number(dictionary, 1728, "Columns", "Width", "W");
            var rows = Number(dictionary, 0, "Rows", "Height", "H");
            return Times((columns + 7) / 8, rows);
        }

        /// <summary>One row, as the settings of a filter give it: it's set aside whole.</summary>
        private static long Rows(DictionaryToken dictionary) =>
            Times(Number(dictionary, 1, "Columns"), Times(Number(dictionary, 1, "Colors"), Number(dictionary, 8, "BitsPerComponent"))) / 8;

        private static long Times(long a, long b) => a > 0 && b > long.MaxValue / a ? long.MaxValue : Math.Max(0, a) * Math.Max(0, b);

        /// <summary>The biggest value any of these names has, in the stream's dictionary or its filters' settings.</summary>
        private static long Number(DictionaryToken dictionary, long usual, params string[] names)
        {
            var found = new[] { dictionary }.Concat(Settings(dictionary, "DecodeParms")).Concat(Settings(dictionary, "DP"))
                .SelectMany(d => names.Select(n => d.TryGet(NameToken.Create(n), out var token) && token is NumericToken number ? (long?)number.Double : null))
                .Max();
            return found ?? usual;
        }

        private static IEnumerable<DictionaryToken> Settings(DictionaryToken dictionary, string name) =>
            !dictionary.TryGet(NameToken.Create(name), out var token) ? []
            : token is DictionaryToken one ? [one]
            : token is ArrayToken several ? several.Data.OfType<DictionaryToken>() : [];
    }
}
