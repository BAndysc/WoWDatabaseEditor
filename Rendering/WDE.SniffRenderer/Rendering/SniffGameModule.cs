using System.Windows.Input;
using TheEngine.Interfaces;
using TheEngine.Structures;
using TheMaths;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.MapRenderer;
using WDE.MapRenderer.Managers;
using WDE.MapSpawns.Models;
using WDE.MapSpawns.Models.Waypoints;
using WDE.Module.Attributes;
using WDE.MpqReader.DBC;

namespace WDE.SniffRenderer.Rendering;

/// <summary>Replays a sniff in the 3D view: <see cref="ReplayScene"/> has the objects, the systems bring them to the time
/// of the <see cref="ReplayClock"/>, one thing each.</summary>
[AutoRegister]
public class SniffGameModule : IGameModule
{
    private readonly FakeSniffDocumentViewModel sniffDocument;
    private readonly IGameContext gameContext;
    private readonly ICachedDatabaseProvider databaseProvider;
    private readonly EmoteStore emoteStore;
    private readonly ISpellService spellService;
    private readonly IInputManager inputManager;
    private readonly DbcManager dbcManager;
    private readonly IWorldSpawnEditService spawnEditService;
    private readonly IWorldInteractionService interaction;
    private readonly SniffReplayMcpBroker mcpBroker;
    private readonly ReplayWindowPlaces windowPlaces;
    private readonly int windowNumber;
    private readonly ReplayCameraOwner cameraOwner;
    private readonly SniffPathsWindow pathsWindow;
    private ReplayChatWindow chat = null!;
    private ReplayNames names = null!;

    private RenderLayer renderLayer;
    private int shownMap = int.MinValue;
    private ReplayScene scene = null!;
    private ReplayGameObjectSystem gameObjects = null!;
    private ReplayVehicleSystem vehicles = null!;
    private ReplayMovementSystem movement = null!;
    private ReplayGearSystem gear = null!;
    private ReplayAnimationSystem animations = null!;
    private ReplaySpeechSystem speech = null!;
    private ReplaySpellSystem spells = null!;
    private ReplayCamera camera = null!;
    private ReplaySelectedPath selectedPath = null!;
    private ReplayVisibilityRing visibilityRing = null!;
    private readonly IWaypointEditorService waypointEditorService;
    private ReplayDayTime dayTime = null!;
    private ReplayWeather weather = null!;
    private ReplayQuestMarkSystem questMarks = null!;
    private ReplayStatusSystem status = null!;
    private ReplayQuestMessages questMessages = null!;
    private readonly ISpellButtonService spellButtons;
    private readonly IDbcSpellService clientSpells;
    private ReplayActionBar actionBar = null!;
    private ReplaySpellIcons spellIcons = null!;
    private ReplayUnitFrames unitFrames = null!;
    private ReplayPointers pointers = null!;
    private ReplayCastFilter castFilter = null!;
    private ReplayDatabaseSpawns databaseSpawns = null!;
    private readonly ISpawnsContainer spawnsContainer;
    private readonly ReplacedSpawns replacedSpawns;
    private readonly Prism.Events.IEventAggregator eventAggregator;
    private ReplayTimeline timeline = null!;
    private ReplaySelection selection = null!;
    private ReplayWindow window = null!;
    private readonly WDE.MapRenderer.Modules.WorldMapLayers worldMapLayers;
    private ReplayMapDots mapDots = null!;

    public object? ViewModel { get; set; }

