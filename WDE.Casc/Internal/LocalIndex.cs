using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace WDE.Casc.Internal;

/// <summary>Where the encoded form of a file is: which archive ("data.NNN"), at which offset, and how long.</summary>
internal struct ArchiveLocation
{
    public int Archive;
    public long Offset;
    /// <summary>The size in the archive, with the 30 bytes which are before the BLTE data.</summary>
    public uint EncodedSize;
}

/// <summary>
/// The local index of a storage: the sixteen ".idx" files which say where each encoded key is in the archives.
/// The entries of a file are sorted by key, so they are kept as they are on the disk and searched in place.
/// </summary>
internal sealed class LocalIndex
{
    public const int BucketCount = 16;
    public const int KeyBytes = 9;

    private readonly byte[][] data = new byte[BucketCount][];
    private readonly int[] starts = new int[BucketCount];
    private readonly int[] counts = new int[BucketCount];
    private int entrySize;
    private int offsetBytes;
    private int sizeBytes;
    private int offsetBits;

    /// <summary>How many entries all the buckets have.</summary>
    public int Count { get; private set; }

    /// <summary>How many bits of the place of a file are its offset in an archive (the rest is the number of the archive).</summary>
    public int OffsetBits => offsetBits;

    /// <summary>The header of an index file of version 7.</summary>
    internal struct Header
    {
        public int Bucket;
        public int SizeBytes;
        public int OffsetBytes;
        public int KeyBytes;
        public int OffsetBits;
        public int EntriesStart;
        public int EntriesLength;
        public int EntrySize => KeyBytes + OffsetBytes + SizeBytes;
    }

    /// <summary>The bucket an encoded key is in: all the bytes of its first nine xored, then the two halves of that xored.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int BucketOf(ulong first8, byte ninth)
    {
        ulong x = first8 ^ (first8 >> 32);
        x ^= x >> 16;
        x ^= x >> 8;
        int folded = (byte)x ^ ninth;
        return (folded & 0xF) ^ (folded >> 4);
    }

    /// <summary>Reads the header of an index file and finds its block of entries.</summary>
    public static bool TryParseHeader(ReadOnlySpan<byte> file, out Header header)
    {
        header = default;
        // the header: its size, its hash, then the header itself (16 bytes in version 7)
        if (file.Length < 0x28)
            return false;
        int headerSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(file);
        if (headerSize < 16 || headerSize > 0x100 || 8 + headerSize + 8 > file.Length)
            return false;
        var fields = file.Slice(8);
        if (BinaryPrimitives.ReadUInt16LittleEndian(fields) != 7 || fields[3] != 0)
            return false;
        header.Bucket = fields[2];
        header.SizeBytes = fields[4];
        header.OffsetBytes = fields[5];
        header.KeyBytes = fields[6];
        header.OffsetBits = fields[7];
        if (header.SizeBytes is < 1 or > 4 || header.OffsetBytes is < 1 or > 8 || header.KeyBytes is < 1 or > 16 || header.OffsetBits > header.OffsetBytes * 8)
            return false;

        // the block of entries starts at the next 16 bytes boundary: its length, its hash, the entries
        int block = (8 + headerSize + 15) & ~15;
        if (block + 8 > file.Length)
            return false;
        int length = (int)BinaryPrimitives.ReadUInt32LittleEndian(file.Slice(block));
        if (length < 0 || block + 8 + (long)length > file.Length)
            return false;
        header.EntriesStart = block + 8;
        header.EntriesLength = length - length % header.EntrySize;
        return true;
    }

    /// <summary>Reads the place of a file from an entry (after its key): the offset field is big endian and holds the
    /// number of the archive above the offset, the size is little endian.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ArchiveLocation DecodeLocation(ReadOnlySpan<byte> afterKey, int offsetBytes, int sizeBytes, int offsetBits)
    {
        ulong packed = 0;
        for (int i = 0; i < offsetBytes; i++)
            packed = (packed << 8) | afterKey[i];
        uint size = 0;
        for (int i = 0; i < sizeBytes; i++)
            size |= (uint)afterKey[offsetBytes + i] << (i * 8);
        return new ArchiveLocation
        {
            Archive = (int)(packed >> offsetBits),
            Offset = (long)(packed & ((1UL << offsetBits) - 1)),
            EncodedSize = size
        };
    }

