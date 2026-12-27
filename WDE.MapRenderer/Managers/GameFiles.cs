using Nito.AsyncEx;
using TheEngine;
using WDE.Common.MPQ;
using WDE.Common.Services.MessageBox;
using WDE.Common.Tasks;
using WDE.Common.Utils;
using WDE.MpqReader;
using WDE.MpqReader.Readers;
using WDE.MpqReader.Structures;

namespace WDE.MapRenderer.Managers;

public class GameFiles : IGameFiles, IDisposable
{
    private static SemaphoreSlim semaphore = null!;
    private static readonly AsyncLocal<bool> readsAhead = new();

    public void ReadAheadOfOthers() => readsAhead.Value = true;

    private readonly IMpqService mpqService;
    private readonly IMessageBoxService messageBoxService;
    private readonly IMainThread mainThread;
    private readonly Engine engine;
    private IMpqArchive mpqSync;

    // Reads run concurrently on separate cloned archive handles (thread-safe across distinct handles),
    // cloned lazily up to maxArchives so we only pay the archive-open cost for concurrency actually used.
    private int maxArchives;
    private readonly Stack<IMpqArchive> availableArchives = new();
    private readonly List<IMpqArchive> allArchives = new(); // every clone, for disposal
    private readonly object archivePoolLock = new();
    private readonly object cloneLock = new();

    public GameFilesVersion WoWVersion { get; private set; }
    
    public GameFiles(IMpqService mpqService,
        IMessageBoxService messageBoxService,
        IMainThread mainThread,
        Engine engine)
    {
        this.mpqService = mpqService;
        this.messageBoxService = messageBoxService;
        this.mainThread = mainThread;
        this.engine = engine;
    }

    public bool Initialize()
    {
        return TryOpenMpq(out mpqSync);
    }

    private bool TryOpenMpq(out IMpqArchive syncArchive)
    {
        syncArchive = null!;
        try
        {
            syncArchive = mpqService.Open();
            WoWVersion = mpqService.Version ?? GameFilesVersion.Wrath_3_3_5a;
            // mpqSync stays out of the async pool (ReadFileSyncLocked uses it under lock); clones are lazy
            maxArchives = syncArchive.Library == MpqLibrary.Managed ? 20 : 8;
            semaphore = new SemaphoreSlim(maxArchives);
            return true;
        }
        catch (DllNotFoundException e)
        {
            // CascLib (Legion and newer clients) or StormLib is a native library next to the editor; the raw
            // DllNotFoundException is a page of dlopen search paths that tells the user nothing
            Console.WriteLine(e);
            var library = e.Message.Contains("casc", StringComparison.OrdinalIgnoreCase) ? "CascLib" :
                e.Message.Contains("storm", StringComparison.OrdinalIgnoreCase) ? "StormLib" : "A native library";
            var fileName = library == "CascLib" ? NativeLibraryFileName("casc") : library == "StormLib" ? NativeLibraryFileName("storm") : null;
            mainThread.Dispatch(() => messageBoxService.ShowDialog(new MessageBoxFactory<bool>()
                .SetTitle("Game files")
                .SetMainInstruction($"Couldn't open the game files: {library} is missing")
                .SetContent((library == "CascLib" ? "Reading Legion and newer clients (CASC storage) needs CascLib. " : "") +
                            (fileName != null ? $"Put {fileName} next to the editor and open the 3D view again." : e.Message))
                .WithButton("Ok", false)
                .Build()).ListenErrors());
            syncArchive?.Dispose();
            syncArchive = null!;
            return false;
        }
        catch (Exception e)
        {
            var message = e.Message;
            // TryOpenMpq runs on the game thread, dialogs must be created on the UI thread
            mainThread.Dispatch(() => messageBoxService.ShowDialog(new MessageBoxFactory<bool>()
                .SetTitle("Invalid MPQ")
                .SetMainInstruction("Couldn't parse game MPQ.")
                .SetContent(message + "\n\nAre you using modified game files?")
                .WithButton("Ok", false)
                .Build()).ListenErrors());
            syncArchive?.Dispose();
            syncArchive = null!;
            return false;
        }
    }

    private static string NativeLibraryFileName(string name) =>
        OperatingSystem.IsWindows() ? $"{name}.dll" : OperatingSystem.IsMacOS() ? $"lib{name}.dylib" : $"lib{name}.so";