    public SniffGameModule(FakeSniffDocumentViewModel sniffDocument,
        IGameContext gameContext,
        ICachedDatabaseProvider databaseProvider,
        EmoteStore emoteStore,
        ISpellService spellService,
        IInputManager inputManager,
        DbcManager dbcManager,
        IWorldSpawnEditService spawnEditService,
        IWorldInteractionService interaction,
        IWaypointEditorService waypointEditorService,
        SniffReplayMcpBroker mcpBroker,
        WDE.MapRenderer.Modules.WorldMapLayers worldMapLayers,
        Prism.Events.IEventAggregator eventAggregator,
        ISpawnsContainer spawnsContainer,
        ReplacedSpawns replacedSpawns,
        ISpellButtonService spellButtons,
        IDbcSpellService clientSpells,
        ReplayWindowPlaces windowPlaces,
        ReplayCameraOwner cameraOwner)
    {
        this.cameraOwner = cameraOwner;
        this.windowPlaces = windowPlaces;
        windowNumber = windowPlaces.Take(this);
        this.spellButtons = spellButtons;
        this.clientSpells = clientSpells;
        this.spawnsContainer = spawnsContainer;
        this.replacedSpawns = replacedSpawns;
        this.eventAggregator = eventAggregator;
        this.sniffDocument = sniffDocument;
        this.gameContext = gameContext;
        this.databaseProvider = databaseProvider;
        this.emoteStore = emoteStore;
        this.spellService = spellService;
        this.inputManager = inputManager;
        this.dbcManager = dbcManager;
        this.spawnEditService = spawnEditService;
        this.interaction = interaction;
        this.mcpBroker = mcpBroker;
        this.worldMapLayers = worldMapLayers;
        pathsWindow = new SniffPathsWindow(sniffDocument.Replay, databaseProvider, waypointEditorService, windowPlaces, windowNumber);
        this.waypointEditorService = waypointEditorService;
    }

    public void Initialize()
    {
        var entityInspector = gameContext.Engine.EntityInspector;
        entityInspector.RegisterInspectorDrawer(new ReplayClockInspector());
        entityInspector.RegisterInspectorDrawer(new ReplayObjectInspector());
        entityInspector.RegisterInspectorDrawer(new ReplayAnimationInspector());

        renderLayer = gameContext.Engine.RenderManager.RegisterRenderLayer(sniffDocument.SniffName);
        gameContext.SpellVisualManager.RenderLayer = renderLayer;
        ReplayTransports.Place(sniffDocument.Replay, dbcManager, databaseProvider);
        scene = new ReplayScene(sniffDocument.Replay, gameContext, databaseProvider, renderLayer, sniffDocument.SniffName);
        gameObjects = new ReplayGameObjectSystem(scene, dbcManager.AnimKitStore);
        vehicles = new ReplayVehicleSystem(scene, dbcManager);
        movement = new ReplayMovementSystem(scene, gameContext);
        gear = new ReplayGearSystem(scene, databaseProvider);
        animations = new ReplayAnimationSystem(scene, vehicles, gameContext.AnimationSystem, emoteStore, dbcManager.AnimKitStore, gameContext.ChunkManager);
        questMarks = new ReplayQuestMarkSystem(scene, gameContext.StatusIconsManager);
        names = new ReplayNames(scene.Replay, databaseProvider, spellService, dbcManager);
        var journal = new ReplayJournal(scene.Replay, names);
        chat = new ReplayChatWindow(journal, sniffDocument.HasPacketDocument, sniffDocument.SniffName, windowPlaces, windowNumber);
        speech = new ReplaySpeechSystem(scene, journal);
        castFilter = new ReplayCastFilter(scene.Replay, clientSpells);
        spells = new ReplaySpellSystem(scene, gameContext, castFilter);
        status = new ReplayStatusSystem(scene, gameContext, names, castFilter);
        questMessages = new ReplayQuestMessages(scene, names, gameContext.Engine.GameView);
        pointers = new ReplayPointers(scene, names, gameContext, spellService, castFilter);
        spellIcons = new ReplaySpellIcons(gameContext, spellButtons);
        actionBar = new ReplayActionBar(scene, names, gameContext, spellButtons, spellIcons);
        unitFrames = new ReplayUnitFrames(scene, names, status, spellIcons, clientSpells, gameContext, windowNumber);
        databaseSpawns = new ReplayDatabaseSpawns(scene, gameContext.Engine.RenderManager, spawnsContainer, replacedSpawns);
        camera = new ReplayCamera(scene, gameContext, cameraOwner);
        selectedPath = new ReplaySelectedPath(scene, vehicles, waypointEditorService, gameContext.UiManager);
        visibilityRing = new ReplayVisibilityRing(scene, camera, gameContext);
        dayTime = new ReplayDayTime(scene, gameContext.TimeManager);
        weather = new ReplayWeather(scene, gameContext.Weather, gameContext.DbcManager.WeatherStore);
        selection = new ReplaySelection(scene, gameContext, inputManager, interaction, spawnEditService, databaseProvider, sniffDocument, names);
        timeline = new ReplayTimeline(scene.Replay);
        window = new ReplayWindow(sniffDocument, scene, camera, dayTime, status, databaseSpawns, timeline, gameContext, databaseProvider, names, windowPlaces, windowNumber);
        window.SelectedPath = selectedPath;
        window.VisibilityRing = visibilityRing;
        window.QuestMarks = questMarks;
        window.QuestMessages = questMessages;
        window.ActionBar = actionBar;
        window.UnitFrames = unitFrames;
        window.Pointers = pointers;
        window.CastFilter = castFilter;
        mapDots = new ReplayMapDots(scene, names, camera, selection);
        worldMapLayers.Add(mapDots);
        mcpBroker.Opened(this, sniffDocument.SniffName);
    }

