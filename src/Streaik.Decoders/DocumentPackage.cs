using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace Streaik.Decoders;

// Reads only referenced parts, never extracts files, and enforces the actual decompressed byte count.
internal sealed class DocumentPackage : IDisposable
{
    private const int MaxPartBytes = 8 * 1024 * 1024;
    private const int MaxParts = 2048;
    private int _remainingBytes = 32 * 1024 * 1024;
    private readonly ZipArchive _zip;
    private readonly MemoryStream _stream;
    private readonly Dictionary<string, ZipArchiveEntry> _entries;
    private readonly CancellationToken _ct;

    internal DocumentPackage(ReadOnlyMemory<byte> bytes, CancellationToken ct, bool caseInsensitive = false)
    {
        _ct = ct;
        _entries = new(caseInsensitive ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        _stream = DocumentText.OpenStream(bytes);
        try
        {
            _zip = new ZipArchive(_stream, ZipArchiveMode.Read, leaveOpen: true);
            try
            {
                if (_zip.Entries.Count > MaxParts) throw Invalid();
                foreach (var entry in _zip.Entries)
                {
                    _ct.ThrowIfCancellationRequested();
                    if (!_entries.TryAdd(entry.FullName, entry)) throw Invalid();
                }
            }
            catch { _zip.Dispose(); throw; }
        }
        catch { _stream.Dispose(); throw; }
    }

    internal bool Contains(string part) => _entries.ContainsKey(part);

    private byte[] Read(string part)
    {
        _ct.ThrowIfCancellationRequested();
        if (!_entries.TryGetValue(part, out var entry) || entry.Length < 0 ||
            entry.Length > Math.Min(MaxPartBytes, _remainingBytes)) throw Invalid();
        var data = new byte[(int)entry.Length];
        using var decompressed = entry.Open();
        for (var offset = 0; offset < data.Length;)
        {
            _ct.ThrowIfCancellationRequested();
            var count = decompressed.Read(data, offset, Math.Min(64 * 1024, data.Length - offset));
            if (count == 0) throw Invalid();
            offset += count;
        }
        if (decompressed.ReadByte() != -1) throw Invalid();
        _remainingBytes -= data.Length;
        return data;
    }

    internal XElement Xml(string part)
    {
        using var data = new MemoryStream(Read(part), writable: false);
        using var reader = XmlReader.Create(data, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxPartBytes,
            IgnoreComments = true, IgnoreProcessingInstructions = true,
        });
        // Construct the tree iteratively so cancellation and complexity limits also apply inside a single part.
        XElement? root = null;
        XElement? current = null;
        var nodes = 0;
        while (reader.Read())
        {
            _ct.ThrowIfCancellationRequested();
            if (reader.Depth > 96 || ++nodes > 500_000) throw Invalid();
            switch (reader.NodeType)
            {
                case XmlNodeType.Element:
                    var element = new XElement(XName.Get(reader.LocalName, reader.NamespaceURI));
                    var empty = reader.IsEmptyElement;
                    while (reader.MoveToNextAttribute())
                    {
                        if (++nodes > 500_000) throw Invalid();
                        if (reader.NamespaceURI != "http://www.w3.org/2000/xmlns/")
                            element.Add(new XAttribute(XName.Get(reader.LocalName, reader.NamespaceURI), reader.Value));
                    }
                    reader.MoveToElement();
                    if (current is null) root = element; else current.Add(element);
                    if (!empty) current = element;
                    break;
                case XmlNodeType.EndElement:
                    current = current!.Parent;
                    break;
                case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace:
                    current?.Add(new XText(reader.Value));
                    break;
            }
        }
        return root ?? throw Invalid();
    }

    internal string Html(string part)
    {
        using var input = new MemoryStream(Read(part), writable: false);
        // EPUB content is UTF-8 or UTF-16; StreamReader handles the BOM.
        using var reader = new StreamReader(input, DocumentText.Utf8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    internal static string Resolve(string sourcePart, string? target)
    {
        if (string.IsNullOrWhiteSpace(target) || target.IndexOfAny(['\\', '?', '#', ':']) >= 0 || target.StartsWith("//", StringComparison.Ordinal))
            throw Invalid();
        var parts = new List<string>();
        var slash = sourcePart.LastIndexOf('/');
        if (!target.StartsWith('/') && slash >= 0) parts.AddRange(sourcePart[..slash].Split('/'));
        foreach (var raw in target.TrimStart('/').Split('/'))
        {
            var part = Uri.UnescapeDataString(raw);
            if (part.IndexOfAny(['/', '\\', '?', '#', ':']) >= 0 || part.Any(char.IsControl) || part.Length == 0) throw Invalid();
            if (part == ".") continue;
            if (part == "..")
            {
                if (parts.Count == 0) throw Invalid();
                parts.RemoveAt(parts.Count - 1);
            }
            else parts.Add(part);
        }
        return parts.Count == 0 ? throw Invalid() : string.Join('/', parts);
    }

    internal static InvalidDataException Invalid() => new("The document package is invalid or exceeds extraction limits.");

    public void Dispose()
    {
        _zip.Dispose();
        _stream.Dispose();
    }
}
