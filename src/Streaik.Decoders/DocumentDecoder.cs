using System.Net.Http.Headers;

namespace Streaik.Decoders;

/// <summary>Dispatches bounded document-to-text conversion by MIME type.</summary>
public sealed class DocumentDecoder
{
    public const int MaxInputBytes = 8 * 1024 * 1024;
    public const int MaxTextCharacters = 256 * 1024;

    private static readonly IContentDecoder[] BuiltIns =
    [
        new PdfContentDecoder(), new RtfContentDecoder(), new HtmlContentDecoder(),
        new JsonContentDecoder(), new TextContentDecoder(), new EmlContentDecoder(),
        new WordContentDecoder(), new SpreadsheetContentDecoder(), new PresentationContentDecoder(),
        new MsgContentDecoder(), new EpubContentDecoder(),
    ];

    public static DocumentDecoder Default { get; } = new();

    private readonly Dictionary<string, IContentDecoder> _decoders = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Uses the built-ins, with later overrides winning for each of their media types.</summary>
    public DocumentDecoder(IEnumerable<IContentDecoder>? overrides = null)
    {
        foreach (var decoder in BuiltIns.Concat(overrides ?? []))
            foreach (var mediaType in decoder.MediaTypes)
                _decoders[mediaType] = decoder;
    }

    public IEnumerable<string> SupportedMediaTypes => _decoders.Keys;

    public bool Supports(MediaTypeHeaderValue contentType) =>
        contentType.MediaType is { } type && _decoders.ContainsKey(type);

    /// <summary>Returns null for unsupported types, parser failures, and empty or oversized content.
    /// Cancellation and out-of-memory errors propagate.</summary>
    public async ValueTask<DecodedContent?> TryDecodeAsync(ReadOnlyMemory<byte> data, string? mimeType, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!MediaTypeHeaderValue.TryParse(mimeType, out var contentType)) return null;

        try
        {
            return await DecodeAsync(data, contentType, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    /// <summary>Like TryDecodeAsync, but leaves parser exceptions to the caller.</summary>
    public async ValueTask<DecodedContent?> DecodeAsync(ReadOnlyMemory<byte> data, MediaTypeHeaderValue contentType, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (data.Length is 0 or > MaxInputBytes || contentType.MediaType is not { } type ||
            !_decoders.TryGetValue(type, out var decoder)) return null;

        var decoded = await decoder.DecodeAsync(data, contentType, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return decoded is { Text.Length: <= MaxTextCharacters } && !string.IsNullOrWhiteSpace(decoded.Text) ? decoded : null;
    }
}
