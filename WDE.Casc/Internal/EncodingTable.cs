using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace WDE.Casc.Internal;

/// <summary>
/// The ENCODING file: for the content key of a file, its size and its encoded key(s). The pages of the file are
/// kept as they are; a key is found by halving over the first key of each page and then walking one page.
/// </summary>
internal sealed class EncodingTable
{
    private const int HeaderSize = 22;

    private readonly byte[] data;
    private readonly int pagesStart;
    private readonly int pageSize;
    private readonly int pageCount;
    // the first key of each page as two big endian numbers, so they compare in the order of the bytes
    private readonly ulong[] firstKeys;

    /// <summary>How many bytes from the start of the ENCODING file are needed to look content keys up:
    /// the header, the block of strings, the index of the pages and the pages of content keys.</summary>
    public static long NeededLength(ReadOnlySpan<byte> header)
    {
        ReadHeader(header, out var pageSize, out var pageCount, out var stringsSize);
        return HeaderSize + stringsSize + (long)pageCount * 32 + (long)pageCount * pageSize;
    }

    private static void ReadHeader(ReadOnlySpan<byte> header, out int pageSize, out int pageCount, out long stringsSize)
    {
        if (header.Length < HeaderSize || header[0] != 'E' || header[1] != 'N')
            throw new CascException("The ENCODING file of the storage is damaged");
        if (header[2] != 1 || header[3] != 16 || header[4] != 16)
            throw new CascException("An ENCODING file of this version is not supported");
        pageSize = BinaryPrimitives.ReadUInt16BigEndian(header.Slice(5)) * 1024;
        pageCount = (int)BinaryPrimitives.ReadUInt32BigEndian(header.Slice(9));
        stringsSize = BinaryPrimitives.ReadUInt32BigEndian(header.Slice(18));
    }

    /// <summary>Makes the table from the start of the decoded ENCODING file (at least <see cref="NeededLength"/> bytes).</summary>
    public EncodingTable(byte[] data)
    {
        ReadHeader(data, out pageSize, out pageCount, out var stringsSize);
        long indexStart = HeaderSize + stringsSize;
        long pages = indexStart + (long)pageCount * 32;
        if (pageSize < 64 || pages + (long)pageCount * pageSize > data.Length)
            throw new CascException("The ENCODING file of the storage is cut");
        this.data = data;
        pagesStart = (int)pages;

        firstKeys = new ulong[pageCount * 2];
        for (int i = 0; i < pageCount; i++)
        {
            var key = data.AsSpan((int)indexStart + i * 32, 16);
            firstKeys[i * 2] = BinaryPrimitives.ReadUInt64BigEndian(key);
            firstKeys[i * 2 + 1] = BinaryPrimitives.ReadUInt64BigEndian(key.Slice(8));
        }
    }

    public int PageCount => pageCount;

    /// <summary>Finds a content key. Returns where its entry is (to give to the other methods), or -1.</summary>
    public int Find(in CascKey key)
    {
        ulong high = BinaryPrimitives.ReverseEndianness(key.Low);
        ulong low = BinaryPrimitives.ReverseEndianness(key.High);

        // the last page whose first key is not after the key
        int first = 0, last = pageCount - 1, page = -1;
        var keys = firstKeys;
        while (first <= last)
        {
            int middle = (first + last) >> 1;
            ulong pageHigh = keys[middle * 2];
            if (pageHigh < high || (pageHigh == high && keys[middle * 2 + 1] <= low))
            {
                page = middle;
                first = middle + 1;
            }
            else
                last = middle - 1;
        }
        if (page < 0)
            return -1;

        // an entry: the count of encoded keys, the size of the content (5 bytes), the content key, the encoded keys
        ref byte start = ref MemoryMarshal.GetArrayDataReference(data);
        int position = pagesStart + page * pageSize;
        int end = position + pageSize;
        while (position + 22 <= end)
        {
            int keyCount = Unsafe.Add(ref start, position);
            if (keyCount == 0)
                break;
            if (Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref start, position + 6)) == key.Low &&
                Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref start, position + 14)) == key.High)
                return position + 22 + keyCount * 16 <= end ? position : -1;
            position += 22 + keyCount * 16;
        }
        return -1;
    }

    /// <summary>How many encoded keys an entry has.</summary>
    public int KeyCount(int entry) => data[entry];

    /// <summary>The size of the content of the file of an entry.</summary>
    public long ContentSize(int entry)
    {
        return ((long)data[entry + 1] << 32) | BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(entry + 2, 4));
    }

    /// <summary>The first nine bytes of an encoded key of an entry: eight as a little endian number, and the ninth.</summary>
    public ulong EncodedKey(int entry, int index, out byte ninth)
    {
        int at = entry + 22 + index * 16;
        ninth = data[at + 8];
        return BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(at, 8));
    }

    /// <summary>The content key of an entry.</summary>
    public CascKey ContentKey(int entry) => new(data.AsSpan(entry + 6, 16));
}
