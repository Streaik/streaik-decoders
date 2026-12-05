using System.Net.Http.Headers;
using System.Text;

namespace Streaik.Decoders;

internal static class MailText
{
    internal static bool TryAppendHeader(StringBuilder text, string name, string? value) => string.IsNullOrWhiteSpace(value)
        || DocumentText.TryAppendLine(text, $"{name}: {value}");

    internal static bool TryAppendBody(StringBuilder text, string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return true;
        if (text.Length != 0) text.Append('\n');
        return DocumentText.TryAppendLine(text, body.Trim());
    }

    // Only dispatch to file decoders at this boundary. In particular, never dispatch attached EML or MSG.
    internal static async ValueTask AppendAttachmentAsync(StringBuilder text, string? mime, string? fileName,
        Func<ValueTask<ReadOnlyMemory<byte>>> load, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var fileType = DocumentMediaTypes.InferFromFileName(mime, fileName) ?? mime;
        if (!MediaTypeHeaderValue.TryParse(fileType, out var type) || !DocumentMediaTypes.IsOfficeOrPdf(type.MediaType)) return;
        try
        {
            if (await DocumentDecoder.Default.TryDecodeAsync(await load(), fileType, ct) is not { } attachment) return;
            var label = fileName is { Length: > 0 }
                ? string.Concat(fileName.Take(256).Select(c => char.IsControl(c) ? ' ' : c)) : "attachment";
            var heading = $"[Attachment: {label}]\n";
            var separator = text.Length == 0 ? "" : "\n\n";
            // No attachment byte pool. Keep the ordinary result limit and don't lose the email if a section won't fit.
            if (separator.Length + heading.Length + attachment.Text.Length <= DocumentDecoder.MaxTextCharacters - text.Length)
                text.Append(separator).Append(heading).Append(attachment.Text);
        }
        catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException))
        {
            ct.ThrowIfCancellationRequested();
            // An unreadable attachment must not discard the parent message.
        }
    }
}
