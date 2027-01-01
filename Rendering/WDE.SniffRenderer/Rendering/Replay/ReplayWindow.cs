using Hexa.NET.ImGui;
using TheEngine.Utils;
using TheEngine;
using TheMaths;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.Common.Utils;
using WDE.MapRenderer;
using WDE.MapRenderer.Managers;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

/// <summary>The window of the replay: its time, where the player is and what is known about the selected object.</summary>
public sealed class ReplayWindow
{
    private const float Width = 430;
    private static readonly float[] SpeedPresets = { -1f, 0.25f, 0.5f, 1f, 2f, 4f, 8f };
    // made once: the texts of the buttons are the same in every frame
    private static readonly string[] SpeedLabels = SpeedPresets
        .Select(preset => preset < 0 ? $"{TheEngine.Lucide.Rewind} {-preset:0.##}x##speed{preset}" : $"{preset:0.##}x##speed{preset}").ToArray();
    // how many of the units and gameobjects which are the nearest are listed, and how often the list is made
    private const int MaxNearby = 40;
    private const long NearbyRefreshMs = 500;

    private readonly FakeSniffDocumentViewModel sniffDocument;
    private readonly SniffReplay replay;
    private readonly ReplayScene scene;
    private readonly ReplayCamera camera;
    private readonly ReplayDayTime dayTime;
    private readonly ReplayStatusSystem status;
    /// <summary>Draws where the selected object goes, null = nobody does</summary>
    public ReplaySelectedPath? SelectedPath;
    public ReplayVisibilityRing? VisibilityRing;
    public ReplayQuestMarkSystem? QuestMarks { get; set; }
    public ReplayQuestMessages? QuestMessages { get; set; }
    public ReplayActionBar? ActionBar { get; set; }
    public ReplayUnitFrames? UnitFrames { get; set; }
    public ReplayPointers? Pointers { get; set; }
    public ReplayCastFilter? CastFilter { get; set; }
    private static ReadOnlySpan<byte> SpellTargetsNames => "Nobody\0Player and selected\0Everybody\0"u8;
    private readonly ReplayDatabaseSpawns databaseSpawns;
    // in the order of DatabaseSpawnsShown
    private static ReadOnlySpan<byte> DatabaseSpawnsNames => "Those the sniff doesn't have\0All\0None\0"u8;
    private readonly ReplayTimeline timeline;
    private readonly IGameContext gameContext;
    private readonly ICachedDatabaseProvider databaseProvider;
    private readonly ReplayNames names;
    private readonly Dictionary<uint, string> phaseNames;
    private readonly ReplayWindowPlaces places;
    private readonly int number;
    private int framesUntilFocus = 3;
    private bool closeRequested;

    public ReplayWindow(FakeSniffDocumentViewModel sniffDocument, ReplayScene scene, ReplayCamera camera, ReplayDayTime dayTime, ReplayStatusSystem status, ReplayDatabaseSpawns databaseSpawns, ReplayTimeline timeline, IGameContext gameContext,
        ICachedDatabaseProvider databaseProvider, ReplayNames names, ReplayWindowPlaces places, int number)
    {
        this.places = places;
        this.number = number;
        this.sniffDocument = sniffDocument;
        this.scene = scene;
        this.camera = camera;
        this.dayTime = dayTime;
        this.status = status;
        this.databaseSpawns = databaseSpawns;
        this.gameContext = gameContext;
        this.databaseProvider = databaseProvider;
        this.names = names;
        replay = scene.Replay;
        this.timeline = timeline;
        phaseNames = databaseProvider.GetPhaseNames()?.ToDictionary(x => x.Id, x => x.Name) ?? [];
    }

    private string? windowTitle;