    public void Update(float delta)
    {
        ShowAskedMoment();
        ServeMcpRequests();
        selection.Update(pathsWindow);
        pathsWindow.Update();
        selectedPath.Update(selection.Selected);

        scene.Clock.Advance(delta);
        camera.Update(delta);
        visibilityRing.Update();
        dayTime.Update();
        weather.Update();
        databaseSpawns.Update();
        // models load asynchronously: while paused nothing else would place them once they are ready
        if (scene.Clock.TimeChanged || scene.Clock.Refresh || scene.IsLoading || spells.HasTables != hadSpellTables || shownMap != gameContext.CurrentMapId)
            UpdateObjects();
        scene.Fade(delta);
        UpdateTerrainSwaps();
        vehicles.PlaceRiders(scene.Clock.Time);
        spells.DrawChains(scene.Clock.Time);
        status.Draw(scene.Clock.Time);
        gameContext.SpellVisualManager.TimeScale = scene.Clock.Playing ? Math.Max(0, scene.Clock.Speed) : 0;
    }

    private List<uint>? terrainSwaps;
    private int terrainSwapsForgotten = -1;

    // the ground as the player had it: the maps which the server laid over the one of the replay. They are said
    // again only when they change (or the view lost them with a load of the map): two replays in one view don't
    // take the ground from each other every frame, and what the user chose in the settings stays until then.
    private void UpdateTerrainSwaps()
    {
        if (!scene.IsOnMap)
        {
            terrainSwaps = null;
            return;
        }
        var wanted = scene.Replay.TerrainSwaps.GetValueAt(scene.Clock.Time);
        var world = gameContext.WorldManager;
        // a replay without any has nothing to say again: what the user chose stays
        if (ReferenceEquals(wanted, terrainSwaps) && (wanted == null || wanted.Count == 0 || terrainSwapsForgotten == world.TerrainSwapsForgotten))
            return;
        terrainSwaps = wanted;
        world.SetTerrainSwaps(wanted);
        // read after: the call itself doesn't make the view forget, a load of the map does
        terrainSwapsForgotten = world.TerrainSwapsForgotten;
    }

    private bool hadSpellTables;

    private void UpdateObjects()
    {
        // The auras are known only after the animations were chosen, and they can change them (one who sits because of
        // an aura). While the time goes the next update comes anyway, a paused replay needs one more.
        bool isNew = scene.Clock.TimeChanged || scene.IsLoading || spells.HasTables != hadSpellTables;
        hadSpellTables = spells.HasTables;
        shownMap = gameContext.CurrentMapId;
        bool isOnMap = scene.IsOnMap;
        scene.Clock.BeginUpdate(isOnMap);
        var clock = scene.Clock;
        // effects only follow a replay that plays forward; everything else starts them over
        if (!clock.Steady && clock.TimeChanged)
            spells.Restart(clock.Time);

        scene.Update(isOnMap);
        gameObjects.Update(in clock);
        vehicles.Update(in clock);
        movement.Update(in clock, vehicles);
        gear.Update(in clock);
        animations.Update(in clock);
        speech.Update(in clock);
        questMarks.Update(in clock);
        spells.Update(in clock, isOnMap);
        scene.Clock.EndUpdate();
        scene.Clock.Refresh = isNew && !scene.Clock.Playing;
    }

    /// <summary>The unit or gameobject of an entry which is there at a time, the nearest to a place; -1 when there is none.</summary>
    private int FindNearest(uint entry, long time, Vector3 from)
    {
        int nearest = -1;
        float nearestDistance = float.MaxValue;
        foreach (var (guid, obj) in scene.Replay.AllObjects)
        {
            if (scene.Replay.GetEntry(guid, time) != entry || guid.Type is UniversalHighGuid.Player || !obj.ExistsAt(time))
                continue;
            float distance = Vector3.DistanceSquared(scene.GetPlaceAt(obj, time).XYZ(), from);
            if (distance < nearestDistance && scene.IndexOf(guid) is var index and >= 0)
            {
                nearest = index;
                nearestDistance = distance;
            }
        }
        return nearest;
    }

