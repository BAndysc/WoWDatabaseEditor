using System.Windows.Input;
using DotnetProfiler;
using Hexa.NET.ImGui;
using Prism.Commands;
using TheEngine.Components;
using TheEngine.ECS;
using TheEngine.Input;
using TheEngine.Interfaces;
using TheEngine.Structures;
using TheEngine.Utils;
using TheMaths;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.Common.Utils;
using WDE.MapRenderer;
using WDE.MapRenderer.Managers;
using WDE.MapRenderer.Managers.Effects;
using WDE.MapRenderer.Managers.Entities;
using WDE.MapRenderer.Utils;
using WDE.MapSpawns.Models;
using WDE.MapSpawns.Models.Waypoints;
using WDE.Module.Attributes;
using WDE.MpqReader.DBC;
using WDE.MpqReader.Structures;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

[AutoRegister]
public class SniffGameModule : IGameModule
{
    private readonly SniffReplay replay;
    private readonly FakeSniffDocumentViewModel sniffDocument;
    private bool closeRequested;
    private const float ReplayWindowWidth = 430;
    private static readonly float[] SpeedPresets = { -1f, 0.25f, 0.5f, 1f, 2f, 4f, 8f };
    private readonly IEntityManager entityManager;
    private readonly IRenderManager renderManager;
    private readonly IGameContext gameContext;
    private readonly ICachedDatabaseProvider databaseProvider;
    private readonly EmoteStore emoteStore;
    private readonly ISpellService spellService;
    private const string UnknownName = "unknown";
    private const float ChatWindowHeight = 200;
    private readonly IInputManager inputManager;
    private readonly DbcManager dbcManager;
    private readonly IWorldSpawnEditService spawnEditService;
    private readonly IWorldInteractionService interaction;
    private readonly IWaypointEditorService waypointEditorService;
    private readonly SniffReplayMcpBroker mcpBroker;
    public object? ViewModel { get; set; }
    private long timeMs = 0;
    private long previousTimeMs = -1;
    private bool modelsStillLoading;

    // spell visuals: casts are consumed in time order while the replay plays forward; any other change
    // of time (seek, reverse) drops all effects and starts again from the new time
    private const long MaxEffectStepMs = 2000;
    private readonly SpellVisualManager spellVisuals;
    private readonly SpellAreaSystem spellAreas;
    // the entities of replay.SpellAreas
    private readonly Entity[] spellAreaEntities;
    private readonly M2EffectsManager effectsManager;
    private readonly List<(SniffSpellCast Cast, int PrecastGroup)> castsInProgress = new();
    private int nextCastIndex;
    private float speed = 1;
    private bool playing = false;
    private bool followPlayer = false;
    private int lastRenderedMapId = int.MinValue;
    private int contextMenuMapId;

    // the sniff's map at the current replay time; the view's map when the sniff doesn't say
    private int ReplayMapId => replay.HasMapInfo ? replay.MapId.GetValueAt(timeMs) : gameContext.CurrentMapId;

    // objects of a sniff on another map must not be drawn at their coordinates on the map the view shows
    private bool IsOnReplayMap => ReplayMapId == gameContext.CurrentMapId;

    /// <summary>Camera to a position of the replay: switches the 3D view to the sniff's map first if needed.</summary>
    private void MoveCameraTo(Vector3 position)
    {
        if (ReplayMapId != gameContext.CurrentMapId)
            gameContext.SetMap(ReplayMapId, position);
        else
            gameContext.CameraManager.Relocate(position);
    }
    private Dictionary<uint, string> phaseNames = null!;
    private ChatWindow chat = new();

    private RenderLayer renderLayer;
    private HighlightPostProcess hoverPostProcess;
    private HighlightPostProcess selectionPostProcess;

    public SniffGameModule(FakeSniffDocumentViewModel sniffDocument,
        IEntityManager entityManager,
        IRenderManager renderManager,
        IMeshManager meshManager,
        IMaterialManager materialManager,
        MdxManager mdxManager,
        IGameContext gameContext,
        ICachedDatabaseProvider databaseProvider,
        EmoteStore emoteStore,
        ISpellService spellService,
        IInputManager inputManager,
        DbcManager dbcManager,
        IWorldSpawnEditService spawnEditService,
        IWorldInteractionService interaction,
        IWaypointEditorService waypointEditorService,
        SniffReplayMcpBroker mcpBroker)
    {
        this.mcpBroker = mcpBroker;
        this.sniffDocument = sniffDocument;
        this.replay = sniffDocument.Replay;
        this.entityManager = entityManager;
        this.renderManager = renderManager;
        this.gameContext = gameContext;
        this.databaseProvider = databaseProvider;
        this.emoteStore = emoteStore;
        this.spellService = spellService;
        this.inputManager = inputManager;
        this.dbcManager = dbcManager;
        this.spawnEditService = spawnEditService;
        this.interaction = interaction;
        this.waypointEditorService = waypointEditorService;
        spellVisuals = gameContext.SpellVisualManager;
        spellAreas = gameContext.SpellAreas;
        spellAreaEntities = new Entity[replay.SpellAreas.Count];
        effectsManager = gameContext.EffectsManager;
        hoverPostProcess = new HighlightPostProcess(gameContext.Engine, Color.Aqua);
        selectionPostProcess = new HighlightPostProcess(gameContext.Engine, Color.Aqua);

        // executed on the UI thread; CreateSpawn only publishes an event the bridge answers there
        importAtCurrentPositionCommand = new DelegateCommand(() =>
        {
            if (contextMenuGuid is { } guid && spawnEditService.IsAvailable)
                spawnEditService.CreateSpawn(true, guid.Entry, contextMenuMapId,
                    contextMenuCurrentPos.XYZ(), contextMenuCurrentPos.W);
        }, () => spawnEditService.IsAvailable);
        importAtFirstSeenPositionCommand = new DelegateCommand(() =>
        {
            if (contextMenuGuid is { } guid && spawnEditService.IsAvailable)
                spawnEditService.CreateSpawn(true, guid.Entry, contextMenuMapId,
                    contextMenuFirstSeenPos, contextMenuFirstSeenOrientation);
        }, () => spawnEditService.IsAvailable);
        showSniffedPathsCommand = new DelegateCommand(() =>
        {
            if (contextMenuGuid is { } guid)
            {
                pendingPathsWindowGuid = guid;
                pendingPathsWindowOpen = true;
            }
        });

        pathsWindow = new SniffPathsWindow(replay, databaseProvider, waypointEditorService);
    }

    /// <summary>sniff_replay_control: the same actions as the replay window's buttons.</summary>
    private void ServeMcpRequests()
    {
        while (mcpBroker.TryTake(out var request))
        {
            if (request.Done.Task.IsCompleted)
                continue; // timed out
            if (request.SeekSeconds is { } seconds)
            {
                var to = Math.Clamp((long)(seconds * 1000), 0, (long)replay.MaxMilliseconds);
                if (to != timeMs)
                {
                    timeMs = to;
                    seenChats.Clear();
                }
            }
            if (request.Speed is { } newSpeed && newSpeed != 0)
            {
                if (Math.Sign(newSpeed) != Math.Sign(speed))
                    seenChats.Clear();
                speed = newSpeed;
            }
            if (request.Playing is { } play)
                playing = play;
            if (request.FollowPlayer is { } follow)
                followPlayer = follow;

            float[]? playerPosition = null;
            if (replay.AllObjects.TryGetValue(replay.PlayerGuid, out var player))
            {
                var pos = GetPositionAt(player);
                playerPosition = [pos.X, pos.Y, pos.Z];
                if (request.GoToPlayer || request.FollowPlayer == true)
                    MoveCameraTo(pos.XYZ() + new Vector3(0, 0, 15));
            }

            request.Done.TrySetResult(new SniffReplayControlOutput
            {
                SniffName = sniffDocument.SniffName,
                TimeSeconds = timeMs / 1000.0,
                TotalSeconds = replay.MaxMilliseconds / 1000.0,
                Playing = playing,
                Speed = speed,
                FollowPlayer = followPlayer,
                ReplayMapId = ReplayMapId,
                ViewMapId = gameContext.CurrentMapId,
                PlayerPosition = playerPosition
            });
        }
    }

    public void Dispose()
    {
        pathsWindow.Close();
        pathsWindow.Update(); // withdraws our preview ribbons from the waypoint render stage
        gameContext.Engine.RenderManager.RemovePostprocess(hoverPostProcess);
        gameContext.Engine.RenderManager.RemovePostprocess(selectionPostProcess);
        hoverPostProcess.Dispose();
        selectionPostProcess.Dispose();
        UpdateSpellAreas(false);
        spellVisuals.Clear();
        spellVisuals.TimeScale = 1;
        foreach (var renderable in renderables.Values)
        {
            renderable.CreatureInstance?.Dispose();
            renderable.GameObjectInstance?.Dispose();
        }
        renderables.Clear();
        renderManager.UnregisterRenderLayer(renderLayer);
    }