    // a place for a file which a model or a building leaves empty: there is nothing to look for
    private static bool IsNoFile(FileId fileId) =>
        fileId.FileType == FileId.Type.FileName && string.IsNullOrEmpty(fileId.FileName.ToString()) ||
        fileId.FileType == FileId.Type.FileId && fileId.FileDataId == 0; // the same in the clients which name files by numbers

    public async ValueTask<PooledArray<byte>?> ReadFile(FileId fileId, bool silent = false, int? maxReadBytes = null)
    {
        if (IsNoFile(fileId))
            return null;

        var bytes = await ReadFileInBackground(fileId, silent, maxReadBytes).ConfigureAwait(false);
        await engine.EnterGameLoop;
        return bytes;
    }

    public async ValueTask<PooledArray<byte>?> ReadFileInBackground(FileId fileId, bool silent = false, int? maxReadBytes = null)
    {
        if (IsNoFile(fileId))
            return null;

        // uncomment to make loading faster, but laggier
        // hard to decide if it's worth it
        /*lock (mpqSync)
        {
            var size = mpqSync.GetFileSize(fileId.ToString());
            if (!size.HasValue)
            {
                if (!silent)
                    Console.WriteLine("File " + fileId + " is unreadable");
                return null;
            }

            if (size < 50_000)
            {
                var b = mpqSync.ReadFilePool(fileId, maxReadBytes: maxReadBytes);
                return b;
            }
        }*/
        if (readsAhead.Value)
            return await ReadFileAhead(fileId, silent, maxReadBytes).ConfigureAwait(false);

        // (not back to the game thread when it is its turn: only as many files as fit in the queue were read in a frame)
        await semaphore.WaitAsync().ConfigureAwait(false);
        await engine.EnterThreadPool;

        PooledArray<byte>? bytes = null;
        Exception? failure = null;
        IMpqArchive? archive = null;
        try
        {
            // free clone, or lazily create one (serialized; the semaphore caps total clones at maxArchives)
            lock (archivePoolLock)
                archive = availableArchives.Count > 0 ? availableArchives.Pop() : null;
            if (archive == null)
            {
                lock (cloneLock)
                    archive = mpqSync.Clone();
                lock (archivePoolLock)
                    allArchives.Add(archive);
            }

            bytes = archive.ReadFilePool(fileId, maxReadBytes: maxReadBytes);
        }
        catch (Exception e)
        {
            // a file which is in the archive but can't be read: the same for the one who asked as no file at all
            failure = e;
        }
        finally
        {
            // whatever the read did: an archive or a place in the queue which is not given back is gone for good,
            // and after a few of them nothing is ever read again
            if (archive != null)
            {
                lock (archivePoolLock)
                    availableArchives.Push(archive);
            }
            semaphore.Release();
        }

        if (failure != null)
            Console.WriteLine("File " + fileId + " is broken: " + failure.Message);
        else if (bytes == null && !silent)
            Console.WriteLine("File " + fileId + " is unreadable");
        return bytes;
    }

    /// <summary>Not in the queue of the others, and with the reader which is always there: one more reader of some
    /// kinds of archives takes a second to open, one after another.</summary>
    private async ValueTask<PooledArray<byte>?> ReadFileAhead(FileId fileId, bool silent, int? maxReadBytes)
    {
        await engine.EnterThreadPool;
        PooledArray<byte>? bytes = null;
        Exception? failure = null;
        try
        {
            lock (mpqSync)
                bytes = mpqSync.ReadFilePool(fileId, maxReadBytes: maxReadBytes);
        }
        catch (Exception e)
        {
            failure = e;
        }

        if (failure != null)
            Console.WriteLine("File " + fileId + " is broken: " + failure.Message);
        else if (bytes == null && !silent)
            Console.WriteLine("File " + fileId + " is unreadable");
        return bytes;
    }

    public byte[]? ReadFileSync(FileId fileId, bool silent = false)
    {
        var bytes = mpqSync.ReadFile(fileId);
        if (bytes == null && !silent)
            Console.WriteLine("File " + fileId + " is unreadable");
        return bytes;
    }

    public bool ReadsSideBySide => mpqSync.Library == MpqLibrary.Managed;

    public byte[]? ReadFileOnAnyThread(FileId fileId)
    {
        semaphore.Wait();
        IMpqArchive? archive = null;
        try
        {
            // as ReadFile does: a free copy of the archive, or one more
            lock (archivePoolLock)
                archive = availableArchives.Count > 0 ? availableArchives.Pop() : null;
            if (archive == null)
            {
                lock (cloneLock)
                    archive = mpqSync.Clone();
                lock (archivePoolLock)
                    allArchives.Add(archive);
            }
            return archive.ReadFile(fileId);
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            if (archive != null)
            {
                lock (archivePoolLock)
                    availableArchives.Push(archive);
            }
            semaphore.Release();
        }
    }

