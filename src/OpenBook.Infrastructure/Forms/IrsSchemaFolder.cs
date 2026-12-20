using System.Collections.Concurrent;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;
using OpenBook.Application.Payroll;

namespace OpenBook.Infrastructure.Forms;

/// <summary>
/// The IRS's 94x schema package, unzipped into a folder by whoever runs OpenBook (L10 P8). The IRS gives it only to
/// registered e-file software developers, so it isn't shipped. A return is checked against the newest
/// <c>Return941.xsd</c> or <c>Return940.xsd</c> under the folder; the schemas they include are read only from inside it,
/// never from a network address, and no DTD is processed. Compiled schemas are kept until the file changes.
/// </summary>
public sealed class IrsSchemaFolder(string folder) : IIrsSchemas
{
    /// <summary>At most this many problems are listed: the first ones usually explain the rest.</summary>
    public const int MaxErrors = 50;

    private readonly ConcurrentDictionary<string, (DateTime Written, XmlSchemaSet Schemas)> _compiled = new(StringComparer.Ordinal);

    public string Folder { get; } = Path.GetFullPath(folder);

    public IrsSchemaCheck Check(XDocument document, string returnType)
    {
        ArgumentNullException.ThrowIfNull(document);
        var schema = Find(returnType, (string?)document.Root?.Attribute("returnVersion"));
        if (schema is null)
            return IrsSchemaCheck.Missing;
        var shown = Path.GetRelativePath(Folder, schema);
        XmlSchemaSet set;
        try
        {
            set = Compiled(schema);
        }
        catch (Exception ex) when (ex is XmlException or XmlSchemaException or IOException or UnauthorizedAccessException)
        {
            return new IrsSchemaCheck(true, shown, [$"The schema couldn't be read: {ex.Message}"]);
        }

        var errors = new List<string>();
        // Validate a copy: validation adds schema information to the elements it passes.
        new XDocument(document).Validate(set, (_, e) =>
        {
            if (e.Severity == XmlSeverityType.Error && errors.Count < MaxErrors)
                errors.Add(e.Message);
        });
        return new IrsSchemaCheck(true, shown, errors);
    }

    /// <summary>The return's schema: under a folder named for the return's version when there is one, else the last by path (versions sort in order).</summary>
    private string? Find(string returnType, string? version)
    {
        if (!Directory.Exists(Folder))
            return null;
        var options = new EnumerationOptions { RecurseSubdirectories = true, MatchCasing = MatchCasing.CaseInsensitive, MaxRecursionDepth = 8, IgnoreInaccessible = true };
        var found = Directory.EnumerateFiles(Folder, $"Return{returnType}.xsd", options).Order(StringComparer.OrdinalIgnoreCase).ToList();
        return found.LastOrDefault(f => version is not null && f.Contains(version, StringComparison.OrdinalIgnoreCase)) ?? found.LastOrDefault();
    }

    private XmlSchemaSet Compiled(string path)
    {
        var written = File.GetLastWriteTimeUtc(path);
        if (_compiled.TryGetValue(path, out var cached) && cached.Written == written)
            return cached.Schemas;
        var resolver = new InsideFolder(Folder);
        var set = new XmlSchemaSet { XmlResolver = resolver };
        using (var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = resolver }))
            set.Add(null, reader);
        set.Compile();
        _compiled[path] = (written, set);
        return set;
    }

    /// <summary>Resolves the schemas' includes and imports only to files inside the package folder.</summary>
    private sealed class InsideFolder(string folder) : XmlUrlResolver
    {
        private readonly string _root = Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar;

        public override object? GetEntity(Uri absoluteUri, string? role, Type? ofObjectToReturn)
        {
            ArgumentNullException.ThrowIfNull(absoluteUri);
            if (!absoluteUri.IsFile)
                throw new XmlException($"The schema refers to {absoluteUri}, which isn't a file in the schema folder.");
            var path = Path.GetFullPath(absoluteUri.LocalPath);
            if (!path.StartsWith(_root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                throw new XmlException("The schema refers to a file outside the schema folder.");
            return File.OpenRead(path);
        }
    }
}
