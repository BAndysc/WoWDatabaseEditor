using System.Buffers;
using System.Text;
using WDE.Casc.Internal;

namespace WDE.Casc;

/// <summary>
/// A local CASC storage of World of Warcraft (the "Data" folder of a game), opened for reading.
/// All the methods can be called from many threads at once: there is no lock on the way of a read, and a read
/// into a buffer of the caller allocates nothing.
/// </summary>
public sealed class CascStorage : IDisposable
{
    private readonly LocalIndex index;
    private readonly EncodingTable encoding;
    private readonly RootTable root;
    private readonly DataArchives archives;
    private readonly ConfigFile buildConfig;
    private readonly ConfigFile? cdnConfig;
    private readonly bool verify;

    /// <summary>The line of ".build.info" the storage was opened for.</summary>
    public CascProductInfo Product { get; }

    /// <summary>The languages files are taken for.</summary>
    public CascLocale Locale { get; }

    /// <summary>The kind of the root file.</summary>
    public CascRootFormat RootFormat => root.Format;

    /// <summary>How many files the root has (for the languages of the storage).</summary>
    public int FileCount => root.FileCount;

    /// <summary>How many files can be found by name.</summary>
    public int NamedFileCount => root.NamedFileCount;

    /// <summary>The biggest number of a file.</summary>
    public uint MaxFileDataId => root.MaxFileId;

    /// <summary>How many encoded files the local index knows.</summary>
    public int IndexEntryCount => index.Count;

    /// <summary>The name of the build ("WOW-60257patch11.1.0_Retail").</summary>
    public string BuildName => buildConfig.Get("build-name") ?? "";

    /// <summary>The keys for the encrypted parts of files. Keys can be added at any time.</summary>
    public TactKeyTable Keys { get; }

    private CascStorage(CascProductInfo product, CascLocale locale, LocalIndex index, EncodingTable encoding, RootTable root,
        DataArchives archives, ConfigFile buildConfig, ConfigFile? cdnConfig, TactKeyTable keys, bool verify)
    {
        Product = product;
        Locale = locale;
        this.index = index;
        this.encoding = encoding;
        this.root = root;
        this.archives = archives;
        this.buildConfig = buildConfig;
        this.cdnConfig = cdnConfig;
        this.verify = verify;
        Keys = keys;
    }

    /// <summary>The products installed in a game folder (the folder which has the ".build.info" file).</summary>
    public static IReadOnlyList<CascProductInfo> GetProducts(string gameFolder)
    {
        var path = Path.Combine(gameFolder, BuildInfo.FileName);
        if (!File.Exists(path))
            throw new CascException("The folder has no .build.info file: it is not a game with a CASC storage");
        return BuildInfo.Parse(File.ReadAllText(path));
    }

