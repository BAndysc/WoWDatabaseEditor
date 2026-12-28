using System.Buffers.Binary;
using NUnit.Framework;

namespace WDE.Casc.Test;

/// <summary>A whole storage, made in a temporary folder, opened and read as a game folder would be.</summary>
public class StorageTests
{
    private const ulong KeyName = 0x0BADF00D0BADF00D;
    private static readonly byte[] Key = Make.Bytes(123, 16);

    private string folder = "";
    private readonly Dictionary<uint, byte[]> contents = new();

    [SetUp]
    public void SetUp()
    {
        folder = Path.Combine(Path.GetTempPath(), "wde-casc-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        contents.Clear();
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(folder))
            Directory.Delete(folder, true);
    }

    private StorageBuilder Build(CascRootFormat format)
    {
        var builder = new StorageBuilder { RootFormat = format };
        var files = new List<Make.RootFile>();
        var random = new Random(1);

        void Add(uint id, string? name, byte[] content, byte[]? blte = null)
        {
            contents[id] = content;
            var key = blte == null ? builder.AddContent(content) : builder.AddContent(content, blte);
            files.Add(new Make.RootFile(id, key, name == null ? 0 : CascStorage.HashFileName(name)));
        }

        // files of many sizes, in one packed frame each
        for (uint i = 0; i < 300; i++)
        {
            var content = i % 3 == 0 ? Make.Bytes((int)i, random.Next(1, 3000)) : Make.Text((int)i, random.Next(1, 60000));
            Add(1000 + i * 3, $"World\\Maps\\Test\\file{i}.dat", content);
        }

        // a file of several frames of every kind
        var a = Make.Text(1, 40000);
        var b = Make.Bytes(2, 5000);
        var c = Make.Text(3, 20000);
        var d = Make.Text(4, 7000);
        Add(50, "Mixed.bin", Make.Concat(a, b, c, d), Make.Blte(
            (Make.ZlibFrame(a), a.Length),
            (Make.PlainFrame(b), b.Length),
            (Make.EncryptedFrame(KeyName, Key, 0x55AA55AA, 2, Make.ZlibFrame(c)), c.Length),
            (Make.NestedFrame(Make.Blte((Make.ZlibFrame(d), d.Length))), d.Length)));
        // a file with no table of frames
        Add(51, "Single.bin", Make.Text(5, 12345), Make.BlteSingle(Make.ZlibFrame(Make.Text(5, 12345))));
        // a file with nothing in it
        Add(52, "Empty.bin", [], Make.Blte());

        files.Sort((x, y) => x.Id.CompareTo(y.Id));
        builder.AddRootBlock(new Make.RootBlock(0, (uint)CascLocale.EnUS, files.ToArray()));

        // the same number in German: must not be taken
        var german = builder.AddContent(Make.Text(999, 100));
        builder.AddRootBlock(new Make.RootBlock(0, (uint)CascLocale.DeDE, new Make.RootFile(50, german, CascStorage.HashFileName("Mixed.bin"))));

        // a file the root has, but whose data is not in the archives
        builder.AddRootBlock(new Make.RootBlock(0, 0, new Make.RootFile(9, Make.Bytes(4242, 16), CascStorage.HashFileName("NotHere.bin"))));
        return builder;
    }

    private CascStorage Open(CascRootFormat format, Action<StorageBuilder>? change = null, CascOpenOptions? options = null)
    {
        var builder = Build(format);
        change?.Invoke(builder);
        builder.Write(folder);
        options ??= new CascOpenOptions();
        options.Keys ??= MakeKeys();
        return CascStorage.Open(folder, options);
    }

    private static TactKeyTable MakeKeys()
    {
        var keys = new TactKeyTable();
        keys.AddKey(KeyName, Key);
        return keys;
    }

