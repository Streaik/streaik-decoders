using System.Net.Http.Headers;

namespace Streaik.Decoders;

/// <summary>Converts bytes of a supported media type to text.</summary>
public interface IContentDecoder
{
    /// <summary>Media types without parameters, matched case-insensitively.</summary>
    IReadOnlyList<string> MediaTypes { get; }

    /// <summary>Returns text and its media type, or null when there is no usable output.</summary>
    ValueTask<DecodedContent?> DecodeAsync(ReadOnlyMemory<byte> data, MediaTypeHeaderValue contentType, CancellationToken cancellationToken);
}

public sealed record DecodedContent(string Text, string MimeType = "text/plain");
