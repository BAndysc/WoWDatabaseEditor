using Hexa.NET.ImGui;
using TheEngine.Components;
using TheEngine.ECS;
using TheMaths;
using WDE.Common.Services;
using WDE.Common.Utils;
using WDE.MapRenderer.Managers;
using WDE.MapRenderer.Managers.Entities;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

/// <summary>Whose spells point at their targets</summary>
public enum SpellTargetsShown
{
    Nobody,
    /// <summary>What the player and the one who is selected cast, and what is cast at them</summary>
    PlayerAndSelected,
    Everybody
}

/// <summary>Points at things: from who casts a spell to whom it is for, and from the player to what it clicks on.
/// Texts and lines of one frame, made from the time of the replay alone.</summary>
public sealed class ReplayPointers
{
    // casts which began longer ago are over
    private const long LongestCast = 20_000;
    private const long LongestChannel = 120_000;
    private const long HitMs = 900;
    private const long ActionMs = 2500;
    private const int MaxTargetsOfCast = 40;

    private const float Chest = 1.3f;
    private const float UnitRadius = 1.1f;
    private const float RadiusOfHeight = 0.45f;
    private const float ChestOfHeight = 0.6f;
    private const float MinRadius = 0.8f;
    private const float MaxRadius = 6;
    private const float ObjectRadius = 1.6f;
    private const float SpotRadius = 1.6f;
    private const float LabelLift = 0.6f;
    // a ring grows by this much while it fades
    private const float RingGrowth = 0.7f;
    private const float CastThickness = 2;
    private const float HitThickness = 3;
    private const float SelectionThickness = 2;

    private static readonly Vector4 EnemiesColor = new(1, 0.35f, 0.25f, 1);
    private static readonly Vector4 FriendsColor = new(0.4f, 1, 0.45f, 1);
    private static readonly Vector4 AnybodyColor = new(1, 0.82f, 0.3f, 1);
    private static readonly Vector4 SelectionColor = new(1, 0.95f, 0.6f, 0.75f);
    private static readonly Vector4 ActionColor = new(0.35f, 0.85f, 1, 1);

    private readonly ReplayScene scene;
    private readonly ReplayNames names;
    private readonly ReplayCastFilter filter;
    private readonly IGameContext gameContext;
    private readonly ISpellService spells;
    private readonly Dictionary<uint, SpellSide> sides = new();
    // the label of an action of the player: what came of it is looked for once
    private readonly Dictionary<int, string> labels = new();

    public SpellTargetsShown SpellTargets = SpellTargetsShown.PlayerAndSelected;
    /// <summary>Off = what the player clicks on isn't pointed at</summary>
    public bool ShowActions = true;
    /// <summary>A ring around whom the player has selected in the game, a line to whom the selected one has</summary>
    public bool ShowSelections = true;

    public ReplayPointers(ReplayScene scene, ReplayNames names, IGameContext gameContext, ISpellService spells, ReplayCastFilter filter)
    {
        this.filter = filter;
        this.scene = scene;
        this.names = names;
        this.gameContext = gameContext;
        this.spells = spells;
    }

    /// <summary>Has to be called in the GUI of the frame.</summary>
    /// <param name="selected">whose spells are shown besides the ones of the player, -1 = nobody</param>
    public void Draw(int selected)
    {
        if (!scene.IsOnMap || SpellTargets == SpellTargetsShown.Nobody && !ShowActions && !ShowSelections)
            return;
        if (ImGui.Begin("3D"u8))
        {
            var overlay = new WorldOverlay(gameContext.Engine.CameraManager.MainCamera, gameContext.Engine.GameView.ViewRect, ImGui.GetWindowDrawList());
            var time = scene.Clock.Time;
            var selectedGuid = selected >= 0 ? scene.GetGuid(selected) : default;
            if (ShowSelections)
                DrawSelections(in overlay, time, selectedGuid);
            if (SpellTargets != SpellTargetsShown.Nobody)
            {
                DrawCasts(in overlay, time, selectedGuid);
                DrawChannels(in overlay, time, selectedGuid);
            }
            if (ShowActions)
                DrawActions(in overlay, time);
        }
        ImGui.End();
    }