    [TestCase(CascRootFormat.Legacy)]
    [TestCase(CascRootFormat.Manifest)]
    [TestCase(CascRootFormat.ManifestV1)]
    [TestCase(CascRootFormat.ManifestV2)]
    public void OpenAndReadEverything(CascRootFormat format)
    {
        using var storage = Open(format);
        Assert.AreEqual(format, storage.RootFormat);
        Assert.AreEqual("wow", storage.Product.Product);
        Assert.AreEqual("1.2.3.4", storage.Product.Version);
        Assert.AreEqual("WOW-1test", storage.BuildName);
        Assert.AreEqual(CascLocale.EnUS, storage.Locale);
        Assert.AreEqual(contents.Count, storage.FileCount);
        Assert.AreEqual(contents.Count, storage.NamedFileCount);

        var ids = new uint[storage.FileCount];
        Assert.AreEqual(ids.Length, storage.CopyFileDataIds(ids));
        CollectionAssert.AreEqual(contents.Keys.OrderBy(k => k), ids);

        var buffer = new byte[100_000];
        foreach (var (id, content) in contents)
        {
            Assert.IsTrue(storage.FileExists(id));
            Assert.IsTrue(storage.TryGetSize(id, out var size));
            Assert.AreEqual(content.Length, size);
            Assert.AreEqual(content.Length, storage.Read(id, buffer), $"file {id}");
            Assert.IsTrue(buffer.AsSpan(0, content.Length).SequenceEqual(content), $"file {id}");

            Assert.IsTrue(storage.TryReadPooled(id, out var pooled));
            using (pooled)
            {
                Assert.AreEqual(content.Length, pooled.Length);
                Assert.IsTrue(pooled.Span.SequenceEqual(content));
            }

            Assert.IsTrue(storage.TryGetContentKey(id, out var contentKey));
            Assert.IsTrue(storage.TryGetSize(contentKey, out size));
            Assert.AreEqual(content.Length, size);
            Assert.AreEqual(content.Length, storage.Read(contentKey, buffer));
            Assert.IsTrue(buffer.AsSpan(0, content.Length).SequenceEqual(content));
        }

        Assert.IsFalse(storage.FileExists(1u));
        Assert.IsFalse(storage.TryGetSize(1u, out _));
        Assert.AreEqual(-1, storage.Read(1u, buffer));
        Assert.IsFalse(storage.TryReadPooled(1u, out _));
        Assert.AreEqual(-1, storage.Read(new CascKey(Make.Bytes(31337, 16)), buffer));
    }

    [Test]
    public void ReadByName()
    {
        using var storage = Open(CascRootFormat.Legacy);
        var buffer = new byte[100_000];
        Assert.IsTrue(storage.TryGetFileDataId("world/maps/test/FILE7.dat", out var id));
        Assert.AreEqual(1000u + 7 * 3, id);
        Assert.IsTrue(storage.FileExists("World\\Maps\\Test\\file7.dat"));
        Assert.IsTrue(storage.TryGetSize("World\\Maps\\Test\\file7.dat", out var size));
        Assert.AreEqual(contents[id].Length, size);
        Assert.AreEqual(size, storage.Read("WORLD\\MAPS\\TEST\\FILE7.DAT", buffer));
        Assert.IsTrue(buffer.AsSpan(0, (int)size).SequenceEqual(contents[id]));
        Assert.IsTrue(storage.TryReadPooled("mixed.bin", out var pooled));
        using (pooled)
            Assert.IsTrue(pooled.Span.SequenceEqual(contents[50]));

        Assert.IsFalse(storage.FileExists("World\\Maps\\Test\\nothing.dat"));
        Assert.IsFalse(storage.TryGetSize("World\\Maps\\Test\\nothing.dat", out _));
        Assert.AreEqual(-1, storage.Read("World\\Maps\\Test\\nothing.dat", buffer));
        Assert.IsFalse(storage.TryReadPooled("World\\Maps\\Test\\nothing.dat", out _));
    }

    [Test]
    public void FileOfTheRootWithoutLocalData_DoesNotExist()
    {
        using var storage = Open(CascRootFormat.ManifestV1);
        Assert.IsFalse(storage.FileExists("NotHere.bin"));
        Assert.IsFalse(storage.FileExists(9u));
        Assert.AreEqual(-1, storage.Read(9u, new byte[10]));
    }

    [Test]
    public void ShortBuffer_GetsTheStartOfTheFile()
    {
        using var storage = Open(CascRootFormat.ManifestV2);
        var content = contents[50];
        foreach (int length in new[] { 0, 1, 39999, 40000, 40001, 45000, 45001, 65000, 65001, content.Length - 1 })
        {
            var buffer = new byte[length + 8];
            buffer.AsSpan().Fill(0xEE);
            Assert.AreEqual(length, storage.Read(50u, buffer.AsSpan(0, length)));
            Assert.IsTrue(buffer.AsSpan(0, length).SequenceEqual(content.AsSpan(0, length)), $"length {length}");
            Assert.IsTrue(buffer.AsSpan(length).IndexOfAnyExcept((byte)0xEE) < 0);
        }
    }