    private const int MaxNearbyInAnswer = 100;

    /// <summary>What of the sniff is there at a time, the nearest to a place first.</summary>
    private SniffReplayNearbyObject[] ListNearby(int count, long time, Vector3 from)
    {
        var all = new List<(float Distance, UniversalGuid Guid, SniffObject Object, Vector4 Place)>();
        foreach (var (guid, obj) in scene.Replay.AllObjects)
        {
            if (guid == scene.Replay.PlayerGuid || !obj.ExistsAt(time) || obj.Transport.Count > 1 && !scene.IsPlaced(obj, time))
                continue;
            var place = scene.GetPlaceAt(obj, time);
            all.Add((Vector3.Distance(place.XYZ(), from), guid, obj, place));
        }
        all.Sort(static (a, b) => a.Distance.CompareTo(b.Distance));

        var result = new SniffReplayNearbyObject[Math.Min(count, all.Count)];
        for (int i = 0; i < result.Length; ++i)
        {
            var (distance, guid, obj, place) = all[i];
            long maxHealth = obj.MaxHealth.GetValueAt(time);
            result[i] = new SniffReplayNearbyObject
            {
                Guid = guid.ToHexString(),
                Entry = scene.Replay.GetEntry(guid, time),
                Name = names.Of(guid, time),
                IsGameObject = ReplayScene.IsGameObject(guid),
                Distance = distance,
                Position = [place.X, place.Y, place.Z],
                HealthPercent = maxHealth > 0 ? (int)(obj.Health.GetValueAt(time) * 100 / maxHealth) : null,
                InCombat = obj.IsInCombat.GetValueAt(time)
            };
        }
        return result;
    }

    /// <summary>The object with this guid, or the only one whose guid ends with these hex digits; -1 when there is none.</summary>
    private int FindByGuid(string guid)
    {
        guid = guid.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? guid[2..] : guid;
        int found = -1;
        foreach (var key in scene.Replay.AllObjects.Keys)
        {
            var copy = key;
            if (!copy.ToHexString().EndsWith(guid, StringComparison.OrdinalIgnoreCase))
                continue;
            if (found >= 0)
                return -1; // of more than one object
            found = scene.IndexOf(key);
        }
        return found;
    }

    /// <summary>"Show in the sniff replay" of the packet list.</summary>
    private void ShowAskedMoment()
    {
        if (sniffDocument.TakeAskedMoment() is not { } moment)
            return;

        ShowMoment(moment.Time, moment.Actor ?? default, goThere: true);
    }

    // who is nearer than this to the camera is seen from where it is
    private const float SeenFromCamera = 80;

    /// <param name="time">of the replay</param>
    /// <param name="actor">who to select, empty = the player</param>
    /// <param name="goThere">false = the camera stays when it is near enough to see it</param>
    private void ShowMoment(long time, UniversalGuid actor, bool goThere)
    {
        ref var clock = ref scene.Clock;
        clock.Seek(time);
        clock.SetPlaying(false); // or the moment is over before it is seen

        var index = actor != scene.Replay.PlayerGuid ? scene.IndexOf(actor) : -1;
        selection.Select(index);
        bool isThere = index >= 0 && scene.GetObject(index).ExistsAt(clock.Time);
        var place = isThere ? scene.GetPlaceAt(scene.GetObject(index), clock.Time) : camera.PlayerPlace ?? camera.PlaceToGoTo;
        if (place is not { } goal || !goThere && scene.IsOnMap && Vector3.Distance(goal.XYZ(), gameContext.CameraManager.Position) < SeenFromCamera)
            return;
        if (isThere)
            camera.FollowsPlayer = false; // it would take the camera back
        camera.GoTo(goal);
    }

