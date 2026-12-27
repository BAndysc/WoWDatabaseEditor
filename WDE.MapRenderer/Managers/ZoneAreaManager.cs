using System.Collections;
using System.Diagnostics;
using System.Text;
using Hexa.NET.ImGui;
using WDE.Common;
using WDE.Common.Disposables;
using WDE.Common.MPQ;
using WDE.Common.Services;
using WDE.MapRenderer.Managers.Areas;
using WDE.MapRenderer.StaticData;
using WDE.MPQ.ViewModels;
using WDE.MpqReader;
using WDE.MpqReader.DBC;
using WDE.MpqReader.Readers;
using WDE.MpqReader.Structures;

namespace WDE.MapRenderer.Managers;

public class ZoneAreaManager : IDisposable
{
    private readonly MapStore mapStore;
    private readonly IFileSystem fileSystem;
    private readonly IGameFiles gameFiles;
    private readonly IMpqSettings mpqSettings;
    private readonly IMpqService mpqService;
    private readonly WmoAreaTableStore wmoAreas;
    private readonly CancellationTokenSource disposed = new();

    private bool loaded;
    private bool loading;
    private WmoFloorsFile? wmoFloors;
    // of each map only the pieces which it has: hundreds of maps have a few or none of the 64x64
    private readonly Dictionary<int, Dictionary<int, ChunkAreas>> areaTables = new();

    private static int PieceKey(int y, int x) => y * 64 + x;

    // shared by all profiles: it only depends on the client version (every profile used to generate its own copy,
    // a few minutes each, again for every new profile)
    // shared by the profiles using the same client folder (the data only depends on the client files; two folders of
    // the same version may still differ - custom patches)
    private FileInfo WmoFloorsPath => fileSystem.ResolvePhysicalPath($"/common/cache/wmo_floors_{(int)gameFiles.WoWVersion}_{ClientPathHash():x8}.bin");
    private FileInfo CachePath => fileSystem.ResolvePhysicalPath($"/common/cache/areas_{(int)gameFiles.WoWVersion}_{ClientPathHash():x8}.bin");

    private uint ClientPathHash()
    {
        // stable across runs (string.GetHashCode is randomized per process): FNV-1a of the normalized path
        var path = (mpqSettings.Path ?? "").Replace('\\', '/').TrimEnd('/').ToLowerInvariant();
        uint hash = 2166136261;
        foreach (var c in path)
            hash = (hash ^ c) * 16777619;
        return hash;
    }
    private FileInfo LegacyProfileCachePath => fileSystem.ResolvePhysicalPath($"~/cache/areas_{(int)gameFiles.WoWVersion}.bin");
    
    private struct ChunkAreas
    {
        public ushort? OneAreaForAll;
        public ushort[,]? Areas;

        public ushort this[int y, int x]
        {
            get
            {
                if (OneAreaForAll.HasValue)
                    return OneAreaForAll.Value;
                return Areas![y, x];
            }
        }
    }
    
    public ZoneAreaManager(MapStore mapStore,
        IFileSystem fileSystem,
        IGameFiles gameFiles,
        IMpqSettings mpqSettings,
        IMpqService mpqService,
        WmoAreaTableStore wmoAreas)
    {
        this.mapStore = mapStore;
        this.fileSystem = fileSystem;
        this.gameFiles = gameFiles;
        this.mpqSettings = mpqSettings;
        this.mpqService = mpqService;
        this.wmoAreas = wmoAreas;
    }
    
    /// <summary>The areas are still being read or generated, <see cref="GetAreaId"/> doesn't know all of them yet</summary>
    public bool IsLoading => loading;

