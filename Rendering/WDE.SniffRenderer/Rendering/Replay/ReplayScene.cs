using TheEngine;
using System.Runtime.CompilerServices;
using Hexa.NET.ImGui;
using TheEngine.ECS;
using TheEngine.Structures;
using TheEngine.Utils;
using TheMaths;
using WDE.Common.Database;
using WDE.Common.Utils;
using WDE.MapRenderer.Managers;
using WDE.MapRenderer.Managers.Entities;
using WDE.MpqReader.Structures;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

/// <summary>An object of the sniff which is in the replay now. Its model is another entity, because it is loaded
/// later and changes with the look of the object.</summary>
public struct ReplayObject : IComponentData
{
    /// <summary>Which object of the sniff it is, see <see cref="ReplayScene"/></summary>
    public int Index;
    /// <summary>The recorded display id</summary>
    public int Model;
    /// <summary>The entry when the model was loaded: it can become another creature</summary>
    public uint Entry;
    /// <summary>The recorded flag: only what it wears and holds is drawn</summary>
    public bool HidesBody;
    /// <summary>Entity of the model, empty while it is being loaded</summary>
    public Entity Entity;
    public bool Shown;
    /// <summary>When the object went away (0 = it is there). The model stays for a while, it could come back.</summary>
    public long GoneSince;
    /// <summary>0 = not seen, 1 = all of it</summary>
    public float Opacity;
    /// <summary>It was there already, with another model or other clothes</summary>
    public bool ReplacesModel;
    /// <summary>How long it is still seen before it goes out, once it left</summary>
    public float StaysMs;
}

/// <summary>On the entity of the model: which object of the sniff it shows</summary>
public struct ReplayModel : IComponentData
{
    public int Index;
}

/// <summary>The objects of the sniff and the entities of those which exist at the time of the replay.
/// The recorded data doesn't change, everything that does is in the components.</summary>
public sealed class ReplayScene : IDisposable
{
    // objects which are gone for a while are unloaded, a few in a frame
    private const long UnloadAfterMs = 15000;
    private const int MaxUnloadsPerFrame = 4;
    // who comes and who goes is not there or away from one frame to the next
    private const float FadeInMs = 500;
    private const float FadeOutMs = 400;
    // an object which is still moving (it falls apart, or was just opened) stays until that is over
    private const float MaxStayMs = 10000;
    // the object is taken away right after it was said that it goes
    private const long DespawnToldMs = 2000;

    private struct Slot
    {
        // most objects of a long sniff exist only for a short part of it
        public long From, To;
        public Entity Entity;
        public UniversalGuid Guid;
        public SniffObject Object;
        public WorldObjectInstance? Instance;
        public PlayerAppearance? Appearance;
    }

    private readonly IGameContext gameContext;
    private readonly IEntityManager entityManager;
    private readonly ICachedDatabaseProvider databaseProvider;
    private readonly RenderLayer renderLayer;
    private readonly Archetype unitArchetype;
    private readonly Archetype gameObjectArchetype;
    private readonly Entity clock;
    private readonly Entity creatures, players, gameObjects;

    private Entity CreateGroup(string name)
    {
        var group = entityManager.CreateEntity(entityManager.NewArchetype(), name);
        entityManager.SetParent(group, clock);
        return group;
    }
    private readonly Slot[] slots;
    private readonly Dictionary<UniversalGuid, int> indices;

    public readonly SniffReplay Replay;
    /// <summary>Units and gameobjects which exist now and have their models loaded</summary>
    public readonly List<int> Units = new();
    public readonly List<int> GameObjects = new();
    // those whose opacity is on its way to where it should be
    private readonly List<int> fading = new();
    /// <summary>Some models are not ready yet</summary>
    public bool IsLoading { get; private set; }
    /// <summary>The object is about to be hidden or unloaded</summary>
    public event Action<int>? Leaving;

