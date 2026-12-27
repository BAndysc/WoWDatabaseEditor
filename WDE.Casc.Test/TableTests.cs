using System.Security.Cryptography;
using NUnit.Framework;
using WDE.Casc.Internal;

namespace WDE.Casc.Test;

public class LocalIndexTests
{
    [Test]
    public void Bucket_OfAKnownKey()
    {
        // the xor of the nine bytes is 0xA5 here, and its two halves xored give the bucket
        byte[] key = [0xA5, 0, 0, 0, 0, 0, 0, 0, 0];
        Assert.AreEqual(0xA ^ 0x5, Make.BucketOf(key));
        byte[] other = [0x01, 0x02, 0x04, 0x08, 0x10, 0x20, 0x40, 0x80, 0xFF];
        Assert.AreEqual(0, Make.BucketOf(other));
        byte[] third = [0x00, 0x00, 0x52, 0xE5, 0x14, 0xF8, 0x9D, 0x30, 0x2B];
        int folded = 0x52 ^ 0xE5 ^ 0x14 ^ 0xF8 ^ 0x9D ^ 0x30 ^ 0x2B;
        Assert.AreEqual((folded & 0xF) ^ (folded >> 4), Make.BucketOf(third));
    }

    [Test]
    public void Entry_PacksArchiveAndOffset()
    {
        // ten bits of archive above thirty bits of offset, big endian; the size little endian
        var entry = Make.IndexEntry(new byte[9], 291, 0x2345_6789, 0x00012345);
        CollectionAssert.AreEqual(new byte[] { 0x48, 0xE3, 0x45, 0x67, 0x89, 0x45, 0x23, 0x01, 0x00 }, entry.AsSpan(9).ToArray());
        var location = LocalIndex.DecodeLocation(entry.AsSpan(9), 5, 4, 30);
        Assert.AreEqual(291, location.Archive);
        Assert.AreEqual(0x2345_6789, location.Offset);
        Assert.AreEqual(0x00012345u, location.EncodedSize);

        // another split of the bits, as the header of an index can say
        location = LocalIndex.DecodeLocation(new byte[] { 0x00, 0x00, 0x00, 0x03, 0xFF, 1, 0, 0, 0 }, 5, 4, 8);
        Assert.AreEqual(3, location.Archive);
        Assert.AreEqual(0xFF, location.Offset);

        location = LocalIndex.DecodeLocation(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF }, 5, 4, 30);
        Assert.AreEqual(1023, location.Archive);
        Assert.AreEqual((1L << 30) - 1, location.Offset);
        Assert.AreEqual(uint.MaxValue, location.EncodedSize);
    }

    private static List<byte[]> KeysOfBucket(int bucket, int count, int seed)
    {
        var keys = new List<byte[]>();
        var random = new Random(seed);
        while (keys.Count < count)
        {
            var key = new byte[9];
            random.NextBytes(key);
            if (Make.BucketOf(key) == bucket)
                keys.Add(key);
        }
        return keys;
    }

    [TestCase(true)]
    [TestCase(false)]
    public void Find_InAFile(bool sorted)
    {
        var keys = KeysOfBucket(5, 500, 1);
        // keys which differ only in their last byte, and in their first
        keys.Add([1, 1, 1, 1, 1, 1, 1, 1, 0]);
        keys.Add([1, 1, 1, 1, 1, 1, 1, 1, 0xFF]);
        keys = keys.Where(k => Make.BucketOf(k) == 5).ToList();
        IEnumerable<byte[]> ordered = sorted
            ? keys.OrderBy(k => k, Comparer<byte[]>.Create((a, b) => a.AsSpan().SequenceCompareTo(b)))
            : keys;
        var entries = ordered.Select(k => Make.IndexEntry(k, k[0] & 3, k[1] * 1000 + k[2], (uint)(k[3] + 31))).ToList();
        var file = Make.IndexFile(5, entries);

        Assert.IsTrue(LocalIndex.TryParseHeader(file, out var header));
        Assert.AreEqual(5, header.Bucket);
        Assert.AreEqual(18, header.EntrySize);
        Assert.AreEqual(30, header.OffsetBits);
        Assert.AreEqual(keys.Count * 18, header.EntriesLength);

        var index = LocalIndex.FromSingleFile(file);
        Assert.AreEqual(keys.Count, index.Count);
        foreach (var key in keys)
        {
            Assert.IsTrue(index.TryFind(BitConverter.ToUInt64(key), key[8], out var location));
            Assert.AreEqual(key[0] & 3, location.Archive);
            Assert.AreEqual(key[1] * 1000 + key[2], location.Offset);
            Assert.AreEqual((uint)(key[3] + 31), location.EncodedSize);
        }

        foreach (var missing in KeysOfBucket(5, 200, 2))
            Assert.IsFalse(index.TryFind(BitConverter.ToUInt64(missing), missing[8], out _));
        // a key of another bucket is not looked for in this file at all
        foreach (var other in KeysOfBucket(6, 20, 3))
            Assert.IsFalse(index.TryFind(BitConverter.ToUInt64(other), other[8], out _));
    }

    [Test]
    public void NotAnIndexFile()
    {
        Assert.IsFalse(LocalIndex.TryParseHeader(new byte[10], out _));
        Assert.IsFalse(LocalIndex.TryParseHeader(new byte[200], out _));
        var file = Make.IndexFile(1, []);
        file[8] = 5; // another version
        Assert.IsFalse(LocalIndex.TryParseHeader(file, out _));
    }
}