    public void RenderGUI(int selected)
    {
        // without a position both this window and Chat opened at ImGui's default (60, 60), Chat covering this one;
        // place it below the 3D toolbar, right of the docked Spawns panel
        var viewport = ImGui.GetMainViewport();
        places.Place(ReplayWindowKind.Controls, number, new System.Numerics.Vector2(viewport.Pos.X + 340, viewport.Pos.Y + 110));
        // a fixed width so the timeline doesn't jump as the texts change; it grows down with its content, but never
        // into the chat window below it (it scrolls instead)
        ImGui.SetNextWindowSizeConstraints(new System.Numerics.Vector2(Width, 0),
            new System.Numerics.Vector2(Width, Math.Max(200, viewport.Size.Y - 110 - ReplayChatWindow.Height - 90)));
        bool replayOpen = true;
        windowTitle ??= $"{TheEngine.Lucide.Play} {ReplayWindowPlaces.ShortName(sniffDocument.SniffName)}###SniffReplay{ReplayWindowPlaces.IdSuffix(number)}";
        ImGui.Begin(windowTitle, ref replayOpen,
            ImGuiWindowFlags.AlwaysAutoResize);
        places.Began(ReplayWindowKind.Controls);
        // (its tab exists only since the first frame)
        if (framesUntilFocus > 0 && --framesUntilFocus == 0)
            ImGui.SetWindowFocus();
        if (!replayOpen && !closeRequested)
        {
            closeRequested = true; // closes the whole replay (it has no tab any more)
            sniffDocument.RequestClose();
        }

        // transport: to the start, 5 s back, play/pause, 5 s forward
        ref var clock = ref scene.Clock;
        if (ImGui.Button($"{TheEngine.Lucide.SkipBack}##toStart"))
            clock.Seek(clock.Begin);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("To the start"u8);
        ImGui.SameLine();
        if (ImGui.Button($"{TheEngine.Lucide.Rewind}##back5"))
            clock.Seek(clock.Time - 5000);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("5 s back"u8);
        ImGui.SameLine();
        if (ImGui.Button(clock.Playing ? $"{TheEngine.Lucide.Pause} Pause##play" : $"{TheEngine.Lucide.Play} Play##play", new System.Numerics.Vector2(80, 0)))
            clock.SetPlaying(!clock.Playing);
        ImGui.SameLine();
        if (ImGui.Button($"{TheEngine.Lucide.FastForward}##fwd5"))
            clock.Seek(clock.Time + 5000);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("5 s forward"u8);
        ImGui.SameLine();
        var ts = TimeSpan.FromMilliseconds(clock.Time);
        var total = TimeSpan.FromMilliseconds(clock.End);
        ImGui.AlignTextToFramePadding();
        ImGuiEx.Text($"{ts:hh\\:mm\\:ss\\.fff}");
        ImGui.SameLine();
        ImGuiEx.TextDisabled($"/ {total:hh\\:mm\\:ss}");

        // the timeline, full width
        int v = (int)clock.Time;
        ImGui.SetNextItemWidth(-1);
        ImGui.SliderInt("##timeline"u8, ref v, (int)clock.Begin, (int)clock.End, " "u8); // no number on the bar
        timeline.DrawMarks(clock.Begin, clock.End);
        if (v != (int)clock.Time)
            clock.Seek(v);

        // to the events which are marked on the timeline
        if (!timeline.IsEmpty)
        {
            if (ImGui.Button($"{TheEngine.Lucide.ChevronFirst}##previousEvent") && timeline.FindPrevious(clock.Time) is { } previous)
                clock.Seek(previous);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("To the previous quest event or text"u8);
            ImGui.SameLine();
            if (ImGui.Button($"{TheEngine.Lucide.ChevronLast}##nextEvent") && timeline.FindNext(clock.Time) is { } next)
                clock.Seek(next);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("To the next quest event or text"u8);
            ImGui.SameLine();
        }
        ImGui.AlignTextToFramePadding();
        int packetId = replay.PacketId.GetValueAt(clock.Time);
        ImGuiEx.TextDisabled($"packet #{packetId}");
        if (sniffDocument.HasPacketDocument)
        {
            ImGui.SameLine();
            if (ImGui.SmallButton($"{TheEngine.Lucide.List}##showPacket"))
                sniffDocument.ShowPacket(packetId);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Show this packet in the packet list"u8);
            if (sniffDocument.FilterChanged)
            {
                ImGui.TextColored(new System.Numerics.Vector4(1, 0.75f, 0.3f, 1), "The filter of the sniff has changed"u8);
                ImGui.SameLine();
                if (ImGui.SmallButton("Play what it shows"u8))
                    sniffDocument.PlayAgain(clock.Time);
            }
        }

        // speed presets (negative plays backwards)
        ImGui.AlignTextToFramePadding();
        ImGuiEx.Text($"{TheEngine.Lucide.Gauge} Speed");
        for (int presetIndex = 0; presetIndex < SpeedPresets.Length; ++presetIndex)
        {
            float preset = SpeedPresets[presetIndex];
            ImGui.SameLine();
            bool active = Math.Abs(clock.Speed - preset) < 0.001f;
            if (active)
                ImGui.PushStyleColor(ImGuiCol.Button, ImGui.GetColorU32(ImGuiCol.SliderGrab));
            if (ImGui.Button(SpeedLabels[presetIndex]))
                clock.SetSpeed(preset);
            if (active)
                ImGui.PopStyleColor();
        }

        if (replay.AllObjects.TryGetValue(replay.PlayerGuid, out var playerObject))
        {
            var playerPos = scene.GetPlaceAt(playerObject, clock.Time);
            ImGui.SeparatorText("Player"u8);
            ImGuiEx.TextDisabled($"{TheEngine.Lucide.MapPin} {playerPos.X:0.#}, {playerPos.Y:0.#}, {playerPos.Z:0.#}");
            if (replay.HasMapInfo)
            {
                ImGui.SameLine();
                if (scene.IsOnMap)
                    ImGuiEx.TextDisabled($"map {scene.MapId}");
                else if (!MapIsInClient(scene.MapId))
                    // a sniff of a newer game on an older client: there is nowhere to show it
                    ImGui.TextColored(new System.Numerics.Vector4(1, 0.45f, 0.35f, 1), $"map {scene.MapId} is not in this client");
                else
                    ImGui.TextColored(new System.Numerics.Vector4(1, 0.75f, 0.3f, 1), $"map {scene.MapId} (the view shows {gameContext.CurrentMapId})");
            }
            if (ImGui.Button($"{TheEngine.Lucide.LocateFixed} Go to player"))
                camera.GoTo(playerPos);
            ImGui.SameLine();
            if (ImGui.Checkbox("Follow the player"u8, ref camera.FollowsPlayer) && camera.FollowsPlayer)
                camera.GoTo(playerPos);
            if (VisibilityRing is { Range: > 0 } sight)
            {
                if (sight.FarRange > 0)
                    ImGuiEx.TextDisabled($"{TheEngine.Lucide.Eye} sees others from about {sight.Range:0} yd (some from {sight.FarRange:0})");
                else
                    ImGuiEx.TextDisabled($"{TheEngine.Lucide.Eye} sees others from about {sight.Range:0} yd");
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("How far from the player others were when the server told of them, over the whole sniff"u8);
            }
        }
        else
        {
            // the movement of the player was not in the sniff (or not understood): the units are what there is to see
            ImGui.SeparatorText("Player"u8);
            ImGuiEx.TextDisabled($"{TheEngine.Lucide.MapPin} not in the sniff");
            if (ImGui.Button($"{TheEngine.Lucide.LocateFixed} Go to the units") && camera.PlaceToGoTo is { } units)
                camera.GoTo(units);
            ImGui.SameLine();
            if (ImGui.Checkbox("Stay where the units are"u8, ref camera.FollowsPlayer) && camera.FollowsPlayer && camera.PlaceToGoTo is { } near)
                camera.GoTo(near);
        }
        ImGui.Spacing();

        if (ImGui.CollapsingHeader("What is shown"u8))
        {
            ImGui.Checkbox("Health above those who are hurt"u8, ref status.ShowHealth);
            ImGui.Checkbox("Spells above those who cast them"u8, ref status.ShowCasts);
            if (CastFilter != null)
            {
                // a paused replay shows the change at once, too
                clock.Refresh |= ImGui.Checkbox("Class spells of players"u8, ref CastFilter.ShowClassSpells);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Attacks, heals, talents and forms of players and their pets: effects, names and lines to the targets.\nSpells of items, quests, races and professions are always shown"u8);
            }
            ImGui.Checkbox("Hits above those who take them"u8, ref status.ShowHits);
            if (QuestMarks != null)
            {
                bool showMarks = QuestMarks.Shown;
                if (ImGui.Checkbox("Marks of quests as the player had them"u8, ref showMarks))
                    QuestMarks.Shown = showMarks;
                bool showClickable = QuestMarks.ClickableShown;
                if (ImGui.Checkbox("Who can be clicked (spell click)"u8, ref showClickable))
                    QuestMarks.ClickableShown = showClickable;
                bool showSparkles = QuestMarks.SparklesShown;
                if (ImGui.Checkbox("What the player can loot or needs for a quest"u8, ref showSparkles))
                    QuestMarks.SparklesShown = showSparkles;
            }
            if (QuestMessages != null)
                ImGui.Checkbox("How the player gets on with quests"u8, ref QuestMessages.Enabled);
            if (Pointers != null)
            {
                ImGui.Checkbox("What the player clicks on"u8, ref Pointers.ShowActions);
                ImGui.Checkbox("Whom the player has as target"u8, ref Pointers.ShowSelections);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("A ring around the target of the player, and a line from the one you selected here to its target"u8);
                int shownTargets = (int)Pointers.SpellTargets;
                ImGui.SetNextItemWidth(ImGui.GetFontSize() * 14);
                if (ImGui.Combo("Targets of spells"u8, ref shownTargets, SpellTargetsNames))
                    Pointers.SpellTargets = (SpellTargetsShown)shownTargets;
            }
            if (UnitFrames != null)
                ImGui.Checkbox("The player, its target and the selected unit at the corner"u8, ref UnitFrames.Enabled);
            if (ActionBar != null)
                ImGui.Checkbox("Action bar of what the player steers"u8, ref ActionBar.Enabled);
            ImGui.Checkbox("Names of those who can't be seen"u8, ref status.ShowNamesOfUnseen);
            if (SelectedPath != null)
                ImGui.Checkbox("The way of the one who is selected"u8, ref SelectedPath.Enabled);
            if (VisibilityRing != null)
                ImGui.Checkbox("How far the player sees"u8, ref VisibilityRing.Enabled);
            int shownSpawns = (int)databaseSpawns.Shown;
            ImGui.SetNextItemWidth(ImGui.GetFontSize() * 14);
            if (ImGui.Combo("Spawns of the database"u8, ref shownSpawns, DatabaseSpawnsNames))
                databaseSpawns.Shown = (DatabaseSpawnsShown)shownSpawns;
            if (dayTime.IsKnown)
            {
                ImGui.Checkbox("Time of the day from the sniff"u8, ref dayTime.Enabled);
                if (dayTime.Enabled && replay.GetDayTimeAt(clock.Time) is { } minutes)
                {
                    ImGui.SameLine();
                    ImGuiEx.TextDisabled($"{minutes / 60:00}:{minutes % 60:00}");
                }
            }
        }

        var phases = replay.Phases.GetValueAt(clock.Time) ?? [];
        var playerAuras = replay.PlayerAuras.GetValueAt(clock.Time);

        if (ImGui.CollapsingHeader(phasesLabel.Get(phases.Count)))
        {
            foreach (var phase in phases)
            {
                if (phaseNames.TryGetValue(phase, out var phaseName))
                {
                    ImGuiEx.Text($" - {phaseName} ({phase})");
                }
                else
                    ImGuiEx.Text($" - {phase}");
            }
            // the maps which the server laid over the one of the player: the ground of the view follows them
            if (replay.TerrainSwaps.GetValueAt(clock.Time) is { Count: > 0 } terrainSwaps)
            {
                ImGuiEx.TextDisabled($"Ground of {terrainSwaps.Count} more:");
                foreach (var map in terrainSwaps)
                    DrawTerrainSwap(map);
            }
        }
        if (ImGui.CollapsingHeader(aurasLabel.Get(playerAuras.Count)))
        {
            DrawAuras(playerAuras);
        }
        if (ImGui.CollapsingHeader("Nearby"u8))
            DrawNearby(selected);
        if (ImGui.CollapsingHeader("Selected object"u8, ImGuiTreeNodeFlags.DefaultOpen))
        {
            DrawSelected(selected);
        }

        ImGui.End();
    }