    public ReplayScene(SniffReplay replay, IGameContext gameContext, ICachedDatabaseProvider databaseProvider, RenderLayer renderLayer, string? name = null)
    {
        Replay = replay;
        this.gameContext = gameContext;
        this.databaseProvider = databaseProvider;
        this.renderLayer = renderLayer;
        entityManager = gameContext.EntityManager;

        // In the tree of the scene: the replay at the top, below it its creatures, players and gameobjects, each
        // of them with its model (and what is on it: its mount, its items, the effects of spells) below it.
        clock = entityManager.CreateEntity(entityManager.NewArchetype().WithComponentData<ReplayClock>(),
            string.IsNullOrEmpty(name) ? "Sniff replay" : "Sniff " + name);
        creatures = CreateGroup("Creatures");
        players = CreateGroup("Players");
        gameObjects = CreateGroup("Gameobjects");
        Clock = ReplayClock.Create(replay.BeginMilliseconds, replay.MaxMilliseconds);
        unitArchetype = entityManager.NewArchetype()
            .WithComponentData<ReplayObject>()
            .WithComponentData<ReplayPlacement>()
            .WithComponentData<ReplayRide>()
            .WithComponentData<ReplayAnimation>()
            .WithComponentData<ReplayGear>()
            .WithComponentData<ReplayAuras>()
            .WithComponentData<ReplaySpeech>()
            .WithComponentData<ReplayQuestMark>();
        gameObjectArchetype = entityManager.NewArchetype()
            .WithComponentData<ReplayObject>()
            .WithComponentData<ReplayGameObject>()
            .WithComponentData<ReplayQuestMark>();

        slots = new Slot[replay.AllObjects.Count];
        indices = new Dictionary<UniversalGuid, int>(slots.Length);
        int i = 0;
        foreach (var (guid, obj) in replay.AllObjects)
        {
            slots[i] = new Slot
            {
                Guid = guid,
                Object = obj,
                From = obj.Exists.FirstTimestamp ?? long.MaxValue,
                To = obj.Exists.LastValue ? long.MaxValue : obj.Exists.LastTimestamp ?? 0
            };
            indices[guid] = i++;
        }
    }

    public ref ReplayClock Clock => ref entityManager.GetComponent<ReplayClock>(clock);

    // the sniff's map at the current replay time; the view's map when the sniff doesn't say
    public int MapId => Replay.HasMapInfo ? Replay.MapId.GetValueAt(Clock.Time) : gameContext.CurrentMapId;

    // objects of a sniff on another map must not be drawn at their coordinates on the map the view shows
    public bool IsOnMap => MapId == gameContext.CurrentMapId;

    public int ViewMapId => gameContext.CurrentMapId;

    public int Count => slots.Length;

    public bool IsThereAt(int index, long time)
    {
        ref readonly var slot = ref slots[index];
        return time >= slot.From && time < slot.To && slot.Object.Exists.GetValueAt(time);
    }

    /// <summary>-1 when the sniff doesn't have it</summary>
    public int IndexOf(UniversalGuid guid) => !guid.IsEmpty() && indices.TryGetValue(guid, out var index) ? index : -1;

    public SniffObject GetObject(int index) => slots[index].Object;

    public UniversalGuid GetGuid(int index) => slots[index].Guid;

    /// <summary>A gameobject, also one which carries others (a ship): it has no life, no auras, no gear</summary>
    public static bool IsPlayer(UniversalGuid guid) => guid.Type is UniversalHighGuid.Player;

    /// <summary>A guid which names nobody</summary>
    public static bool IsNobody(UniversalGuid guid) => guid.IsEmpty();

    public static bool IsGameObject(UniversalGuid guid) => guid.Type is UniversalHighGuid.GameObject or UniversalHighGuid.Transport;

    /// <summary>Component of an object which is in the replay now</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref T Get<T>(int index) where T : unmanaged, IComponentData => ref entityManager.GetComponent<T>(slots[index].Entity);

    public bool Has(int index) => slots[index].Entity != Entity.Empty;

    public CreatureInstance GetUnit(int index) => (CreatureInstance)slots[index].Instance!;

    public GameObjectInstance GetGameObject(int index) => (GameObjectInstance)slots[index].Instance!;

    /// <summary>Which object the model shows, -1 = none of this sniff: several can be played at once</summary>
    public int IndexOfModel(Entity model) =>
        !model.IsEmpty() && entityManager.Exist(model) && entityManager.HasComponent<ReplayModel>(model) && entityManager.GetComponent<ReplayModel>(model).Index is var index
        && index < slots.Length && Has(index) && Get<ReplayObject>(index).Entity == model ? index : -1;

    /// <summary>The unit when it exists now and its model is loaded</summary>
    public CreatureInstance? GetPresentUnit(int index)
    {
        if (index < 0 || !Has(index) || slots[index].Instance is not CreatureInstance unit)
            return null;
        ref readonly var state = ref Get<ReplayObject>(index);
        return state.Entity == Entity.Empty || state.GoneSince != 0 ? null : unit;
    }