    public byte[]? ReadFileSyncLocked(FileId fileId, bool silent = false)
    {
        byte[]? bytes;
        lock (mpqSync)
        {
            bytes = mpqSync.ReadFile(fileId);
        }
        if (bytes == null && !silent)
            Console.WriteLine("File " + fileId + " is unreadable");
        return bytes;
    }

    // In the clients whose files have no names: the file which tells what a map is made of, by the folder of the
    // map, and what it tells (read when a file of the map is asked for the first time).
    private readonly Dictionary<string, uint> mapFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, WdtFiles?> mapContents = new(StringComparer.OrdinalIgnoreCase);

    public void SetMapFile(string mapName, uint wdtFileId)
    {
        lock (mapFiles)
        {
            if (wdtFileId != 0)
                mapFiles[mapName] = wdtFileId;
        }
    }

    /// <summary>null = the files of the map are found by its name</summary>
    private WdtFiles? GetMapContents(string mapName)
    {
        uint wdt;
        lock (mapFiles)
        {
            if (mapContents.TryGetValue(mapName, out var known))
                return known;
            if (!mapFiles.TryGetValue(mapName, out wdt))
                return null;
        }
        var bytes = ReadFileSyncLocked(new FileId(wdt), true);
        var contents = bytes == null ? null : new WdtFiles(new MemoryBinaryReader(bytes));
        lock (mapFiles)
            mapContents[mapName] = contents;
        return contents;
    }

    // a number of 0 = the map has no such file: an empty name, which is no file
    private static FileId OrNone(uint file) => file == 0 ? new FileId("") : new FileId(file);

    private bool HasNumberedFiles(string mapName)
    {
        lock (mapFiles)
            return mapFiles.ContainsKey(mapName);
    }

    public FileId Adt(string mapName, int x, int y) => HasNumberedFiles(mapName)
        ? OrNone(GetMapContents(mapName)?[x, y].Root ?? 0)
        : $"World\\Maps\\{mapName}\\{mapName}_{x}_{y}.adt";

    public FileId AdtTex0(string mapName, int x, int y) => HasNumberedFiles(mapName)
        ? OrNone(GetMapContents(mapName)?[x, y].Tex0 ?? 0)
        : $"World\\Maps\\{mapName}\\{mapName}_{x}_{y}_tex0.adt";

    public FileId AdtObj0(string mapName, int x, int y) => HasNumberedFiles(mapName)
        ? OrNone(GetMapContents(mapName)?[x, y].Obj0 ?? 0)
        : $"World\\Maps\\{mapName}\\{mapName}_{x}_{y}_obj0.adt";

    public FileId AdtLod0(string mapName, int x, int y) => HasNumberedFiles(mapName)
        ? OrNone(GetMapContents(mapName)?[x, y].Lod ?? 0)
        : $"World\\Maps\\{mapName}\\{mapName}_{x}_{y}_lod.adt";

    public FileId? Minimap(string mapName, int x, int y) => HasNumberedFiles(mapName)
        ? OrNone(GetMapContents(mapName)?[x, y].Minimap ?? 0)
        : default(FileId?); // a bare null would become a name

    public FileId Wdt(string mapName)
    {
        lock (mapFiles)
        {
            if (mapFiles.TryGetValue(mapName, out var wdt))
                return new FileId(wdt);
        }
        return $"World\\Maps\\{mapName}\\{mapName}.wdt";
    }

    public FileId Wdl(string mapName) => HasNumberedFiles(mapName)
        ? OrNone(GetMapContents(mapName)?.Wdl ?? 0)
        : $"World\\Maps\\{mapName}\\{mapName}.wdl";

    public PooledArray<byte>? ReadFileSyncPool(FileId fileId)
    {
        var bytes = mpqSync.ReadFilePool(fileId);
        if (bytes == null)
            Console.WriteLine("File " + fileId + " is unreadable");
        return bytes;
    }

    public void Dispose()
    {
        lock (archivePoolLock)
        {
            foreach (var arch in allArchives) // lazily-created async clones
                arch.Dispose();
            allArchives.Clear();
            availableArchives.Clear();
        }
        mpqSync.Dispose();
    }
}