using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Xml.Linq;

namespace Streaik.Decoders;

internal abstract class OfficeContentDecoder : IContentDecoder
{
    private const string Transitional = "http://schemas.openxmlformats.org/";
    private const string Strict = "http://purl.oclc.org/ooxml/";
    private const string RelationshipType = "officeDocument/relationships";
    private static readonly XNamespace PackageRelationships = Transitional + "package/2006/relationships";
    private static readonly XNamespace ContentTypes = Transitional + "package/2006/content-types";

    public abstract IReadOnlyList<string> MediaTypes { get; }

    public ValueTask<DecodedContent?> DecodeAsync(ReadOnlyMemory<byte> data, MediaTypeHeaderValue contentType, CancellationToken ct)
    {
        using var package = new DocumentPackage(data, ct, caseInsensitive: true);
        if (package.Xml("[Content_Types].xml").Name != ContentTypes + "Types") throw DocumentPackage.Invalid();
        var relationship = ReadRelationships(package, "").Values.SingleOrDefault(rel => rel.Type == "officeDocument");
        var main = DocumentPackage.Resolve("", relationship?.Target);
        var text = new StringBuilder();
        Extract(package, main, text, ct);
        return ValueTask.FromResult<DecodedContent?>(new(text.ToString()));
    }

    protected abstract void Extract(DocumentPackage package, string main, StringBuilder text, CancellationToken ct);

    protected static XNamespace Namespace(XElement root, string family, string localName) =>
        root.Name.LocalName == localName && (root.Name.NamespaceName == Transitional + family + "/2006/main" ||
            root.Name.NamespaceName == Strict + family + "/main") ? root.Name.Namespace : throw DocumentPackage.Invalid();

    protected static string? RelationshipId(XElement element) =>
        (string?)element.Attribute(XName.Get("id", Transitional + "officeDocument/2006/relationships")) ??
        (string?)element.Attribute(XName.Get("id", Strict + RelationshipType));

    protected sealed record Relationship(string Type, string? Target);

    protected static Dictionary<string, Relationship> ReadRelationships(DocumentPackage package, string part)
    {
        var slash = part.LastIndexOf('/') + 1;
        var path = part[..slash] + "_rels/" + part[slash..] + ".rels";
        if (!package.Contains(path)) return new(StringComparer.Ordinal);
        var root = package.Xml(path);
        if (root.Name != PackageRelationships + "Relationships") throw DocumentPackage.Invalid();
        var relationships = new Dictionary<string, Relationship>(StringComparer.Ordinal);
        foreach (var rel in root.Elements(PackageRelationships + "Relationship"))
        {
            if (rel.Attribute("TargetMode") is { Value: not "Internal" }) continue;
            var type = (string?)rel.Attribute("Type") ?? "";
            var prefix = type.StartsWith(Transitional + "officeDocument/2006/relationships/", StringComparison.Ordinal)
                ? Transitional + "officeDocument/2006/relationships/" : Strict + RelationshipType + "/";
            if (type.StartsWith(prefix, StringComparison.Ordinal)) type = type[prefix.Length..];
            var id = (string?)rel.Attribute("Id") ?? throw DocumentPackage.Invalid();
            if (!relationships.TryAdd(id, new(type, (string?)rel.Attribute("Target")))) throw DocumentPackage.Invalid();
        }
        return relationships;
    }

    protected static string Part(string parent, Dictionary<string, Relationship> relationships, XElement reference, string type) =>
        RelationshipId(reference) is { } id && relationships.TryGetValue(id, out var rel) && rel.Type == type
            ? DocumentPackage.Resolve(parent, rel.Target) : throw DocumentPackage.Invalid();

    protected static void Line(StringBuilder output, string line)
    {
        if (!DocumentText.TryAppendLine(output, line)) throw DocumentPackage.Invalid();
    }
}

internal sealed class WordContentDecoder : OfficeContentDecoder
{
    public override IReadOnlyList<string> MediaTypes { get; } = [DocumentMediaTypes.Docx, DocumentMediaTypes.Docm];

    protected override void Extract(DocumentPackage package, string main, StringBuilder text, CancellationToken ct)
    {
        var root = package.Xml(main);
        var w = Namespace(root, "wordprocessingml", "document");
        var body = root.Element(w + "body") ?? throw DocumentPackage.Invalid();
        foreach (var element in body.Descendants())
        {
            ct.ThrowIfCancellationRequested();
            if (element.Name == w + "p" && !element.Ancestors(w + "tc").Any())
            {
                var paragraph = Paragraph(element, w);
                if (!string.IsNullOrWhiteSpace(paragraph)) Line(text, paragraph);
            }
            else if (element.Name == w + "tr")
            {
                var row = string.Join('\t', element.Elements(w + "tc").Select(cell => string.Join(" / ",
                    cell.Descendants(w + "p").Where(p => p.Ancestors(w + "tc").FirstOrDefault() == cell)
                        .Select(p => Paragraph(p, w)).Where(p => !string.IsNullOrWhiteSpace(p)))));
                if (!string.IsNullOrWhiteSpace(row)) Line(text, row);
            }
        }
    }

    private static string Paragraph(XElement paragraph, XNamespace w) => string.Concat(paragraph.Descendants()
        .Where(e => e.Name.Namespace == w && e.Name.LocalName is ("t" or "tab" or "br" or "cr") &&
            e.Ancestors(w + "p").First() == paragraph)
        .Select(e => e.Name.LocalName switch { "tab" => "\t", "br" or "cr" => "\n", _ => e.Value }));
}

internal sealed class PresentationContentDecoder : OfficeContentDecoder
{
    public override IReadOnlyList<string> MediaTypes { get; } = [DocumentMediaTypes.Pptx, DocumentMediaTypes.Pptm];