    /// <summary>The unit when it can be seen</summary>
    public CreatureInstance? GetShownUnit(int index)
    {
        return GetPresentUnit(index) is { } unit && Get<ReplayObject>(index).Shown ? unit : null;
    }

    public CreatureInstance? GetShownUnit(UniversalGuid guid) => GetShownUnit(IndexOf(guid));

    public void Show(int index, bool shown)
    {
        ref var state = ref Get<ReplayObject>(index);
        if (state.Shown == shown)
            return;
        state.Shown = shown;
        slots[index].Instance!.EnableRendering = shown;
    }

    /// <summary>Where the object is at the time: position and orientation. This is where the server has it, a passenger
    /// is drawn on its seat.</summary>
    public Vector4 GetPlaceAt(SniffObject obj, long time, int depth = 0)
    {
        var ride = obj.Vehicle.GetValueAt(time);
        if (ride.Vehicle.IsEmpty() || depth > 4 || !Replay.AllObjects.TryGetValue(ride.Vehicle, out var vehicle))
        {
            var own = new Vector4(obj.Position.GetValueAt(time), obj.Orientation.GetValueAt(time));
            // on a ship or a zeppelin the sniffed place is told from it
            var transport = obj.Transport.GetValueAt(time);
            if (transport.IsEmpty() || depth > 4 || !Replay.AllObjects.TryGetValue(transport, out var carrier))
                return own;
            return Carry(GetPlaceAt(carrier, time, depth + 1), own);
        }

        // on a vehicle the sniffed place is relative to it
        return Carry(GetPlaceAt(vehicle, time, depth + 1), ride.offset);
    }

    /// <summary>Is it known where the object is? Not when it stands on a ship which is not there, or whose path nobody
    /// knows: its own place is then only a place on that ship.</summary>
    public bool IsPlaced(SniffObject obj, long time)
    {
        var transport = obj.Transport.GetValueAt(time);
        if (transport.IsEmpty())
            return obj.Position.Count > 0 || !obj.Vehicle.GetValueAt(time).Vehicle.IsEmpty();
        return Replay.AllObjects.TryGetValue(transport, out var carrier) && carrier.ExistsAt(time) &&
               carrier.Position.Count > 0 && carrier.Position.GetValueAt(time) != default;
    }

    /// <summary>A place which is told from another one (what carries it), in the world</summary>
    public static Vector4 Carry(Vector4 carrier, Vector4 place)
    {
        var (sin, cos) = MathF.SinCos(carrier.W);
        return new Vector4(
            carrier.X + place.X * cos - place.Y * sin,
            carrier.Y + place.X * sin + place.Y * cos,
            carrier.Z + place.Z,
            carrier.W + place.W);
    }

    /// <summary>Loads what appeared, hides what went away and finds which objects are to be updated</summary>
    public void Update(bool isOnMap)
    {
        Units.Clear();
        GameObjects.Clear();
        IsLoading = false;
        long time = Clock.Time;
        long now = Environment.TickCount64;
        int unloadsLeft = MaxUnloadsPerFrame;
        for (int i = 0; i < slots.Length; ++i)
        {
            ref var slot = ref slots[i];
            bool inLifetime = isOnMap && time >= slot.From && time < slot.To;
            if (!inLifetime && slot.Entity == Entity.Empty)
                continue;

            if (!inLifetime || !slot.Object.Exists.GetValueAt(time))
            {
                if (slot.Entity != Entity.Empty)
                    Leave(i, now, ref unloadsLeft);
                continue;
            }

            int model = slot.Object.Model.GetValueAt(time);
            var appearance = slot.Object.Appearance.GetValueAt(time); // players and their images; a new object when the look changed
            bool hidesBody = slot.Object.HidesBody.GetValueAt(time);
            if (slot.Entity == Entity.Empty || Get<ReplayObject>(i) is var shown && (shown.Model != model || shown.HidesBody != hidesBody || slot.Object.EntryChanges.Count > 0 && shown.Entry != Replay.GetEntry(slot.Guid, time)) || !ReferenceEquals(slot.Appearance, appearance))
            {
                bool wasThere = slot.Entity != Entity.Empty && Get<ReplayObject>(i) is { Shown: true, GoneSince: 0 };
                Unload(i);
                if (!Load(i, model, hidesBody, appearance))
                    continue;
                Get<ReplayObject>(i).ReplacesModel = wasThere;
            }

            ref var state = ref Get<ReplayObject>(i);
            if (state.GoneSince != 0)
            {
                state.GoneSince = 0;
                Appear(i, ref state);
            }
            if (state.Entity == Entity.Empty)
            {
                state.Entity = slot.Instance!.WorldObjectEntity;
                if (state.Entity == Entity.Empty)
                {
                    IsLoading = true;
                    continue;
                }
                entityManager.AddComponent(state.Entity, new ReplayModel { Index = i });
                // (the model is of the one who shows it: it goes with them, see Unload)
                entityManager.SetParent(state.Entity, slot.Entity);
                Appear(i, ref state);
            }
            (slot.Instance is GameObjectInstance ? GameObjects : Units).Add(i);
        }
    }