    /// <summary>
    /// The area of the closest floor below the position: of a building or a cave when it has its own, of the terrain
    /// otherwise. Where there is neither (most of the dungeons), the area of the whole object or of the map.
    /// Can be called on any thread when nothing <see cref="IsLoading"/>.
    /// </summary>
    public unsafe int? GetAreaId(int map, Vector3 wowPosition)
    {
        int areaId;
        var insideWmo = false;
        WmoFloor floor = default;
        if (wmoFloors is { } floors && floors.TryGetFloor(map, wowPosition, out floor))
        {
            insideWmo = true;
            areaId = wmoAreas.GetAreaId(floor.WmoId, floor.NameSet, floor.GroupId);
            if (areaId != 0)
                return areaId;
        }

        if (GetTerrainAreaId(map, wowPosition) is { } terrain and not 0)
            return terrain;

        if (insideWmo)
        {
            areaId = wmoAreas.GetAreaId(floor.WmoId, floor.NameSet, WmoAreaTableStore.WholeObject);
            if (areaId != 0)
                return areaId;
        }

        return mapStore.TryGetValue(map, out var mapData) && mapData->AreaTableId != 0 ? mapData->AreaTableId : null;
    }

    /// <summary>The area of the ground, no matter what is built on it.</summary>
    public int? GetTerrainAreaId(int map, Vector3 wowPosition)
    {
        if (!areaTables.TryGetValue(map, out var areas))
            return null;
        
        var chunk = wowPosition.WoWPositionToChunk();
        if (chunk.Item1 < 0 || chunk.Item1 >= 64 || chunk.Item2 < 0 || chunk.Item2 >= 64)
            return null;
        
        if (!areas.TryGetValue(PieceKey(chunk.Item1, chunk.Item2), out var areaIds))
            return null;
        
        var chunkPosition = chunk.ChunkToWoWPosition();
        var relativePosition = chunkPosition - wowPosition;
        var x = Math.Clamp((int)(relativePosition.X / Constants.ChunkSize), 0, 63);
        var y = Math.Clamp((int)(relativePosition.Y / Constants.ChunkSize), 0, 63);
        return areaIds[x, y];
    }

    private class GenerationProgress
    {
        public int Total;
        public int Done;
        public string Current;
    }

    private GenerationProgress? progress;

    public void RenderGUI()
    {
        if (progress == null)
            return;

        // bottom right corner: on the very first run the quick tour opens in the middle of the view at the same
        // time, and a centred progress window sat on top of it (covering its "Got it" button)
        ImGui.SetNextWindowSize(new Vector2(300, 190), ImGuiCond.Always);
        var viewport = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(new Vector2(viewport.Pos.X + viewport.Size.X - 12, viewport.Pos.Y + viewport.Size.Y - 52),
            ImGuiCond.Always, new Vector2(1f, 1f));
        ImGui.Begin("First time data generation"u8, ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoResize);
        
        ImGui.TextWrapped("The editor needs to process the game files first.\n\nIt may take a few minutes and has to be done only once."u8);

        var frac = progress.Done * 1.0f / progress.Total;
        ImGui.ProgressBar(frac, new Vector2(-1, 0), $"{frac*100:0.00}%");
        
        ImGui.Text("Processing: " + progress.Current);
        
        ImGui.End();
    }

    public async ValueTask Load()
    {
        if (loaded || loading)
            return;

        loading = true;
        try
        {
            await LoadTerrain();
            await LoadWmoFloors();
            loaded = true;
        }
        finally
        {
            progress = null;
            loading = false;
        }
    }

    private async Task LoadWmoFloors()
    {
        var path = WmoFloorsPath.FullName;
        try
        {
            wmoFloors = WmoFloorsFile.TryOpen(path, wmoAreas.ContentHash);
            if (wmoFloors != null)
                return;

            var maps = new List<(int id, string directory)>();
            for (int i = 0; i < mapStore.Count; ++i)
            {
                ref var map = ref mapStore.ElementAt(i);
                maps.Add((map.Id, map.Directory.ToString()));
            }

            var current = progress = new GenerationProgress { Total = 1, Current = "Buildings and caves" };
            var cancel = disposed.Token;
            await Task.Run(() => GenerateWmoFloors(path, maps, current, cancel), cancel);
            if (!cancel.IsCancellationRequested)
                wmoFloors = WmoFloorsFile.TryOpen(path, wmoAreas.ContentHash);
        }
        catch (OperationCanceledException)
        {
            // the view was closed, next time it starts again
        }
        catch (Exception e)
        {
            // still usable: only without areas of buildings
            LOG.LogWarning(e, "Couldn't process areas of buildings and caves");
        }
    }

