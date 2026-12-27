using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using WDE.Casc.Internal;

namespace WDE.Casc.Test;

/// <summary>Writers of the formats of a storage, small and simple: the tests make their data with them.</summary>
internal static class Make
{
    public static byte[] Bytes(int seed, int length)
    {
        var data = new byte[length];
        new Random(seed).NextBytes(data);
        return data;
    }

    /// <summary>Bytes which pack well: words of a small set.</summary>
    public static byte[] Text(int seed, int length)
    {
        var random = new Random(seed);
        var words = new[] { "world", "maps", "azeroth", "kalimdor", "texture", ".blp", ".m2", "\\", "creature", " " };
        var text = new StringBuilder();
        while (text.Length < length)
            text.Append(words[random.Next(words.Length)]);
        return Encoding.ASCII.GetBytes(text.ToString(0, length));
    }

    public static byte[] Zlib(byte[] data, CompressionLevel level = CompressionLevel.Optimal)
    {
        var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, level, true))
            zlib.Write(data);
        return output.ToArray();
    }

    public static byte[] Deflate(byte[] data, CompressionLevel level = CompressionLevel.Optimal)
    {
        var output = new MemoryStream();
        using (var deflate = new DeflateStream(output, level, true))
            deflate.Write(data);
        return output.ToArray();
    }

    public static byte[] Concat(params byte[][] parts)
    {
        var result = new byte[parts.Sum(p => p.Length)];
        int at = 0;
        foreach (var part in parts)
        {
            part.CopyTo(result, at);
            at += part.Length;
        }
        return result;
    }

    // ---- frames of BLTE

    public static byte[] PlainFrame(byte[] content) => Concat([(byte)'N'], content);

    public static byte[] ZlibFrame(byte[] content) => Concat([(byte)'Z'], Zlib(content));

    public static byte[] NestedFrame(byte[] blte) => Concat([(byte)'F'], blte);

    /// <summary>An encrypted frame around another frame.</summary>
    public static byte[] EncryptedFrame(ulong keyName, byte[] key, uint vector, int frameIndex, byte[] innerFrame, char cipher = 'S')
    {
        var encrypted = (byte[])innerFrame.Clone();
        ulong low = BinaryPrimitives.ReadUInt64LittleEndian(key);
        ulong high = BinaryPrimitives.ReadUInt64LittleEndian(key.AsSpan(8));
        ulong mixed = vector ^ (uint)frameIndex;
        if (cipher == 'S')
            Salsa20.Transform(encrypted, low, high, mixed);
        else
            Arc4.TransformFrame(encrypted, low, high, mixed);

        var header = new byte[1 + 1 + 8 + 1 + 4 + 1];
        header[0] = (byte)'E';
        header[1] = 8;
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(2), keyName);
        header[10] = 4;
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(11), vector);
        header[15] = (byte)cipher;
        return Concat(header, encrypted);
    }

    /// <summary>BLTE data with a table of frames.</summary>
    public static byte[] Blte(params (byte[] frame, int contentSize)[] frames)
    {
        int headerSize = 12 + frames.Length * 24;
        var header = new byte[headerSize];
        "BLTE"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), (uint)headerSize);
        header[8] = 0x0F;
        header[9] = (byte)(frames.Length >> 16);
        header[10] = (byte)(frames.Length >> 8);
        header[11] = (byte)frames.Length;
        for (int i = 0; i < frames.Length; i++)
        {
            var entry = header.AsSpan(12 + i * 24);
            BinaryPrimitives.WriteUInt32BigEndian(entry, (uint)frames[i].frame.Length);
            BinaryPrimitives.WriteUInt32BigEndian(entry.Slice(4), (uint)frames[i].contentSize);
            MD5.HashData(frames[i].frame, entry.Slice(8, 16));
        }
        return Concat([header, ..frames.Select(f => f.frame)]);
    }

    /// <summary>BLTE data with no table: all of it is one frame.</summary>
    public static byte[] BlteSingle(byte[] frame)
    {
        var header = new byte[8];
        "BLTE"u8.CopyTo(header);
        return Concat(header, frame);
    }

    // ---- the index

    public static byte[] IndexEntry(ReadOnlySpan<byte> key, int archive, long offset, uint encodedSize, int offsetBits = 30)
    {
        var entry = new byte[18];
        key.Slice(0, 9).CopyTo(entry);
        ulong packed = ((ulong)archive << offsetBits) | (ulong)offset;
        for (int i = 0; i < 5; i++)
            entry[9 + i] = (byte)(packed >> ((4 - i) * 8));
        BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(14), encodedSize);
        return entry;
    }

    public static byte[] IndexFile(int bucket, IEnumerable<byte[]> entries, int offsetBits = 30)
    {
        var all = Concat(entries.ToArray());
        var file = new byte[0x28 + all.Length + 64];
        BinaryPrimitives.WriteUInt32LittleEndian(file, 16);
        var header = file.AsSpan(8);
        BinaryPrimitives.WriteUInt16LittleEndian(header, 7);
        header[2] = (byte)bucket;
        header[4] = 4;
        header[5] = 5;
        header[6] = 9;
        header[7] = (byte)offsetBits;
        BinaryPrimitives.WriteUInt64LittleEndian(header.Slice(8), 1UL << offsetBits);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(0x20), (uint)all.Length);
        all.CopyTo(file, 0x28);
        return file;
    }

    public static int BucketOf(ReadOnlySpan<byte> key)
    {
        return LocalIndex.BucketOf(BinaryPrimitives.ReadUInt64LittleEndian(key), key[8]);
    }

    // ---- the ENCODING file

    /// <summary>An ENCODING file with pages of content keys only. Each file: its content key, its size, its encoded keys.</summary>
    public static byte[] EncodingFile(IEnumerable<(byte[] contentKey, long size, byte[][] encodedKeys)> files, int pageSizeKb = 1)
    {
        var sorted = files.OrderBy(f => f.contentKey, Comparer<byte[]>.Create((a, b) => a.AsSpan().SequenceCompareTo(b))).ToList();
        int pageSize = pageSizeKb * 1024;
        var pages = new List<byte[]>();
        var firstKeys = new List<byte[]>();
        var page = new MemoryStream();
        foreach (var file in sorted)
        {
            int entrySize = 22 + file.encodedKeys.Length * 16;
            if (page.Length + entrySize > pageSize)
            {
                pages.Add(Pad(page.ToArray(), pageSize));
                page = new MemoryStream();
            }
            if (page.Length == 0)
                firstKeys.Add(file.contentKey);
            page.WriteByte((byte)file.encodedKeys.Length);
            page.WriteByte((byte)(file.size >> 32));
            var size = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(size, (uint)file.size);
            page.Write(size);
            page.Write(file.contentKey);
            foreach (var key in file.encodedKeys)
                page.Write(key);
        }
        if (page.Length > 0)
            pages.Add(Pad(page.ToArray(), pageSize));

        var strings = "z\0n\0"u8.ToArray();
        var header = new byte[22];
        header[0] = (byte)'E';
        header[1] = (byte)'N';
        header[2] = 1;
        header[3] = 16;
        header[4] = 16;
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(5), (ushort)pageSizeKb);
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(7), (ushort)pageSizeKb);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(9), (uint)pages.Count);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(13), 0);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(18), (uint)strings.Length);

        var index = new MemoryStream();
        for (int i = 0; i < pages.Count; i++)
        {
            index.Write(firstKeys[i]);
            index.Write(MD5.HashData(pages[i]));
        }
        // what comes after the pages of content keys is not read: some bytes stand for it
        return Concat([header, strings, index.ToArray(), ..pages, Bytes(1, 100)]);
    }

    private static byte[] Pad(byte[] data, int size)
    {
        var padded = new byte[size];
        data.CopyTo(padded, 0);
        return padded;
    }

    // ---- the root

    public record RootFile(uint Id, byte[] ContentKey, ulong NameHash);

    public record RootBlock(uint ContentFlags, uint LocaleFlags, params RootFile[] Files);

    public static byte[] Root(CascRootFormat format, params RootBlock[] blocks)
    {
        var output = new MemoryStream();
        var writer = new BinaryWriter(output);
        int total = blocks.Sum(b => b.Files.Length);
        int named = blocks.Where(b => (b.ContentFlags & (uint)CascContentFlags.NoNameHash) == 0).Sum(b => b.Files.Length);
        if (format != CascRootFormat.Legacy)
        {
            writer.Write("TSFM"u8);
            if (format != CascRootFormat.Manifest)
            {
                writer.Write(24);
                writer.Write(format == CascRootFormat.ManifestV1 ? 1 : 2);
            }
            writer.Write(total);
            writer.Write(named);
            if (format != CascRootFormat.Manifest)
                writer.Write(0);
        }

        foreach (var block in blocks)
        {
            writer.Write(block.Files.Length);
            if (format == CascRootFormat.ManifestV2)
            {
                // the flags in their three parts: the low ones, the high ones, and the bits from 17 on in a byte
                writer.Write(block.LocaleFlags);
                writer.Write(block.ContentFlags & 0x1FFFFu & ~0x1FE0000u);
                writer.Write(block.ContentFlags & 0xFE000000u);
                writer.Write((byte)((block.ContentFlags >> 17) & 0xFF));
            }
            else
            {
                writer.Write(block.ContentFlags);
                writer.Write(block.LocaleFlags);
            }

            uint previous = 0;
            bool first = true;
            foreach (var file in block.Files)
            {
                writer.Write(first ? file.Id : file.Id - previous - 1);
                previous = file.Id;
                first = false;
            }

            if (format == CascRootFormat.Legacy)
            {
                foreach (var file in block.Files)
                {
                    writer.Write(file.ContentKey);
                    writer.Write(file.NameHash);
                }
            }
            else
            {
                foreach (var file in block.Files)
                    writer.Write(file.ContentKey);
                if ((block.ContentFlags & (uint)CascContentFlags.NoNameHash) == 0)
                    foreach (var file in block.Files)
                        writer.Write(file.NameHash);
            }
        }

        writer.Flush();
        return output.ToArray();
    }
}