    /// <summary>A text with a number in it which is made again only when the number changes.</summary>
    private sealed class CountLabel(string name, string id)
    {
        private int count = -1;
        private string text = "";

        public string Get(int newCount)
        {
            if (newCount != count)
            {
                count = newCount;
                text = $"{name} ({newCount})###{id}";
            }
            return text;
        }
    }

    private readonly CountLabel phasesLabel = new("Phases", "phases");
    private readonly CountLabel aurasLabel = new("Player auras", "auras");

    private readonly List<(int Index, float Distance)> nearby = new();
    private readonly Dictionary<(int Index, uint Entry), string> nearbyLabels = new();
    private long nearbyMadeAt;
    private int requestedSelection = -1;

    /// <summary>What was clicked in the list of the window since the last call, -1 = nothing.</summary>
    public int TakeRequestedSelection()
    {
        int requested = requestedSelection;
        requestedSelection = -1;
        return requested;
    }

    private void MakeNearby(Vector3 from, long time)
    {
        nearby.Clear();
        AddNearby(scene.Units, from, time);
        AddNearby(scene.GameObjects, from, time);
        nearby.Sort(static (a, b) => a.Distance.CompareTo(b.Distance));
        if (nearby.Count > MaxNearby)
            nearby.RemoveRange(MaxNearby, nearby.Count - MaxNearby);
    }