public class EncodingTableTests
{
    [Test]
    public void Find_OverManyPages()
    {
        var random = new Random(1);
        var files = new List<(byte[] contentKey, long size, byte[][] encodedKeys)>();
        for (int i = 0; i < 2000; i++)
        {
            var encodedKeys = Enumerable.Range(0, i % 7 == 0 ? 3 : 1).Select(k => Make.Bytes(i * 10 + k + 100000, 16)).ToArray();
            long size = i == 5 ? 0x12_3456_789A : random.Next(1, 1 << 30);
            files.Add((Make.Bytes(i, 16), size, encodedKeys));
        }

        var data = Make.EncodingFile(files);
        long needed = EncodingTable.NeededLength(data);
        Assert.AreEqual(data.Length - 100, needed, "all but what is after the pages of content keys");

        // the table is made from the needed part only
        var table = new EncodingTable(data.AsSpan(0, (int)needed).ToArray());
        Assert.Greater(table.PageCount, 50);
        foreach (var file in files)
        {
            int entry = table.Find(new CascKey(file.contentKey));
            Assert.GreaterOrEqual(entry, 0);
            Assert.AreEqual(file.size, table.ContentSize(entry));
            Assert.AreEqual(file.encodedKeys.Length, table.KeyCount(entry));
            Assert.AreEqual(new CascKey(file.contentKey), table.ContentKey(entry));
            for (int k = 0; k < file.encodedKeys.Length; k++)
            {
                ulong first8 = table.EncodedKey(entry, k, out var ninth);
                Assert.AreEqual(BitConverter.ToUInt64(file.encodedKeys[k]), first8);
                Assert.AreEqual(file.encodedKeys[k][8], ninth);
            }
        }

        for (int i = 0; i < 500; i++)
            Assert.AreEqual(-1, table.Find(new CascKey(Make.Bytes(50000 + i, 16))));
        // before the first key and after the last one
        Assert.AreEqual(-1, table.Find(new CascKey(new byte[16])));
        var last = new byte[16];
        last.AsSpan().Fill(0xFF);
        Assert.AreEqual(-1, table.Find(new CascKey(last)));
    }

    [Test]
    public void DamagedFile_IsAnError()
    {
        var data = Make.EncodingFile([(Make.Bytes(1, 16), 10, [Make.Bytes(2, 16)])]);
        Assert.Throws<CascException>(() => new EncodingTable(data.AsSpan(0, 500).ToArray()));
        data[0] = (byte)'X';
        Assert.Throws<CascException>(() => new EncodingTable(data));
        Assert.Throws<CascException>(() => EncodingTable.NeededLength(new byte[5]));
    }
}