/// <summary>Makes a whole storage in a folder: archives, index, ENCODING, root and the configuration files.</summary>
internal sealed class StorageBuilder
{
    private readonly MemoryStream archive = new();
    private readonly List<(byte[] key, long offset, uint size)> indexEntries = new();
    private readonly List<(byte[] contentKey, long size, byte[][] encodedKeys)> encodingEntries = new();
    private readonly List<Make.RootBlock> rootBlocks = new();

    public CascRootFormat RootFormat { get; set; } = CascRootFormat.ManifestV2;
    public string Tags { get; set; } = "OSX enUS speech?:OSX enUS text?";
    public bool ArchiveHeaders { get; set; } = true;

    /// <summary>Puts encoded data into the archive and the index. Returns its encoded key.</summary>
    public byte[] AddEncoded(byte[] blte)
    {
        var encodedKey = MD5.HashData(blte);
        long offset = archive.Length;
        if (ArchiveHeaders)
            archive.Write(new byte[Blte.ArchiveHeaderSize]);
        archive.Write(blte);
        indexEntries.Add((encodedKey, offset, (uint)(archive.Length - offset)));
        return encodedKey;
    }

    /// <summary>Adds a file with this content, encoded as given. Returns its content key.</summary>
    public byte[] AddContent(byte[] content, byte[] blte)
    {
        var contentKey = MD5.HashData(content);
        encodingEntries.Add((contentKey, content.Length, [AddEncoded(blte)]));
        return contentKey;
    }