    /// <summary>Opens the storage of a game folder (the folder which has the ".build.info" file).</summary>
    public static CascStorage Open(string gameFolder, CascOpenOptions? options = null)
    {
        options ??= new CascOpenOptions();
        var products = GetProducts(gameFolder);
        CascProductInfo? product;
        if (options.Product != null)
        {
            product = products.FirstOrDefault(p => p.Product.Equals(options.Product, StringComparison.OrdinalIgnoreCase));
            if (product == null)
                throw new CascException($"The product '{options.Product}' is not installed in this folder (installed: {string.Join(", ", products.Select(p => p.Product))})");
        }
        else
            product = products.FirstOrDefault(p => p.Active) ?? products.FirstOrDefault();
        if (product == null || product.BuildKey.Length < 4)
            throw new CascException("The .build.info file names no build");

        var dataFolder = Path.Combine(gameFolder, "Data");
        var buildConfigPath = ConfigFile.PathOf(dataFolder, product.BuildKey);
        if (!File.Exists(buildConfigPath))
            throw new CascException("The build configuration of the product is not in the storage");
        var buildConfig = ConfigFile.Parse(File.ReadAllText(buildConfigPath));
        ConfigFile? cdnConfig = null;
        if (product.CdnKey.Length >= 4 && ConfigFile.PathOf(dataFolder, product.CdnKey) is var cdnPath && File.Exists(cdnPath))
            cdnConfig = ConfigFile.Parse(File.ReadAllText(cdnPath));

        var locale = options.Locale;
        if (locale == CascLocale.None)
            locale = BuildInfo.LocalesOfTags(product.Tags);
        if (locale == CascLocale.None)
            locale = CascLocale.All;

        var keys = options.Keys ?? new TactKeyTable();
        if (product.KeyRing.Length >= 4 && ConfigFile.PathOf(dataFolder, product.KeyRing) is var keyRingPath && File.Exists(keyRingPath))
            keys.AddKeysFromText(File.ReadAllText(keyRingPath));

        var archiveFolder = Path.Combine(dataFolder, "data");
        if (!Directory.Exists(archiveFolder))
            throw new CascException("The game folder has no Data/data folder");
        var index = LocalIndex.Load(archiveFolder);
        var archives = new DataArchives(archiveFolder, 1 << Math.Clamp(40 - index.OffsetBits, 1, 16));
        try
        {
            var encoding = LoadEncoding(buildConfig, index, archives, keys);

            var rootKeyText = buildConfig.Get("root", 0);
            if (rootKeyText == null || !CascKey.TryParse(rootKeyText, out var rootKey))
                throw new CascException("The build configuration names no root file");
            int rootEntry = encoding.Find(rootKey);
            if (rootEntry < 0 || !TryLocate(encoding, index, rootEntry, out var rootLocation))
                throw new CascException("The root file is not in the storage");
            long rootSize = encoding.ContentSize(rootEntry);
            var rootReader = BlteFrameReader.Open(archives.Get(rootLocation.Archive), rootLocation.Offset, rootLocation.EncodedSize, rootSize);
            if (rootReader.ContentSize > int.MaxValue)
                throw new CascException("The root file is too big");
            var rootData = GC.AllocateUninitializedArray<byte>((int)rootReader.ContentSize);
            rootReader.Decode(0, rootReader.FrameCount, rootData, keys);
            var root = RootTable.Parse(rootData, rootData.Length, encoding, locale);

            var storage = new CascStorage(product, locale, index, encoding, root, archives, buildConfig, cdnConfig, keys, options.VerifyFrames);
            if (options.LoadKeysFromClientTables)
                ClientKeyTables.Load(storage);
            return storage;
        }
        catch
        {
            archives.Dispose();
            throw;
        }
    }

    private static EncodingTable LoadEncoding(ConfigFile buildConfig, LocalIndex index, DataArchives archives, TactKeyTable keys)
    {
        // The line has the content key and the encoded key of the file: the encoded key is the way in,
        // as the file itself is what maps content keys to encoded keys.
        var encodedKeyText = buildConfig.Get("encoding", 1);
        if (encodedKeyText == null || !CascKey.TryParse(encodedKeyText, out var encodedKey))
            throw new CascException("The build configuration names no ENCODING file");
        if (!index.TryFind(encodedKey.Low, (byte)encodedKey.High, out var location))
            throw new CascException("The ENCODING file is not in the storage");
        long.TryParse(buildConfig.Get("encoding-size", 0), out var contentSize);

        var reader = BlteFrameReader.Open(archives.Get(location.Archive), location.Offset, location.EncodedSize, contentSize);
        if (reader.FrameCount == 0)
            throw new CascException("The ENCODING file of the storage is empty");

        // Only the first part of the file is needed (the pages of content keys); the rest, about as big, is
        // skipped. The first frame has the header, which says where that part ends.
        long firstEnd = reader.ContentEnd(0);
        if (firstEnd > int.MaxValue)
            throw new CascException("The ENCODING file is too big");
        var first = GC.AllocateUninitializedArray<byte>((int)firstEnd);
        reader.Decode(0, 1, first, keys);
        long needed = EncodingTable.NeededLength(first);
        int frames = reader.FramesFor(needed);
        if (frames <= 1)
            return new EncodingTable(first);

        long length = reader.ContentEnd(frames - 1);
        if (length > int.MaxValue)
            throw new CascException("The ENCODING file is too big");
        var data = GC.AllocateUninitializedArray<byte>((int)length);
        first.CopyTo(data.AsSpan());
        reader.Decode(1, frames - 1, data, keys);
        return new EncodingTable(data);
    }

