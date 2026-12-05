# streaik-decoders

MIME-based document-to-text decoding for .NET 11. This is the same decoder set used by Streaik MCP's resource reader. The library does not depend on MCP, ASP.NET Core, or a Windows UI framework.

## Supported formats

| Input | Accepted MIME types | Output |
| --- | --- | --- |
| PDF | `application/pdf` | Embedded page text as `text/plain`. No OCR. |
| RTF | `application/rtf`, `text/rtf`, `application/x-rtf` | `text/plain` |
| HTML | `text/html`, `application/xhtml+xml` | `text/plain` |
| JSON | `application/json` | Validated JSON as `application/json` |
| EML | `message/rfc822` | Common headers and body as `text/plain`. Attachments are not extracted. |
| Plain text and text-based formats | `text/plain`, `text/markdown`, `text/xml`, `application/xml`, `text/csv`, `application/csv`, `application/vnd.sdmx.data+csv`, `text/tab-separated-values` | Original text and media type, without MIME parameters. XML is not parsed and CSV is not paged. |

MIME matching is case-insensitive and does not guess from filenames or fall back to arbitrary `text/*` types. The built-ins use the existing MCP versions of Html Agility Pack, MimeKit, PdfPig, and RtfPipe.

## Use from a .NET client

Add a project reference to [`Streaik.Decoders.csproj`](src/Streaik.Decoders/Streaik.Decoders.csproj). Pass the document bytes and its MIME type to [`DocumentDecoder.Default.TryDecodeAsync()`](src/Streaik.Decoders/DocumentDecoder.cs:36). The result contains the extracted text and its output MIME type. This is the same API a Windows client can call after reading a local file; the library does not open files or fetch URLs on your behalf.

The default dispatcher returns no result for unsupported or malformed content, blank output, input above 8 MiB, or output above 262,144 characters. PDF extraction is limited to 100 pages. Cancellation propagates. Callers should enforce an input limit before buffering files. Hosts with their own limits can use the low-level [`DocumentText`](src/Streaik.Decoders/DocumentText.cs:7) methods for text or PDF extraction.

MCP keeps protocol policy in the server: CSV paging, MCP App HTML passthrough, resource metadata, and blob fallback. The custom resource reader also reuses the PDF extractor with a separate paging budget.
