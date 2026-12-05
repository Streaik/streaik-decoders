using System.Net.Http.Headers;
using System.Text;
using System.Xml.Linq;

namespace Streaik.Decoders;

internal sealed class EpubContentDecoder : IContentDecoder
{
    private static readonly XNamespace Container = "urn:oasis:names:tc:opendocument:xmlns:container";
    private static readonly XNamespace Opf = "http://www.idpf.org/2007/opf";

    public IReadOnlyList<string> MediaTypes { get; } = [DocumentMediaTypes.Epub];

    public ValueTask<DecodedContent?> DecodeAsync(ReadOnlyMemory<byte> data, MediaTypeHeaderValue contentType, CancellationToken ct)
    {
        using var package = new DocumentPackage(data, ct);
        var root = package.Xml("META-INF/container.xml");
        if (root.Name != Container + "container") throw DocumentPackage.Invalid();
        var opf = root.Element(Container + "rootfiles")?.Elements(Container + "rootfile")
            .FirstOrDefault(e => (string?)e.Attribute("media-type") == "application/oebps-package+xml");
        var path = DocumentPackage.Resolve("", (string?)opf?.Attribute("full-path"));
        root = package.Xml(path);
        if (root.Name != Opf + "package") throw DocumentPackage.Invalid();
        var manifest = (root.Element(Opf + "manifest") ?? throw DocumentPackage.Invalid()).Elements(Opf + "item")
            .ToDictionary(item => (string?)item.Attribute("id") ?? throw DocumentPackage.Invalid(), StringComparer.Ordinal);
        var spine = root.Element(Opf + "spine") ?? throw DocumentPackage.Invalid();
        var text = new StringBuilder();
        foreach (var reference in spine.Elements(Opf + "itemref"))
        {
            ct.ThrowIfCancellationRequested();
            if ((string?)reference.Attribute("linear") == "no") continue;
            if ((string?)reference.Attribute("idref") is not { } id || !manifest.TryGetValue(id, out var item)) throw DocumentPackage.Invalid();
            if ((string?)item.Attribute("media-type") is not ("application/xhtml+xml" or "text/html")) continue;
            var chapter = DocumentPackage.Resolve(path, (string?)item.Attribute("href"));
            var chapterText = HtmlContentDecoder.ExtractText(package.Html(chapter), ct);
            if (chapterText is null) return ValueTask.FromResult<DecodedContent?>(null);
            if (string.IsNullOrWhiteSpace(chapterText)) continue;
            if (text.Length != 0) text.Append('\n');
            if (!DocumentText.TryAppendLine(text, chapterText)) return ValueTask.FromResult<DecodedContent?>(null);
        }
        return ValueTask.FromResult<DecodedContent?>(new(text.ToString()));
    }
}