    public void Initialize()
    {
        gameContext.Engine.RenderManager.AddPostprocess(hoverPostProcess);
        gameContext.Engine.RenderManager.AddPostprocess(selectionPostProcess);
        renderLayer = renderManager.RegisterRenderLayer(sniffDocument.SniffName);
        spellVisuals.RenderLayer = renderLayer;
        phaseNames = databaseProvider.GetPhaseNames()
            ?.ToDictionary(x => x.Id, x=> x.Name) ?? [];
    }

    private class RenderableObject
    {
        public CreatureInstance? CreatureInstance;
        public GameObjectInstance? GameObjectInstance;
        public int CachedGameObjectDisplayId;
        public int CachedGameObjectState = -1;
        public float CachedGameObjectScale;
        public bool GameObjectHidden;
        // what the instance was given last (NaN = nothing yet): placing it again would only redo its bounds
        public Vector4 PlacedAt = Unplaced;
        public Quaternion PlacedRotation;
        // index in the riders list (-1 = not on a vehicle) and the last pass which placed it
        public int RiderIndex = -1;
        public int RiderPass;
        public bool WasRiding;
        // the last time it got on or off a vehicle and how far that is
        public long RideChangeTime = -1;
        public VehicleSeatTransition.Phase RidePhase, SeenRidePhase;
        // animation of a vehicle with somebody on it, and the pass which asked for it
        public int RiddenAnimation = -1;
        public int RiddenPass;
        // when the object went away (0 = it is there)
        public long GoneSince;
        public bool HasInstance => CreatureInstance != null || GameObjectInstance != null;
        // spell state kits shown for the unit's auras (group 0 = that aura has no visual here)
        public List<(uint Spell, int Group)>? AuraVisuals;
        public bool AuraVisualsSynced;
        public int AuraCountSynced;
        // animation of the spell being cast (-1 = none), from the spell's precast kit
        public int CastAnimation = -1;
        public bool WasDead;
        // the last swings which were played
        public int SwingPacket, HitPacket;
        public (uint MainHand, uint OffHand, uint Ranged) CachedItems;
        public PlayerAppearance? Appearance;
        public (uint Creature, uint DisplayId) CachedMount;
        public bool IsRendering;
        public M2AnimationType CachedAnimation { get; set; }
    }

    private Dictionary<UniversalGuid, RenderableObject> renderables = new();

    /// <summary>Starts the swings made since the last time; without play they are only remembered, e.g. after a jump in time.</summary>
    private void PlayMelee(RenderableObject renderable, SniffObject obj, bool play)
    {
        var swing = obj.Swings.GetValueAt(timeMs);
        bool swings = swing.PacketId != renderable.SwingPacket;
        renderable.SwingPacket = swing.PacketId;
        var hit = obj.HitsTaken.GetValueAt(timeMs);
        bool isHit = hit.PacketId != renderable.HitPacket;
        renderable.HitPacket = hit.PacketId;
        if (!play)
            return;

        if (swings && !swing.IsEmpty && !swing.NoAnimation)
            renderable.CreatureInstance!.Attack(swing.OffHand);
        MeleeDefense? defense = hit.VictimState switch
        {
            MeleeVictimState.MeleeVictimDodge => MeleeDefense.Dodge,
            MeleeVictimState.MeleeVictimParry => MeleeDefense.Parry,
            MeleeVictimState.MeleeVictimBlock => MeleeDefense.Block,
            _ when hit.Damage > 0 => hit.Critical ? MeleeDefense.CriticallyWounded : MeleeDefense.Wounded,
            _ => null
        };
        if (isHit && !hit.IsEmpty && defense.HasValue)
            renderable.CreatureInstance!.Defend(defense.Value);
    }

    private static readonly Vector4 Unplaced = new(float.NaN);

    // objects which are gone for a while are unloaded, a few in a frame
    private const long UnloadAfterMs = 15000;
    private const int MaxUnloadsPerFrame = 4;

    private readonly record struct ReplayObject(UniversalGuid Guid, SniffObject Object, RenderableObject Renderable, long From, long To);
    private ReplayObject[]? replayObjects;

    // most objects of a long sniff exist only for a short part of it
    private ReplayObject[] BuildReplayObjects()
    {
        var result = new ReplayObject[replay.AllObjects.Count];
        int i = 0;
        foreach (var (guid, obj) in replay.AllObjects)
            result[i++] = new ReplayObject(guid, obj, GetOrCreateRenderable(guid), obj.Exists.FirstTimestamp ?? long.MaxValue,
                obj.Exists.LastValue ? long.MaxValue : obj.Exists.LastTimestamp ?? 0);
        return result;
    }

    private void Unload(RenderableObject renderable)
    {
        StopAuraVisuals(renderable);
        renderable.CreatureInstance?.Dispose();
        renderable.CreatureInstance = null;
        renderable.GameObjectInstance?.Dispose();
        renderable.GameObjectInstance = null;
        renderable.CachedGameObjectState = -1;
        renderable.GameObjectHidden = false;
        renderable.CachedItems = default;
        renderable.CachedMount = default;
        renderable.PlacedAt = Unplaced;
        renderable.WasDead = false;
        renderable.RideChangeTime = -1;
        renderable.IsRendering = false;
        renderable.GoneSince = 0;
    }

    private RenderableObject GetOrCreateRenderable(UniversalGuid guid)
    {
        if (!renderables.TryGetValue(guid, out var renderableObject))
        {
            renderableObject = new RenderableObject
            {
            };
            renderables[guid] = renderableObject;
        }
        return renderableObject;
    }

    private UniversalGuid? hoveredGuid;
    private UniversalGuid? selectedGuid;

    // the object right-clicked last, with its transforms snapshotted at click time (on the engine
    // thread) - GenerateContextMenu/commands run on the UI thread and must not chase live replay state
    private UniversalGuid? contextMenuGuid;
    private Vector4 contextMenuCurrentPos;
    private Vector3 contextMenuFirstSeenPos;
    private float contextMenuFirstSeenOrientation;
    private readonly ICommand importAtCurrentPositionCommand;
    private readonly ICommand importAtFirstSeenPositionCommand;
    private readonly ICommand showSniffedPathsCommand;

    private readonly SniffPathsWindow pathsWindow;
    // set on the UI thread (menu command), consumed by Update on the engine thread
    private UniversalGuid pendingPathsWindowGuid;
    private volatile bool pendingPathsWindowOpen;

    public void Render(float delta)
    {
        // hover is re-picked at most every ~100ms, so the instance may have been disposed since
        if (hoveredGuid.HasValue &&
            GetOrCreateRenderable(hoveredGuid.Value) is { } renderable &&
            renderable.CreatureInstance != null &&
            renderable.CreatureInstance.WorldObjectEntity != Entity.Empty &&
            entityManager.Exist(renderable.CreatureInstance.WorldObjectEntity))
        {
            hoverPostProcess.Render([renderable.CreatureInstance.WorldObjectEntity]);
        }
        else
        {
            hoverPostProcess.Render([]);
        }
        if (selectedGuid.HasValue &&
            GetOrCreateRenderable(selectedGuid.Value) is { } selectedRenderable &&
            selectedRenderable.CreatureInstance != null &&
            selectedRenderable.CreatureInstance.WorldObjectEntity != Entity.Empty &&
            entityManager.Exist(selectedRenderable.CreatureInstance.WorldObjectEntity))
        {
            selectionPostProcess.Render([selectedRenderable.CreatureInstance.WorldObjectEntity]);
        }
        else
        {
            selectionPostProcess.Render([]);
        }
    }