    [Test]
    public void MissingKey_ThatPartReadsAsZeros_UntilTheKeyIsAdded()
    {
        var keys = new TactKeyTable(false);
        using var storage = Open(CascRootFormat.ManifestV1, options: new CascOpenOptions { Keys = keys });
        Assert.AreSame(keys, storage.Keys);
        var content = contents[50];
        var buffer = new byte[content.Length];
        Assert.AreEqual(content.Length, storage.Read(50u, buffer));
        Assert.IsTrue(buffer.AsSpan(0, 45000).SequenceEqual(content.AsSpan(0, 45000)));
        Assert.IsTrue(buffer.AsSpan(45000, 20000).IndexOfAnyExcept((byte)0) < 0, "the encrypted frame is zeros");
        Assert.IsTrue(buffer.AsSpan(65000).SequenceEqual(content.AsSpan(65000)));
        Assert.AreEqual(KeyName, keys.LastMissingKey);

        keys.AddKey(KeyName, Key);
        Assert.AreEqual(content.Length, storage.Read(50u, buffer));
        Assert.IsTrue(buffer.AsSpan().SequenceEqual(content));
    }

    [Test]
    public void VerifyFrames_ReadsGoodData_AndFindsDamage()
    {
        using (var storage = Open(CascRootFormat.Manifest, options: new CascOpenOptions { VerifyFrames = true }))
        {
            var buffer = new byte[100_000];
            foreach (var (id, content) in contents)
            {
                Assert.AreEqual(content.Length, storage.Read(id, buffer));
                Assert.IsTrue(buffer.AsSpan(0, content.Length).SequenceEqual(content));
            }
        }

        // one byte of the archive changed, in the middle of the frames of the first files
        var archive = Path.Combine(folder, "Data", "data", "data.000");
        var bytes = File.ReadAllBytes(archive);
        bytes[2000] ^= 0x40;
        File.WriteAllBytes(archive, bytes);
        using var damaged = CascStorage.Open(folder, new CascOpenOptions { VerifyFrames = true, Keys = MakeKeys() });
        int errors = 0;
        var output = new byte[100_000];
        foreach (var id in contents.Keys)
        {
            try
            {
                damaged.Read(id, output);
            }
            catch (CascException)
            {
                errors++;
            }
        }
        Assert.AreEqual(1, errors);
    }

    [Test]
    public void FilesWithoutTheHeaderOfTheArchive()
    {
        using var storage = Open(CascRootFormat.ManifestV1, b => b.ArchiveHeaders = false);
        var buffer = new byte[100_000];
        foreach (var (id, content) in contents)
        {
            Assert.AreEqual(content.Length, storage.Read(id, buffer));
            Assert.IsTrue(buffer.AsSpan(0, content.Length).SequenceEqual(content));
        }
    }

    [Test]
    public void Products_AndTheLanguagesOfTheTags()
    {
        using (Open(CascRootFormat.Legacy, b => b.Tags = "Windows x86_64 EU? deDE speech?:Windows x86_64 EU? deDE text?"))
        {
        }

        var products = CascStorage.GetProducts(folder);
        Assert.AreEqual(2, products.Count);
        Assert.AreEqual("wow_other", products[0].Product);
        Assert.IsFalse(products[0].Active);
        Assert.AreEqual("wow", products[1].Product);
        Assert.IsTrue(products[1].Active);

        // the language of the tags: the German file of number 50 is taken now
        using (var german = CascStorage.Open(folder))
        {
            Assert.AreEqual(CascLocale.DeDE, german.Locale);
            Assert.IsTrue(german.TryGetSize(50u, out var size));
            Assert.AreEqual(100, size);
        }

        // and the language asked for wins over the tags
        using (var english = CascStorage.Open(folder, new CascOpenOptions { Locale = CascLocale.EnUS, Product = "WOW" }))
        {
            Assert.IsTrue(english.TryGetSize(50u, out var size));
            Assert.AreEqual(contents[50].Length, size);
        }

        Assert.Throws<CascException>(() => CascStorage.Open(folder, new CascOpenOptions { Product = "wow_classic" }));
        // the other product is in the list, but its build is not in the storage
        Assert.Throws<CascException>(() => CascStorage.Open(folder, new CascOpenOptions { Product = "wow_other" }));
        Assert.Throws<CascException>(() => CascStorage.Open(Path.Combine(folder, "Data")));
    }