    /// <summary>Loads the newest index file of each bucket from the folder of the archives.</summary>
    public static LocalIndex Load(string dataFolder)
    {
        // the name of an index file: two digits of the bucket, eight of its version
        var candidates = new List<(uint version, string path)>[BucketCount];
        for (int i = 0; i < BucketCount; i++)
            candidates[i] = new List<(uint, string)>();
        foreach (var path in Directory.EnumerateFiles(dataFolder, "*.idx"))
        {
            var name = Path.GetFileNameWithoutExtension(path.AsSpan());
            if (name.Length != 10 ||
                !int.TryParse(name.Slice(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var bucket) ||
                !uint.TryParse(name.Slice(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var version) ||
                bucket >= BucketCount)
                continue;
            candidates[bucket].Add((version, path));
        }

        var index = new LocalIndex();
        var headers = new Header[BucketCount];
        var loaded = new bool[BucketCount];
        Parallel.For(0, BucketCount, bucket =>
        {
            // newest first; an older one is taken only when the newest cannot be read
            candidates[bucket].Sort((a, b) => b.version.CompareTo(a.version));
            foreach (var (_, path) in candidates[bucket])
            {
                var file = File.ReadAllBytes(path);
                if (!TryParseHeader(file, out var header) || header.Bucket != bucket)
                    continue;
                headers[bucket] = header;
                index.data[bucket] = EnsureSorted(file, ref headers[bucket]);
                loaded[bucket] = true;
                break;
            }
        });

        bool any = false;
        for (int bucket = 0; bucket < BucketCount; bucket++)
        {
            if (!loaded[bucket])
            {
                index.data[bucket] = [];
                continue;
            }
            var header = headers[bucket];
            if (header.KeyBytes != KeyBytes)
                throw new CascException($"An index with keys of {header.KeyBytes} bytes is not supported");
            if (any && (header.EntrySize != index.entrySize || header.OffsetBits != index.offsetBits || header.OffsetBytes != index.offsetBytes))
                throw new CascException("The index files of the storage do not have the same layout");
            any = true;
            index.entrySize = header.EntrySize;
            index.offsetBytes = header.OffsetBytes;
            index.sizeBytes = header.SizeBytes;
            index.offsetBits = header.OffsetBits;
            index.starts[bucket] = header.EntriesStart;
            index.counts[bucket] = header.EntriesLength / header.EntrySize;
            index.Count += index.counts[bucket];
        }

        if (!any)
            throw new CascException("The storage has no index files");
        return index;
    }

    /// <summary>Makes an index of one bucket from the bytes of an index file. For tests.</summary>
    internal static LocalIndex FromSingleFile(byte[] file)
    {
        if (!TryParseHeader(file, out var header) || header.KeyBytes != KeyBytes)
            throw new CascException("Not an index file");
        var index = new LocalIndex();
        for (int i = 0; i < BucketCount; i++)
            index.data[i] = [];
        index.data[header.Bucket] = EnsureSorted(file, ref header);
        index.entrySize = header.EntrySize;
        index.offsetBytes = header.OffsetBytes;
        index.sizeBytes = header.SizeBytes;
        index.offsetBits = header.OffsetBits;
        index.starts[header.Bucket] = header.EntriesStart;
        index.counts[header.Bucket] = header.EntriesLength / header.EntrySize;
        index.Count = index.counts[header.Bucket];
        return index;
    }

    /// <summary>The entries are searched by halving, which needs them sorted by key. The files are written sorted;
    /// one which is not gets a sorted copy of its entries.</summary>
    private static byte[] EnsureSorted(byte[] file, ref Header header)
    {
        int entrySize = header.EntrySize;
        int count = header.EntriesLength / entrySize;
        var entries = file.AsSpan(header.EntriesStart, count * entrySize);
        int keyBytes = header.KeyBytes;
        bool sorted = true;
        for (int i = 1; i < count && sorted; i++)
            sorted = entries.Slice((i - 1) * entrySize, keyBytes).SequenceCompareTo(entries.Slice(i * entrySize, keyBytes)) <= 0;
        if (sorted)
            return file;

        var order = new int[count];
        for (int i = 0; i < count; i++)
            order[i] = i;
        int entriesStart = header.EntriesStart;
        Array.Sort(order, (a, b) =>
        {
            int compared = file.AsSpan(entriesStart + a * entrySize, keyBytes)
                .SequenceCompareTo(file.AsSpan(entriesStart + b * entrySize, keyBytes));
            return compared != 0 ? compared : a.CompareTo(b);
        });
        var copy = new byte[count * entrySize];
        for (int i = 0; i < count; i++)
            entries.Slice(order[i] * entrySize, entrySize).CopyTo(copy.AsSpan(i * entrySize));
        header.EntriesStart = 0;
        return copy;
    }

    /// <summary>Finds an encoded key, given as its first eight bytes (read as a little endian number) and its ninth byte.</summary>
    public bool TryFind(ulong first8, byte ninth, out ArchiveLocation location)
    {
        int bucket = BucketOf(first8, ninth);
        var entries = data[bucket];
        int start = starts[bucket];
        int size = entrySize;
        // the order of the keys is the order of their bytes: compare them as big endian numbers
        ulong wanted = BinaryPrimitives.ReverseEndianness(first8);

        int low = 0, high = counts[bucket] - 1;
        while (low <= high)
        {
            int middle = (int)(((uint)low + (uint)high) >> 1);
            int at = start + middle * size;
            ulong key = BinaryPrimitives.ReadUInt64BigEndian(entries.AsSpan(at, 8));
            int compared = key < wanted ? -1 : key > wanted ? 1 : entries[at + 8].CompareTo(ninth);
            if (compared == 0)
            {
                location = DecodeLocation(entries.AsSpan(at + KeyBytes, offsetBytes + sizeBytes), offsetBytes, sizeBytes, offsetBits);
                return true;
            }
            if (compared < 0)
                low = middle + 1;
            else
                high = middle - 1;
        }

        location = default;
        return false;
    }
}