    private void AddNearby(List<int> indices, Vector3 from, long time)
    {
        foreach (var index in indices)
        {
            if (scene.GetGuid(index) != replay.PlayerGuid)
                nearby.Add((index, Vector3.Distance(scene.GetPlaceAt(scene.GetObject(index), time).XYZ(), from)));
        }
    }

    /// <summary>The units and gameobjects of the sniff around the player, the nearest first: a click selects one,
    /// two go to it.</summary>
    private void DrawNearby(int selected)
    {
        long now = Environment.TickCount64;
        if (now - nearbyMadeAt >= NearbyRefreshMs)
        {
            nearbyMadeAt = now;
            var from = replay.AllObjects.TryGetValue(replay.PlayerGuid, out var player)
                ? scene.GetPlaceAt(player, scene.Clock.Time).XYZ()
                : gameContext.CameraManager.Position;
            MakeNearby(from, scene.Clock.Time);
        }

        if (nearby.Count == 0)
        {
            ImGui.TextDisabled("Nothing of the sniff is here"u8);
            return;
        }

        foreach (var (index, distance) in nearby)
        {
            var guid = scene.GetGuid(index);
            var key = (index, replay.GetEntry(guid, scene.Clock.Time));
            if (!nearbyLabels.TryGetValue(key, out var label))
            {
                nearbyLabels[key] = label = guid.Type is UniversalHighGuid.Player
                    ? $"{names.Of(guid)}##nearby{index}"
                    : $"{names.WithEntry(guid, scene.Clock.Time)}##nearby{index}";
            }
            if (ImGui.Selectable(label, index == selected, ImGuiSelectableFlags.AllowDoubleClick))
            {
                requestedSelection = index;
                if (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
                    camera.GoTo(scene.GetPlaceAt(scene.GetObject(index), scene.Clock.Time));
            }
            ImGui.SameLine(ImGui.GetWindowWidth() - DistanceColumnWidth);
            ImGuiEx.TextDisabled($"{distance:0} yd");
        }
    }

    private const float DistanceColumnWidth = 66; // with the scroll bar of the window

    /// <summary>What is under the mouse</summary>
    public void DrawTooltip(int index)
    {
        ImGui.SetNextWindowPos(ImGui.GetIO().MousePos, ImGuiCond.Always);
        ImGui.Begin("##HoveredUnitInfo"u8, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoInputs);
        var guid = scene.GetGuid(index);
        if (guid == replay.PlayerGuid)
            ImGuiEx.Text($"{names.Of(guid)} (the sniffing character)");
        else if (guid.Type is UniversalHighGuid.Player)
            ImGuiEx.Text($"Player: {names.Of(guid)}");
        else if (ReplayScene.IsGameObject(guid))
            ImGuiEx.Text($"Gameobject: {names.WithEntry(guid, scene.Clock.Time)}");
        else
            ImGuiEx.Text($"Unit: {names.WithEntry(guid, scene.Clock.Time)}");
        var auras = scene.GetObject(index).Auras.GetValueAt(scene.Clock.Time);
        if (auras.Count > 0)
        {
            ImGui.TextUnformatted("Auras:"u8);
            DrawAuras(auras);
        }
        ImGui.End();
    }

    private unsafe bool MapIsInClient(int map) => gameContext.DbcManager.MapStore.TryGetValue(map, out _);

    private void DrawAuras(SmallList<uint> auras)
    {
        for (int i = 0; i < auras.Count; ++i)
        {
            ImGuiEx.Text($" - {names.OfSpell(auras[i])} ({auras[i]})");
            SpellClick(auras[i]);
        }
    }

    /// <summary>What the user asked to see in the page of spells since the last call, 0 = nothing.</summary>
    public uint TakeRequestedSpell()
    {
        uint spell = requestedSpell;
        requestedSpell = 0;
        return spell;
    }

    private uint requestedSpell;

    // the line before is a spell: a click on it opens its page
    private void SpellClick(uint spell)
    {
        if (!ImGui.IsItemHovered())
            return;
        ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        if (ImGui.IsItemClicked())
            requestedSpell = spell;
    }

    private readonly List<(int Index, int Depth, int Seat)> vehicleTree = new();
    private readonly List<string> vehicleTreeLabels = new();
    private long vehicleTreeMadeAt = long.MinValue / 2;
    private int vehicleTreeOf = -1;
    private const long VehicleTreeRefreshMs = 300;
    private const int MaxVehicleDepth = 6;

    /// <summary>Who rides whom around an object: the same tree for a rider and for what it rides, from the one at
    /// the bottom which nothing carries. Nothing is drawn for an object which neither rides nor is ridden.</summary>
    private void DrawVehicleTree(int selected, long time)
    {
        long now = Environment.TickCount64;
        if (vehicleTreeOf != selected || now - vehicleTreeMadeAt >= VehicleTreeRefreshMs)
        {
            vehicleTreeOf = selected;
            vehicleTreeMadeAt = now;
            vehicleTree.Clear();
            vehicleTreeLabels.Clear();
            int root = selected;
            for (int depth = 0; depth < MaxVehicleDepth; ++depth)
            {
                var carrier = scene.GetObject(root).Vehicle.GetValueAt(time).Vehicle;
                if (carrier.IsEmpty() || scene.IndexOf(carrier) is not (>= 0 and var up))
                    break;
                root = up;
            }
            AddToVehicleTree(root, 0, -1, time);
            if (vehicleTree.Count < 2)
                vehicleTree.Clear();
        }
        if (vehicleTree.Count == 0)
            return;

        ImGui.TextUnformatted("Vehicles:"u8);
        for (int i = 0; i < vehicleTree.Count; ++i)
        {
            var (index, depth, _) = vehicleTree[i];
            ImGui.Indent(12 * (depth + 1));
            if (ImGui.Selectable(vehicleTreeLabels[i], index == selected))
                requestedSelection = index;
            ImGui.Unindent(12 * (depth + 1));
        }
    }

    private void AddToVehicleTree(int index, int depth, int seat, long time)
    {
        var guid = scene.GetGuid(index);
        var obj = scene.GetObject(index);
        uint vehicleId = obj.VehicleId.GetValueAt(time);
        string label = seat < 0 ? $"{names.WithEntry(guid, scene.Clock.Time)}" : $"seat {seat}: {names.WithEntry(guid, scene.Clock.Time)}";
        if (vehicleId != 0)
            label += $"  [vehicle {vehicleId}]";
        vehicleTree.Add((index, depth, seat));
        vehicleTreeLabels.Add(label + "##vehicle" + index);
        if (depth >= MaxVehicleDepth)
            return;
        // all of the sniff: a passenger can be too far to be shown
        int first = vehicleTree.Count;
        foreach (var (otherGuid, other) in replay.AllObjects)
        {
            if (other.Vehicle.Count == 0 || !other.ExistsAt(time))
                continue;
            var ride = other.Vehicle.GetValueAt(time);
            if (ride.Vehicle == guid && scene.IndexOf(otherGuid) is >= 0 and var passenger && passenger != index)
                vehicleTree.Add((passenger, -1, ride.Seat)); // to be put in order below
        }
        if (vehicleTree.Count == first)
            return;
        var passengers = vehicleTree.GetRange(first, vehicleTree.Count - first);
        vehicleTree.RemoveRange(first, vehicleTree.Count - first);
        passengers.Sort(static (a, b) => a.Seat.CompareTo(b.Seat));
        foreach (var (passenger, _, passengerSeat) in passengers)
            AddToVehicleTree(passenger, depth + 1, passengerSeat, time);
    }

    private unsafe void DrawTerrainSwap(uint map)
    {
        if (gameContext.DbcManager.MapStore.TryGetValue((int)map, out var row))
            ImGuiEx.Text($" - {row->Directory} ({map})");
        else
            ImGuiEx.Text($" - map {map}");
    }

    /// <summary>The name of a player of the sniff, or of the creature or the gameobject in the database, else the
    /// one which the sniff has</summary>
    private int selectedGuidOf = -1;
    private string selectedGuid = "";

    private void DrawSelected(int index)
    {
        if (index < 0)
        {
            ImGui.TextDisabled("Click a unit or a gameobject of the sniff"u8);
            return;
        }
        var time = scene.Clock.Time;
        var obj = scene.GetObject(index);
        var guid = scene.GetGuid(index);
        bool isGameObject = ReplayScene.IsGameObject(guid);

        if (guid.Type is UniversalHighGuid.Player)
            ImGui.TextUnformatted(names.Of(guid));
        else
            ImGuiEx.Text($"{names.WithEntry(guid, scene.Clock.Time)}");
        // the text of the guid is made once for an object, not every frame
        if (selectedGuidOf != index)
        {
            selectedGuidOf = index;
            selectedGuid = guid.ToHexString();
        }
        ImGui.TextDisabled(selectedGuid);
        ImGui.SameLine();
        if (ImGui.SmallButton("Copy##guid"u8))
            ImGui.SetClipboardText(selectedGuid);

        if (!obj.ExistsAt(time))
        {
            ImGui.TextDisabled("Not there at this time"u8);
            return;
        }

        var place = scene.GetPlaceAt(obj, time);
        ImGuiEx.Text($"Position: {place.X:0.##}, {place.Y:0.##}, {place.Z:0.##}, {place.W:0.###}");
        ImGui.SameLine();
        if (ImGui.SmallButton("Go to##selected"u8))
            camera.GoTo(place);
        float scale = obj.Scale.GetValueAt(time);
        if (scale > 0)
            ImGuiEx.Text($"Display: {obj.Model.GetValueAt(time)}, scale {scale:0.##}");
        else
            ImGuiEx.Text($"Display: {obj.Model.GetValueAt(time)}");
        if (isGameObject)
        {
            ImGuiEx.Text($"State: {obj.GameObjectState.GetValueAt(time)}");
            if (obj.Sparkles.GetValueAt(time))
                ImGui.TextUnformatted("For a quest of the player"u8);
            return;
        }

        if (scene.GetPresentUnit(index) != null)
            ImGuiEx.Text($"Animation: {scene.Get<ReplayAnimation>(index).Current}");
        if (obj.IsDead.GetValueAt(time))
            ImGui.TextUnformatted(obj.Sparkles.GetValueAt(time) ? "Dead, the player can loot it"u8 : "Dead"u8);
        else if (obj.FeignsDeath.GetValueAt(time))
            ImGui.TextUnformatted("Feigns death"u8);
        else if (obj.IsInCombat.GetValueAt(time))
            ImGui.TextUnformatted("In combat"u8);
        long maxHealth = obj.MaxHealth.GetValueAt(time);
        if (maxHealth > 0)
        {
            long health = obj.Health.GetValueAt(time);
            ImGuiEx.Text($"Health: {health * 100 / maxHealth}% ({health} / {maxHealth})");
        }
        // (the last time it came into the range of the player before now)
        if (obj.SeenFrom.GetIndexAt(time) is >= 0 and var sighting)
            ImGuiEx.Text($"Came into sight {obj.SeenFrom.GetEntry(sighting).Value:0} yd from the player");
        var target = obj.Target.GetValueAt(time);
        if (!target.IsEmpty())
            ImGuiEx.Text($"Target: {names.Of(target, time)}");
        if (obj.ChannelSpell.GetValueAt(time) is var channel && channel != 0)
        {
            ImGuiEx.Text($"Keeps up: {names.OfSpell(channel)} ({channel})");
            SpellClick(channel);
        }
        else if (status.GetCastAt(index, time) is { } cast)
        {
            ImGuiEx.Text($"Casts: {names.OfSpell(cast.Spell)} ({cast.Spell})");
            SpellClick(cast.Spell);
        }
        else if (obj.IsCastingSpell.GetValueAt(time))
            ImGui.TextUnformatted("Casts a spell"u8);
        if (obj.EmoteState.GetValueAt(time) is var emoteState && emoteState != 0)
            ImGuiEx.Text($"Emote state: {emoteState}");
        if (obj.StandState.GetValueAt(time) is var standState && standState != 0)
            ImGuiEx.Text($"Stand state: {standState}");
        if (obj.AiAnimKit.GetValueAt(time) is var animKit && animKit != 0)
            ImGuiEx.Text($"Animation kit: {animKit}");
        if (obj.QuestMark.GetIndexAt(time) is >= 0 and var questMark && obj.QuestMark.GetEntry(questMark).Value is var mark && mark != QuestGiverMark.QuestMarkNone)
            ImGuiEx.Text($"Quests for the player: {ReplayQuestMarkSystem.GetName(mark)}");
        if (obj.StateAnimKit.GetValueAt(time) is var stateKit && stateKit != 0)
            ImGuiEx.Text($"State animation kit: {stateKit}");
        if (obj.StateAnimation.GetValueAt(time) is var stateAnimation && stateAnimation != 0)
            ImGuiEx.Text($"State animation: {stateAnimation}");
        if (obj.StateVisual.GetValueAt(time) is var stateVisual && stateVisual != 0)
            ImGuiEx.Text($"State spell visual: {stateVisual}");

        var mount = obj.Mount.GetValueAt(time);
        if (mount.Creature != 0)
            ImGuiEx.Text($"Mount: {names.OfCreature(mount.Creature)} ({mount.Creature})");
        else if (mount.DisplayId != 0)
            ImGuiEx.Text($"Mount: display {mount.DisplayId}");
        var vehicle = obj.Vehicle.GetValueAt(time);
        if (!vehicle.Vehicle.IsEmpty())
            ImGuiEx.Text($"Rides: {names.WithEntry(vehicle.Vehicle, time)}, seat {vehicle.Seat}");
        if (obj.VehicleId.GetValueAt(time) is var vehicleId && vehicleId != 0)
            ImGuiEx.Text($"Is a vehicle: {vehicleId}");
        DrawVehicleTree(index, time);

        var auras = obj.Auras.GetValueAt(time);
        if (auras.Count > 0)
        {
            ImGuiEx.Text($"Auras ({auras.Count}):");
            DrawAuras(auras);
        }
        var chat = obj.Chats.GetValueAt(time);
        if (!chat.IsEmpty)
        {
            ImGui.PushTextWrapPos(0);
            ImGuiEx.Text($"Says: {chat.Text}");
            ImGui.PopTextWrapPos();
        }
    }
}
