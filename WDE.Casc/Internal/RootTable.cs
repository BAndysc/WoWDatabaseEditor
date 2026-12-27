using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace WDE.Casc.Internal;

/// <summary>
/// The root file of a World of Warcraft storage: for the number of a file (and, where the root has it, for the hash
/// of its name) the entry of the file in the ENCODING table. Of the entries a file has (one for each language or
/// kind) one is picked when the root is read, so a lookup is one step.
/// </summary>
internal sealed class RootTable
{
    private const uint ManifestMagic = 0x4D465354; // the bytes "TSFM"
    private const uint NotFound = uint.MaxValue;
    // more than any client has by far: a bigger number means the file is not a root file
    private const uint MaxSupportedFileId = 1u << 28;

    // one bit for each file number, the count of the bits before each word, and the entries of the files in the order of their numbers
    private ulong[] present = [];
    private uint[] rank = [];
    private uint[] entries = [];

    // open addressing table: hash of the name -> number of the file; a zero hash is a free slot
    private ulong[] hashKeys = [];
    private uint[] hashValues = [];

    public CascRootFormat Format { get; private set; }
    public int FileCount => entries.Length;
    public int NamedFileCount { get; private set; }
    public uint MaxFileId { get; private set; }

    /// <summary>One block of the root: files which share their flags.</summary>
    internal struct Block
    {
        public int Count;
        public uint ContentFlags;
        public uint LocaleFlags;
        public int IdsOffset;
        public int KeysOffset;
        public int KeyStride;
        public int HashesOffset; // -1: the block has no hashes of names
        public int HashStride;
        public int First; // where the files of the block are in the temporary arrays, -1: the block is not used
    }

    /// <summary>Finds the entry (in the ENCODING table) of a file by its number.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGet(uint fileId, out int encodingEntry)
    {
        uint word = fileId >> 6;
        var bitmap = present;
        if (word < (uint)bitmap.Length)
        {
            ulong bits = bitmap[word];
            ulong bit = 1UL << (int)(fileId & 63);
            if ((bits & bit) != 0)
            {
                encodingEntry = (int)entries[rank[word] + (uint)BitOperations.PopCount(bits & (bit - 1))];
                return true;
            }
        }
        encodingEntry = -1;
        return false;
    }

    /// <summary>Finds the number of a file by the hash of its name.</summary>
    public bool TryGetFileId(ulong nameHash, out uint fileId)
    {
        var keys = hashKeys;
        if (keys.Length != 0 && nameHash != 0)
        {
            int mask = keys.Length - 1;
            int slot = (int)nameHash & mask;
            while (true)
            {
                ulong key = keys[slot];
                if (key == nameHash)
                {
                    fileId = hashValues[slot];
                    return true;
                }
                if (key == 0)
                    break;
                slot = (slot + 1) & mask;
            }
        }
        fileId = 0;
        return false;
    }

    /// <summary>Writes the numbers of all the files, in rising order. Returns how many were written.</summary>
    public int CopyFileIds(Span<uint> destination)
    {
        int written = 0;
        for (int word = 0; word < present.Length && written < destination.Length; word++)
        {
            ulong bits = present[word];
            while (bits != 0 && written < destination.Length)
            {
                destination[written++] = (uint)(word * 64 + BitOperations.TrailingZeroCount(bits));
                bits &= bits - 1;
            }
        }
        return written;
    }