    private void GenerateWmoFloors(string path, List<(int id, string directory)> maps, GenerationProgress progress, CancellationToken cancel)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            // its own archives: the game keeps reading the others
            using var archive = mpqService.Open();
            using var archives = new ThreadLocal<IMpqArchive>(() =>
            {
                lock (archive)
                    return archive.Clone();
            }, true);
            using var disposeArchives = new ActionDisposable(() =>
            {
                foreach (var clone in archives.Values)
                    clone.Dispose();
            });
            var builder = new WmoFloorsBuilder(file => TryRead(archives.Value!, file), wmoAreas, cancel);
            progress.Total = maps.Count * 2;
            foreach (var (id, directory) in maps)
            {
                builder.AddMap(id, directory);
                progress.Done++;
            }

            using (var stream = File.Create(temp))
                builder.Write(stream, (done, total) => progress.Done = maps.Count + maps.Count * done / total);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }

    // a client which was not downloaded whole knows files it doesn't have
    private static PooledArray<byte>? TryRead(IMpqArchive archive, string file)
    {
        try
        {
            return archive.ReadFilePool(file);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public void Dispose()
    {
        disposed.Cancel();
        wmoFloors?.Dispose();
        wmoFloors = null;
    }

    private async ValueTask LoadTerrain()
    {
        Stopwatch sw = new();
        var cacheFile = CachePath;
        if (!cacheFile.Directory?.Exists ?? true)
            cacheFile.Directory!.Create();

        if (!File.Exists(cacheFile.FullName))
        {
            // generated by an older version into this profile: share it instead of generating it again
            try
            {
                var legacy = LegacyProfileCachePath;
                if (legacy.Exists)
                {
                    // copy aside + move: another instance starting at the same time must never read a half-copied file
                    var temp = cacheFile.FullName + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    File.Copy(legacy.FullName, temp);
                    try
                    {
                        File.Move(temp, cacheFile.FullName, overwrite: false);
                    }
                    finally
                    {
                        if (File.Exists(temp))
                            File.Delete(temp);
                    }
                }
            }
            catch (Exception e)
            {
                LOG.LogWarning(e, "Couldn't reuse the profile's area cache");
            }
        }

        if (File.Exists(cacheFile.FullName))
        {
            LoadCached(cacheFile.FullName);
            return;
        }

        var tempFile = Path.GetTempFileName();
        var file = File.Open(tempFile, FileMode.Create);
        BinaryWriter binWriter = new BinaryWriter(file);
        
        sw.Start();
        progress = new GenerationProgress
        {
            Total = mapStore.Count * 64 * 64
        };

        for (int mapIndex = 0; mapIndex < mapStore.Count; ++mapIndex)
        {
            // copy what the loop needs out of the DBC row: a pointer local outside an unsafe block does not compile
            // on every SDK (CS0214), and Map is a ref struct, so it cannot live across the awaits either
            int mapId;
            ManagedString mapDirectory;
            FileId fullName;
            {
                ref var map = ref mapStore.ElementAt(mapIndex);
                mapId = map.Id;
                mapDirectory = map.Directory;
                progress.Current = Encoding.UTF8.GetString(map.Name.AsSpan()) + " (" + map.Id + ")";
                fullName = gameFiles.Wdt(map.Directory);
            }
            PooledArray<byte>? wdtBytes;
            try
            {
                wdtBytes = await gameFiles.ReadFile(fullName);
            }
            catch (Exception)
            {
                Console.WriteLine("Couldn't load file: " + fullName);
                progress.Done += 64 * 64;
                continue;
            }

            if (wdtBytes == null)
            {
                progress.Done += 64 * 64;
                continue;
            }
            
            var areas = new Dictionary<int, ChunkAreas>();
            areaTables[mapId] = areas;
            
            var currentWdt = new FastWDTChunks(new MemoryBinaryReader(wdtBytes!));
            wdtBytes.Dispose();

            binWriter.Write(mapId);
            var fileOffsetForCount = file.Position;
            int totalPresentChunks = 0;
            binWriter.Write((ushort)0);
            
            // All the pieces of the map are read in one go, away from the game: a piece is read in half a
            // millisecond, but who asks the game for one file at a time gets one file in a frame, and the newer
            // clients have tens of thousands of pieces (minutes instead of seconds).
            string directory = mapDirectory.ToString();
            var tables = await Task.Run(() =>
            {
                var read = new FastAdtAreaTable?[64, 64];
                for (int y = 0; y < 64; ++y)
                {
                    for (int x = 0; x < 64; ++x)
                    {
                        if (!currentWdt.Chunks[y][x])
                            continue;
                        var bytes = gameFiles.ReadFileOnAnyThread(gameFiles.Adt(directory, x, y));
                        if (bytes != null)
                            read[y, x] = new FastAdtAreaTable(new MemoryBinaryReader(bytes));
                    }
                }
                return read;
            });
            progress.Done += 64 * 64;

            for (int y = 0; y < 64; ++y)
            {
                for (int x = 0; x < 64; ++x)
                {
                    {
                        if (tables[y, x] is { } adt)
                        {
                            totalPresentChunks++;
                            binWriter.Write((byte)y);
                            binWriter.Write((byte)x);
                            if (adt.AllAreasAreSame)
                            {
                                binWriter.Write((byte)0);
                                binWriter.Write(adt.AreaIds[0, 0]);
                            }
                            else
                            {
                                byte count = 0;
                                ushort? prevArea = null;
                                foreach (var area in adt.AreaIds)
                                {
                                    if (prevArea.HasValue && area != prevArea || count == 254)
                                    {
                                        binWriter.Write(count);
                                        binWriter.Write(prevArea!.Value);
                                        count = 0;
                                    }
                                    count++;
                                    prevArea = area;
                                }

                                if (count > 0)
                                {
                                    binWriter.Write(count);
                                    binWriter.Write(prevArea!.Value);
                                }
                            }

                            if (adt.AllAreasAreSame)
                                areas[PieceKey(y, x)] = new ChunkAreas() { OneAreaForAll = adt.AreaIds[0, 0] };
                            else
                                areas[PieceKey(y, x)] = new ChunkAreas() { Areas = adt.AreaIds };
                        }
                    }   
                }
            }

            var offset = file.Position;
            file.Position = fileOffsetForCount;
            binWriter.Write((ushort)totalPresentChunks);
            file.Position = offset;
        }
        Console.WriteLine("Loaded all areas in " + sw.Elapsed.TotalSeconds + "s ");

        file.Dispose();
        binWriter.Dispose();
        
        // another editor may have finished the same file meanwhile: overwrite (same content)
        File.Move(tempFile, cacheFile.FullName, overwrite: true);
        progress = null;
    }

    private void LoadCached(string fullName)
    {
        using var file = File.Open(fullName, FileMode.Open, FileAccess.Read);
        using BinaryReader br = new(file);
        var fileLength = file.Length;
        while (file.Position < fileLength)
        {
            var mapId = br.ReadInt32();
            var chunksCount = br.ReadUInt16();

            var mapAreaIds = new Dictionary<int, ChunkAreas>(chunksCount);
            areaTables[mapId] = mapAreaIds;
            
            for (int i = 0; i < chunksCount; ++i)
            {
                var y = br.ReadByte();
                var x = br.ReadByte();
                
                var countOfAreas = br.ReadByte();
                if (countOfAreas == 0) // allAreasTheSame
                {
                    var areaId = br.ReadUInt16();
                    mapAreaIds[PieceKey(y, x)] = new ChunkAreas(){OneAreaForAll = areaId};
                }
                else
                {
                    ushort[,] areaIds = new ushort[16, 16];
                    int a = 0;
                    int b = 0;
                    int readAreas = 0;
                    while (true)
                    {
                        var areaId = br.ReadUInt16();
                        for (int j = 0; j < countOfAreas; ++j)
                        {
                            areaIds[a, b] = areaId;
                            b++;
                            if (b == 16)
                            {
                                a++;
                                b = 0;
                            }
                        }
                        readAreas += countOfAreas;
                        if (readAreas == 16 * 16)
                            break;
                        countOfAreas = br.ReadByte();
                    }

                    mapAreaIds[PieceKey(y, x)] = new ChunkAreas(){Areas = areaIds};
                }
            }
        }
    }
}