    /// <summary>Adds a file with this content, packed in one frame.</summary>
    public byte[] AddContent(byte[] content)
    {
        return AddContent(content, Make.Blte((Make.ZlibFrame(content), content.Length)));
    }

    public void AddRootBlock(Make.RootBlock block) => rootBlocks.Add(block);

    public void Write(string gameFolder)
    {
        var rootContent = Make.Root(RootFormat, rootBlocks.ToArray());
        var rootKey = AddContent(rootContent);

        var encodingContent = Make.EncodingFile(encodingEntries);
        var encodingBlte = Make.Blte(
            (Make.PlainFrame(encodingContent.AsSpan(0, 22).ToArray()), 22),
            (Make.ZlibFrame(encodingContent.AsSpan(22).ToArray()), encodingContent.Length - 22));
        var encodingEncodedKey = AddEncoded(encodingBlte);

        var data = Path.Combine(gameFolder, "Data", "data");
        Directory.CreateDirectory(data);
        File.WriteAllBytes(Path.Combine(data, "data.000"), archive.ToArray());
        foreach (var bucket in indexEntries.GroupBy(e => Make.BucketOf(e.key)))
        {
            var entries = bucket.OrderBy(e => e.key, Comparer<byte[]>.Create((a, b) => a.AsSpan().SequenceCompareTo(b)))
                .Select(e => Make.IndexEntry(e.key, 0, e.offset, e.size));
            // an older file of the same bucket, with nothing in it: the newer one must be taken
            File.WriteAllBytes(Path.Combine(data, $"{bucket.Key:x2}00000001.idx"), Make.IndexFile(bucket.Key, []));
            File.WriteAllBytes(Path.Combine(data, $"{bucket.Key:x2}00000002.idx"), Make.IndexFile(bucket.Key, entries));
        }

        const string buildKey = "00112233445566778899aabbccddeeff";
        var config = Path.Combine(gameFolder, "Data", "config", "00", "11");
        Directory.CreateDirectory(config);
        File.WriteAllText(Path.Combine(config, buildKey),
            "# Build Configuration\n\n" +
            $"root = {Convert.ToHexStringLower(rootKey)}\n" +
            $"encoding = {Convert.ToHexStringLower(MD5.HashData(encodingContent))} {Convert.ToHexStringLower(encodingEncodedKey)}\n" +
            $"encoding-size = {encodingContent.Length} {encodingBlte.Length}\n" +
            "build-name = WOW-1test\n");
        File.WriteAllText(Path.Combine(gameFolder, ".build.info"),
            "Branch!STRING:0|Active!DEC:1|Build Key!HEX:16|CDN Key!HEX:16|Tags!STRING:0|Version!STRING:0|Product!STRING:0\n" +
            $"eu|0|ffffffffffffffffffffffffffffffff||{Tags}|1.0.0.1|wow_other\n" +
            $"eu|1|{buildKey}||{Tags}|1.2.3.4|wow\n");
    }
}
