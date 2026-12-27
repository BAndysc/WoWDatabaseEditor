using Hexa.NET.ImGui;
using TheEngine.Utils;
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
    private const string UnknownName = "unknown";
    private const float Width = 430;
    private static readonly float[] SpeedPresets = { -1f, 0.25f, 0.5f, 1f, 2f, 4f, 8f };

    private readonly FakeSniffDocumentViewModel sniffDocument;
    private readonly SniffReplay replay;
    private readonly ReplayScene scene;
    private readonly ReplayCamera camera;
    private readonly ReplayDayTime dayTime;
    private readonly ReplayTimeline timeline;
    private readonly IGameContext gameContext;
    private readonly ICachedDatabaseProvider databaseProvider;
    private readonly ISpellService spellService;
    private readonly Dictionary<uint, string> phaseNames;
    private bool closeRequested;

    public ReplayWindow(FakeSniffDocumentViewModel sniffDocument, ReplayScene scene, ReplayCamera camera, ReplayDayTime dayTime, ReplayTimeline timeline, IGameContext gameContext,
        ICachedDatabaseProvider databaseProvider, ISpellService spellService)
    {
        this.sniffDocument = sniffDocument;
        this.scene = scene;
        this.camera = camera;
        this.dayTime = dayTime;
        this.gameContext = gameContext;
        this.databaseProvider = databaseProvider;
        this.spellService = spellService;
        replay = scene.Replay;
        this.timeline = timeline;
        phaseNames = databaseProvider.GetPhaseNames()?.ToDictionary(x => x.Id, x => x.Name) ?? [];
    }

    public void RenderGUI(int selected)
    {
        // without a position both this window and Chat opened at ImGui's default (60, 60), Chat covering this one;
        // place it below the 3D toolbar, right of the docked Spawns panel
        var viewport = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(new System.Numerics.Vector2(viewport.Pos.X + 340, viewport.Pos.Y + 110), ImGuiCond.FirstUseEver);
        // a fixed width so the timeline doesn't jump as the texts change; it grows down with its content, but never
        // into the chat window below it (it scrolls instead)
        ImGui.SetNextWindowSizeConstraints(new System.Numerics.Vector2(Width, 0),
            new System.Numerics.Vector2(Width, Math.Max(200, viewport.Size.Y - 110 - ReplayChatWindow.Height - 90)));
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
        ref var clock = ref scene.Clock;
        long end = replay.MaxMilliseconds;
        if (ImGui.Button($"{TheEngine.Lucide.SkipBack}##toStart"))
            clock.Seek(0, end);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("To the start"u8);
        ImGui.SameLine();
        if (ImGui.Button($"{TheEngine.Lucide.Rewind}##back5"))
            clock.Seek(clock.Time - 5000, end);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("5 s back"u8);
        ImGui.SameLine();
        if (ImGui.Button(clock.Playing ? $"{TheEngine.Lucide.Pause} Pause##play" : $"{TheEngine.Lucide.Play} Play##play", new System.Numerics.Vector2(80, 0)))
            clock.SetPlaying(!clock.Playing);
        ImGui.SameLine();
        if (ImGui.Button($"{TheEngine.Lucide.FastForward}##fwd5"))
            clock.Seek(clock.Time + 5000, end);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("5 s forward"u8);
        ImGui.SameLine();
        var ts = TimeSpan.FromMilliseconds(clock.Time);
        var total = TimeSpan.FromMilliseconds(replay.MaxMilliseconds);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted($"{ts:hh\\:mm\\:ss\\.fff}");
        ImGui.SameLine();
        ImGui.TextDisabled($"/ {total:hh\\:mm\\:ss}");

        // the timeline, full width
        int v = (int)clock.Time;
        ImGui.SetNextItemWidth(-1);
        ImGui.SliderInt("##timeline"u8, ref v, 0, (int)replay.MaxMilliseconds, " "u8); // no number on the bar
        timeline.DrawMarks(end);
        if (v != (int)clock.Time)
            clock.Seek(v, end);

        // to the events which are marked on the timeline
        if (!timeline.IsEmpty)
        {
            if (ImGui.Button($"{TheEngine.Lucide.ChevronFirst}##previousEvent") && timeline.FindPrevious(clock.Time) is { } previous)
                clock.Seek(previous, end);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("To the previous quest event or text"u8);
            ImGui.SameLine();
            if (ImGui.Button($"{TheEngine.Lucide.ChevronLast}##nextEvent") && timeline.FindNext(clock.Time) is { } next)
                clock.Seek(next, end);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("To the next quest event or text"u8);
            ImGui.SameLine();
        }
        ImGui.AlignTextToFramePadding();
        ImGui.TextDisabled($"packet #{replay.PacketId.GetValueAt(clock.Time)}");

        // speed presets (negative plays backwards)
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted($"{TheEngine.Lucide.Gauge} Speed");
        foreach (var preset in SpeedPresets)
        {
            ImGui.SameLine();
            bool active = Math.Abs(clock.Speed - preset) < 0.001f;
            if (active)
                ImGui.PushStyleColor(ImGuiCol.Button, ImGui.GetColorU32(ImGuiCol.SliderGrab));
            if (ImGui.Button(preset < 0 ? $"{TheEngine.Lucide.Rewind} {-preset:0.##}x##speed{preset}" : $"{preset:0.##}x##speed{preset}"))
                clock.SetSpeed(preset);
            if (active)
                ImGui.PopStyleColor();
        }

        if (replay.AllObjects.TryGetValue(replay.PlayerGuid, out var playerObject))
        {
            var playerPos = scene.GetPlaceAt(playerObject, clock.Time);
            ImGui.SeparatorText("Player"u8);
            ImGui.TextDisabled($"{TheEngine.Lucide.MapPin} {playerPos.X:0.#}, {playerPos.Y:0.#}, {playerPos.Z:0.#}");
            if (replay.HasMapInfo)
            {
                ImGui.SameLine();
                if (scene.IsOnMap)
                    ImGui.TextDisabled($"map {scene.MapId}");
                else
                    ImGui.TextColored(new System.Numerics.Vector4(1, 0.75f, 0.3f, 1), $"map {scene.MapId} (the view shows {gameContext.CurrentMapId})");
            }
            if (ImGui.Button($"{TheEngine.Lucide.LocateFixed} Go to player"))
                camera.GoTo(playerPos);
            ImGui.SameLine();
            if (ImGui.Checkbox("Follow the player"u8, ref camera.FollowsPlayer) && camera.FollowsPlayer)
                camera.GoTo(playerPos);
        }
        if (dayTime.IsKnown)
        {
            ImGui.Checkbox("Time of the day from the sniff"u8, ref dayTime.Enabled);
            if (dayTime.Enabled && replay.GetDayTimeAt(clock.Time) is { } minutes)
            {
                ImGui.SameLine();
                ImGui.TextDisabled($"{minutes / 60:00}:{minutes % 60:00}");
            }
        }
        ImGui.Spacing();

        var phases = replay.Phases.GetValueAt(clock.Time) ?? [];
        var playerAuras = replay.PlayerAuras.GetValueAt(clock.Time);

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
            DrawAuras(playerAuras);
        }
        if (ImGui.CollapsingHeader("Selected object"u8, ImGuiTreeNodeFlags.DefaultOpen))
        {
            DrawSelected(selected);
        }

        ImGui.End();
    }

    /// <summary>What is under the mouse</summary>
    public void DrawTooltip(int index)
    {
        ImGui.SetNextWindowPos(ImGui.GetIO().MousePos, ImGuiCond.Always);
        ImGui.Begin("##HoveredUnitInfo"u8, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoInputs);
        var guid = scene.GetGuid(index);
        if (guid == replay.PlayerGuid)
            ImGui.TextUnformatted($"{GetName(guid)} (the sniffing character)");
        else if (guid.Type is UniversalHighGuid.Player)
            ImGui.TextUnformatted($"Player: {GetName(guid)}");
        else if (guid.Type is UniversalHighGuid.GameObject)
            ImGui.TextUnformatted($"Gameobject: {GetName(guid)} ({guid.Entry})");
        else
            ImGui.TextUnformatted($"Unit: {GetName(guid)} ({guid.Entry})");
        var auras = scene.GetObject(index).Auras.GetValueAt(scene.Clock.Time);
        if (auras.Count > 0)
        {
            ImGui.TextUnformatted("Auras:"u8);
            DrawAuras(auras);
        }
        ImGui.End();
    }

    private void DrawAuras(SmallList<uint> auras)
    {
        for (int i = 0; i < auras.Count; ++i)
        {
            if (spellService.Exists(auras[i]) && spellService.GetName(auras[i]) is { } auraName)
                ImGui.TextUnformatted($" - {auraName} ({auras[i]})");
            else
                ImGui.TextUnformatted($" - {auras[i]} (unknown spell)");
        }
    }

    private string GetName(UniversalGuid guid)
    {
        if (guid.Type is UniversalHighGuid.Player)
            return replay.PlayerNames.GetValueOrDefault(guid) ?? "Player";
        if (guid.Type is UniversalHighGuid.GameObject)
            return databaseProvider.GetCachedGameObjectTemplate(guid.Entry)?.Name ?? UnknownName;
        return databaseProvider.GetCachedCreatureTemplate(guid.Entry)?.Name ?? UnknownName;
    }

    private string GetSpellName(uint spell) => spellService.Exists(spell) ? spellService.GetName(spell) ?? UnknownName : UnknownName;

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
        bool isGameObject = guid.Type is UniversalHighGuid.GameObject;

        ImGui.TextUnformatted(guid.Type is UniversalHighGuid.Player ? GetName(guid) : $"{GetName(guid)} ({guid.Entry})");
        ImGui.TextDisabled(guid.ToHexString());
        ImGui.SameLine();
        if (ImGui.SmallButton("Copy##guid"u8))
            ImGui.SetClipboardText(guid.ToHexString());

        if (!obj.Exists.GetValueAt(time))
        {
            ImGui.TextDisabled("Not there at this time"u8);
            return;
        }

        var place = scene.GetPlaceAt(obj, time);
        ImGui.TextUnformatted($"Position: {place.X:0.##}, {place.Y:0.##}, {place.Z:0.##}, {place.W:0.###}");
        float scale = obj.Scale.GetValueAt(time);
        ImGui.TextUnformatted(scale > 0 ? $"Display: {obj.Model.GetValueAt(time)}, scale {scale:0.##}" : $"Display: {obj.Model.GetValueAt(time)}");
        if (isGameObject)
        {
            ImGui.TextUnformatted($"State: {obj.GameObjectState.GetValueAt(time)}");
            return;
        }

        if (scene.GetPresentUnit(index) != null)
            ImGui.TextUnformatted($"Animation: {scene.Get<ReplayAnimation>(index).Current}");
        if (obj.IsDead.GetValueAt(time))
            ImGui.TextUnformatted("Dead"u8);
        else if (obj.IsInCombat.GetValueAt(time))
            ImGui.TextUnformatted("In combat"u8);
        if (obj.ChannelSpell.GetValueAt(time) is var channel && channel != 0)
            ImGui.TextUnformatted($"Keeps up: {GetSpellName(channel)} ({channel})");
        else if (obj.IsCastingSpell.GetValueAt(time))
            ImGui.TextUnformatted("Casts a spell"u8);
        if (obj.EmoteState.GetValueAt(time) is var emoteState && emoteState != 0)
            ImGui.TextUnformatted($"Emote state: {emoteState}");
        if (obj.StandState.GetValueAt(time) is var standState && standState != 0)
            ImGui.TextUnformatted($"Stand state: {standState}");
        if (obj.AiAnimKit.GetValueAt(time) is var animKit && animKit != 0)
            ImGui.TextUnformatted($"Animation kit: {animKit}");

        var mount = obj.Mount.GetValueAt(time);
        if (mount.Creature != 0)
            ImGui.TextUnformatted($"Mount: {databaseProvider.GetCachedCreatureTemplate(mount.Creature)?.Name ?? UnknownName} ({mount.Creature})");
        else if (mount.DisplayId != 0)
            ImGui.TextUnformatted($"Mount: display {mount.DisplayId}");
        var vehicle = obj.Vehicle.GetValueAt(time);
        if (!vehicle.Vehicle.IsEmpty())
            ImGui.TextUnformatted($"Rides: {GetName(vehicle.Vehicle)} ({vehicle.Vehicle.Entry}), seat {vehicle.Seat}");
        if (obj.VehicleId.GetValueAt(time) is var vehicleId && vehicleId != 0)
            ImGui.TextUnformatted($"Is a vehicle: {vehicleId}");

        var auras = obj.Auras.GetValueAt(time);
        if (auras.Count > 0)
        {
            ImGui.TextUnformatted($"Auras ({auras.Count}):");
            DrawAuras(auras);
        }
        var chat = obj.Chats.GetValueAt(time);
        if (!chat.IsEmpty)
        {
            ImGui.PushTextWrapPos(0);
            ImGui.TextUnformatted($"Says: {chat.Text}");
            ImGui.PopTextWrapPos();
        }
    }
}