    private void Leave(int index, long now, ref int unloadsLeft)
    {
        ref var state = ref Get<ReplayObject>(index);
        if (state.Entity == Entity.Empty)
        {
            Unload(index); // still loading: it would show up at the map origin once it is ready
        }
        else if (state.GoneSince == 0)
        {
            state.GoneSince = now;
            Leaving?.Invoke(index);
            if (Clock.Steady && state.Shown)
            {
                state.StaysMs = Math.Clamp(PlayLeaving(index) - FadeOutMs, 0, MaxStayMs);
                StartFade(index);
            }
            else
                Show(index, false);
        }
        else if (state.Shown && !Clock.Steady && Clock.TimeChanged)
            Show(index, false); // somebody went to another time while it was going
        else if (now - state.GoneSince > UnloadAfterMs && unloadsLeft > 0)
        {
            unloadsLeft--;
            Unload(index);
        }
    }

    private void Appear(int index, ref ReplayObject state)
    {
        // after a jump everything is there at once
        if (!Clock.Steady || state.ReplacesModel)
            state.Opacity = 1;
        else if (!state.Shown)
            state.Opacity = 0;
        StartFade(index);
    }

    // how much longer (ms) there is something to see of a gameobject which is taken away
    private float PlayLeaving(int index)
    {
        if (slots[index].Instance is not GameObjectInstance gameObject)
            return 0;
        var obj = slots[index].Object;
        long now = Clock.Time;
        if (obj.GameObjectAnimations.GetIndexAt(now) is >= 0 and var last && obj.GameObjectAnimations.GetEntry(last) is var (told, animation) &&
            animation.IsDespawn && now - told <= DespawnToldMs && gameObject.DespawnTime is > 0 and var time)
        {
            // it plays already when it was told a while ago
            if (Get<ReplayGameObject>(index).Animation != last)
                gameObject.PlayDespawn();
            return time - (now - told);
        }
        if (obj.GameObjectState.GetIndexAt(now) is > 0 and var change && obj.GameObjectState.GetEntry(change) is var (changed, state))
        {
            if (Get<ReplayGameObject>(index).State != state)
                gameObject.SetState(state, true);
            return gameObject.GetTransitionTime(state) - (now - changed);
        }
        return 0;
    }

    private void StartFade(int index)
    {
        if (!fading.Contains(index))
            fading.Add(index);
    }

    /// <summary>Brings the opacity of who comes and who goes a step on. It takes the time of who watches, not that
    /// of the replay. Has to be called every frame after the objects were updated.</summary>
    public void Fade(float delta)
    {
        for (int i = fading.Count - 1; i >= 0; --i)
        {
            int index = fading[i];
            if (Has(index) && Get<ReplayObject>(index).Entity != Entity.Empty)
            {
                ref var state = ref Get<ReplayObject>(index);
                bool leaves = state.GoneSince != 0;
                if (leaves && state.Shown && state.StaysMs > 0)
                {
                    state.StaysMs -= delta;
                    continue;
                }
                if (leaves)
                    state.Opacity = state.Shown ? Math.Max(0, state.Opacity - delta / FadeOutMs) : 0;
                else if (state.Shown)
                    state.Opacity = Math.Min(1, state.Opacity + delta / FadeInMs);
                slots[index].Instance!.SetOpacity(state.Opacity);
                if (leaves ? state.Opacity > 0 : state.Opacity < 1)
                    continue; // also who is there but not placed yet
                if (leaves)
                    Show(index, false);
            }
            fading[i] = fading[^1];
            fading.RemoveAt(fading.Count - 1);
        }
    }

