# streaik-decoders

MIME-based document-to-text decoding for .NET 11. This is the same decoder set used by Streaik MCP's resource reader. The library does not depend on MCP, ASP.NET Core, or a Windows UI framework.

## Supported formats

| Input | Accepted MIME types | Output |
| --- | --- | --- |
| PDF | `application/pdf` | Embedded page text as `text/plain`. No OCR. |
| RTF | `application/rtf`, `text/rtf`, `application/x-rtf` | `text/plain` |
| HTML | `text/html`, `application/xhtml+xml` | `text/plain` |
| JSON | `application/json` | Validated JSON as `application/json` |
| Word (DOCX, DOCM) | `application/vnd.openxmlformats-officedocument.wordprocessingml.document`, `application/vnd.ms-word.document.macroenabled.12` | Body paragraphs and table rows as `text/plain` |
| Excel (XLSX, XLSM) | `application/vnd.openxmlformats-officedocument.spreadsheetml.sheet`, `application/vnd.ms-excel.sheet.macroenabled.12` | Named sheets and tab-separated rows as `text/plain`. Formulas use stored results only; display formatting is not reproduced. |
| PowerPoint (PPTX, PPTM) | `application/vnd.openxmlformats-officedocument.presentationml.presentation`, `application/vnd.ms-powerpoint.presentation.macroenabled.12` | Slide text in presentation order as `text/plain` |
| EPUB | `application/epub+zip` | HTML chapter text in linear reading order as `text/plain` |
| EML | `message/rfc822` | Common headers, body, and direct Office/PDF attachment text as `text/plain` |
| Outlook MSG | `application/vnd.ms-outlook`, `application/x-msg` | Common headers, plain-text/HTML/RTF body, and direct Office/PDF attachment text as `text/plain` |
| Plain text and text-based formats | `text/plain`, `text/markdown`, `text/xml`, `application/xml`, `text/csv`, `application/csv`, `application/vnd.sdmx.data+csv`, `text/tab-separated-values` | Original text and media type, without MIME parameters. XML is not parsed and CSV is not paged. |

The dispatcher matches MIME types case-insensitively and does not guess from filenames or fall back to arbitrary `text/*` types. Hosts can use [`DocumentMediaTypes.InferFromFileName()`](src/Streaik.Decoders/DocumentMediaTypes.cs:24) when a known extension is available but the upstream MIME type is missing or generic binary. The built-ins use Html Agility Pack, MimeKit, PdfPig, and RtfPipe. Office, EPUB, and MSG are read in-process without any new package dependencies.

Extraction never runs macros or formulas, fetches external content, or opens Office. Legacy binary DOC/XLS/PPT, XLSB, password-protected Office files, DRM-protected EPUBs, and OCR are not supported. Output is extracted text, not a page-accurate rendering.

## Use from a .NET client

Add a project reference to [`Streaik.Decoders.csproj`](src/Streaik.Decoders/Streaik.Decoders.csproj). Pass the document bytes and its MIME type to [`DocumentDecoder.Default.TryDecodeAsync()`](src/Streaik.Decoders/DocumentDecoder.cs:38). The result contains the extracted text and its output MIME type. This is the same API a Windows client can call after reading a local file; the library does not open files or fetch URLs on your behalf.

The default dispatcher returns no result for unsupported or malformed content, blank output, input above 8 MiB, or output above 262,144 characters. PDF extraction is limited to 100 pages. Office and EPUB read only referenced parts, with up to 2,048 ZIP entries, 8 MiB per extracted part and 32 MiB across extracted parts in a package. Cancellation propagates. Callers should enforce an input limit before buffering files. Hosts with their own limits can use the low-level [`DocumentText`](src/Streaik.Decoders/DocumentText.cs:7) methods for text or PDF extraction.

Email attachment extraction is one level deep. Only supported Office files and PDFs are decoded; attached messages, unsupported files, and unreadable attachments are skipped. The normal limits apply to each attachment, with no separate aggregate attachment-byte limit. The final email text still has the ordinary output limit: if a complete attachment section won't fit, it is skipped so the email body stays available.

MCP keeps protocol policy in the server: CSV paging, MCP App HTML passthrough, resource metadata, and blob fallback. The custom resource reader also reuses the PDF extractor with a separate paging budget.
