using System.Buffers.Binary;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;

namespace Streaik.Decoders;

internal sealed class MsgContentDecoder : IContentDecoder
{
    private const string PropertyStream = "__properties_version1.0";
    private const string AttachmentStorage = "__attach_version1.0_#";
    private const string RecipientStorage = "__recip_version1.0_#";
    private static readonly MediaTypeHeaderValue RtfType = new("application/rtf");

    public IReadOnlyList<string> MediaTypes { get; } = [DocumentMediaTypes.Msg, "application/x-msg"];

    public async ValueTask<DecodedContent?> DecodeAsync(ReadOnlyMemory<byte> data, MediaTypeHeaderValue contentType, CancellationToken ct)
    {
        var file = new CompoundDocument(data, ct);
        var root = file.Root;
        var properties = file.Read(root, PropertyStream);
        if (properties is null || properties.Length < 32) return null;
        var messageCodePage = ReadInt(properties, 32, 0x3FFD0003);
        var encoding = GetEncoding(messageCodePage);
        var children = file.Children(root).Values;
        var recipients = ReadRecipients(file, children, encoding, ct);
        var text = new StringBuilder();
        var senderName = ReadString(file, root, "0C1A", encoding);
        var senderAddress = ReadString(file, root, "5D01", encoding) ?? ReadString(file, root, "0C1F", encoding);
        if (!MailText.TryAppendHeader(text, "From", Mailbox(senderName, senderAddress)) ||
            !MailText.TryAppendHeader(text, "To", ReadString(file, root, "0E04", encoding) ?? recipients.To) ||
            !MailText.TryAppendHeader(text, "Cc", ReadString(file, root, "0E03", encoding) ?? recipients.Cc) ||
            !MailText.TryAppendHeader(text, "Date", ReadDate(properties)) ||
            !MailText.TryAppendHeader(text, "Subject", ReadString(file, root, "0037", encoding) ?? ReadString(file, root, "0E1D", encoding))) return null;

        var body = ReadString(file, root, "1000", encoding);
        if (string.IsNullOrWhiteSpace(body))
        {
            var html = file.Read(root, StreamName("1013", "0102")) is { } bytes
                ? DecodeHtml(bytes, ReadInt(properties, 32, 0x3FDE0003) ?? messageCodePage)
                : ReadString(file, root, "1013", encoding);
            if (!string.IsNullOrWhiteSpace(html))
            {
                body = HtmlContentDecoder.ExtractText(html, ct);
                if (body is null) return null;
            }
        }
        if (string.IsNullOrWhiteSpace(body) && file.Read(root, StreamName("1009", "0102")) is { } rtf)
        {
            try { body = (await new RtfContentDecoder().DecodeAsync(OutlookRtf.Decompress(rtf, ct), RtfType, ct))?.Text; }
            catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) { ct.ThrowIfCancellationRequested(); }
        }
        if (!MailText.TryAppendBody(text, body)) return null;