    [Test]
    public void ManyThreads_ReadTheSameStorage()
    {
        using var storage = Open(CascRootFormat.ManifestV2);
        var ids = contents.Keys.ToArray();
        int wrong = 0;
        Parallel.For(0, 12, new ParallelOptions { MaxDegreeOfParallelism = 12 }, worker =>
        {
            var buffer = new byte[100_000];
            var random = new Random(worker);
            for (int i = 0; i < 2000; i++)
            {
                uint id = ids[random.Next(ids.Length)];
                int read = storage.Read(id, buffer);
                if (read != contents[id].Length || !buffer.AsSpan(0, read).SequenceEqual(contents[id]))
                    Interlocked.Increment(ref wrong);
            }
        });
        Assert.AreEqual(0, wrong);
    }

#if !DEBUG // only optimized code keeps everything on the stack
    [Test]
    public void SteadyReads_AllocateNothing()
    {
        using var storage = Open(CascRootFormat.ManifestV2);
        var ids = contents.Keys.ToArray();
        var buffer = new byte[100_000];
        const string name = "World\\Maps\\Test\\file11.dat";
        // long enough for the runtime to be done with compiling the code, which allocates on this thread
        for (int round = 0; round < 4; round++)
        {
            foreach (var id in ids)
            {
                storage.FileExists(id);
                storage.TryGetSize(id, out _);
                storage.Read(id, buffer);
            }
            storage.Read(name, buffer);
            storage.TryGetSize(name, out _);
            storage.FileExists(name);
            Thread.Sleep(150);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        long total = 0;
        foreach (var id in ids)
        {
            if (storage.FileExists(id) && storage.TryGetSize(id, out var size))
                total += storage.Read(id, buffer.AsSpan(0, (int)size));
        }
        total += storage.Read(name, buffer);
        storage.TryGetSize(name, out _);
        storage.FileExists(name);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.AreEqual(0, allocated);
        Assert.Greater(total, 0);
    }
#endif

    [Test]
    public void ClientKeyTables_GiveTheirKeys()
    {
        // the two tables of the client, each with one section: rows of plain bytes, then the numbers of the rows
        static byte[] Table(int rowSize, params (uint id, byte[] row)[] rows)
        {
            const int header = 4 + 4 + 128 + 68;
            var file = new byte[header + 40 + rows.Length * (rowSize + 4)];
            "WDC5"u8.CopyTo(file);
            var counts = file.AsSpan(4 + 4 + 128);
            BinaryPrimitives.WriteInt32LittleEndian(counts, rows.Length);
            BinaryPrimitives.WriteInt32LittleEndian(counts.Slice(8), rowSize);
            BinaryPrimitives.WriteUInt16LittleEndian(counts.Slice(36), 4);
            BinaryPrimitives.WriteInt32LittleEndian(counts.Slice(64), 1);
            var section = file.AsSpan(header);
            BinaryPrimitives.WriteInt32LittleEndian(section.Slice(8), header + 40);
            BinaryPrimitives.WriteInt32LittleEndian(section.Slice(12), rows.Length);
            BinaryPrimitives.WriteInt32LittleEndian(section.Slice(24), rows.Length * 4);
            for (int i = 0; i < rows.Length; i++)
            {
                rows[i].row.CopyTo(file, header + 40 + i * rowSize);
                BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(header + 40 + rows.Length * rowSize + i * 4), rows[i].id);
            }
            return file;
        }

        var nameBytes = new byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(nameBytes, KeyName);
        var lookup = Table(8, (7, nameBytes), (8, Make.Bytes(1, 8)), (9, Make.Bytes(2, 8)));
        var keyTable = Table(16, (7, Key), (8, new byte[16]));

        var keys = new TactKeyTable(false);
        using var storage = Open(CascRootFormat.ManifestV2, b =>
        {
            b.AddRootBlock(new Make.RootBlock((uint)CascContentFlags.NoNameHash, 0,
                new Make.RootFile(1302850, b.AddContent(keyTable), 0),
                new Make.RootFile(1302851, b.AddContent(lookup), 0)));
        }, new CascOpenOptions { Keys = keys });

        // the row with a key, not the row whose key is zeros, not the row with no key at all
        Assert.AreEqual(1, keys.Count);
        var read = new byte[16];
        Assert.IsTrue(keys.TryGetKey(KeyName, read));
        CollectionAssert.AreEqual(Key, read);

        var buffer = new byte[contents[50].Length];
        storage.Read(50u, buffer);
        Assert.IsTrue(buffer.AsSpan().SequenceEqual(contents[50]));
        Assert.AreEqual(0, keys.MissingKeyCount);
    }
}