    public unsafe void Update(float delta)
    {
        ServeMcpRequests();
        {
            // deferred pick: stall-free (the sync PickObject drains the GPU queue - at one pick per
            // frame it alone halved the framerate); the result is a couple frames stale
            var pickedEntity = renderManager.PickObjectDeferred(inputManager.Mouse.NormalizedPosition);

            // stale result - the entity may be gone by now (the replay disposes and recreates
            // instances on model changes), so Exist-check before touching components.
            // GetRoot (unlike a raw CopyParentTransform walk) is destroyed-entity-safe.
            pickedEntity = pickedEntity.IsEmpty() ? pickedEntity : pickedEntity.GetRoot(entityManager);

            if (!pickedEntity.IsEmpty() && entityManager.Exist(pickedEntity) &&
                entityManager.HasComponent<SniffGuidComponent>(pickedEntity))
            {
                hoveredGuid = entityManager.GetComponent<SniffGuidComponent>(pickedEntity).Guid;
            }
            else
            {
                hoveredGuid = null;
            }
        }
        if (inputManager.Mouse.HasJustClicked(MouseButton.Left))
        {
            selectedGuid = hoveredGuid;
        }

        // right click over a sniffed object feeds the NATIVE context menu (IGameModule.GenerateContextMenu,
        // shown by the Avalonia layer merged with the spawn editor's items). Snapshot the transforms
        // now, on the engine thread - the menu and its commands run later on the UI thread.
        if (inputManager.Mouse.HasJustClicked(MouseButton.Right))
        {
            contextMenuGuid = hoveredGuid;
            contextMenuMapId = ReplayMapId;
            if (hoveredGuid is { } ctxGuid && replay.AllObjects.TryGetValue(ctxGuid, out var ctxObj))
            {
                contextMenuCurrentPos = GetPositionAt(ctxObj); // what the user sees (vehicle offsets included)
                var firstTs = ctxObj.Exists.FirstTimestamp ?? 0; // usually the true spawn point of a pathing npc
                contextMenuFirstSeenPos = ctxObj.Position.GetValueAt(firstTs);
                contextMenuFirstSeenOrientation = ctxObj.Orientation.GetValueAt(firstTs);
                interaction.UsePointerThisFrame();
            }
        }

        // the "Sniffed paths..." menu command runs on the UI thread; the window lives here
        if (pendingPathsWindowOpen)
        {
            pendingPathsWindowOpen = false;
            pathsWindow.Open(pendingPathsWindowGuid);
        }
        pathsWindow.Update();

        if (playing)
        {
            timeMs += (long)(speed * delta);
            timeMs = Math.Clamp(timeMs, 0, replay.MaxMilliseconds);
        }
        if (followPlayer && playing && replay.AllObjects.TryGetValue(replay.PlayerGuid, out var playerObject))
        {
            var playerPos = GetPositionAt(playerObject).XYZ();
            MoveCameraTo(playerPos + new Vector3(0, 0, 15));
        }
        // models load asynchronously: while paused nothing else would place them once they are ready
        if (previousTimeMs != timeMs || lastRenderedMapId != gameContext.CurrentMapId || modelsStillLoading)
        {
            modelsStillLoading = false;
            lastRenderedMapId = gameContext.CurrentMapId;
            // a jump back in time (the slider, a new start): the chat log must not keep lines from the "future";
            // reverse playback keeps its log
            if (timeMs < previousTimeMs && !(playing && speed < 0))
            {
                chat.Clear();
                seenChats.Clear();
            }
            var onReplayMap = IsOnReplayMap;
            // effects only follow a replay that plays forward; everything else starts them over
            bool steadyStep = playing && speed > 0 && onReplayMap && timeMs >= previousTimeMs &&
                              timeMs - previousTimeMs <= MaxEffectStepMs && previousTimeMs >= 0;
            if (!steadyStep && timeMs != previousTimeMs)
                ResetEffects();

            if (replay.PlayerUpdates.GetValueAt(timeMs) is { } update &&
                update.UpdateKind != PlayerUpdateKind.None &&
                seenChats.Add(update.PacketId))
            {
                var quest = databaseProvider.GetCachedQuestTemplate(update.QuestId);
                var questName = quest?.Name ?? UnknownName;
                switch (update.UpdateKind)
                {
                    case PlayerUpdateKind.None:
                        break;
                    case PlayerUpdateKind.QuestAccepted:
                        chat.AddMessage(0, $"Quest {questName} ({update.QuestId}) accepted");
                        break;
                    case PlayerUpdateKind.QuestFailed:
                        chat.AddMessage(0, $"Quest {questName} ({update.QuestId}) failed");
                        break;
                    case PlayerUpdateKind.QuestCompleted:
                        chat.AddMessage(0, $"Quest {questName} ({update.QuestId}) completed");
                        break;
                    case PlayerUpdateKind.QuestRewarded:
                        chat.AddMessage(0, $"Quest {questName} ({update.QuestId}) rewarded");
                        break;
                    case PlayerUpdateKind.GossipSelected:
                        chat.AddMessage(0, $"Selected gossip: {update.Text}");
                        break;
                    case PlayerUpdateKind.UseItem:
                        chat.AddMessage(0, spellService.Exists(update.SpellId) && spellService.GetName(update.SpellId) is { } usedSpellName
                            ? $"Used item and cast spell: {usedSpellName} ({update.SpellId})"
                            : $"Used item and cast spell: {update.SpellId}");
                        break;
                    case PlayerUpdateKind.UseGameObject:
                        var template = databaseProvider.GetCachedGameObjectTemplate(update.GameObject.Entry);
                        chat.AddMessage(0, $"Used game object: {template?.Name ?? UnknownName} ({update.GameObject.Entry})");
                        break;
                    default:
                        throw new ArgumentOutOfRangeException();
                }
            }

            replayObjects ??= BuildReplayObjects();
            long now = Environment.TickCount64;
            int unloadsLeft = MaxUnloadsPerFrame;
            ClearRiders();
            for (int objectIndex = 0; objectIndex < replayObjects.Length; ++objectIndex)
            {
                ref readonly var replayObject = ref replayObjects[objectIndex];
                var renderable = replayObject.Renderable;
                bool inLifetime = onReplayMap && timeMs >= replayObject.From && timeMs < replayObject.To;
                if (!inLifetime && !renderable.HasInstance)
                    continue;

                var guid = replayObject.Guid;
                var obj = replayObject.Object;
                var exists = inLifetime && obj.Exists.GetValueAt(timeMs);

                if (!exists)
                {
                    if (!renderable.HasInstance)
                        continue;
                    // still loading: it would show up at the map origin once it is ready
                    if ((renderable.CreatureInstance?.WorldObjectEntity ?? renderable.GameObjectInstance!.WorldObjectEntity) == Entity.Empty)
                    {
                        Unload(renderable);
                        continue;
                    }
                    if (renderable.GoneSince == 0)
                    {
                        renderable.GoneSince = now;
                        renderable.IsRendering = true; // hidden below, also when it got ready only now
                    }
                    else if (now - renderable.GoneSince > UnloadAfterMs && unloadsLeft > 0)
                    {
                        unloadsLeft--;
                        Unload(renderable);
                        continue;
                    }
                    // a gameobject that went away while its model was still loading shows up once loaded
                    if (renderable.GameObjectInstance is { } lateGo && lateGo.WorldObjectEntity != Entity.Empty &&
                        !renderable.GameObjectHidden)
                    {
                        lateGo.EnableRendering = false;
                        renderable.GameObjectHidden = true;
                        renderable.IsRendering = false;
                    }
                    if (renderable.IsRendering)
                    {
                        if (renderable.CreatureInstance is { } instance && instance.WorldObjectEntity != Entity.Empty)
                        {
                            instance.EnableRendering = false;
                            renderable.IsRendering = false;
                            StopAuraVisuals(renderable);
                        }
                        if (renderable.GameObjectInstance is { } goInstance && goInstance.WorldObjectEntity != Entity.Empty)
                        {
                            goInstance.EnableRendering = false;
                            renderable.IsRendering = false;
                        }
                    }
                    continue;
                }

                renderable.GoneSince = 0;
                if (guid.Type is UniversalHighGuid.GameObject)
                {
                    UpdateGameObjectRenderable(guid, obj, renderable);
                    continue;
                }

                var model = obj.Model.GetValueAt(timeMs);
                var appearance = obj.Appearance.GetValueAt(timeMs); // players only; a new object when the look changed
                if (renderable.CreatureInstance == null || renderable.CreatureInstance.CreatureDisplayId != model ||
                    !ReferenceEquals(renderable.Appearance, appearance))
                {
                    Unload(renderable);
                    renderable.Appearance = appearance;

                    if (guid.Type is UniversalHighGuid.Vehicle or UniversalHighGuid.Creature)
                    {
                        var template = databaseProvider.GetCachedCreatureTemplate(guid.Entry);
                        if (template == null)
                            continue;
                        var creatureInstance = new CreatureInstance(gameContext, template, (uint)model, renderLayer);
                        creatureInstance.Load().FireAndForget();
                        renderable.CreatureInstance = creatureInstance;
                    }
                    else if (guid.Type is UniversalHighGuid.Player)
                    {
                        var creatureInstance = SniffPlayerModels.Create(gameContext, replay.PlayerNames.GetValueOrDefault(guid), (uint)model, appearance, renderLayer);
                        creatureInstance.Load().FireAndForget();
                        renderable.CreatureInstance = creatureInstance;
                    }
                    else
                    {
                        continue; // transports and other guid types have no renderer (yet)
                    }
                }

                if (renderable.CreatureInstance == null || renderable.CreatureInstance.WorldObjectEntity == Entity.Empty)
                {
                    modelsStillLoading |= renderable.CreatureInstance != null;
                    continue;
                }

                if (!entityManager.HasComponent<SniffGuidComponent>(renderable.CreatureInstance.WorldObjectEntity))
                {
                    entityManager.AddComponent(renderable.CreatureInstance.WorldObjectEntity, new SniffGuidComponent(){Guid = guid});
                }

                var mount = obj.Mount.GetValueAt(timeMs);
                if (mount != renderable.CachedMount)
                {
                    var mountDisplayId =
                        mount.Creature > 0
                            ? databaseProvider.GetCachedCreatureTemplate(mount.Creature)?.GetRandomModel()
                            : mount.DisplayId;
                    if (mountDisplayId.HasValue)
                    {
                        renderable.CreatureInstance.LoadMount(mountDisplayId.Value).FireAndForget();
                    }
                    renderable.CachedMount = mount;
                }

                var newPos = GetPositionAt(obj);
                var oldPos = renderable.CreatureInstance.Position;
                M2AnimationType animation = M2AnimationType.Stand;
                // a spline says how fast the unit moves; the player (client movement) only shows as a changing position
                float moveSpeed = obj.MoveSpeed.GetValueAt(timeMs);
                var vehicleState = obj.Vehicle.GetValueAt(timeMs);
                bool riding = !vehicleState.Vehicle.IsEmpty();
                var seat = riding ? FindSeat(vehicleState.Vehicle, vehicleState.Seat, out _) : null;
                var rideChange = FindRideChange(obj);
                // the seat it gets on, or off when it goes to the ground
                var changingSeat = rideChange.HasValue ? riding ? seat : FindSeat(rideChange.Value.From.Vehicle, rideChange.Value.From.Seat, out _) : null;
                if (changingSeat == null)
                    rideChange = null;
                bool changingPlace = UpdateRideChange(renderable, rideChange);
                // a passenger is carried, it does not walk
                bool moving = !riding && !changingPlace && (moveSpeed > 0.1f || (newPos.XYZ() - oldPos).Length() > 0.01);
                int animTier = obj.AnimTier.GetValueAt(timeMs);
                if (animTier > 4)
                    animTier = 0;
                bool dead = obj.IsDead.GetValueAt(timeMs);
                if (dead && !renderable.WasDead && steadyStep)
                    renderable.CreatureInstance.OneShotAnimation = M2AnimationType.Death;
                renderable.WasDead = dead;


                var changeAnimation = changingPlace ? GetRideChangeAnimation(renderable, in *changingSeat, riding) : -1;
                if (changeAnimation >= 0)
                {
                    animation = (M2AnimationType)changeAnimation;
                }
                else if (seat != null && (!changingPlace || renderable.RidePhase != VehicleSeatTransition.Phase.Waiting) && seat->Flags.HasFlagFast(VehicleSeatFlags.HasRideAnimation) && seat->RideAnimationLoop >= 0)
                {
                    animation = (M2AnimationType)seat->RideAnimationLoop;
                }
                else if (renderable.CachedMount == default || renderable.CreatureInstance.Mount == null) // no mount, or one this client can't show
                {
                    if (dead)
                    {
                        animation = M2AnimationType.Dead;
                    }
                    else
                    {
                        if (moving)
                        {
                            animation = animTier == 1 ? M2AnimationType.Swim
                                : obj.IsRunning.GetValueAt(timeMs) ? M2AnimationType.Run : M2AnimationType.Walk;
                        }
                        else if (renderable.CastAnimation >= 0)
                        {
                            animation = (M2AnimationType)renderable.CastAnimation;
                        }
                        else if (obj.IsCastingSpell.GetValueAt(timeMs))
                        {
                            animation = M2AnimationType.ReadySpellOmni;
                        }
                        else if (obj.IsInCombat.GetValueAt(timeMs))
                        {
                            animation = renderable.CreatureInstance.ReadyAnimation;
                        }
                        else if (animTier != 0)
                        {
                            animation = animTier == 1
                                ? M2AnimationType.SwimIdle
                                : gameContext.AnimationSystem.GetAnimationType(renderable.CreatureInstance.Model, null, null, (AnimTier)animTier) ?? M2AnimationType.Stand;
                        }
                    }

                    if (animation == M2AnimationType.Stand)
                    {
                        if (obj.EmoteState.GetValueAt(timeMs) is { } emoteState && emoteState != 0)
                        {
                            if (emoteStore.TryGetValue((uint)emoteState, out var emote))
                            {
                                animation = (M2AnimationType)emote->AnimId;
                            }
                        }
                        else if (obj.StandState.GetValueAt(timeMs) is { } standState && standState != 0)
                        {
                            animation = standState switch
                            {
                                1 => M2AnimationType.SitGround,
                                2 => M2AnimationType.SitChairMed,
                                3 => M2AnimationType.Sleep,
                                4 => M2AnimationType.SitChairLow,
                                5 => M2AnimationType.SitChairMed,
                                6 => M2AnimationType.SitChairHigh,
                                7 => M2AnimationType.Dead,
                                8 => M2AnimationType.KneelLoop,
                                9 => M2AnimationType.Submerged,
                                _ => M2AnimationType.Stand
                            };
                        }
                    }
                }
                else
                {
                    animation = M2AnimationType.Mount;
                }
                if (animation == M2AnimationType.Stand && renderable.RiddenAnimation >= 0 && renderable.RiddenPass >= ridersPass)
                    animation = (M2AnimationType)renderable.RiddenAnimation;

                if (rideChange.HasValue)
                    PlayRideChange(renderable, in *changingSeat, rideChange.Value, riding, steadyStep);
                if (seat != null && seat->Flags.HasFlagFast(VehicleSeatFlags.HasVehicleRideAnimation) && seat->VehicleRideAnimationLoop >= 0)
                {
                    var ridden = GetOrCreateRenderable(vehicleState.Vehicle);
                    ridden.RiddenAnimation = seat->VehicleRideAnimationLoop;
                    ridden.RiddenPass = ridersPass + 1; // it can come earlier in the list: it is for the next pass too
                }

                if (obj.OneShotEmotes.GetValueAt(timeMs) is { } oneShotEmote && !oneShotEmote.IsEmpty &&
                    emoteStore.TryGetValue((uint)oneShotEmote.EmoteId, out var oneShotEmoteEmote) &&
                    seenChats.Add(oneShotEmote.PacketId))
                {
                    renderable.CreatureInstance.OneShotAnimation = (M2AnimationType)oneShotEmoteEmote->AnimId;
                }

                PlayMelee(renderable, obj, steadyStep && !dead && seat == null);

                // movement animations play at the rate the unit really moves, so the feet don't slide
                float animationRate = 1;
                if (moving && moveSpeed > 0.1f && animation is M2AnimationType.Walk or M2AnimationType.Run or M2AnimationType.Swim)
                {
                    var authoredSpeed = renderable.CreatureInstance.GetAnimationMoveSpeed(animation);
                    if (authoredSpeed > 0.1f)
                        animationRate = Math.Clamp(moveSpeed / authoredSpeed, 0.4f, 2.5f);
                }

                renderable.CachedAnimation = animation;
                renderable.CreatureInstance.Animation = animation;
                // the legs run, the arms cast
                renderable.CreatureInstance.UpperBodyAnimation =
                    renderable.CastAnimation >= 0 && AnimationSplit.IsSplit((int)animation, renderable.CastAnimation) ? (M2AnimationType)renderable.CastAnimation
                    : seat != null && !changingPlace && seat->Flags.HasFlagFast(VehicleSeatFlags.HasRideUpperAnimation) && seat->RideUpperAnimationLoop >= 0 ? (M2AnimationType)seat->RideUpperAnimationLoop
                    : null;
                // paused: idle animations go on, but nobody runs on the spot
                renderable.CreatureInstance.AnimationSpeed = playing ? speed * animationRate : moving ? 0 : 1;

                SyncAuraVisuals(renderable, renderable.CreatureInstance, obj.Auras.GetValueAt(timeMs));

                var items = obj.VirtualItems.GetValueAt(timeMs);
                if (renderable.CachedItems != items)
                {
                    renderable.CachedItems = items;
                    renderable.CreatureInstance.SetVirtualItem(0, items.MainHand, CancellationToken.None).FireAndForget();
                    renderable.CreatureInstance.SetVirtualItem(1, items.OffHand, CancellationToken.None).FireAndForget();
                    renderable.CreatureInstance.SetVirtualItem(2, items.Ranged, CancellationToken.None).FireAndForget();
                }
                renderable.CreatureInstance.SetSheathState((SheathState)obj.SheathState.GetValueAt(timeMs), steadyStep);

                if (riding || rideChange.HasValue)
                {
                    renderable.RiderIndex = riders.Count;
                    riders.Add(new Rider(renderable, GetRiderPlace(vehicleState, newPos), rideChange, riding,
                        rideChange is { } change ? GetRiderPlace(change.From, GetGroundPlace(obj, change.Time)) : default));
                    renderable.PlacedAt = Unplaced;
                    renderable.WasRiding = true;
                }
                else if (newPos != renderable.PlacedAt)
                {
                    if (renderable.WasRiding)
                    {
                        // the seat could have tilted it
                        renderable.WasRiding = false;
                        renderable.CreatureInstance.LocalToWorld = Matrix.CreateScale(renderable.CreatureInstance.BaseScale);
                    }
                    renderable.CreatureInstance.Position = newPos.XYZ();
                    renderable.CreatureInstance.Orientation = newPos.W;
                    renderable.PlacedAt = newPos;
                }
                bool visible = seat == null || changingPlace || !seat->Flags.HasFlagFast(VehicleSeatFlags.HidePassenger);
                if (renderable.IsRendering != visible)
                {
                    renderable.CreatureInstance.EnableRendering = visible;
                    renderable.IsRendering = visible;
                }

                if (obj.Chats.GetValueAt(timeMs) is { } chatMessage && (chatMessage.IsEmpty || seenChats.Add(chatMessage.PacketId)))
                {
                    if (chatMessage.IsEmpty)
                        renderable.CreatureInstance.StopSaying();
                    else
                    {
                        var speaker = guid.Type is UniversalHighGuid.Player ? null : databaseProvider.GetCachedCreatureTemplate(guid.Entry);
                        var speakerName = speaker?.Name ?? replay.PlayerNames.GetValueOrDefault(guid) ?? "Player";
                        bool isPlayerFemale = replay.AllObjects.GetValueOrDefault(replay.PlayerGuid)?.Appearance.GetValueAt(timeMs)?.Sex == 1;
                        var text = ChatText.Fill(chatMessage.Text, speakerName, replay.PlayerNames.GetValueOrDefault(replay.PlayerGuid) ?? "Player", isPlayerFemale);
                        renderable.CreatureInstance.Say(chatMessage.TextType, text);
                        // the text of an emote has the name in it
                        if (chatMessage.TextType is CreatureTextType.Emote or CreatureTextType.BossEmote)
                            chat.AddMessage(chatMessage.TextType, text);
                        else if (speaker != null)
                            chat.AddMessage(chatMessage.TextType, $"{speakerName} ({speaker.Entry}): {text}");
                        else if (guid.Type is UniversalHighGuid.Player)
                            chat.AddMessage(chatMessage.TextType, $"{speakerName}: {text}");
                    }
                }
            }
            if (onReplayMap)
                UpdateSpellCasts(steadyStep);
            UpdateSpellAreas(onReplayMap);
            previousTimeMs = timeMs;
        }
        PlaceRiders();
        spellVisuals.TimeScale = playing && speed > 0 ? speed : 0;
    }

