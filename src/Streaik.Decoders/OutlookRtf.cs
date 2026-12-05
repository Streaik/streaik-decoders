namespace Streaik.Decoders;

// MS-OXRTFCP (LZFu or uncompressed RTF). Length is checked before allocating or decompressing.
internal static class OutlookRtf
{
    private static ReadOnlySpan<byte> Seed =>
        "{\\rtf1\\ansi\\mac\\deff0\\deftab720{\\fonttbl;}{\\f0\\fnil \\froman \\fswiss \\fmodern \\fscript \\fdecor MS Sans SerifSymbolArialTimes New RomanCourier{\\colortbl\\red0\\green0\\blue0\r\n\\par \\pard\\plain\\f0\\fs20\\b\\i\\u\\tab\\tx"u8;

    internal static ReadOnlyMemory<byte> Decompress(ReadOnlyMemory<byte> input, CancellationToken ct)
    {
        var bytes = input.Span;
        if (bytes.Length < 16 || CompoundDocument.I32(bytes) != bytes.Length - 4) throw CompoundDocument.Invalid();
        var length = CompoundDocument.I32(bytes[4..]);
        if (length is <= 0 or > 2 * 1024 * 1024) throw CompoundDocument.Invalid();
        var signature = CompoundDocument.I32(bytes[8..]);
        if (signature == 0x414C454D && bytes.Length - 16 == length) return input[16..]; // MELA
        if (signature != 0x75465A4C) throw CompoundDocument.Invalid(); // LZFu

        var output = new byte[length];
        Span<byte> window = stackalloc byte[4096];
        window.Clear();
        Seed.CopyTo(window);
        var write = Seed.Length;
        var source = 16;
        var target = 0;
        while (target < length && source < bytes.Length)
        {
            ct.ThrowIfCancellationRequested();
            var flags = bytes[source++];
            for (var bit = 0; bit < 8 && target < length; bit++)
            {
                if (source >= bytes.Length) throw CompoundDocument.Invalid();
                if ((flags & (1 << bit)) == 0)
                {
                    output[target++] = window[write] = bytes[source++];
                    write = (write + 1) & 4095;
                }
                else
                {
                    if (source + 1 >= bytes.Length) throw CompoundDocument.Invalid();
                    var reference = (bytes[source] << 4) | (bytes[source + 1] >> 4);
                    var count = (bytes[source + 1] & 15) + 2;
                    source += 2;
                    if (reference == write || count > length - target) throw CompoundDocument.Invalid();
                    for (var i = 0; i < count; i++)
                    {
                        output[target++] = window[write] = window[reference];
                        write = (write + 1) & 4095;
                        reference = (reference + 1) & 4095;
                    }
                }
            }
        }
        return target == length ? output : throw CompoundDocument.Invalid();
    }
}