    /// <summary>sniff_replay_control: the same actions as the replay window's buttons.</summary>
    private void ServeMcpRequests()
    {
        while (mcpBroker.TryTake(this, out var request))
        {
            if (request.Done.Task.IsCompleted)
                continue; // timed out
            ref var clock = ref scene.Clock;
            if (request.SeekSeconds is { } seconds)
                clock.Seek((long)(seconds * 1000));
            if (request.ToNextEvent && timeline.FindNext(clock.Time) is { } next)
                clock.Seek(next);
            if (request.ToPreviousEvent && timeline.FindPrevious(clock.Time) is { } previous)
                clock.Seek(previous);
            if (request.Speed is { } speed && speed != 0)
                clock.SetSpeed(speed);
            if (request.Playing is { } playing)
                clock.SetPlaying(playing);
            if (request.FollowPlayer is { } follow)
                camera.FollowsPlayer = follow;
            if (request.SniffDayTime is { } sniffDayTime)
                dayTime.Enabled = sniffDayTime;
            if (request.NamesOfUnseen is { } namesOfUnseen)
                status.ShowNamesOfUnseen = namesOfUnseen;
            if (request.VisibilityRing is { } showVisibilityRing)
                visibilityRing.Enabled = showVisibilityRing;
            if (request.DatabaseSpawns is { } showDatabaseSpawns)
                databaseSpawns.Shown = showDatabaseSpawns;
            if (request.ClassSpells is { } classSpells)
            {
                castFilter.ShowClassSpells = classSpells;
                clock.Refresh = true;
            }
            if (request.FightTexts is { } fightTexts)
                status.ShowHealth = status.ShowCasts = status.ShowHits = fightTexts;

            var player = camera.PlayerPlace;
            if (request.GoToPlayer || request.FollowPlayer == true)
            {
                // a sniff without the player: to the units, or the camera stays where nothing is
                if ((player ?? camera.PlaceToGoTo) is { } goal)
                    camera.GoTo(goal);
            }

            if (request.SelectEntry is { } entry)
                selection.Select(entry == 0 ? -1 : FindNearest(entry, clock.Time, player?.XYZ() ?? gameContext.CameraManager.Position));
            if (!string.IsNullOrEmpty(request.SelectGuid))
                selection.Select(FindByGuid(request.SelectGuid));
            Vector4? selected = selection.Selected >= 0 ? scene.GetPlaceAt(scene.GetObject(selection.Selected), clock.Time) : null;
            if (request.GoToSelected && selected.HasValue)
                camera.GoTo(selected.Value);
            var selectedGuid = selected.HasValue ? scene.GetGuid(selection.Selected) : default;
            var selectedObject = selected.HasValue ? scene.GetObject(selection.Selected) : null;
            if (request.ChangeFilter is { } filterChange && selected.HasValue)
                sniffDocument.RequestFilterChange(filterChange, selectedGuid);
            if (request.PlayFiltered)
                sniffDocument.PlayAgain(clock.Time);
            var selectedTarget = selectedObject?.Target.GetValueAt(clock.Time) ?? default;
            long selectedMaxHealth = selectedObject?.MaxHealth.GetValueAt(clock.Time) ?? 0;

            var shownSelected = selected.HasValue ? scene.GetShownUnit(selection.Selected) : null;

            request.Done.TrySetResult(new SniffReplayControlOutput
            {
                SniffName = sniffDocument.SniffName,
                TimeSeconds = clock.Time / 1000.0,
                TotalSeconds = scene.Replay.MaxMilliseconds / 1000.0,
                Playing = clock.Playing,
                Speed = clock.Speed,
                FollowPlayer = camera.FollowsPlayer,
                ReplayMapId = scene.MapId,
                ViewMapId = gameContext.CurrentMapId,
                TerrainSwaps = scene.Replay.TerrainSwaps.GetValueAt(clock.Time) is { Count: > 0 } swaps ? swaps.ToArray() : null,
                PlayerPosition = player is { } place ? [place.X, place.Y, place.Z] : null,
                VisibilityRange = visibilityRing.Range > 0 ? visibilityRing.Range : null,
                FarVisibilityRange = visibilityRing.FarRange > 0 ? visibilityRing.FarRange : null,
                SelectedGuid = selected.HasValue ? selectedGuid.ToHexString() : null,
                SelectedEntry = selected.HasValue ? scene.Replay.GetEntry(selectedGuid, clock.Time) : null,
                SelectedName = selected.HasValue ? names.Of(selectedGuid, clock.Time) : null,
                SelectedPosition = selected is { } at ? [at.X, at.Y, at.Z] : null,
                SelectedHealth = selectedMaxHealth > 0 ? selectedObject!.Health.GetValueAt(clock.Time) : null,
                SelectedMaxHealth = selectedMaxHealth > 0 ? selectedMaxHealth : null,
                SelectedTargetGuid = selectedTarget.IsEmpty() ? null : selectedTarget.ToHexString(),
                SelectedTargetName = selectedTarget.IsEmpty() ? null : names.Of(selectedTarget, clock.Time),
                SelectedAnimation = shownSelected != null ? scene.Get<ReplayAnimation>(selection.Selected).Current.ToString() : null,
                SelectedAnimationPlayed = shownSelected is { Model: { } shownModel }
                    ? ((WDE.MpqReader.Structures.M2AnimationType)gameContext.AnimationSystem.Resolve(shownModel, scene.Get<ReplayAnimation>(selection.Selected).Current).animId).ToString() : null,
                SelectedMoving = shownSelected != null ? scene.Get<ReplayPlacement>(selection.Selected).Moving : null,
                SelectedSpeed = shownSelected != null ? scene.Get<ReplayPlacement>(selection.Selected).Speed : null,
                SniffDayTime = dayTime.Enabled && dayTime.IsKnown,
                FilterChanged = sniffDocument.FilterChanged,
                Nearby = request.Nearby > 0 ? ListNearby(Math.Min(request.Nearby, MaxNearbyInAnswer), clock.Time, player?.XYZ() ?? gameContext.CameraManager.Position) : null
            });
        }
    }

