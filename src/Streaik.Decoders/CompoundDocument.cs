using System.Buffers.Binary;
using System.Text;

namespace Streaik.Decoders;

// Read-only subset of MS-CFB: storages and streams, including the small-stream allocation table.
internal sealed class CompoundDocument
{
    private const int End = -2;
    private const int Free = -1;
    private const int MiniSectorSize = 64;
    private const int MiniCutoff = 4096;
    private readonly ReadOnlyMemory<byte> _data;
    private readonly CancellationToken _ct;
    private readonly int _sectorSize;
    private readonly int[] _fat;
    private readonly int[] _miniFat;
    private readonly byte[] _miniStream;
    private readonly byte[] _directory;
    private readonly Dictionary<int, Dictionary<string, Entry>> _children = [];
    private readonly HashSet<int> _indexedEntries = [0];
    private readonly HashSet<int> _claimedRegular = [];
    private readonly HashSet<int> _claimedMini = [];

    internal sealed record Entry(int Id, string Name, byte Type, int Left, int Right, int Child, int FirstSector, ulong Length)
    {
        public bool IsStorage => Type is 1 or 5;
    }

    internal CompoundDocument(ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        _data = data;
        _ct = ct;
        var header = data.Span;
        if (header.Length < 512 || !header[..8].SequenceEqual(new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }) ||
            U16(header[28..]) != 0xFFFE || U16(header[32..]) != 6 || I32(header[56..]) != MiniCutoff) throw Invalid();
        var version = U16(header[26..]);
        _sectorSize = (version, U16(header[30..])) switch { (3, 9) => 512, (4, 12) => 4096, _ => throw Invalid() };
        var sectors = data.Length / _sectorSize - 1;
        if (sectors <= 0 || data.Length % _sectorSize != 0) throw Invalid();

        var fatCount = I32(header[44..]);
        var difatCount = I32(header[72..]);
        var difat = I32(header[68..]);
        var entriesPerSector = _sectorSize / sizeof(int);
        if (fatCount <= 0 || fatCount > sectors || fatCount * entriesPerSector < sectors || difatCount < 0 || difatCount > sectors) throw Invalid();
        var fatSectors = new List<int>(fatCount);
        ReadDifat(header[76..512]);
        for (var i = 0; i < difatCount; i++)
        {
            ct.ThrowIfCancellationRequested();
            if ((uint)difat >= sectors || !_claimedRegular.Add(difat)) throw Invalid();
            var block = Sector(difat);
            ReadDifat(block[..^4]);
            difat = I32(block[^4..]);
        }
        if (fatSectors.Count != fatCount || difatCount != 0 && difat != End) throw Invalid();

        _fat = new int[sectors];
        for (var i = 0; i < sectors; i++)
        {
            ct.ThrowIfCancellationRequested();
            _fat[i] = I32(Sector(fatSectors[i / entriesPerSector])[(i % entriesPerSector * 4)..]);
        }
        if (fatSectors.Any(id => _fat[id] != -3)) throw Invalid();

        var directoryCount = I32(header[40..]);
        if (version == 4 && (directoryCount <= 0 || directoryCount > sectors)) throw Invalid();
        _directory = ReadChain(I32(header[48..]), _fat, _sectorSize, version == 4 ? directoryCount * _sectorSize : null, mini: false);
        Root = DirectoryEntry(0);
        if (Root.Type != 5) throw Invalid();
        _miniStream = ReadChain(Root.FirstSector, _fat, _sectorSize, CheckedLength(Root.Length), mini: false);
        var miniFatCount = I32(header[64..]);
        if (miniFatCount < 0 || miniFatCount > sectors) throw Invalid();
        var miniFat = ReadChain(I32(header[60..]), _fat, _sectorSize, miniFatCount * _sectorSize, mini: false);
        _miniFat = new int[miniFat.Length / 4];
        for (var i = 0; i < _miniFat.Length; i++) _miniFat[i] = I32(miniFat.AsSpan(i * 4));

