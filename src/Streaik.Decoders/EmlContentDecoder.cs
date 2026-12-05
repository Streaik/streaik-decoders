using System.Net.Http.Headers;
using System.Text;
using MimeKit;

namespace Streaik.Decoders;

internal sealed class EmlContentDecoder : IContentDecoder
{
    public IReadOnlyList<string> MediaTypes { get; } = [DocumentMediaTypes.Eml];

    public async ValueTask<DecodedContent?> DecodeAsync(ReadOnlyMemory<byte> data, MediaTypeHeaderValue contentType, CancellationToken cancellationToken)
    {
        using var stream = DocumentText.OpenStream(data);
        using var message = await MimeMessage.LoadAsync(new ParserOptions { MaxMimeDepth = 32 }, stream, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        var text = new StringBuilder();
        if (!MailText.TryAppendHeader(text, "From", message.From.ToString()) || !MailText.TryAppendHeader(text, "To", message.To.ToString()) ||
            !MailText.TryAppendHeader(text, "Cc", message.Cc.ToString()) || !MailText.TryAppendHeader(text, "Date", message.Headers[HeaderId.Date]) ||
            !MailText.TryAppendHeader(text, "Subject", message.Subject)) return null;

        var body = message.TextBody;
        if (string.IsNullOrWhiteSpace(body) && message.HtmlBody is { } html)
        {
            body = HtmlContentDecoder.ExtractText(html, cancellationToken);
            if (body is null) return null;
        }
        if (!MailText.TryAppendBody(text, body)) return null;
        foreach (var attachment in FileAttachments(message.Body, cancellationToken))
        {
            await MailText.AppendAttachmentAsync(text, attachment.ContentType.MimeType, attachment.FileName, async () =>
            {
                using var decoded = new MemoryStream();
                if (attachment.Content is { } content) await content.DecodeToAsync(decoded, cancellationToken);
                return decoded.GetBuffer().AsMemory(0, (int)decoded.Length);
            }, cancellationToken);
        }
        return text.Length == 0 ? null : new(text.ToString());
    }

    private static IEnumerable<MimePart> FileAttachments(MimeEntity? entity, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (entity is MimePart part && (part.IsAttachment || part.FileName is not null)) yield return part;
        else if (entity is Multipart container && !container.IsAttachment)
            foreach (var child in container)
                foreach (var file in FileAttachments(child, ct)) yield return file;
        // MessagePart deliberately isn't visited: attachment extraction is one message deep.
    }
}