    public void Render(float delta) => selection.Render();

    public void RenderGUI()
    {
        pointers.Draw(selection.Selected);
        questMessages.Draw(unitFrames.End);
        window.RenderGUI(selection.Selected);
        uint spellToShow = window.TakeRequestedSpell();
        if (status.DrawSpellLinks() is var clickedInWorld && clickedInWorld != 0)
            spellToShow = clickedInWorld;
        if (actionBar.Draw() is var clickedOnBar && clickedOnBar != 0)
            spellToShow = clickedOnBar;
        var clickedOnFrames = camera.IsLeftToAnother ? UnitFrameClick.None : unitFrames.Draw(camera.FollowsPlayer, selection.Selected);
        if (clickedOnFrames.Spell != 0)
            spellToShow = clickedOnFrames.Spell;
        if (clickedOnFrames.Unit >= 0)
            selection.Select(clickedOnFrames.Unit);
        if (spellToShow != 0)
            eventAggregator.GetEvent<WDE.Common.Events.ShowSpellInfoEvent>().Publish(spellToShow);
        if (window.TakeRequestedSelection() is >= 0 and var requested)
            selection.Select(requested);
        if (selection.Hovered >= 0)
            window.DrawTooltip(selection.Hovered);
        chat.RenderGUI(scene.Clock.Time);
        if (chat.TakeRequest() is { } request)
            Do(in request);
        pathsWindow.RenderGUI();
    }

    private void Do(in ReplayChatRequest request)
    {
        var line = request.Line;
        switch (request.Action)
        {
            case ReplayChatAction.GoToMoment:
                ShowMoment(line.Time, line.Actor, goThere: false);
                break;
            case ReplayChatAction.GoToActor:
                ShowMoment(line.Time, line.Actor, goThere: true);
                break;
            case ReplayChatAction.ShowPacket:
                sniffDocument.ShowPacket(line.Packet);
                break;
            case ReplayChatAction.ShowSpell:
                eventAggregator.GetEvent<WDE.Common.Events.ShowSpellInfoEvent>().Publish(line.Spell);
                break;
        }
    }

    public IEnumerable<(string, ICommand, object?)>? GenerateContextMenu() => selection.GenerateContextMenu();

    public void Dispose()
    {
        mcpBroker.Closed(this);
        windowPlaces.Release(this);
        if (cameraOwner.Current == camera)
            cameraOwner.Current = null;
        worldMapLayers.Remove(mapDots);
        pathsWindow.Close();
        selectedPath.Hide();
        visibilityRing.Dispose();
        pathsWindow.Update(); // withdraws our preview ribbons from the waypoint render stage
        selection.Dispose();
        dayTime.Dispose();
        weather.Dispose();
        databaseSpawns.Dispose();
        actionBar.Dispose();
        spellIcons.Dispose();
        spells.Dispose();
        scene.Dispose();
        gameContext.WorldManager.SetTerrainSwaps(null);
        gameContext.Engine.RenderManager.UnregisterRenderLayer(renderLayer);
    }
}