        foreach (var storage in children.Where(e => IsNamedStorage(e, AttachmentStorage)).OrderBy(e => e.Name, StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var attachment = file.Read(storage, PropertyStream);
                if (ReadInt(attachment, 8, 0x37050003) is not (null or 1)) continue; // Only ATTACH_BY_VALUE.
                var name = ReadString(file, storage, "3707", encoding) ?? ReadString(file, storage, "3704", encoding) ??
                    ReadString(file, storage, "3001", encoding);
                var mime = ReadString(file, storage, "370E", encoding);
                await MailText.AppendAttachmentAsync(text, mime, name, () =>
                    ValueTask.FromResult<ReadOnlyMemory<byte>>(file.Read(storage, StreamName("3701", "0102")) ?? []), ct);
            }
            catch (InvalidDataException) { ct.ThrowIfCancellationRequested(); }
        }
        return text.Length == 0 ? null : new(text.ToString());
    }

    private static (string To, string Cc) ReadRecipients(CompoundDocument file, IEnumerable<CompoundDocument.Entry> children, Encoding encoding, CancellationToken ct)
    {
        var to = new StringBuilder();
        var cc = new StringBuilder();
        foreach (var recipient in children.Where(e => IsNamedStorage(e, RecipientStorage)).OrderBy(e => e.Name, StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            var type = ReadInt(file.Read(recipient, PropertyStream), 8, 0x0C150003);
            var list = type switch { 1 => to, 2 => cc, _ => null };
            if (list is null) continue;
            var name = ReadString(file, recipient, "3001", encoding);
            var email = ReadString(file, recipient, "39FE", encoding) ?? ReadString(file, recipient, "3003", encoding);
            var recipientText = Mailbox(name, email);
            if (string.IsNullOrWhiteSpace(recipientText)) continue;
            if (recipientText.Length + 2 > DocumentDecoder.MaxTextCharacters - list.Length) throw CompoundDocument.Invalid();
            if (list.Length != 0) list.Append("; ");
            list.Append(recipientText);
        }
        return (to.ToString(), cc.ToString());
    }

    private static bool IsNamedStorage(CompoundDocument.Entry entry, string prefix) => entry.Type == 1 &&
        entry.Name.Length == prefix.Length + 8 && entry.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
        uint.TryParse(entry.Name.AsSpan(prefix.Length), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _);

    private static string? Mailbox(string? name, string? address) => string.IsNullOrWhiteSpace(name) ? address
        : string.IsNullOrWhiteSpace(address) || name.Equals(address, StringComparison.OrdinalIgnoreCase) ? name : $"{name} <{address}>";

    private static string StreamName(string id, string type) => "__substg1.0_" + id + type;

    private static string? ReadString(CompoundDocument file, CompoundDocument.Entry storage, string id, Encoding ansi)
    {
        if (file.Read(storage, StreamName(id, "001F")) is { Length: > 0 } unicode)
            return Encoding.Unicode.GetString(unicode).TrimEnd('\0');
        if (file.Read(storage, StreamName(id, "001E")) is { Length: > 0 } bytes)
            return ansi.GetString(bytes).TrimEnd('\0');
        return null;
    }

    private static string DecodeHtml(byte[] bytes, int? codePage)
    {
        try { return DecodeHtmlWithEncoding(bytes, codePage is > 0 ? GetEncoding(codePage) : DocumentText.Utf8); }
        catch (DecoderFallbackException) { return DecodeHtmlWithEncoding(bytes, GetEncoding(null)); }
    }

    private static string DecodeHtmlWithEncoding(byte[] bytes, Encoding encoding)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        using var reader = new StreamReader(stream, encoding, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd().TrimEnd('\0');
    }

    private static Encoding GetEncoding(int? codePage)
    {
        var fallback = CodePagesEncodingProvider.Instance.GetEncoding(1252) ?? Encoding.Latin1;
        if (codePage is not > 0) return fallback;
        try { return CodePagesEncodingProvider.Instance.GetEncoding(codePage.Value) ?? Encoding.GetEncoding(codePage.Value); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException) { return fallback; }
    }

    private static int? ReadInt(byte[]? properties, int header, uint tag) =>
        FindProperty(properties, header, tag) is var offset && offset >= 0 ? CompoundDocument.I32(properties!.AsSpan(offset)) : null;

    private static string? ReadDate(byte[] properties)
    {
        var offset = FindProperty(properties, 32, 0x00390040); // Client submit time.
        if (offset < 0) offset = FindProperty(properties, 32, 0x0E060040); // Delivery time.
        if (offset < 0) return null;
        var time = BinaryPrimitives.ReadInt64LittleEndian(properties.AsSpan(offset));
        return time <= 0 || time > DateTime.MaxValue.ToFileTimeUtc() ? null
            : DateTime.FromFileTimeUtc(time).ToString("O", CultureInfo.InvariantCulture);
    }

    private static int FindProperty(byte[]? properties, int header, uint tag)
    {
        if (properties is null) return -1;
        for (var offset = header; offset <= properties.Length - 16; offset += 16)
            if (BinaryPrimitives.ReadUInt32LittleEndian(properties.AsSpan(offset)) == tag) return offset + 8;
        return -1;
    }
}
