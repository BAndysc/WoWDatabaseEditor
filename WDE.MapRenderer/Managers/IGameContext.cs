using System.Collections;
using TheEngine;
using TheEngine.Coroutines;
using TheEngine.ECS;
using TheEngine.Interfaces;
using TheEngine.PhysicsSystem;
using TheMaths;
using WDE.Common.MPQ;
using WDE.MapRenderer.Managers.Entities;
using WDE.MpqReader;
using WDE.MpqReader.DBC;
using WDE.MpqReader.Structures;

namespace WDE.MapRenderer.Managers
{
    public interface IGameFiles
    {
        ValueTask<PooledArray<byte>?> ReadFile(FileId fileId, bool silent = false, int? maxReadBytes = null);
        /// <summary>The same, but the caller may go on on a thread of the pool (with ConfigureAwait(false)), without the
        /// wait for the next frame: for files whose content is worked on away from the game thread anyway.</summary>
        ValueTask<PooledArray<byte>?> ReadFileInBackground(FileId fileId, bool silent = false, int? maxReadBytes = null) => ReadFile(fileId, silent, maxReadBytes);
        /// <summary>From here on the files which the asynchronous work of the caller reads (and what it awaits) don't
        /// wait behind the ones others asked for before: for the few things which the user looks at while a whole
        /// scene loads.</summary>
        void ReadAheadOfOthers() { }
        PooledArray<byte>? ReadFileSyncPool(FileId fileId);
        byte[]? ReadFileSync(FileId fileId, bool silent = false);
        byte[]? ReadFileSyncLocked(FileId fileId, bool silent = false);
        /// <summary>Reads a file on the thread which asks, whichever it is, side by side with other reads. Null when
        /// the file is not there or can't be read.</summary>
        byte[]? ReadFileOnAnyThread(FileId fileId) => ReadFileSyncLocked(fileId, true);
        /// <summary>Whether reads on several threads at once are worth it: each of them needs a reader of the archives
        /// of its own, and with some kinds of archives one more reader takes a second to open.</summary>
        bool ReadsSideBySide => false;
        FileId Adt(string mapName, int x, int y);
        FileId AdtTex0(string mapName, int x, int y);
        FileId AdtObj0(string mapName, int x, int y);
        FileId AdtLod0(string mapName, int x, int y);
        FileId Wdt(string mapName);
        FileId Wdl(string mapName);
        /// <summary>The picture of a piece of a map as it is seen from above, in the clients whose files have no names;
        /// null where such pictures are found by their names</summary>
        FileId? Minimap(string mapName, int x, int y) => null;
        /// <summary>In the clients whose files have no names: the file which tells what a map is made of. The files
        /// of the map are then found through it, not by the name of the map.</summary>
        void SetMapFile(string mapName, uint wdtFileId) { }
        bool Initialize();
        GameFilesVersion WoWVersion { get; }
    }
    
    public interface IGameContext
    {
        float Delta { get; }
        event Action<int>? ChangedMap;
        unsafe Map* CurrentMap { get; }
        int CurrentMapId { get; }
        void SetMap(int id, Vector3? position = null);
        
        CoroutineManager CoroutineManager { get; }
        NotificationsCenter NotificationsCenter { get; }
        TimeManager TimeManager { get; }
        ScreenSpaceSelector ScreenSpaceSelector { get; }
        WoWMeshManager MeshManager { get; }
        WoWTextureManager TextureManager { get; }
        ChunkManager ChunkManager { get; }
        ModuleManager ModuleManager { get; }
        MdxManager MdxManager { get; }
        WmoManager WmoManager { get; }
        CameraManager CameraManager { get; }
        RaycastSystem RaycastSystem { get; }
        DbcManager DbcManager { get; }
        LightingManager LightingManager { get; }
        AreaTriggerManager AreaTriggerManager { get; }
        UpdateManager UpdateLoop { get; }
        WorldManager WorldManager { get; }
        LoadingManager LoadingManager { get; }
        ZoneAreaManager ZoneAreaManager { get; }
        AnimationSystem AnimationSystem { get; }
        StatusIconsManager StatusIconsManager { get; }
        Effects.M2EffectsManager EffectsManager { get; }
        Weather.WeatherSystem Weather { get; }
        ModelEntitySystem ModelEntities { get; }
        HeldItemSystem HeldItems { get; }
        MountSystem Mounts { get; }
        SeatSystem Seats { get; }
        UnitTextSystem UnitTexts { get; }
        GameObjectSystem GameObjects { get; }
        Effects.SpellVisualManager SpellVisualManager { get; }
        Effects.SpellAreaSystem SpellAreas { get; }
        Effects.GroundPictureSystem GroundPictures { get; }
        IEntityManager EntityManager { get; }
        ITextureManager EngineTextureManager { get; }
        IMeshManager EngineMeshManager { get; }
        IMaterialManager MaterialManager { get; }
        Archetypes Archetypes { get; }
        Engine Engine { get; }
        IUIManager UiManager { get; }
    }
}