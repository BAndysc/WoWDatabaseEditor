using System.Collections.Generic;
using System.Linq;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>A server stops creatures which no player is near, so who walks in a scene could stay somewhere on its way when the player leaves.
/// It is kept active for the scene, as the scripts of the databases do it.</summary>
internal static class SceneActivity
{
    /// <summary>In milliseconds: a few steps are over before anybody leaves.</summary>
    private const int LongWalkMs = 5000;

    /// <param name="steps">in the order of their time</param>
    /// <param name="canSummonActive">the server can summon creatures which are active from the beginning</param>
    public static IReadOnlyList<SceneStep> Keep(IReadOnlyList<SceneStep> steps, bool canSummonActive)
    {
        var result = steps.ToList();
        foreach (var actor in steps.GroupBy(s => (s.Entry, s.Number)))
        {
            var walks = actor.Where(s => s.Kind == SceneStepKind.Move).ToList();
            if (walks.Sum(w => w.MovesMs) < LongWalkMs)
                continue;
            var summon = steps.FirstOrDefault(s => s.Kind == SceneStepKind.Summon && (s.Id, s.SummonedNumber) == actor.Key);
            if (summon != null && canSummonActive)
            {
                summon.SummonsActive = true;
                continue;
            }
            result.Insert(result.IndexOf(walks[0]), Active(walks[0], walks[0].Time, true));
            // who goes away takes it along
            if (summon == null && !actor.Any(s => s.Kind == SceneStepKind.Despawn))
                AddEnd(result, actor.Last(), walks.Max(w => w.Time + w.MovesMs));
        }
        return result;
    }

    private static void AddEnd(List<SceneStep> steps, SceneStep last, long arrives)
    {
        var from = steps.IndexOf(last) + 1;
        // the script can stop when somebody leaves
        var before = steps.FindIndex(from, s => s.Kind == SceneStepKind.Despawn || s.Time > arrives);
        var time = before != -1 && steps[before].Time < arrives ? steps[before].Time : arrives > last.Time ? arrives : last.Time;
        steps.Insert(before == -1 ? steps.Count : before, Active(last, time, false));
    }

    private static SceneStep Active(SceneStep of, long time, bool isActive) => new()
    {
        Kind = SceneStepKind.Active, Entry = of.Entry, Actor = of.Actor, Number = of.Number, SpawnGuid = of.SpawnGuid, AppearedAt = of.AppearedAt, Time = time, Packet = of.Packet,
        Id = isActive ? 1u : 0, TargetsSelf = true, StartsWithSummon = isActive && of.StartsWithSummon, FromMain = isActive ? of.FromMain : of.FromMainAtEnd
    };
}
