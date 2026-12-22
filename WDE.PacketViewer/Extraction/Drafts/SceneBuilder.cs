using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

public static class SceneBuilder
{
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
            SceneStepKind? kind = e.Type switch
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
}