    private bool IsWanted(UniversalGuid guid, UniversalGuid selected) => !guid.IsEmpty() &&
        (guid == selected || guid == scene.Replay.PlayerGuid || guid == scene.Replay.ActionBars.GetValueAt(scene.Clock.Time)?.Unit);

    private void DrawSelections(in WorldOverlay overlay, long time, UniversalGuid selected)
    {
        var player = scene.Replay.PlayerGuid;
        if (TryFindTargetOf(player, time, out _, out var ofPlayer))
            overlay.DrawRing(ofPlayer.At + new Vector3(0, 0, 0.1f), ofPlayer.Radius, SelectionColor, SelectionThickness);
        if (selected != player && TryFindTargetOf(selected, time, out var from, out var to))
            Point(in overlay, from, to, 1, SelectionColor, 0);
    }

    private bool TryFindTargetOf(UniversalGuid guid, long time, out Place from, out Place to)
    {
        from = to = default;
        return TryFind(guid, time, out from) && scene.Replay.AllObjects[guid].Target.GetValueAt(time) is var target && target != guid
            && TryFind(target, time, out to);
    }

    private void DrawCasts(in WorldOverlay overlay, long time, UniversalGuid selected)
    {
        var casts = scene.Replay.SpellCasts;
        for (int i = casts.LastUntil(time, static cast => cast.StartTime); i >= 0 && casts[i].StartTime > time - LongestCast; --i)
        {
            var cast = casts[i];
            bool isCasting = cast.IsCastingAt(time);
            if (!isCasting && (!cast.Went || time - cast.GoTime >= HitMs) || filter.Hides(cast.Caster, cast.Spell))
                continue;
            if (SpellTargets != SpellTargetsShown.Everybody && !IsWanted(cast.Caster, selected) && !IsWanted(cast.Target, selected))
                continue;
            if (!TryFind(cast.Caster, time, out var caster))
                continue;

            var color = ColorOf(cast.Spell);
            if (isCasting)
            {
                // the line gets to the target when the cast is over
                float done = (time - cast.StartTime) / (float)Math.Max(1, cast.CastEndTime - cast.StartTime);
                if (cast.TargetPosition is { } spot && (cast.Target.IsEmpty() || cast.Target == cast.Caster))
                    Point(in overlay, caster, new Place(spot, SpotRadius, 0), done, color, 0);
                else if (cast.Target != cast.Caster && TryFind(cast.Target, time, out var target))
                    Point(in overlay, caster, target, done, color, 0);
                continue;
            }

            float age = (time - cast.GoTime) / (float)HitMs;
            bool hitsOther = false;
            for (int j = 0; j < cast.HitTargets.Length && j < MaxTargetsOfCast; ++j)
            {
                if (cast.HitTargets[j] == cast.Caster || !TryFind(cast.HitTargets[j], time, out var target))
                    continue;
                Point(in overlay, caster, target, 1, color, age);
                hitsOther = true;
            }
            if (cast.TargetPosition is { } place)
                Point(in overlay, caster, new Place(place, SpotRadius, 0), hitsOther ? 0 : 1, color, age);
            else if (!hitsOther && !cast.Target.IsEmpty() && cast.Target != cast.Caster && TryFind(cast.Target, time, out var target))
                Point(in overlay, caster, target, 1, color, age);
        }
    }

    private void DrawChannels(in WorldOverlay overlay, long time, UniversalGuid selected)
    {
        var channels = scene.Replay.Channels;
        for (int i = channels.LastUntil(time, static channel => channel.From); i >= 0 && channels[i].From > time - LongestChannel; --i)
        {
            var channel = channels[i];
            if (!channel.IsOnAt(time) || filter.Hides(channel.Caster, channel.Spell) || !TryFind(channel.Caster, time, out var caster))
                continue;
            foreach (var guid in channel.Targets)
            {
                if (guid == channel.Caster || SpellTargets != SpellTargetsShown.Everybody && !IsWanted(channel.Caster, selected) && !IsWanted(guid, selected))
                    continue;
                if (TryFind(guid, time, out var target))
                    Point(in overlay, caster, target, 1, ColorOf(channel.Spell) with { W = 0.6f }, 0);
            }
        }
    }