    private static bool TryLocate(EncodingTable encoding, LocalIndex index, int entry, out ArchiveLocation location)
    {
        // a file can have several encoded forms: any which is in the local archives will do
        int count = encoding.KeyCount(entry);
        for (int i = 0; i < count; i++)
        {
            ulong first8 = encoding.EncodedKey(entry, i, out var ninth);
            if (index.TryFind(first8, ninth, out location))
                return true;
        }
        location = default;
        return false;
    }

    /// <summary>A value of the build configuration of the storage ("build-name", "root", ...), or null.</summary>
    public string? GetBuildConfigValue(string name) => buildConfig.Get(name);

    /// <summary>A value of the CDN configuration of the storage ("archives", ...), or null.</summary>
    public string? GetCdnConfigValue(string name) => cdnConfig?.Get(name);

    /// <summary>The hash the root file has for the name of a file. The case of the letters and the kind of the slashes do not matter.</summary>
    public static ulong HashFileName(ReadOnlySpan<char> name) => Jenkins.HashFileName(name);

    // ---- finding a file

    /// <summary>The number of a file by its name. Only for the files the root has the hash of the name of:
    /// all of them in the clients before 8.2, few in the later ones.</summary>
    public bool TryGetFileDataId(ReadOnlySpan<char> name, out uint fileDataId)
    {
        return root.TryGetFileId(Jenkins.HashFileName(name), out fileDataId);
    }

    /// <summary>The number of a file by the hash of its name (see <see cref="HashFileName"/>).</summary>
    public bool TryGetFileDataId(ulong nameHash, out uint fileDataId) => root.TryGetFileId(nameHash, out fileDataId);

    /// <summary>The content key of a file.</summary>
    public bool TryGetContentKey(uint fileDataId, out CascKey contentKey)
    {
        if (root.TryGet(fileDataId, out var entry))
        {
            contentKey = encoding.ContentKey(entry);
            return true;
        }
        contentKey = default;
        return false;
    }

    /// <summary>Writes the numbers of all the files of the storage, in rising order. The destination should have
    /// room for <see cref="FileCount"/> numbers. Returns how many were written.</summary>
    public int CopyFileDataIds(Span<uint> destination) => root.CopyFileIds(destination);

    private bool TryResolve(uint fileDataId, out ArchiveLocation location, out long size)
    {
        if (root.TryGet(fileDataId, out var entry) && TryLocate(encoding, index, entry, out location))
        {
            size = encoding.ContentSize(entry);
            return true;
        }
        location = default;
        size = 0;
        return false;
    }

    private bool TryResolve(in CascKey contentKey, out ArchiveLocation location, out long size)
    {
        int entry = encoding.Find(contentKey);
        if (entry >= 0 && TryLocate(encoding, index, entry, out location))
        {
            size = encoding.ContentSize(entry);
            return true;
        }
        location = default;
        size = 0;
        return false;
    }

    /// <summary>Is the file in the storage, with its data in the local archives.</summary>
    public bool FileExists(uint fileDataId) => TryResolve(fileDataId, out _, out _);

    /// <summary>Is the file in the storage, with its data in the local archives.</summary>
    public bool FileExists(ReadOnlySpan<char> name) => TryGetFileDataId(name, out var id) && FileExists(id);

    /// <summary>Is a file with this content key in the storage, with its data in the local archives.</summary>
    public bool FileExists(in CascKey contentKey) => TryResolve(contentKey, out _, out _);

    /// <summary>The size of a file. False when the storage does not have the file.</summary>
    public bool TryGetSize(uint fileDataId, out long size) => TryResolve(fileDataId, out _, out size);

    /// <summary>The size of a file. False when the storage does not have the file.</summary>
    public bool TryGetSize(ReadOnlySpan<char> name, out long size)
    {
        size = 0;
        return TryGetFileDataId(name, out var id) && TryGetSize(id, out size);
    }