public class RootTableTests
{
    private const uint EnUS = (uint)CascLocale.EnUS;
    private const uint DeDE = (uint)CascLocale.DeDE;
    private const uint EnGB = (uint)CascLocale.EnGB;
    private const uint NoNames = (uint)CascContentFlags.NoNameHash;

    private static byte[] ContentKey(int n) => MD5.HashData(BitConverter.GetBytes(n));

    /// <summary>An ENCODING table with the files 0..count-1: the size of a file is its number + 1.</summary>
    private static EncodingTable Encoding(int count)
    {
        var files = Enumerable.Range(0, count).Select(n => (ContentKey(n), (long)n + 1, new[] { Make.Bytes(n, 16) }));
        return new EncodingTable(Make.EncodingFile(files));
    }

    private static Make.RootFile File(uint id, int content, string? name = null)
    {
        return new Make.RootFile(id, ContentKey(content), name == null ? 0 : CascStorage.HashFileName(name));
    }

    private static int ContentOf(RootTable root, EncodingTable encoding, uint id)
    {
        return root.TryGet(id, out var entry) ? (int)encoding.ContentSize(entry) - 1 : -1;
    }

    private static RootTable Parse(byte[] data, EncodingTable encoding, CascLocale locale = CascLocale.EnUS)
    {
        return RootTable.Parse(data, data.Length, encoding, locale);
    }

    [TestCase(CascRootFormat.Legacy)]
    [TestCase(CascRootFormat.Manifest)]
    [TestCase(CascRootFormat.ManifestV1)]
    [TestCase(CascRootFormat.ManifestV2)]
    public void EachFormat_FilesByNumberAndByName(CascRootFormat format)
    {
        var encoding = Encoding(100);
        var data = Make.Root(format,
            new Make.RootBlock(0, EnUS, File(5, 0, "a/one.txt"), File(6, 1, "a/two.txt"), File(100, 2, "b\\three.txt"), File(70000, 3, "four")),
            new Make.RootBlock(0x10, DeDE, File(5, 10, "a/one.txt"), File(7, 11, "de/only.txt")),
            new Make.RootBlock(0, 0, File(0, 20, "every/language"), File(63, 21, "x63"), File(64, 22, "x64"), File(65, 23, "x65")));

        var blocks = RootTable.ReadBlocks(data, out var readFormat);
        Assert.AreEqual(format, readFormat);
        Assert.AreEqual(3, blocks.Length);
        Assert.AreEqual(4, blocks[0].Count);
        Assert.AreEqual(EnUS, blocks[0].LocaleFlags);
        Assert.AreEqual(0x10u, blocks[1].ContentFlags);
        Assert.AreEqual(DeDE, blocks[1].LocaleFlags);

        var root = Parse(data, encoding);
        Assert.AreEqual(format, root.Format);
        Assert.AreEqual(8, root.FileCount);
        Assert.AreEqual(8, root.NamedFileCount);
        Assert.AreEqual(70000u, root.MaxFileId);
        Assert.AreEqual(0, ContentOf(root, encoding, 5), "the English file, not the German one");
        Assert.AreEqual(1, ContentOf(root, encoding, 6));
        Assert.AreEqual(2, ContentOf(root, encoding, 100));
        Assert.AreEqual(3, ContentOf(root, encoding, 70000));
        Assert.AreEqual(20, ContentOf(root, encoding, 0));
        Assert.AreEqual(21, ContentOf(root, encoding, 63));
        Assert.AreEqual(22, ContentOf(root, encoding, 64));
        Assert.AreEqual(23, ContentOf(root, encoding, 65));
        foreach (uint missing in new uint[] { 1, 4, 7, 62, 66, 99, 101, 69999, 70001, 1_000_000, uint.MaxValue })
            Assert.AreEqual(-1, ContentOf(root, encoding, missing), $"file {missing}");

        Assert.IsTrue(root.TryGetFileId(CascStorage.HashFileName("A\\ONE.TXT"), out var id));
        Assert.AreEqual(5u, id);
        Assert.IsTrue(root.TryGetFileId(CascStorage.HashFileName("b/three.txt"), out id));
        Assert.AreEqual(100u, id);
        Assert.IsTrue(root.TryGetFileId(CascStorage.HashFileName("every/language"), out id));
        Assert.AreEqual(0u, id);
        Assert.IsFalse(root.TryGetFileId(CascStorage.HashFileName("de/only.txt"), out _), "a file of another language");
        Assert.IsFalse(root.TryGetFileId(CascStorage.HashFileName("no/such/file"), out _));
        Assert.IsFalse(root.TryGetFileId(0, out _));

        var ids = new uint[20];
        Assert.AreEqual(8, root.CopyFileIds(ids));
        CollectionAssert.AreEqual(new uint[] { 0, 5, 6, 63, 64, 65, 100, 70000 }, ids.Take(8));

        // the German client sees its own files, and the ones for every language
        var german = Parse(data, encoding, CascLocale.DeDE);
        Assert.AreEqual(10, ContentOf(german, encoding, 5));
        Assert.AreEqual(11, ContentOf(german, encoding, 7));
        Assert.AreEqual(-1, ContentOf(german, encoding, 6));
        Assert.AreEqual(20, ContentOf(german, encoding, 0));

        // every language: the first entry in the order of the root is taken
        var all = Parse(data, encoding, CascLocale.All);
        Assert.AreEqual(0, ContentOf(all, encoding, 5));
        Assert.AreEqual(11, ContentOf(all, encoding, 7));
        Assert.AreEqual(9, all.FileCount);
    }