        void ReadDifat(ReadOnlySpan<byte> slots)
        {
            for (var i = 0; i < slots.Length; i += 4)
            {
                var id = I32(slots[i..]);
                if (id == Free) continue;
                if ((uint)id >= sectors || !_claimedRegular.Add(id) || fatSectors.Count >= fatCount) throw Invalid();
                fatSectors.Add(id);
            }
        }
    }

    internal Entry Root { get; }

    internal IReadOnlyDictionary<string, Entry> Children(Entry storage)
    {
        if (!storage.IsStorage) throw Invalid();
        if (_children.TryGetValue(storage.Id, out var cached)) return cached;
        var result = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<int>();
        pending.Push(storage.Child);
        while (pending.TryPop(out var id))
        {
            _ct.ThrowIfCancellationRequested();
            if (id == Free) continue;
            if (!_indexedEntries.Add(id)) throw Invalid();
            var entry = DirectoryEntry(id);
            if (entry.Type is not (1 or 2) || !result.TryAdd(entry.Name, entry)) throw Invalid();
            pending.Push(entry.Left);
            pending.Push(entry.Right);
        }
        _children.Add(storage.Id, result);
        return result;
    }

    internal byte[]? Read(Entry storage, string name) =>
        Children(storage).TryGetValue(name, out var stream) && stream.Type == 2 ? Read(stream) : null;

    private byte[] Read(Entry stream)
    {
        var length = CheckedLength(stream.Length);
        return length < MiniCutoff
            ? ReadChain(stream.FirstSector, _miniFat, MiniSectorSize, length, mini: true)
            : ReadChain(stream.FirstSector, _fat, _sectorSize, length, mini: false);
    }

    private Entry DirectoryEntry(int id)
    {
        if ((uint)id >= _directory.Length / 128) throw Invalid();
        var entry = _directory.AsSpan(id * 128, 128);
        var nameBytes = U16(entry[64..]);
        if (nameBytes is < 2 or > 64 || nameBytes % 2 != 0 || U16(entry[(nameBytes - 2)..]) != 0) throw Invalid();
        var length = BinaryPrimitives.ReadUInt64LittleEndian(entry[120..]);
        if (_sectorSize == 512) length &= uint.MaxValue; // MS-CFB v3 uses only the low 32 bits.
        return new(id, Encoding.Unicode.GetString(entry[..(nameBytes - 2)]), entry[66], I32(entry[68..]), I32(entry[72..]),
            I32(entry[76..]), I32(entry[116..]), length);
    }

    private byte[] ReadChain(int first, int[] fat, int blockSize, int? length, bool mini)
    {
        if (length == 0) return [];
        var maxBlocks = (length.GetValueOrDefault(_data.Length) + blockSize - 1) / blockSize;
        var chain = new List<int>();
        var claimed = mini ? _claimedMini : _claimedRegular;
        for (var block = first; block != End; block = fat[block])
        {
            _ct.ThrowIfCancellationRequested();
            if ((uint)block >= fat.Length || chain.Count >= maxBlocks || !claimed.Add(block)) throw Invalid();
            chain.Add(block);
        }
        if (length.HasValue && chain.Count != maxBlocks) throw Invalid();
        var result = new byte[length ?? chain.Count * blockSize];
        var offset = 0;
        foreach (var block in chain)
        {
            _ct.ThrowIfCancellationRequested();
            var count = Math.Min(blockSize, result.Length - offset);
            if (mini)
            {
                if (block >= (_miniStream.Length + blockSize - 1) / blockSize || block * blockSize + count > _miniStream.Length) throw Invalid();
                _miniStream.AsSpan(block * blockSize, count).CopyTo(result.AsSpan(offset));
            }
            else Sector(block)[..count].CopyTo(result.AsSpan(offset));
            offset += count;
        }
        return result;
    }

    private ReadOnlySpan<byte> Sector(int sector) => _data.Span.Slice((sector + 1) * _sectorSize, _sectorSize);
    private int CheckedLength(ulong length) => length <= (ulong)_data.Length ? (int)length : throw Invalid();
    private static ushort U16(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt16LittleEndian(bytes);
    internal static int I32(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadInt32LittleEndian(bytes);
    internal static InvalidDataException Invalid() => new("The Outlook compound document is invalid or exceeds extraction limits.");
}
