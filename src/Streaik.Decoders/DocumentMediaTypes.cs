using System.Net.Http.Headers;

namespace Streaik.Decoders;

/// <summary>Filename-based MIME hints for hosts that don't have a specific upstream media type.</summary>
public static class DocumentMediaTypes
{
    internal const string Docx = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
    internal const string Docm = "application/vnd.ms-word.document.macroenabled.12";
    internal const string Xlsx = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    internal const string Xlsm = "application/vnd.ms-excel.sheet.macroenabled.12";
    internal const string Pptx = "application/vnd.openxmlformats-officedocument.presentationml.presentation";
    internal const string Pptm = "application/vnd.ms-powerpoint.presentation.macroenabled.12";
    internal const string Pdf = "application/pdf";
    internal const string Msg = "application/vnd.ms-outlook";
    internal const string Epub = "application/epub+zip";
    internal const string Eml = "message/rfc822";

    private static readonly Dictionary<string, string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        [".docx"] = Docx, [".docm"] = Docm, [".xlsx"] = Xlsx, [".xlsm"] = Xlsm,
        [".pptx"] = Pptx, [".pptm"] = Pptm, [".msg"] = Msg, [".epub"] = Epub, [".eml"] = Eml, [".pdf"] = Pdf,
    };

    /// <summary>Returns a MIME hint for a known filename only if the supplied type is absent or generic binary.</summary>
    public static string? InferFromFileName(string? mimeType, string? fileName) =>
        IsMissingOrBinary(mimeType) ? Extensions.GetValueOrDefault(Path.GetExtension(fileName) ?? "") : null;

    /// <summary>Whether the type is one of the documented file types eligible for a host's explicit MIME hint.</summary>
    public static bool IsFileType(string? mediaType) => IsOfficeOrPdf(mediaType) ||
        mediaType?.ToLowerInvariant() is Msg or "application/x-msg" or Epub or Eml;

    internal static bool IsMissingOrBinary(string? mimeType) => string.IsNullOrWhiteSpace(mimeType) ||
        MediaTypeHeaderValue.TryParse(mimeType, out var parsed) &&
        parsed.MediaType!.Equals("application/octet-stream", StringComparison.OrdinalIgnoreCase);

    internal static bool IsOfficeOrPdf(string? type) => type?.ToLowerInvariant() is Docx or Docm or Xlsx or Xlsm or Pptx or Pptm or Pdf;
}