    /// <summary>The size of the file with a content key. False when the storage does not have the file.</summary>
    public bool TryGetSize(in CascKey contentKey, out long size) => TryResolve(contentKey, out _, out size);

    // ---- reading a file

    /// <summary>Reads a file into the destination and returns how many bytes were written, or -1 when the storage
    /// does not have the file. A destination shorter than the file gets the start of the file.
    /// A part of the file which is encrypted with a key the storage does not have reads as zeros.</summary>
    public int Read(uint fileDataId, Span<byte> destination)
    {
        if (!TryResolve(fileDataId, out var location, out var size))
            return -1;
        return ReadAt(location, size, destination);
    }

    /// <summary>Reads a file by its name. See <see cref="Read(uint,Span{byte})"/>.</summary>
    public int Read(ReadOnlySpan<char> name, Span<byte> destination)
    {
        if (!TryGetFileDataId(name, out var id))
            return -1;
        return Read(id, destination);
    }

    /// <summary>Reads the file with a content key. See <see cref="Read(uint,Span{byte})"/>.</summary>
    public int Read(in CascKey contentKey, Span<byte> destination)
    {
        if (!TryResolve(contentKey, out var location, out var size))
            return -1;
        return ReadAt(location, size, destination);
    }

    /// <summary>Reads a whole file into a buffer from the shared pool. Dispose the buffer when done with it.</summary>
    public bool TryReadPooled(uint fileDataId, out CascPooledBuffer buffer)
    {
        if (!TryResolve(fileDataId, out var location, out var size))
        {
            buffer = default;
            return false;
        }
        return ReadPooled(location, size, out buffer);
    }

    /// <summary>Reads a whole file, by its name, into a buffer from the shared pool. Dispose the buffer when done with it.</summary>
    public bool TryReadPooled(ReadOnlySpan<char> name, out CascPooledBuffer buffer)
    {
        if (!TryGetFileDataId(name, out var id))
        {
            buffer = default;
            return false;
        }
        return TryReadPooled(id, out buffer);
    }

    /// <summary>Reads the whole file with a content key into a buffer from the shared pool. Dispose the buffer when done with it.</summary>
    public bool TryReadPooled(in CascKey contentKey, out CascPooledBuffer buffer)
    {
        if (!TryResolve(contentKey, out var location, out var size))
        {
            buffer = default;
            return false;
        }
        return ReadPooled(location, size, out buffer);
    }

    private bool ReadPooled(in ArchiveLocation location, long size, out CascPooledBuffer buffer)
    {
        if (size > Array.MaxLength)
            throw new CascException("The file is too big for one buffer");
        var array = ArrayPool<byte>.Shared.Rent((int)size);
        try
        {
            int read = ReadAt(location, size, array.AsSpan(0, (int)size));
            buffer = new CascPooledBuffer(array, read);
            return true;
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(array);
            throw;
        }
    }

    private int ReadAt(in ArchiveLocation location, long size, Span<byte> destination)
    {
        int want = (int)Math.Min(size, destination.Length);
        if (want == 0)
            return 0;
        int encodedSize = (int)location.EncodedSize;
        if (encodedSize < 8)
            throw new CascException("A file of the storage is too short");

        // One read for the whole encoded file, into a buffer this thread keeps, then the frames are decoded
        // straight to the destination.
        var handle = archives.Get(location.Archive);
        var buffer = Scratch.Rent(encodedSize, out var pooled);
        try
        {
            var encoded = buffer.AsSpan(0, encodedSize);
            Blte.ReadFully(handle, encoded, location.Offset);
            var target = destination.Slice(0, want);
            int written = Blte.Decode(encoded.Slice(Blte.DataStart(encoded)), target, Keys, verify);
            if (written < want)
                target.Slice(written).Clear();
            return want;
        }
        finally
        {
            Scratch.Return(buffer, pooled);
        }
    }

    /// <summary>Closes the archives. Reads which are running on other threads end with an error.</summary>
    public void Dispose() => archives.Dispose();
}
