using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Who comes to a scene without npc flags and gets them later (nobody can hand in the quest before the talk is over) has them from its template at once
/// in the database: then the step which gives them does nothing.</summary>
internal static class SceneSpawnFlags
{
    /// <summary>Lets such actors lose the flags as the first thing they do.</summary>
    /// <param name="steps">of the scene, in the order of time</param>
    /// <param name="spawned">the entry whose spawn starts the scene, null = something else starts it</param>
    /// <param name="flagsOf">the ones of the template of an entry</param>
    /// <returns>what to tell about it</returns>
    public static IEnumerable<string> Add(List<SceneStep> steps, uint? spawned, Func<uint, GameDefines.NpcFlags> flagsOf)
    {
        var changed = steps.Where(s => s is { Kind: SceneStepKind.AddNpcFlags or SceneStepKind.RemoveNpcFlags, Actor: not null }).GroupBy(s => s.Actor!).Select(ofActor => ofActor.First()).ToList();
        // (who was there before the scene lost them earlier)
        foreach (var gets in changed.Where(s => s.Kind == SceneStepKind.AddNpcFlags && (s.AppearedAt != null || s.Entry == spawned)))
        {
            var had = (uint)flagsOf(gets.Entry) & gets.Id;
            var index = steps.FindIndex(s => s.Actor == gets.Actor);
            if (had == 0 || steps[index] == gets)
                continue;
            var first = steps[index];
            steps.Insert(index, new SceneStep
            {
                Kind = SceneStepKind.RemoveNpcFlags, Entry = first.Entry, Actor = first.Actor, Number = first.Number, SpawnGuid = first.SpawnGuid, AppearedAt = first.AppearedAt,
                Time = first.Time, Packet = first.Packet, Id = had, TargetsSelf = true, FromMain = first.FromMain, FromMainAtEnd = first.FromMainAtEnd, StartsWithSummon = first.StartsWithSummon
            });
            yield return $"{gets.Entry} has the npc flags {had} only from {gets.Time} ms on (packet {gets.Packet}), but creature_template.npcflag gives them at once: players could talk to it, or hand in the quest, before it is ready. " +
                         "The draft takes them away first. When every one of the entry spawns without them, npcflag without them in the template is better";
        }
    }
}