    private bool Load(int index, int model, bool hidesBody, PlayerAppearance? appearance)
    {
        ref var slot = ref slots[index];
        string name;
        bool isGameObject = false;
        float scale = 0;
        uint shownEntry = Replay.GetEntry(slot.Guid, Clock.Time);
        switch (slot.Guid.Type)
        {
            case UniversalHighGuid.Vehicle or UniversalHighGuid.Creature or UniversalHighGuid.Pet:
            {
                // a creature which the database doesn't know is shown as the sniff has it
                var template = databaseProvider.GetCachedCreatureTemplate(shownEntry);
                name = template?.Name ?? Replay.CreatureNames.GetValueOrDefault(shownEntry) ?? "Creature " + shownEntry;
                var unit = appearance != null ? SniffPlayerModels.Create(gameContext, name, (uint)model, appearance, renderLayer)
                    : template != null
                    ? new CreatureInstance(gameContext, template, (uint)model, renderLayer) { HidesBody = hidesBody }
                    : new CreatureInstance(gameContext, name, (uint)model, renderLayer) { HidesBody = hidesBody };
                unit.Load().FireAndForget();
                slot.Instance = unit;
                break;
            }
            case UniversalHighGuid.Player:
            {
                name = Replay.PlayerNames.GetValueOrDefault(slot.Guid) ?? "Player";
                // the one who is followed is not to wait for all the others
                var unit = SniffPlayerModels.Create(gameContext, name, (uint)model, appearance, renderLayer, slot.Guid == Replay.PlayerGuid);
                unit.Load().FireAndForget();
                slot.Instance = unit;
                break;
            }
            case UniversalHighGuid.GameObject or UniversalHighGuid.Transport:
            {
                // the sniffed display id is enough to draw it; the template only adds the name and the default size
                var template = databaseProvider.GetCachedGameObjectTemplate(shownEntry);
                var displayId = model > 0 ? (uint)model : template?.DisplayId ?? 0;
                if (displayId == 0)
                    return false;
                scale = slot.Object.Scale.GetValueAt(Clock.Time);
                var gameObject = new GameObjectInstance(gameContext, template, displayId, scale > 0 ? scale : null, renderLayer);
                gameObject.Load().FireAndForget();
                slot.Instance = gameObject;
                name = template?.Name ?? Replay.GameObjectNames.GetValueOrDefault(shownEntry) ?? "Gameobject";
                isGameObject = true;
                break;
            }
            default:
                return false; // other guid types have no renderer
        }

        slot.Appearance = appearance;
        // (with the entry: many have the same name)
        slot.Entity = entityManager.CreateEntity(isGameObject ? gameObjectArchetype : unitArchetype,
            shownEntry != 0 ? $"{name} ({shownEntry})" : name);
        entityManager.SetParent(slot.Entity, isGameObject ? gameObjects : slot.Guid.Type is UniversalHighGuid.Player ? players : creatures);
        Get<ReplayObject>(index) = new ReplayObject { Index = index, Model = model, Entry = shownEntry, HidesBody = hidesBody, Opacity = 1 };
        if (isGameObject)
            Get<ReplayGameObject>(index) = ReplayGameObject.Create(scale);
        else
        {
            Get<ReplayPlacement>(index) = ReplayPlacement.Create();
            Get<ReplayRide>(index) = ReplayRide.Create();
            Get<ReplayAnimation>(index) = ReplayAnimation.Create();
            Get<ReplayGear>(index) = default;
            Get<ReplayAuras>(index) = ReplayAuras.Create();
            Get<ReplaySpeech>(index) = ReplaySpeech.Create();
        }
        Get<ReplayQuestMark>(index) = ReplayQuestMark.Create();
        return true;
    }

    private void Unload(int index)
    {
        ref var slot = ref slots[index];
        if (slot.Entity == Entity.Empty)
            return;
        Leaving?.Invoke(index);
        // the model first: it is below the entity in the tree, and what is destroyed takes all below it along,
        // which would leave the model destroyed twice
        slot.Instance!.Dispose();
        slot.Instance = null;
        entityManager.DestroyEntity(slot.Entity);
        slot.Entity = Entity.Empty;
        slot.Appearance = null;
    }

    public void Dispose()
    {
        for (int i = 0; i < slots.Length; ++i)
            Unload(i);
        entityManager.DestroyEntity(clock);
    }
}

public sealed class ReplayObjectInspector : IRefInspectorDrawer<ReplayObject>
{
    public void Draw(Entity entity, ref ReplayObject component)
    {
        ImGuiEx.Text($"Object {component.Index}, display id: {component.Model}");
        ImGui.TextUnformatted(component.Entity == Entity.Empty ? "Loading"u8 : component.GoneSince != 0 ? "Gone"u8 : component.Shown ? "Shown"u8 : "Hidden"u8);
    }
}
