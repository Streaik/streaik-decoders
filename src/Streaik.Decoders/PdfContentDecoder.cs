using System.Net.Http.Headers;
using System.Text;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace Streaik.Decoders;

internal sealed class PdfContentDecoder : IContentDecoder
{
    private const int MaxPages = 100;
    public IReadOnlyList<string> MediaTypes { get; } = ["application/pdf"];

    public ValueTask<DecodedContent?> DecodeAsync(ReadOnlyMemory<byte> data, MediaTypeHeaderValue contentType, CancellationToken cancellationToken)
        => ValueTask.FromResult(Extract(data, DocumentText.MaxCharacters, cancellationToken) is { } text ? new DecodedContent(text) : null);

    internal static string? Extract(ReadOnlyMemory<byte> data, int maxCharacters, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var document = PdfDocument.Open(data);
        if (document.NumberOfPages > MaxPages) return null;

        var text = new StringBuilder();
        for (var pageNumber = 1; pageNumber <= document.NumberOfPages; pageNumber++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var pageText = ContentOrderTextExtractor.GetText(document.GetPage(pageNumber)).Trim();
            if (pageText.Length == 0) continue;
            if (pageText.Length + (text.Length == 0 ? 0 : 1) > maxCharacters - text.Length) return null;
            if (text.Length != 0) text.Append('\n');
            text.Append(pageText);
        }
        return text.Length == 0 ? null : text.ToString();
    }
}