    [TestCase(CascRootFormat.Manifest)]
    [TestCase(CascRootFormat.ManifestV1)]
    [TestCase(CascRootFormat.ManifestV2)]
    public void BlocksWithoutNames(CascRootFormat format)
    {
        var encoding = Encoding(50);
        var data = Make.Root(format,
            new Make.RootBlock(NoNames, EnUS, File(10, 0), File(11, 1), File(500, 2)),
            new Make.RootBlock(0, EnUS, File(20, 3, "named.txt")),
            new Make.RootBlock(NoNames | 0x8, EnUS, File(30, 4)));

        var blocks = RootTable.ReadBlocks(data, out _);
        Assert.AreEqual(3, blocks.Length);
        Assert.AreEqual(-1, blocks[0].HashesOffset);
        Assert.GreaterOrEqual(blocks[1].HashesOffset, 0);
        Assert.AreEqual(NoNames | 0x8, blocks[2].ContentFlags);

        var root = Parse(data, encoding);
        Assert.AreEqual(5, root.FileCount);
        Assert.AreEqual(1, root.NamedFileCount);
        Assert.AreEqual(2, ContentOf(root, encoding, 500));
        Assert.AreEqual(4, ContentOf(root, encoding, 30));
        Assert.IsTrue(root.TryGetFileId(CascStorage.HashFileName("named.txt"), out var id));
        Assert.AreEqual(20u, id);
    }

    [Test]
    public void BlocksTheClientDoesNotLoad_AreSkipped()
    {
        var encoding = Encoding(50);
        var data = Make.Root(CascRootFormat.ManifestV1,
            new Make.RootBlock((uint)CascContentFlags.DoNotLoad, EnUS, File(1, 0, "one")),
            new Make.RootBlock((uint)CascContentFlags.LowViolence, EnUS, File(2, 1, "two")),
            new Make.RootBlock(0, EnUS, File(1, 5, "one"), File(3, 6, "three")));
        var root = Parse(data, encoding);
        Assert.AreEqual(5, ContentOf(root, encoding, 1));
        Assert.AreEqual(-1, ContentOf(root, encoding, 2));
        Assert.AreEqual(6, ContentOf(root, encoding, 3));
        Assert.IsFalse(root.TryGetFileId(CascStorage.HashFileName("two"), out _));
    }