    private void DrawActions(in WorldOverlay overlay, long time)
    {
        var updates = scene.Replay.PlayerUpdates;
        for (int i = updates.GetIndexAt(time); i >= 0; --i)
        {
            var (at, update) = updates.GetEntry(i);
            if (time - at >= ActionMs)
                break;
            if (!update.IsClick || !TryFind(update.GameObject, time, out var target) || !TryFind(scene.Replay.PlayerGuid, time, out var player))
                continue;
            if (!labels.TryGetValue(i, out var label))
                labels[i] = label = names.OfClick(at, in update);
            float age = (time - at) / (float)ActionMs;
            Point(in overlay, player, target, 1, ActionColor, age);
            overlay.DrawLabel(target.At + new Vector3(0, 0, target.Chest + LabelLift), label, ActionColor with { W = OpacityAt(age) });
        }
    }

    private readonly record struct Place(Vector3 At, float Radius, float Chest);

    /// <param name="overlay">to draw on</param>
    /// <param name="from">who points</param>
    /// <param name="to">at whom</param>
    /// <param name="part">of the line which is drawn, 0 = only the ring</param>
    /// <param name="color">of both</param>
    /// <param name="age">0 = new, 1 = gone</param>
    private static void Point(in WorldOverlay overlay, Place from, Place to, float part, Vector4 color, float age)
    {
        var faded = color with { W = color.W * OpacityAt(age) };
        overlay.DrawRing(to.At + new Vector3(0, 0, 0.1f), to.Radius * (1 + RingGrowth * age), faded, HitThickness);
        // nothing to see between two in one place (a rider and its mount)
        if (part > 0 && Vector3.DistanceSquared(from.At, to.At) > 1)
            overlay.DrawArc(from.At + new Vector3(0, 0, from.Chest), to.At + new Vector3(0, 0, to.Chest), part, faded, age > 0 ? HitThickness : CastThickness);
    }

    private static float OpacityAt(float age) => Math.Clamp(1 - age * age, 0, 1);

    /// <summary>Also those who have nothing to draw: a trigger is where many spells go</summary>
    private bool TryFind(UniversalGuid guid, long time, out Place place)
    {
        place = default;
        if (guid.IsEmpty() || !scene.Replay.AllObjects.TryGetValue(guid, out var obj) || !obj.ExistsAt(time) || !scene.IsPlaced(obj, time))
            return false;
        if (scene.GetShownUnit(guid) is { } unit)
        {
            // who rides sits where the model has the seat, and the name is above the head
            var entityManager = gameContext.EntityManager;
            var at = entityManager.GetComponent<LocalToWorld>(unit.WorldObjectEntity).Position;
            var name = entityManager.GetComponent<UnitText>(unit.WorldObjectEntity).Name;
            var height = name == Entity.Empty ? 0 : entityManager.GetComponent<LocalToWorld>(name).Position.Z - at.Z;
            place = new Place(at, Math.Clamp(height * RadiusOfHeight, MinRadius, MaxRadius), height > 0 ? height * ChestOfHeight : Chest);
            return true;
        }
        var told = scene.GetPlaceAt(obj, time).XYZ();
        place = ReplayScene.IsGameObject(guid) ? new Place(told, ObjectRadius, 0.5f) : new Place(told, UnitRadius, Chest);
        return true;
    }

    private Vector4 ColorOf(uint spell)
    {
        if (!sides.TryGetValue(spell, out var side))
            sides[spell] = side = spells.GetSide(spell);
        return side switch
        {
            SpellSide.Enemies => EnemiesColor,
            SpellSide.Friends => FriendsColor,
            _ => AnybodyColor
        };
    }
}
