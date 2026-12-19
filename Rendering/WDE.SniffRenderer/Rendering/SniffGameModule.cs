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
using WDE.MapRenderer;
using WDE.MapRenderer.Managers;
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
        phaseNames = databaseProvider.GetPhaseNames()
            ?.ToDictionary(x => x.Id, x=> x.Name) ?? [];
    }

    private class RenderableObject
    {
        public CreatureInstance? CreatureInstance;
        public GameObjectInstance? GameObjectInstance;
        public int CachedGameObjectDisplayId;
        public (uint Creature, uint DisplayId) CachedMount;
        public bool IsRendering;
        public M2AnimationType CachedAnimation { get; set; }
    }

    private Dictionary<UniversalGuid, RenderableObject> renderables = new();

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
        if (previousTimeMs != timeMs || lastRenderedMapId != gameContext.CurrentMapId)
        {
            lastRenderedMapId = gameContext.CurrentMapId;
            // a jump back in time (the slider, a new start): the chat log must not keep lines from the "future";
            // reverse playback keeps its log
            if (timeMs < previousTimeMs && !(playing && speed < 0))
            {
                chat.Clear();
                seenChats.Clear();
            }
            var onReplayMap = IsOnReplayMap;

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

            foreach (var (guid, obj) in replay.AllObjects)
            {
                var renderable = GetOrCreateRenderable(guid);

                var exists = onReplayMap && obj.Exists.GetValueAt(timeMs) && timeMs >= obj.Exists.FirstTimestamp;

                if (!exists)
                {
                    if (renderable.IsRendering)
                    {
                        if (renderable.CreatureInstance is { } instance && instance.WorldObjectEntity != Entity.Empty)
                        {
                            instance.EnableRendering = false;
                            renderable.IsRendering = false;
                        }
                        if (renderable.GameObjectInstance is { } goInstance && goInstance.WorldObjectEntity != Entity.Empty)
                        {
                            goInstance.EnableRendering = false;
                            renderable.IsRendering = false;
                        }
                    }
                    continue;
                }

                if (guid.Type is UniversalHighGuid.GameObject)
                {
                    UpdateGameObjectRenderable(guid, obj, renderable);
                    continue;
                }

                var model = obj.Model.GetValueAt(timeMs);
                if (renderable.CreatureInstance == null || renderable.CreatureInstance.CreatureDisplayId != model)
                {
                    if (renderable.CreatureInstance != null && renderable.CreatureInstance.WorldObjectEntity != Entity.Empty)
                    {
                        renderable.CreatureInstance.Dispose();
                    }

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
                        var creatureInstance = new CreatureInstance(gameContext, "Player", (uint)model, renderLayer);
                        creatureInstance.Load().FireAndForget();
                        renderable.CreatureInstance = creatureInstance;
                    }
                    else
                    {
                        continue; // transports and other guid types have no renderer (yet)
                    }
                }

                if (renderable.CreatureInstance == null || renderable.CreatureInstance.WorldObjectEntity == Entity.Empty)
                    continue;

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


                var vehicleState = obj.Vehicle.GetValueAt(timeMs);
                if (vehicleState is { } veh2 && !veh2.Vehicle.IsEmpty() &&
                    GetOrCreateRenderable(veh2.Vehicle) is { } vehicleRenderable &&
                    vehicleRenderable.CreatureInstance != null &&
                    vehicleRenderable.CreatureInstance.WorldObjectEntity != Entity.Empty)
                {
                    renderable.CreatureInstance.masterAnimation.AttachedTo =
                        vehicleRenderable.CreatureInstance.masterAnimation;
                    renderable.CreatureInstance.masterAnimation.AttachmentType =
                        (M2AttachmentType.VehicleSeat1 + veh2.Seat);
                }
                else if (mount == default)
                {
                    renderable.CreatureInstance.masterAnimation.AttachedTo = null;
                }

                if (vehicleState is { } veh && !veh.Vehicle.IsEmpty() &&
                    replay.AllObjects.TryGetValue(veh.Vehicle, out var vehicleObj) &&
                    vehicleObj.VehicleId.GetValueAt(timeMs) is { } vehicleId && vehicleId > 0 &&
                    dbcManager.VehicleStore.TryGetValue((int)vehicleId, out var vehicleTemplate) &&
                    vehicleTemplate->GetSeatId(veh.Seat) is { } seatId &&
                    dbcManager.VehicleSeatStore.TryGetValue(seatId, out var vehicleSeatTemplate))
                {
                    animation = (M2AnimationType)vehicleSeatTemplate->RideAnimationLoop;
                }
                else if (renderable.CachedMount == default)
                {
                    if (obj.IsDead.GetValueAt(timeMs))
                    {
                        animation = M2AnimationType.Dead;
                    }
                    else
                    {
                        if ((newPos.XYZ() - oldPos).Length() > 0.01)
                        {
                            animation = obj.IsRunning.GetValueAt(timeMs) ? M2AnimationType.Run : M2AnimationType.Walk;
                        }
                        else if (obj.IsCastingSpell.GetValueAt(timeMs))
                        {
                            animation = M2AnimationType.SpellCastOmni;
                        }
                        else if (obj.IsInCombat.GetValueAt(timeMs))
                        {
                            animation = M2AnimationType.Attack1H;
                        }
                        else
                        {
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

                if (obj.OneShotEmotes.GetValueAt(timeMs) is { } oneShotEmote && !oneShotEmote.IsEmpty &&
                    emoteStore.TryGetValue((uint)oneShotEmote.EmoteId, out var oneShotEmoteEmote) &&
                    seenChats.Add(oneShotEmote.PacketId))
                {
                    renderable.CreatureInstance.OneShotAnimation = (M2AnimationType)oneShotEmoteEmote->AnimId;
                }

                renderable.CachedAnimation = animation;
                renderable.CreatureInstance.Animation = animation;
                renderable.CreatureInstance.AnimationSpeed = speed;
                renderable.CreatureInstance.Position = newPos.XYZ();
                renderable.CreatureInstance.Orientation = newPos.W;
                if (renderable.IsRendering != exists)
                {
                    renderable.CreatureInstance.EnableRendering = exists;
                    renderable.IsRendering = exists;
                }

                if (obj.Chats.GetValueAt(timeMs) is { } chatMessage && (chatMessage.IsEmpty || seenChats.Add(chatMessage.PacketId)))
                {
                    if (chatMessage.IsEmpty)
                        renderable.CreatureInstance.StopSaying();
                    else
                    {
                        renderable.CreatureInstance.Say(chatMessage.TextType, chatMessage.Text);
                        var template = databaseProvider.GetCachedCreatureTemplate(guid.Entry);
                        if (template == null)
                            continue;
                        chat.AddMessage(chatMessage.TextType, $"{template.Name} ({template.Entry}): {chatMessage.Text}");
                    }
                }
            }
            previousTimeMs = timeMs;
        }
    }

    /// <summary>Gameobjects have no animation/mount/vehicle logic - just (re)load on a display id
    /// change and follow the sniffed transform.</summary>
    private void UpdateGameObjectRenderable(UniversalGuid guid, SniffObject obj, RenderableObject renderable)
    {
        var displayId = obj.Model.GetValueAt(timeMs);
        if (renderable.GameObjectInstance == null || renderable.CachedGameObjectDisplayId != displayId)
        {
            renderable.GameObjectInstance?.Dispose();
            renderable.GameObjectInstance = null;
            var template = databaseProvider.GetCachedGameObjectTemplate(guid.Entry);
            if (template == null)
                return;
            var instance = new GameObjectInstance(gameContext, template, displayId > 0 ? (uint)displayId : null, renderLayer);
            instance.Load().FireAndForget();
            renderable.GameObjectInstance = instance;
            renderable.CachedGameObjectDisplayId = displayId;
            renderable.IsRendering = true; // instances render by default once loaded
        }

        var go = renderable.GameObjectInstance;
        if (go == null || go.WorldObjectEntity == Entity.Empty)
            return; // still loading

        if (!entityManager.HasComponent<SniffGuidComponent>(go.WorldObjectEntity))
            entityManager.AddComponent(go.WorldObjectEntity, new SniffGuidComponent { Guid = guid });

        go.Position = obj.Position.GetValueAt(timeMs);
        go.Rotation = Quaternion.CreateFromAxisAngle(Vectors.Up, obj.Orientation.GetValueAt(timeMs));
        if (!renderable.IsRendering)
        {
            go.EnableRendering = true;
            renderable.IsRendering = true;
        }
    }

    private unsafe Vector4 GetPositionAt(SniffObject obj)
    {
        Vector3 newPos = obj.Position.GetValueAt(timeMs);
        float orientation = obj.Orientation.GetValueAt(timeMs);
        var vehicle = obj.Vehicle.GetValueAt(timeMs);
        Vector3 offset = default;
        while (!vehicle.Vehicle.IsEmpty() &&
               replay.AllObjects.TryGetValue(vehicle.Vehicle, out var vehicleObj_) &&
               vehicleObj_.Vehicle.GetValueAt(timeMs) is { } evenParentVehicle &&
               !evenParentVehicle.Vehicle.IsEmpty())
        {
            var vehicleId = vehicleObj_.VehicleId.GetValueAt(timeMs);
            if (dbcManager.VehicleStore.TryGetValue((int)vehicleId, out var vehicleTemplate))
            {
                if (dbcManager.VehicleSeatStore.TryGetValue(vehicleTemplate->GetSeatId(vehicle.Seat), out var vehicleSeatTemplate))
                {
                    offset += vehicleSeatTemplate->AttachmentOffset;
                }
            }
            vehicle = evenParentVehicle;
            offset += vehicle.offset.XYZ();
        }
        if (!vehicle.Vehicle.IsEmpty() &&
            replay.AllObjects.TryGetValue(vehicle.Vehicle, out var vehicleObj))
        {
            var vehicleId = vehicleObj.VehicleId.GetValueAt(timeMs);
            if (dbcManager.VehicleStore.TryGetValue((int)vehicleId, out var vehicleTemplate))
            {
                if (dbcManager.VehicleSeatStore.TryGetValue(vehicleTemplate->GetSeatId(vehicle.Seat), out var vehicleSeatTemplate))
                {
                    offset += vehicleSeatTemplate->AttachmentOffset;
                }
            }
            offset += vehicle.offset.XYZ();

            orientation = vehicleObj.Orientation.GetValueAt(timeMs);// + vehicle.SeatOffset.Orientation;
            var rotatedOffset = Rotate(offset.XY(), orientation);
            newPos = vehicleObj.Position.GetValueAt(timeMs) + new Vector3(rotatedOffset.X, rotatedOffset.Y, offset.Z);
        }

        Vector2 Rotate(Vector2 vec, float orientation)
        {
            orientation += orientationOffset;
            if (swapXY)
            {
                vec = new Vector2(vec.Y, vec.X);
            }

            if (minusOrientation)
            {
                orientation = -orientation;
            }
            float cos = (float)Math.Cos(orientation);
            float sin = (float)Math.Sin(orientation);
            return new Vector2(
                vec.X * cos - vec.Y * sin,
                vec.X * sin + vec.Y * cos
            );
        }

        return new Vector4(newPos, orientation);
    }

    // vehicle-offset debugging leftovers, all default (the Rotate helper still honors them)
    public bool swapXY;
    public float orientationOffset;
    public bool minusOrientation;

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
            ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.AlwaysAutoResize);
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
                ImGui.TextUnformatted("Player (the sniffing character)"u8);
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

