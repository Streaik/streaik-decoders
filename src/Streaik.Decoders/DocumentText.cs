using System.Runtime.InteropServices;
using System.Text;

namespace Streaik.Decoders;

/// <summary>Low-level extractors for callers that enforce their own input byte limits.</summary>
public static class DocumentText
{
    internal const int MaxCharacters = DocumentDecoder.MaxTextCharacters;
    internal static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    internal static MemoryStream OpenStream(ReadOnlyMemory<byte> data) => MemoryMarshal.TryGetArray(data, out var bytes)
        ? new MemoryStream(bytes.Array!, bytes.Offset, bytes.Count, writable: false)
        : new MemoryStream(data.ToArray(), writable: false);

    /// <summary>Reads text using the specified charset (UTF-8 by default), honoring a byte-order mark.
    /// Returns null if text exceeds the character limit. Invalid encodings or bytes can raise exceptions.</summary>
    public static async Task<string?> ReadAsync(ReadOnlyMemory<byte> data, string? charset, int maxCharacters, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfNegative(maxCharacters);
        var encoding = string.IsNullOrEmpty(charset) ? Utf8
            : Encoding.GetEncoding(charset.Trim('"'), EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        using var reader = new StreamReader(OpenStream(data), encoding, detectEncodingFromByteOrderMarks: true);
        var buffer = new char[4096];
        var text = new StringBuilder();
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), cancellationToken)) != 0)
        {
            if (count > maxCharacters - text.Length) return null;
            text.Append(buffer, 0, count);
        }
        return text.ToString();
    }

    /// <summary>Extracts embedded PDF text, limited to 100 pages and the specified character count.
    /// Returns null if no text is found or either limit is exceeded. Parser errors propagate to the caller.</summary>
    public static string? ExtractPdf(ReadOnlyMemory<byte> data, int maxCharacters, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxCharacters);
        return PdfContentDecoder.Extract(data, maxCharacters, cancellationToken);
    }

    internal static bool TryAppendLine(StringBuilder target, string line)
    {
        if (line.Length + (target.Length == 0 ? 0 : 1) > MaxCharacters - target.Length) return false;
        if (target.Length != 0) target.Append('\n');
        target.Append(line);
        return true;
    }
}