    /// <summary>Splits a root file into its blocks, and says which kind of root it is.</summary>
    internal static Block[] ReadBlocks(ReadOnlySpan<byte> data, out CascRootFormat format)
    {
        int position = 0;
        format = CascRootFormat.Legacy;
        if (data.Length >= 12 && BinaryPrimitives.ReadUInt32LittleEndian(data) == ManifestMagic)
        {
            // After the magic either the two counts of files, or (newer) the size of the header and a version
            // before them. A count of files is never as small as the size of a header.
            uint second = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(4));
            uint third = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(8));
            if (second is >= 20 and <= 64 && third is >= 1 and < 16)
            {
                format = third switch
                {
                    1 => CascRootFormat.ManifestV1,
                    2 => CascRootFormat.ManifestV2,
                    _ => throw new CascException($"A root file of version {third} is not supported")
                };
                position = (int)second;
            }
            else
            {
                format = CascRootFormat.Manifest;
                position = 12;
            }
        }

        var blocks = new List<Block>();
        while (position < data.Length)
        {
            var block = new Block { First = -1 };
            if (format == CascRootFormat.ManifestV2)
            {
                // the flags are in three parts here, and the languages come before them
                if (data.Length - position < 17)
                    throw new CascException("The root file is damaged");
                block.Count = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(position));
                block.LocaleFlags = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(position + 4));
                block.ContentFlags = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(position + 8)) |
                                     BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(position + 12)) |
                                     ((uint)data[position + 16] << 17);
                position += 17;
            }
            else
            {
                if (data.Length - position < 12)
                    throw new CascException("The root file is damaged");
                block.Count = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(position));
                block.ContentFlags = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(position + 4));
                block.LocaleFlags = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(position + 8));
                position += 12;
            }

            long count = block.Count;
            long size;
            block.IdsOffset = position;
            if (format == CascRootFormat.Legacy)
            {
                // a key and a hash for each file, one after another
                block.KeysOffset = position + block.Count * 4;
                block.KeyStride = 24;
                block.HashesOffset = block.KeysOffset + 16;
                block.HashStride = 24;
                size = count * (4 + 24);
            }
            else
            {
                // all the keys, then (unless the block has no names) all the hashes
                bool named = (block.ContentFlags & (uint)CascContentFlags.NoNameHash) == 0;
                block.KeysOffset = position + block.Count * 4;
                block.KeyStride = 16;
                block.HashesOffset = named ? block.KeysOffset + block.Count * 16 : -1;
                block.HashStride = 8;
                size = count * (4 + 16 + (named ? 8 : 0));
            }

            if (count < 0 || size > data.Length - position)
                throw new CascException("The root file is damaged, or of a kind which is not known");
            position += (int)size;
            blocks.Add(block);
        }

        return blocks.ToArray();
    }

    private static bool IsLoaded(in Block block)
    {
        // blocks the client never reads, and the ones for the low violence version of the game
        return (block.ContentFlags & (uint)(CascContentFlags.DoNotLoad | CascContentFlags.LowViolence)) == 0;
    }

    private static bool IsForLocale(in Block block, uint localeMask)
    {
        return block.LocaleFlags == 0 || (block.LocaleFlags & localeMask) != 0;
    }

    /// <summary>Reads a root file. The encoded form of each file is looked up in the ENCODING table right away:
    /// a file which is not there does not count.</summary>
    public static RootTable Parse(byte[] data, int length, EncodingTable encoding, CascLocale locale)
    {
        var table = new RootTable();
        var blocks = ReadBlocks(data.AsSpan(0, length), out var format);
        table.Format = format;

        // The languages to take files of, best first: British English falls back to American, and the
        // Portuguese of Portugal to the one of Brazil, as their clients share most files.
        uint mask = (uint)locale;
        Span<uint> passes = stackalloc uint[2];
        int passCount = 1;
        passes[0] = mask;
        if (locale == CascLocale.EnGB)
            passes[passCount++] = (uint)CascLocale.EnUS;
        else if (locale == CascLocale.PtPT)
            passes[passCount++] = (uint)CascLocale.PtBR;
        uint anyMask = passes[0] | (passCount > 1 ? passes[1] : 0);

        int total = 0;
        for (int i = 0; i < blocks.Length; i++)
        {
            if (!IsLoaded(blocks[i]) || !IsForLocale(blocks[i], anyMask) || blocks[i].Count == 0)
                continue;
            blocks[i].First = total;
            total += blocks[i].Count;
        }

        // The number of each file: stored as steps from the number before.
        var ids = GC.AllocateUninitializedArray<uint>(total);
        var found = GC.AllocateUninitializedArray<uint>(total);
        for (int b = 0; b < blocks.Length; b++)
        {
            ref readonly var block = ref blocks[b];
            if (block.First < 0)
                continue;
            var steps = MemoryMarshal.Cast<byte, uint>(data.AsSpan(block.IdsOffset, block.Count * 4));
            var target = ids.AsSpan(block.First, block.Count);
            uint id = 0;
            for (int i = 0; i < steps.Length; i++)
            {
                id += BitConverter.IsLittleEndian ? steps[i] : BinaryPrimitives.ReverseEndianness(steps[i]);
                target[i] = id++;
            }
        }

        // The slow part, on all cores: the entry of each file in the ENCODING table. Blocks are of very
        // different sizes, so the work is cut in pieces of the same size, not in blocks.
        const int PieceSize = 4096;
        var pieces = new List<(int block, int start)>();
        for (int b = 0; b < blocks.Length; b++)
        {
            if (blocks[b].First < 0)
                continue;
            for (int start = 0; start < blocks[b].Count; start += PieceSize)
                pieces.Add((b, start));
        }

        Parallel.For(0, pieces.Count, p =>
        {
            var (b, first) = pieces[p];
            var block = blocks[b];
            ref byte start = ref MemoryMarshal.GetArrayDataReference(data);
            int end = Math.Min(block.Count, first + PieceSize);
            for (int i = first; i < end; i++)
            {
                var key = Unsafe.ReadUnaligned<CascKey>(ref Unsafe.Add(ref start, block.KeysOffset + i * block.KeyStride));
                int entry = encoding.Find(key);
                found[block.First + i] = entry < 0 ? NotFound : (uint)entry;
            }
        });

        uint maxId = 0;
        for (int i = 0; i < total; i++)
        {
            if (found[i] != NotFound && ids[i] > maxId)
                maxId = ids[i];
        }
        if (maxId > MaxSupportedFileId)
            throw new CascException("The root file is damaged, or of a kind which is not known");
        table.MaxFileId = maxId;

        // Pick one entry for each file: the first in the order of the root, files whose top flag is not set
        // before the others, the wanted language before its fallback.
        var byId = GC.AllocateUninitializedArray<uint>((int)maxId + 1);
        byId.AsSpan().Fill(NotFound);
        int fileCount = 0;
        int namedUpperBound = 0;
        for (uint topFlag = 0; topFlag <= 1; topFlag++)
        {
            for (int pass = 0; pass < passCount; pass++)
            {
                foreach (ref readonly var block in blocks.AsSpan())
                {
                    if (block.First < 0 || block.ContentFlags >> 31 != topFlag || !IsForLocale(block, passes[pass]))
                        continue;
                    for (int i = 0; i < block.Count; i++)
                    {
                        uint entry = found[block.First + i];
                        if (entry == NotFound)
                            continue;
                        ref uint slot = ref byId[ids[block.First + i]];
                        if (slot == NotFound)
                        {
                            slot = entry;
                            fileCount++;
                        }
                    }
                }
            }
        }

        foreach (ref readonly var block in blocks.AsSpan())
            if (block.First >= 0 && block.HashesOffset >= 0)
                namedUpperBound += block.Count;

        // Pack the table: most numbers are not used.
        int words = (int)(maxId / 64) + 1;
        table.present = new ulong[words];
        table.rank = new uint[words];
        table.entries = GC.AllocateUninitializedArray<uint>(fileCount);
        int next = 0;
        for (int word = 0; word < words; word++)
        {
            table.rank[word] = (uint)next;
            ulong bits = 0;
            int end = Math.Min(64, byId.Length - word * 64);
            var slice = byId.AsSpan(word * 64, end);
            for (int bit = 0; bit < slice.Length; bit++)
            {
                if (slice[bit] != NotFound)
                {
                    bits |= 1UL << bit;
                    table.entries[next++] = slice[bit];
                }
            }
            table.present[word] = bits;
        }

        if (namedUpperBound > 0)
            table.BuildNameHashes(data, blocks, ids, found, namedUpperBound);
        return table;
    }

    private void BuildNameHashes(byte[] data, Block[] blocks, uint[] ids, uint[] found, int upperBound)
    {
        int capacity = 16;
        while (capacity < (long)upperBound * 3 / 2)
            capacity *= 2;
        var keys = new ulong[capacity];
        var values = new uint[capacity];
        int mask = capacity - 1;
        int count = 0;
        foreach (ref readonly var block in blocks.AsSpan())
        {
            if (block.First < 0 || block.HashesOffset < 0)
                continue;
            for (int i = 0; i < block.Count; i++)
            {
                if (found[block.First + i] == NotFound)
                    continue;
                ulong hash = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(block.HashesOffset + i * block.HashStride, 8));
                if (hash == 0)
                    continue;
                int slot = (int)hash & mask;
                while (keys[slot] != 0 && keys[slot] != hash)
                    slot = (slot + 1) & mask;
                if (keys[slot] == 0)
                {
                    keys[slot] = hash;
                    values[slot] = ids[block.First + i];
                    count++;
                }
            }
        }

        hashKeys = keys;
        hashValues = values;
        NamedFileCount = count;
    }
}
