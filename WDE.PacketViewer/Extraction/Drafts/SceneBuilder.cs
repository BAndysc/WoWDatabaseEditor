using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using WDE.Common.Services;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

public static class SceneBuilder
{
    /// <summary>A walk is 2.5 yd/s.</summary>
    private const float WalkMaxSpeed = 4.5f;
    /// <summary>The same pause in two plays of a scene can differ that much: a walk begins somewhere else.</summary>
    private const int RepeatToleranceMs = 5000;

    /// <summary>Steps this close are the same moment.</summary>
    private const int SameMomentMs = 100;

    public static List<SceneStep> Build(SniffEventCollector sniff, HashSet<string> actors, IReadOnlyDictionary<string, SniffObjectInfo> objects,
        int fromPacket, int toPacket, IDbcSpellService spells)
    {
        var steps = new List<SceneStep>();
        long? start = null;
        long lastTime = 0;
        var triggered = new HashSet<(string caster, uint spell)>();
        foreach (var e in sniff.Events)
        {
            if (e.Packet < fromPacket || e.Packet > toPacket || e.Guid == null || !actors.Contains(e.Guid) || e.Entry is not { } entry)
                continue;
            var kind = KindOf(e);
            if (kind == null)
                continue;
            if (kind == SceneStepKind.Cast)
            {
                var spell = e.Spell ?? 0;
                // casted by the spell before it, or the end of a cast which is in the scene already
                if (triggered.Contains((e.Guid, spell)) || e.Type == "spell_cast" && steps.Any(s => s.Kind == SceneStepKind.Cast && s.Entry == entry && s.Id == spell &&
                        e.TimeMs - start - s.Time <= (spells.GetSpellCastingTime(spell)?.TotalMilliseconds ?? 0) + 500))
                    continue;
                if (spells.Exists(spell))
                    for (int i = 0, count = spells.GetSpellEffectsCount(spell); i < count; ++i)
                        if (spells.GetSpellEffectTriggerSpell(spell, i) is var child && child != 0 && child != spell)
                            triggered.Add((e.Guid, child));
            }

            start ??= e.TimeMs;
            var time = e.TimeMs - start.Value;
            if (time - lastTime < SameMomentMs)
                time = lastTime;
            lastTime = time;
            var targetInfo = e.Target != null ? objects.GetValueOrDefault(e.Target) : null;
            steps.Add(new SceneStep
            {
                Kind = kind.Value, Entry = entry, Time = time, Text = e.Text, Position = e.Position,
                Orientation = kind == SceneStepKind.Move ? FacingAfter(e, targetInfo) : null, Runs = kind == SceneStepKind.Move && SpeedOf(e) > WalkMaxSpeed,
                Id = kind switch
                {
                    SceneStepKind.Cast => e.Spell ?? 0,
                    SceneStepKind.Emote => (uint)(e.Emote ?? 0),
                    SceneStepKind.Sound => e.Sound ?? 0,
                    _ => 0
                },
                TargetsSelf = e.Target == null || e.Target == e.Guid,
                TargetsPlayer = targetInfo?.ObjectType == "Player",
                TargetEntry = targetInfo is { Entry: > 0 } ? targetInfo.Entry : null
            });
        }
        return steps;
    }

    private static SceneStepKind? KindOf(SniffEvent e) => e.Type switch
    {
        "chat" => SceneStepKind.Talk,
        "emote" => SceneStepKind.Emote,
        "sound" or "object_sound" => SceneStepKind.Sound,
        "spell_cast" or "spell_cast_start" => SceneStepKind.Cast,
        "move" => SceneStepKind.Move,
        "jump" => SceneStepKind.Jump,
        "despawn" => SceneStepKind.Despawn,
        _ => null
    };

    private static float SpeedOf(SniffEvent e)
    {
        if (e.Points is not { Count: > 1 } points || e.DurationMs is not > 0)
            return 0;
        float length = 0;
        for (int i = 1; i < points.Count; ++i)
            length += Vector3.Distance(new Vector3(points[i - 1]), new Vector3(points[i]));
        return length / (e.DurationMs.Value / 1000f);
    }

    private static float? FacingAfter(SniffEvent e, SniffObjectInfo? target)
    {
        if (e.Orientation is { } orientation)
            return orientation;
        if (e.Position is not { } at || target is not { ObjectType: not "Player", FirstPosition: { } to })
            return null;
        var angle = MathF.Atan2(to[1] - at[1], to[0] - at[0]);
        return angle < 0 ? angle + MathF.Tau : angle;
    }

    /// <summary>The starts of all plays of the scene, the given one too: the main actor does most of the same things with
    /// the same pauses.</summary>
    public static List<(int packet, long timeMs)> FindPlays(IReadOnlyList<SniffEvent> events, string mainActor, int fromPacket, int toPacket)
    {
        var all = events.Where(e => e.Guid == mainActor && KindOf(e) != null).ToList();
        var scene = all.Where(e => e.Packet >= fromPacket && e.Packet <= toPacket).ToList();
        var plays = new List<(int, long)>();
        if (scene.Count == 0)
            return plays;
        var length = scene[^1].TimeMs - scene[0].TimeMs;
        var busyUntil = long.MinValue;
        for (int i = 0; i < all.Count; ++i)
        {
            if (all[i].TimeMs < busyUntil || !IsSame(all[i], scene[0]))
                continue;
            int matched = 0, next = i;
            long sceneTime = scene[0].TimeMs, playTime = all[i].TimeMs;
            foreach (var step in scene)
            {
                var expected = playTime + step.TimeMs - sceneTime;
                for (int j = next; j < all.Count && all[j].TimeMs <= expected + RepeatToleranceMs; ++j)
                {
                    if (all[j].TimeMs < expected - RepeatToleranceMs || !IsSame(all[j], step))
                        continue;
                    matched++;
                    next = j + 1;
                    sceneTime = step.TimeMs;
                    playTime = all[j].TimeMs;
                    break;
                }
            }
            if (matched < 3 || matched * 3 < scene.Count * 2)
                continue;
            plays.Add((all[i].Packet, all[i].TimeMs));
            busyUntil = Math.Max(playTime, all[i].TimeMs + length) + 1;
        }
        return plays;
    }

    private static bool IsSame(SniffEvent a, SniffEvent b) =>
        a.Type == b.Type && a.Emote == b.Emote && a.Spell == b.Spell && a.Sound == b.Sound && a.Text == b.Text;
}