    /// <summary>A jump in time: nothing of the old moment may stay (missiles in flight, impact effects,
    /// particles). Aura and cast visuals of the new moment are put back by the next pass.</summary>
    private void ResetEffects()
    {
        spellVisuals.Clear();
        spellAreas.Restart();
        effectsManager.ClearAll();
        castsInProgress.Clear();
        foreach (var renderable in renderables.Values)
        {
            renderable.AuraVisuals?.Clear();
            renderable.AuraVisualsSynced = false;
            renderable.CastAnimation = -1;
        }

        // first cast that starts after the new time; the ones still casting at it get their precast visual back
        var casts = replay.SpellCasts;
        int lo = 0, hi = casts.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (casts[mid].StartTime <= timeMs)
                lo = mid + 1;
            else
                hi = mid;
        }
        nextCastIndex = lo;
        for (int i = lo - 1; i >= 0 && i >= lo - 64; --i)
        {
            if (casts[i].IsCastingAt(timeMs))
                BeginCast(casts[i]);
        }
    }

    private void UpdateSpellCasts(bool steadyStep)
    {
        var casts = replay.SpellCasts;
        while (nextCastIndex < casts.Count && casts[nextCastIndex].StartTime <= timeMs)
        {
            var cast = casts[nextCastIndex++];
            if (!steadyStep)
                continue;
            if (cast.Went && cast.GoTime <= timeMs)
                SpellWent(cast); // instant
            else if (cast.IsCastingAt(timeMs))
                BeginCast(cast);
        }

        for (int i = castsInProgress.Count - 1; i >= 0; --i)
        {
            var (cast, precastGroup) = castsInProgress[i];
            if (cast.IsCastingAt(timeMs))
                continue;
            castsInProgress.RemoveAt(i);
            spellVisuals.StopGroup(precastGroup);
            if (renderables.TryGetValue(cast.Caster, out var caster))
                caster.CastAnimation = -1;
            if (steadyStep && cast.Went && cast.GoTime <= timeMs)
                SpellWent(cast);
        }
    }

    private void UpdateSpellAreas(bool visible)
    {
        for (int i = 0; i < spellAreaEntities.Length; ++i)
        {
            var area = replay.SpellAreas[i];
            bool exists = visible && area.ExistsAt(timeMs);
            if (exists == (spellAreaEntities[i] != Entity.Empty))
                continue;
            if (exists)
                spellAreaEntities[i] = spellAreas.Create(area.Spell, area.Position, area.Orientation, area.Radius);
            else
            {
                spellAreas.Destroy(spellAreaEntities[i]);
                spellAreaEntities[i] = Entity.Empty;
            }
        }
    }

    private CreatureInstance? LoadedCreature(UniversalGuid guid)
    {
        if (guid.IsEmpty() || !renderables.TryGetValue(guid, out var renderable) || !renderable.IsRendering)
            return null;
        var creature = renderable.CreatureInstance;
        return creature == null || creature.WorldObjectEntity == Entity.Empty ? null : creature;
    }

    private void BeginCast(SniffSpellCast cast)
    {
        var data = spellVisuals.Data;
        if (data == null || !renderables.TryGetValue(cast.Caster, out var renderable))
            return;
        int group = 0;
        int animation = (int)(cast.Target.IsEmpty() ? M2AnimationType.ReadySpellOmni : M2AnimationType.ReadySpellDirected);
        if (data.TryGetSpell(cast.Spell, out var visual, out _))
        {
            if (data.TryGetKit(visual.PrecastKit, out var kit) && kit.Animation >= 0)
                animation = kit.Animation;
            if (LoadedCreature(cast.Caster) is { } caster)
                group = spellVisuals.PlayKit(visual.PrecastKit, caster, true);
        }
        renderable.CastAnimation = animation;
        castsInProgress.Add((cast, group));
    }

    private void SpellWent(SniffSpellCast cast)
    {
        var data = spellVisuals.Data;
        if (data == null || !data.TryGetSpell(cast.Spell, out var visual, out var missileSpeed))
            return;
        var caster = LoadedCreature(cast.Caster);
        if (caster != null)
        {
            spellVisuals.PlayKit(visual.CastKit, caster, false);
            spellVisuals.PlayKit(visual.CasterImpactKit, caster, false);
            if (data.TryGetKit(visual.CastKit, out var castKit) && castKit.Animation > 0)
                caster.OneShotAnimation = (M2AnimationType)castKit.Animation;
        }

        var mainTarget = !cast.Target.IsEmpty() ? cast.Target : cast.HitTargets.Length > 0 ? cast.HitTargets[0] : default;
        if (caster != null && visual.MissileModel != 0 && missileSpeed > 0 && mainTarget != cast.Caster)
        {
            var target = LoadedCreature(mainTarget);
            if (target != null || cast.TargetPosition.HasValue)
            {
                spellVisuals.LaunchMissile(visual, missileSpeed, caster, target, cast.TargetPosition);
                return;
            }
        }

        // no missile: the impact shows at once on everything hit
        int shown = 0;
        for (int i = 0; i < cast.HitTargets.Length && shown < 8; ++i)
        {
            if (LoadedCreature(cast.HitTargets[i]) is not { } hit)
                continue;
            spellVisuals.PlayKit(visual.ImpactKit, hit, false);
            spellVisuals.PlayKit(visual.TargetImpactKit, hit, false);
            shown++;
        }
        if (shown == 0 && LoadedCreature(mainTarget) is { } single)
            spellVisuals.PlayKit(visual.ImpactKit, single, false);
    }

    /// <summary>Keeps the state kits of the unit's auras in step with the aura list of the current time.</summary>
    private void SyncAuraVisuals(RenderableObject renderable, CreatureInstance creature, SmallList<uint> auras)
    {
        if (renderable.AuraVisualsSynced && renderable.AuraCountSynced == auras.Count && AurasMatch(renderable, auras))
            return;
        var data = spellVisuals.Data;
        if (data == null)
            return; // tables still loading, try again on the next pass

        var visuals = renderable.AuraVisuals ??= new();
        for (int i = visuals.Count - 1; i >= 0; --i)
        {
            bool still = false;
            for (int a = 0; a < auras.Count; ++a)
                still |= auras[a] == visuals[i].Spell;
            if (still)
                continue;
            spellVisuals.StopGroup(visuals[i].Group);
            visuals.RemoveAt(i);
        }
        for (int a = 0; a < auras.Count; ++a)
        {
            bool known = false;
            for (int i = 0; i < visuals.Count; ++i)
                known |= visuals[i].Spell == auras[a];
            if (known)
                continue;
            int group = data.TryGetSpell(auras[a], out var visual, out _) ? spellVisuals.PlayKit(visual.StateKit, creature, true) : 0;
            visuals.Add((auras[a], group));
        }
        renderable.AuraVisualsSynced = true;
        renderable.AuraCountSynced = auras.Count;
    }

    private static bool AurasMatch(RenderableObject renderable, SmallList<uint> auras)
    {
        var visuals = renderable.AuraVisuals;
        if (visuals == null || visuals.Count != auras.Count)
            return false;
        // same order as long as nothing changed: both lists are built from the same aura list
        for (int i = 0; i < visuals.Count; ++i)
            if (visuals[i].Spell != auras[i])
                return false;
        return true;
    }

    private void StopAuraVisuals(RenderableObject renderable)
    {
        if (renderable.AuraVisuals is { Count: > 0 } visuals)
        {
            for (int i = 0; i < visuals.Count; ++i)
                spellVisuals.StopGroup(visuals[i].Group);
            visuals.Clear();
        }
        renderable.AuraVisualsSynced = false;
    }

    /// <summary>Gameobjects have no animation/mount/vehicle logic - just (re)load on a display id
    /// change and follow the sniffed transform.</summary>
    private void UpdateGameObjectRenderable(UniversalGuid guid, SniffObject obj, RenderableObject renderable)
    {
        var displayId = obj.Model.GetValueAt(timeMs);
        var scale = obj.Scale.GetValueAt(timeMs);
        if (renderable.GameObjectInstance == null || renderable.CachedGameObjectDisplayId != displayId)
        {
            Unload(renderable);
            renderable.CachedGameObjectDisplayId = displayId;
            // the sniffed display id is enough to draw it; the template only adds the name and the default size
            var template = databaseProvider.GetCachedGameObjectTemplate(guid.Entry);
            var modelId = displayId > 0 ? (uint)displayId : template?.DisplayId ?? 0;
            if (modelId == 0)
                return;
            var instance = new GameObjectInstance(gameContext, template, modelId, scale > 0 ? scale : null, renderLayer);
            instance.Load().FireAndForget();
            renderable.GameObjectInstance = instance;
            renderable.CachedGameObjectState = -1;
            renderable.CachedGameObjectScale = scale;
            renderable.GameObjectHidden = false;
            renderable.IsRendering = true; // instances render by default once loaded
        }

        var go = renderable.GameObjectInstance;
        if (go == null || go.WorldObjectEntity == Entity.Empty)
        {
            modelsStillLoading |= go != null;
            return; // still loading
        }

        if (!entityManager.HasComponent<SniffGuidComponent>(go.WorldObjectEntity))
            entityManager.AddComponent(go.WorldObjectEntity, new SniffGuidComponent { Guid = guid });

        var placement = new Vector4(obj.Position.GetValueAt(timeMs), 0);
        var rotation = obj.Rotation.GetValueAt(timeMs) ?? Quaternion.CreateFromAxisAngle(Vectors.Up, obj.Orientation.GetValueAt(timeMs));
        if (placement != renderable.PlacedAt || rotation != renderable.PlacedRotation)
        {
            go.Position = placement.XYZ();
            go.Rotation = rotation;
            renderable.PlacedAt = placement;
            renderable.PlacedRotation = rotation;
        }
        if (scale > 0 && scale != renderable.CachedGameObjectScale)
        {
            go.Scale = scale;
            renderable.CachedGameObjectScale = scale;
        }
        var state = obj.GameObjectState.GetValueAt(timeMs);
        if (state != renderable.CachedGameObjectState)
        {
            // animate only a change seen while playing, not the first frame or a seek
            go.SetState(state, renderable.CachedGameObjectState >= 0 && playing && Math.Abs(timeMs - previousTimeMs) < 1000);
            renderable.CachedGameObjectState = state;
        }
        if (!renderable.IsRendering || renderable.GameObjectHidden)
        {
            go.EnableRendering = true;
            renderable.IsRendering = true;
            renderable.GameObjectHidden = false;
        }
    }

    private Vector4 GetPositionAt(SniffObject obj, int depth = 0)
    {
        var ride = obj.Vehicle.GetValueAt(timeMs);
        if (ride.Vehicle.IsEmpty() || depth > 4 || !replay.AllObjects.TryGetValue(ride.Vehicle, out var vehicle))
            return new Vector4(obj.Position.GetValueAt(timeMs), obj.Orientation.GetValueAt(timeMs));

        // on a vehicle the sniffed place is relative to it. This is where the server has the passenger,
        // it is drawn on its seat (see PlaceRiders)
        var vehiclePosition = GetPositionAt(vehicle, depth + 1);
        var (sin, cos) = MathF.SinCos(vehiclePosition.W);
        return new Vector4(
            vehiclePosition.X + ride.offset.X * cos - ride.offset.Y * sin,
            vehiclePosition.Y + ride.offset.X * sin + ride.offset.Y * cos,
            vehiclePosition.Z + ride.offset.Z,
            vehiclePosition.W + ride.offset.W);
    }

    /// <summary>A seat, or a place on the ground when there is no vehicle.</summary>
    private readonly record struct RiderPlace(RenderableObject? Vehicle, int SeatId, float Facing, Vector4 Fallback);

    private readonly record struct Rider(RenderableObject Passenger, RiderPlace Place, VehicleRideChange? Change, bool Entering, RiderPlace From);

    private unsafe VehicleSeat* FindSeat(UniversalGuid vehicle, int seat, out int seatId)
    {
        seatId = -1;
        if (!vehicle.IsEmpty() && replay.AllObjects.TryGetValue(vehicle, out var vehicleObject) &&
            dbcManager.VehicleStore.TryGetValue((int)vehicleObject.VehicleId.GetValueAt(timeMs), out var template))
        {
            seatId = template->GetSeatId(seat);
            if (dbcManager.VehicleSeatStore.TryGetValue(seatId, out var result))
                return result;
        }
        return null;
    }

    private unsafe RiderPlace GetRiderPlace((UniversalGuid Vehicle, int Seat, Vector4 Offset) ride, Vector4 fallback)
    {
        if (ride.Vehicle.IsEmpty())
            return new RiderPlace(null, -1, 0, fallback);
        FindSeat(ride.Vehicle, ride.Seat, out var seatId);
        return new RiderPlace(GetOrCreateRenderable(ride.Vehicle), seatId, ride.Offset.W, fallback);
    }

    private static Vector4 GetGroundPlace(SniffObject obj, long time)
    {
        int index = obj.Position.GetIndexAt(time);
        return new Vector4(index < 0 ? default : obj.Position.GetEntry(index).Value, obj.Orientation.GetValueAt(time));
    }

    private VehicleRideChange? FindRideChange(SniffObject obj)
    {
        if (obj.Vehicle.Count < 2)
            return null;
        if (VehicleRideChange.Find(obj, timeMs, (long)(VehicleSeatTransition.LongestTransition * 1000)) is not { } change)
            return null;
        // off a vehicle which is gone: there is nothing to jump from
        if (!change.From.Vehicle.IsEmpty() && !(replay.AllObjects.TryGetValue(change.From.Vehicle, out var vehicle) && vehicle.Exists.GetValueAt(timeMs)))
            return null;
        return change;
    }

    /// <summary>true while the unit is on its way</summary>
    private static bool UpdateRideChange(RenderableObject renderable, VehicleRideChange? change)
    {
        var time = change?.Time ?? -1;
        if (renderable.RideChangeTime != time)
        {
            renderable.RideChangeTime = time;
            // PlaceRider says how far it is
            renderable.RidePhase = VehicleSeatTransition.Phase.Waiting;
            renderable.SeenRidePhase = VehicleSeatTransition.Phase.Waiting;
        }
        return change.HasValue && renderable.RidePhase != VehicleSeatTransition.Phase.Done;
    }

    private static int GetRideChangeAnimation(RenderableObject renderable, in VehicleSeat seat, bool entering)
    {
        if (renderable.RidePhase == VehicleSeatTransition.Phase.Waiting)
            return !entering && seat.Flags.HasFlagFast(VehicleSeatFlags.HasRideAnimation) ? seat.RideAnimationLoop : -1;
        if (entering)
            return seat.Flags.HasFlagFast(VehicleSeatFlags.HasEnterAnimation) ? seat.EnterAnimationLoop : -1;
        return seat.Flags.HasFlagFast(VehicleSeatFlags.HasExitAnimation) ? seat.ExitAnimationLoop : -1;
    }

    /// <summary>Animations which are played once at the turning points of the way to or off a seat.</summary>
    private void PlayRideChange(RenderableObject renderable, in VehicleSeat seat, VehicleRideChange change, bool entering, bool steadyStep)
    {
        if (steadyStep && entering && previousTimeMs < change.Time && timeMs >= change.Time &&
            seat.Flags.HasFlagFast(VehicleSeatFlags.HasVehicleEnterAnimation) && seat.VehicleEnterAnimation > 0 &&
            LoadedCreature(change.To.Vehicle) is { } vehicle)
            vehicle.OneShotAnimation = (M2AnimationType)seat.VehicleEnterAnimation;

        if (renderable.SeenRidePhase == renderable.RidePhase)
            return;
        renderable.SeenRidePhase = renderable.RidePhase;
        if (!steadyStep)
            return;
        bool moving = renderable.RidePhase == VehicleSeatTransition.Phase.Moving;
        int once = -1;
        if (entering && moving && seat.Flags.HasFlagFast(VehicleSeatFlags.HasEnterAnimation))
            once = seat.EnterAnimationStart;
        else if (entering && !moving && seat.Flags.HasFlagFast(VehicleSeatFlags.HasRideAnimation))
            once = seat.RideAnimationStart;
        else if (!entering && seat.Flags.HasFlagFast(VehicleSeatFlags.HasExitAnimation))
            once = moving ? seat.ExitAnimationStart : seat.ExitAnimationEnd;
        if (once > 0)
            renderable.CreatureInstance!.OneShotAnimation = (M2AnimationType)once;
    }

    private readonly List<Rider> riders = new();

    private void ClearRiders()
    {
        foreach (var rider in riders)
            rider.Passenger.RiderIndex = -1;
        riders.Clear();
    }

    /// <summary>Every frame, also when paused: passengers follow the animation of their vehicle.</summary>
    private void PlaceRiders()
    {
        ridersPass++;
        for (int i = 0; i < riders.Count; ++i)
            PlaceRider(i);
    }

    private int ridersPass;

    private unsafe void PlaceRider(int index)
    {
        var rider = riders[index];
        if (rider.Passenger.RiderPass == ridersPass)
            return;
        rider.Passenger.RiderPass = ridersPass;
        if (rider.Passenger.CreatureInstance is not { } passenger || passenger.WorldObjectEntity == Entity.Empty)
            return;

        TryGetPlace(rider.Place, passenger, out var place);
        if (rider.Change is { } change)
        {
            // the seat which is got off does not matter to somebody who changes to another one
            var seatPlace = rider.Entering ? rider.Place : rider.From;
            var phase = VehicleSeatTransition.Phase.Done;
            if (TryGetPlace(rider.From, passenger, out var from) &&
                dbcManager.VehicleSeatStore.TryGetValue(seatPlace.SeatId, out var seat))
            {
                var distance = Vector3.Distance(from.Translation, place.Translation);
                if (distance < VehicleSeatTransition.MaxDistance)
                {
                    var jump = rider.Entering ? seat->Enter : seat->Exit;
                    var time = (timeMs - change.Time) / 1000f;
                    phase = VehicleSeatTransition.GetPhase(in jump, distance, time);
                    place = VehicleSeatTransition.Compute(in jump,
                        seat->Flags.HasFlagFast(rider.Entering ? VehicleSeatFlags.EnterEaseIn : VehicleSeatFlags.ExitEaseIn),
                        seat->Flags.HasFlagFast(rider.Entering ? VehicleSeatFlags.EnterEaseOut : VehicleSeatFlags.ExitEaseOut),
                        in from, in place, time);
                }
            }
            rider.Passenger.RidePhase = phase;
        }
        passenger.LocalToWorld = place;
    }

    /// <returns>false when the seat can't be found and the fallback is used instead</returns>
    private unsafe bool TryGetPlace(in RiderPlace place, CreatureInstance passenger, out Matrix result)
    {
        if (place.Vehicle != null)
        {
            // a vehicle can ride another one
            if (place.Vehicle.RiderIndex >= 0)
                PlaceRider(place.Vehicle.RiderIndex);

            if (place.Vehicle.GoneSince == 0 &&
                place.Vehicle.CreatureInstance is { } vehicle && vehicle.WorldObjectEntity != Entity.Empty &&
                dbcManager.VehicleSeatStore.TryGetValue(place.SeatId, out var seat))
            {
                result = VehicleSeatPlacement.Compute(in *seat, vehicle, passenger, place.Facing);
                return true;
            }
        }
        result = Utilities.TRS(place.Fallback.XYZ(), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, place.Fallback.W), passenger.BaseScale * Vector3.One);
        return place.Vehicle == null;
    }

    private HashSet<int> seenChats = new();

    private void DrawSelectedInfo()
    {
        if (selectedGuid == null)
            return;
        if (!replay.AllObjects.TryGetValue(selectedGuid.Value, out var obj))
        {
            ImGui.TextUnformatted("Selected object not found"u8);
            return;
        }

        var renderable = GetOrCreateRenderable(selectedGuid.Value);

        var guid = selectedGuid.Value;
        ImGui.TextUnformatted($"Guid: {guid.ToHexString()}");
        ImGui.TextUnformatted($"Exists: {obj.Exists.GetValueAt(timeMs)}");
        var pos = obj.Position.GetValueAt(timeMs);
        ImGui.TextUnformatted($"Position: {pos.X:0.##}, {pos.Y:0.##}, {pos.Z:0.##}");
        ImGui.TextUnformatted($"Orientation: {obj.Orientation.GetValueAt(timeMs):0.###}");
        ImGui.TextUnformatted($"Animation: {renderable.CachedAnimation}");
        ImGui.TextUnformatted($"Model: {obj.Model.GetValueAt(timeMs)}");
        ImGui.TextUnformatted($"IsDead: {obj.IsDead.GetValueAt(timeMs)}");
        ImGui.TextUnformatted($"IsInCombat: {obj.IsInCombat.GetValueAt(timeMs)}");
        ImGui.TextUnformatted($"IsCastingSpell: {obj.IsCastingSpell.GetValueAt(timeMs)}");
        ImGui.TextUnformatted($"EmoteState: {obj.EmoteState.GetValueAt(timeMs)}");
        ImGui.TextUnformatted($"StandState: {obj.StandState.GetValueAt(timeMs)}");
        ImGui.TextUnformatted($"IsRunning: {obj.IsRunning.GetValueAt(timeMs)}");
        ImGui.TextUnformatted($"VehicleId: {obj.VehicleId.GetValueAt(timeMs)}");
        var mount = obj.Mount.GetValueAt(timeMs);
        ImGui.TextUnformatted($"Mount: Creature={mount.Creature}, DisplayId={mount.DisplayId}");
        var vehicle = obj.Vehicle.GetValueAt(timeMs);
        ImGui.TextUnformatted($"Vehicle: Guid={vehicle.Vehicle.ToHexString()}, Seat={vehicle.Seat}");
        var auras = obj.Auras.GetValueAt(timeMs);
        ImGui.TextUnformatted($"Auras: {string.Join(", ", auras)}");
        var oneShot = obj.OneShotEmotes.GetValueAt(timeMs);
        ImGui.TextUnformatted($"OneShotEmote: EmoteId={oneShot.EmoteId}, PacketId={oneShot.PacketId}");
        var chat = obj.Chats.GetValueAt(timeMs);
        if (!chat.IsEmpty)
            ImGui.TextUnformatted($"Chat: {chat.Text}");
    }

    /// <summary>Items for the native (Avalonia) game-view context menu - merged with the spawn
    /// editor's items by <see cref="WDE.MapRenderer.GameManager"/>. Import = a pending creature
    /// spawn via the spawn editor (dithered ghost, undo, one Save, session-tracked).</summary>
    public IEnumerable<(string, ICommand, object?)>? GenerateContextMenu()
    {
        if (contextMenuGuid is not { } guid)
            return null;
        if (guid.Type is not (UniversalHighGuid.Creature or UniversalHighGuid.Vehicle))
            return null;

        var name = databaseProvider.GetCachedCreatureTemplate(guid.Entry)?.Name ?? "creature";
        var items = new List<(string, ICommand, object?)>
        {
            ($"Import spawn {name} (current position)", importAtCurrentPositionCommand, null),
            ($"Import spawn {name} (first seen position)", importAtFirstSeenPositionCommand, null),
        };
        if (replay.Movements.TryGetValue(guid, out var movementState) && SniffPathsWindow.HasUsablePath(movementState))
            items.Add(($"Sniffed paths of {name}...", showSniffedPathsCommand, null));
        return items;
    }

    public void RenderGUI()
    {
        // without a position both this window and Chat opened at ImGui's default (60, 60), Chat covering this one;
        // place it below the 3D toolbar, right of the docked Spawns panel
        var viewport = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(new System.Numerics.Vector2(viewport.Pos.X + 340, viewport.Pos.Y + 110), ImGuiCond.FirstUseEver);
        // grows with its content, but never down into the chat window below it (it scrolls instead)
        ImGui.SetNextWindowSizeConstraints(new System.Numerics.Vector2(0, 0),
            new System.Numerics.Vector2(float.MaxValue, Math.Max(200, viewport.Size.Y - 110 - ChatWindowHeight - 90)));
        // sized to its content (height); a fixed width so the timeline doesn't jump as the texts change
        ImGui.SetNextWindowSizeConstraints(new System.Numerics.Vector2(ReplayWindowWidth, 0),
            new System.Numerics.Vector2(ReplayWindowWidth, Math.Max(200, viewport.Size.Y - 110 - ChatWindowHeight - 90)));
        bool replayOpen = true;
        var sniffName = sniffDocument.SniffName.StartsWith("Sniff ") ? sniffDocument.SniffName["Sniff ".Length..] : sniffDocument.SniffName;
        ImGui.Begin($"{TheEngine.Lucide.Play} Sniff replay - {sniffName}###SniffReplay", ref replayOpen,
            ImGuiWindowFlags.AlwaysAutoResize);
        if (!replayOpen && !closeRequested)
        {
            closeRequested = true; // closes the whole replay (it has no tab any more)
            sniffDocument.RequestClose();
        }

        // transport: to the start, 5 s back, play/pause, 5 s forward
        void Seek(long to)
        {
            var clamped = Math.Clamp(to, 0, (long)replay.MaxMilliseconds);
            if (clamped != (long)timeMs)
            {
                timeMs = clamped;
                seenChats.Clear();
            }
        }
        if (ImGui.Button($"{TheEngine.Lucide.SkipBack}##toStart"))
            Seek(0);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("To the start"u8);
        ImGui.SameLine();
        if (ImGui.Button($"{TheEngine.Lucide.Rewind}##back5"))
            Seek((long)timeMs - 5000);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("5 s back"u8);
        ImGui.SameLine();
        if (ImGui.Button(playing ? $"{TheEngine.Lucide.Pause} Pause##play" : $"{TheEngine.Lucide.Play} Play##play", new System.Numerics.Vector2(80, 0)))
            playing = !playing;
        ImGui.SameLine();
        if (ImGui.Button($"{TheEngine.Lucide.FastForward}##fwd5"))
            Seek((long)timeMs + 5000);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("5 s forward"u8);
        ImGui.SameLine();
        var ts = TimeSpan.FromMilliseconds(timeMs);
        var total = TimeSpan.FromMilliseconds(replay.MaxMilliseconds);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted($"{ts:hh\\:mm\\:ss\\.fff}");
        ImGui.SameLine();
        ImGui.TextDisabled($"/ {total:hh\\:mm\\:ss}");

        // the timeline, full width
        int v = (int)timeMs;
        ImGui.SetNextItemWidth(-1);
        ImGui.SliderInt("##timeline"u8, ref v, 0, (int)replay.MaxMilliseconds, " "u8); // no number on the bar
        if (v != (int)timeMs)
            Seek(v);
        ImGui.TextDisabled($"packet #{replay.PacketId.GetValueAt(timeMs)}");

        // speed presets (negative plays backwards)
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted($"{TheEngine.Lucide.Gauge} Speed");
        foreach (var preset in SpeedPresets)
        {
            ImGui.SameLine();
            bool active = Math.Abs(speed - preset) < 0.001f;
            if (active)
                ImGui.PushStyleColor(ImGuiCol.Button, ImGui.GetColorU32(ImGuiCol.SliderGrab));
            if (ImGui.Button(preset < 0 ? $"{TheEngine.Lucide.Rewind} {-preset:0.##}x##speed{preset}" : $"{preset:0.##}x##speed{preset}"))
            {
                if (Math.Sign(preset) != Math.Sign(speed))
                    seenChats.Clear();
                speed = preset;
            }
            if (active)
                ImGui.PopStyleColor();
        }

        if (replay.AllObjects.TryGetValue(replay.PlayerGuid, out var playerObject))
        {
            var playerPos = GetPositionAt(playerObject);
            ImGui.SeparatorText("Player"u8);
            ImGui.TextDisabled($"{TheEngine.Lucide.MapPin} {playerPos.X:0.#}, {playerPos.Y:0.#}, {playerPos.Z:0.#}");
            if (replay.HasMapInfo)
            {
                ImGui.SameLine();
                if (IsOnReplayMap)
                    ImGui.TextDisabled($"map {ReplayMapId}");
                else
                    ImGui.TextColored(new System.Numerics.Vector4(1, 0.75f, 0.3f, 1), $"map {ReplayMapId} (the view shows {gameContext.CurrentMapId})");
            }
            if (ImGui.Button($"{TheEngine.Lucide.LocateFixed} Go to player"))
                MoveCameraTo(playerPos.XYZ() + new Vector3(0, 0, 15));
            ImGui.SameLine();
            var oldFollowPlayer = followPlayer;
            ImGui.Checkbox("Follow the player"u8, ref followPlayer);
            if (oldFollowPlayer != followPlayer && followPlayer)
                MoveCameraTo(playerPos.XYZ() + new Vector3(0, 0, 15));
        }
        ImGui.Spacing();

        var phases = replay.Phases.GetValueAt(timeMs) ?? [];
        var playerAuras = replay.PlayerAuras.GetValueAt(timeMs);

        if (ImGui.CollapsingHeader($"Phases ({phases.Count})###phases"))
        {
            foreach (var phase in phases)
            {
                if (phaseNames.TryGetValue(phase, out var phaseName))
                {
                    ImGui.Text($" - {phaseName} ({phase})");
                }
                else
                    ImGui.Text($" - {phase}");
            }
        }
        if (ImGui.CollapsingHeader($"Player auras ({playerAuras.Count})###auras"))
        {
            foreach (var aura in playerAuras)
            {
                if (spellService.Exists(aura) && spellService.GetName(aura) is { } auraName)
                {
                    ImGui.TextUnformatted($" - {auraName} ({aura})");
                }
                else
                {
                    ImGui.TextUnformatted($" - {aura} (unknown spell)");
                }
            }
        }
        if (ImGui.CollapsingHeader("Selected object"u8))
        {
            DrawSelectedInfo();
        }

        // Draw hovered unit info box at mouse position
        if (hoveredGuid != null)
        {
            // Use ScreenPosition instead of Position for mouse
            ImGui.SetNextWindowPos(ImGui.GetIO().MousePos, ImGuiCond.Always);
            ImGui.Begin("##HoveredUnitInfo"u8, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoInputs);
            var entry = hoveredGuid.Value.Entry;
            var template = databaseProvider.GetCachedCreatureTemplate(entry);
            if (hoveredGuid.Value == replay.PlayerGuid)
                ImGui.TextUnformatted(replay.PlayerNames.TryGetValue(replay.PlayerGuid, out var ownName) ? $"{ownName} (the sniffing character)" : "Player (the sniffing character)");
            else if (hoveredGuid.Value.Type is UniversalHighGuid.Player)
                ImGui.TextUnformatted($"Player: {replay.PlayerNames.GetValueOrDefault(hoveredGuid.Value) ?? UnknownName}");
            else
                ImGui.TextUnformatted($"Unit: {template?.Name ?? "Unknown"} ({entry})");
            if (replay.AllObjects.TryGetValue(hoveredGuid.Value, out var hoveredObj))
            {
                var auras = hoveredObj.Auras.GetValueAt(timeMs);
                if (auras.Count > 0)
                {
                    ImGui.TextUnformatted("Auras:"u8);
                    foreach (var aura in auras)
                    {
                        if (spellService.Exists(aura) && spellService.GetName(aura) is { } auraName)
                            ImGui.TextUnformatted($" - {auraName} ({aura})");
                        else
                            ImGui.TextUnformatted($" - {aura} (unknown spell)");
                    }
                }
            }
            else
            {
                ImGui.Text("No object data"u8);
            }
            ImGui.End();
        }

        ImGui.End();
        chat.RenderGui();
        pathsWindow.RenderGUI();
    }

    public class ChatWindow
    {
        private readonly List<(CreatureTextType type, string text)> _messages = new();
        private bool _scrollToBottom = false;

        public void Clear() => _messages.Clear();

        public void AddMessage(CreatureTextType type, string text)
        {
            _messages.Add((type, text));
            _scrollToBottom = true; // Will trigger scrolling in next frame
        }

        public void RenderGui()
        {
            // Set window size (height = 250)
            ImGui.SetNextWindowSize(new System.Numerics.Vector2(420, ChatWindowHeight), ImGuiCond.FirstUseEver);
            // lower left corner of the view, above the hint bar, under the Sniff Replay window (the right edge
            // belongs to the spawn inspector)
            var viewport = ImGui.GetMainViewport();
            ImGui.SetNextWindowPos(new System.Numerics.Vector2(viewport.Pos.X + 340, viewport.Pos.Y + viewport.Size.Y - 70),
                ImGuiCond.FirstUseEver, new System.Numerics.Vector2(0, 1));

            // Begin window
            if (ImGui.Begin("Chat"u8, ImGuiWindowFlags.AlwaysVerticalScrollbar))
            {
                // Child region for scrollable area, fill available width/height
                ImGui.BeginChild("ScrollRegion"u8, new System.Numerics.Vector2(0, 0));

                // Enable text wrapping
                ImGui.PushTextWrapPos(0);

                foreach (var msg in _messages)
                {
                    ImGui.PushStyleColor(ImGuiCol.Text, msg.type.GetTextColor());
                    ImGui.TextUnformatted( msg.text);
                    ImGui.PopStyleColor();
                }

                ImGui.PopTextWrapPos();

                // Auto-scroll to bottom
                if (_scrollToBottom)
                {
                    ImGui.SetScrollHereY(1.0f); // 1.0 == bottom
                    _scrollToBottom = false;
                }

                ImGui.EndChild();
            }
            ImGui.End();
        }
    }

    public struct SniffGuidComponent : IComponentData
    {
        public UniversalGuid Guid;
    }
}