    protected override void Extract(DocumentPackage package, string main, StringBuilder text, CancellationToken ct)
    {
        var root = package.Xml(main);
        var p = Namespace(root, "presentationml", "presentation");
        var relationships = ReadRelationships(package, main);
        var number = 0;
        foreach (var reference in root.Element(p + "sldIdLst")?.Elements(p + "sldId") ?? [])
        {
            ct.ThrowIfCancellationRequested();
            number++;
            var slide = package.Xml(Part(main, relationships, reference, "slide"));
            Namespace(slide, "presentationml", "sld");
            var headingWritten = false;
            foreach (var paragraph in slide.Descendants().Where(e => e.Name.LocalName == "p" && e.Name.NamespaceName is
                "http://schemas.openxmlformats.org/drawingml/2006/main" or "http://purl.oclc.org/ooxml/drawingml/main"))
            {
                ct.ThrowIfCancellationRequested();
                var a = paragraph.Name.Namespace;
                var line = string.Concat(paragraph.Descendants().Where(e => e.Name == a + "t" || e.Name == a + "br")
                    .Select(e => e.Name.LocalName == "br" ? "\n" : e.Value));
                if (string.IsNullOrWhiteSpace(line)) continue;
                if (!headingWritten) Line(text, $"[Slide {number}]");
                headingWritten = true;
                Line(text, line);
            }
        }
    }
}

internal sealed class SpreadsheetContentDecoder : OfficeContentDecoder
{
    public override IReadOnlyList<string> MediaTypes { get; } = [DocumentMediaTypes.Xlsx, DocumentMediaTypes.Xlsm];

    protected override void Extract(DocumentPackage package, string main, StringBuilder text, CancellationToken ct)
    {
        var root = package.Xml(main);
        var x = Namespace(root, "spreadsheetml", "workbook");
        var relationships = ReadRelationships(package, main);
        var shared = relationships.Values.SingleOrDefault(rel => rel.Type == "sharedStrings");
        string[] strings = [];
        if (shared is not null)
        {
            var table = package.Xml(DocumentPackage.Resolve(main, shared.Target));
            var ns = Namespace(table, "spreadsheetml", "sst");
            strings = table.Elements(ns + "si").Select(item => RichText(item, ns)).ToArray();
        }
        foreach (var reference in root.Element(x + "sheets")?.Elements(x + "sheet") ?? [])
        {
            ct.ThrowIfCancellationRequested();
            if (RelationshipId(reference) is not { } id || !relationships.TryGetValue(id, out var rel)) throw DocumentPackage.Invalid();
            if (rel.Type != "worksheet") continue; // Chartsheets and macro sheets are not cell data.
            var sheet = package.Xml(DocumentPackage.Resolve(main, rel.Target));
            var ns = Namespace(sheet, "spreadsheetml", "worksheet");
            var headingWritten = false;
            foreach (var row in sheet.Element(ns + "sheetData")?.Elements(ns + "row") ?? [])
            {
                ct.ThrowIfCancellationRequested();
                var line = new StringBuilder();
                var lastColumn = 0;
                var writtenColumn = 0;
                foreach (var cell in row.Elements(ns + "c"))
                {
                    ct.ThrowIfCancellationRequested();
                    var column = (string?)cell.Attribute("r") is { } address ? Column(address) : lastColumn + 1;
                    if (column <= lastColumn || column > 16_384) throw DocumentPackage.Invalid();
                    lastColumn = column;
                    var value = CellText(cell, ns, strings);
                    if (value.Length == 0) continue;
                    if (value.IndexOfAny(['\t', '\r', '\n', '"']) >= 0) value = '"' + value.Replace("\"", "\"\"", StringComparison.Ordinal) + '"';
                    var tabs = column - Math.Max(writtenColumn, 1);
                    if (line.Length + tabs + value.Length > DocumentDecoder.MaxTextCharacters) throw DocumentPackage.Invalid();
                    line.Append('\t', tabs).Append(value);
                    writtenColumn = column;
                }
                if (writtenColumn == 0) continue;
                if (!headingWritten) Line(text, $"[Sheet: {(string?)reference.Attribute("name") ?? id}]");
                headingWritten = true;
                Line(text, line.ToString());
            }
        }
    }

    private static int Column(string address)
    {
        var column = 0;
        var i = 0;
        while (i < address.Length && address[i] is >= 'A' and <= 'Z')
        {
            if (i >= 3) throw DocumentPackage.Invalid();
            column = column * 26 + address[i++] - 'A' + 1;
        }
        if (i == address.Length || !int.TryParse(address.AsSpan(i), NumberStyles.None, CultureInfo.InvariantCulture, out var row) ||
            row is < 1 or > 1_048_576) throw DocumentPackage.Invalid();
        return column;
    }

    private static string RichText(XElement node, XNamespace ns) => string.Concat(node.Elements()
        .Select(e => e.Name == ns + "t" ? e.Value : e.Name == ns + "r" ? e.Element(ns + "t")?.Value : null));

    private static string CellText(XElement cell, XNamespace ns, string[] strings)
    {
        var value = cell.Element(ns + "v")?.Value ?? "";
        var type = (string?)cell.Attribute("t");
        if (type == "s" && value.Length != 0)
        {
            return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && (uint)index < strings.Length
                ? strings[index] : throw DocumentPackage.Invalid();
        }
        if (type == "inlineStr" && cell.Element(ns + "is") is { } inline) return RichText(inline, ns);
        if (type == "b" && value.Length != 0) return value == "1" ? "TRUE" : "FALSE";
        // Use stored values only; formulas, links, styles and macros aren't executed or rendered.
        return value;
    }
}