    [Test]
    public void FileNotInEncoding_DoesNotCount_TheNextEntryIsTaken()
    {
        var encoding = Encoding(10);
        var data = Make.Root(CascRootFormat.Legacy,
            new Make.RootBlock(0, EnUS, File(1, 9999, "one"), File(2, 9998, "two")),
            new Make.RootBlock(0, 0, File(1, 3, "one")));
        var root = Parse(data, encoding);
        Assert.AreEqual(3, ContentOf(root, encoding, 1));
        Assert.AreEqual(-1, ContentOf(root, encoding, 2));
        Assert.AreEqual(1, root.FileCount);
        Assert.IsFalse(root.TryGetFileId(CascStorage.HashFileName("two"), out _));
    }

    [Test]
    public void FilesWithTheTopFlag_ComeAfterTheOthers()
    {
        var encoding = Encoding(10);
        var data = Make.Root(CascRootFormat.ManifestV1,
            new Make.RootBlock(0x80000000, EnUS, File(1, 1, "one"), File(2, 2, "two")),
            new Make.RootBlock(0, EnUS, File(1, 3, "one")));
        var root = Parse(data, encoding);
        Assert.AreEqual(3, ContentOf(root, encoding, 1));
        Assert.AreEqual(2, ContentOf(root, encoding, 2));
    }

    [Test]
    public void BritishEnglish_FallsBackToAmerican()
    {
        var encoding = Encoding(10);
        var data = Make.Root(CascRootFormat.Legacy,
            new Make.RootBlock(0, EnUS, File(1, 1, "one"), File(2, 2, "two")),
            new Make.RootBlock(0, EnGB, File(1, 3, "one")),
            new Make.RootBlock(0, DeDE, File(4, 4, "four")));
        var root = Parse(data, encoding, CascLocale.EnGB);
        Assert.AreEqual(3, ContentOf(root, encoding, 1), "the British file first");
        Assert.AreEqual(2, ContentOf(root, encoding, 2), "the American file when there is no British one");
        Assert.AreEqual(-1, ContentOf(root, encoding, 4));
    }

    [Test]
    public void ManyFiles_InManyBlocks()
    {
        // more files than one piece of the parallel work, with gaps between their numbers
        var encoding = Encoding(30000);
        var random = new Random(1);
        var files = new List<Make.RootFile>();
        uint id = 0;
        for (int i = 0; i < 30000; i++)
        {
            id += (uint)random.Next(1, 50);
            files.Add(File(id, i, "file" + i));
        }
        var data = Make.Root(CascRootFormat.Manifest,
            new Make.RootBlock(0, EnUS, files.Take(20000).ToArray()),
            new Make.RootBlock(0, 0, files.Skip(20000).ToArray()));
        var root = Parse(data, encoding);
        Assert.AreEqual(30000, root.FileCount);
        Assert.AreEqual(30000, root.NamedFileCount);
        for (int i = 0; i < files.Count; i++)
        {
            Assert.AreEqual(i, ContentOf(root, encoding, files[i].Id));
            Assert.IsTrue(root.TryGetFileId(files[i].NameHash, out var found));
            Assert.AreEqual(files[i].Id, found);
        }
        var ids = new uint[30000];
        Assert.AreEqual(30000, root.CopyFileIds(ids));
        CollectionAssert.AreEqual(files.Select(f => f.Id), ids);
    }

    [Test]
    public void DamagedRoot_IsAnError()
    {
        var encoding = Encoding(10);
        var data = Make.Root(CascRootFormat.ManifestV2, new Make.RootBlock(0, EnUS, File(1, 1, "one"), File(2, 2, "two")));
        Assert.Throws<CascException>(() => Parse(data.AsSpan(0, data.Length - 3).ToArray(), encoding));
        var legacy = Make.Root(CascRootFormat.Legacy, new Make.RootBlock(0, EnUS, File(1, 1, "one")));
        legacy[0] = 200; // more files than the block has bytes for
        Assert.Throws<CascException>(() => Parse(legacy, encoding));
    }
}
