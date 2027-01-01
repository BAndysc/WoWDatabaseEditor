using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Auras without an end which all creatures of an entry get when they spawn: the core gives them (creature_template_addon), a script must not.</summary>
public static class SpawnAuras
{
    /// <summary>From the spawn to the cast.</summary>
    private const int AtOnceMs = 500;
    /// <summary>In percent of the spawns.</summary>
    private const int NearlyAll = 90;
    /// <summary>What only one did can be of the scene.</summary>
    private const int FewestSpawns = 2;

    /// <param name="steps">of the scene, without these casts afterwards</param>
    /// <param name="events">of the sniff</param>
    /// <param name="spells">of the client</param>
    /// <returns>what the reader has to know</returns>
    public static IEnumerable<string> Remove(List<SceneStep> steps, IReadOnlyList<SniffEvent> events, IDbcSpellService spells)
    {
        var casts = steps.Where(s => IsAtSpawn(s) && spells.HasAuraWithoutEnd(s.Id) && !spells.IsBoarding(s.Id) &&
                                     !steps.Exists(other => other.Kind == SceneStepKind.RemoveAura && other.Actor == s.Actor && other.Id == s.Id)).ToList();
        var ofSpawn = casts.GroupBy(s => s.Entry).SelectMany(ofEntry => ofEntry.Join(OfEachSpawn(events, ofEntry.Key, [.. ofEntry.Select(s => s.Id)]), s => s.Id, spell => spell, (step, _) => step)).ToHashSet();
        // (a scene of nothing else would be empty)
        if (ofSpawn.Count == 0 || ofSpawn.Count == steps.Count)
            yield break;
        foreach (var actor in ofSpawn.Where(s => s.StartsWithSummon).Select(s => s.Actor).ToList())
            if (steps.Find(s => s.Actor == actor && !ofSpawn.Contains(s)) is { } next)
                next.StartsWithSummon = true;
        steps.RemoveAll(ofSpawn.Contains);
        foreach (var ofEntry in ofSpawn.GroupBy(s => s.Entry))
            yield return $"Left out: {ofEntry.Key} casts {spells.Named([.. ofEntry.Select(s => s.Id).Distinct()])} on itself each time when it spawns, and never loses it. " +
                         $"The auras of creature_template_addon do that without a script: apply the suggestion of the kind 'addon' for {ofEntry.Key} when the entry lacks them";
    }

    private static bool IsAtSpawn(SceneStep step) => step is { Kind: SceneStepKind.Cast, TargetsSelf: true, AppearedAt: { } appeared } && step.Time - appeared is >= 0 and <= AtOnceMs;

    /// <summary>Not e.g. one which finds somebody else on its own.</summary>
    private static bool IsOnlyForItself(SniffEvent cast) => cast.Targets is not { Count: > 0 } targets || targets.TrueForAll(t => t == cast.Guid);

    /// <returns>the ones of the spells which nearly all creatures of the entry cast when they spawn</returns>
    private static IEnumerable<uint> OfEachSpawn(IReadOnlyList<SniffEvent> events, uint entry, HashSet<uint> candidates)
    {
        var spawned = new Dictionary<string, long>();
        var times = new Dictionary<uint, int>();
        var (spawns, seen) = (0, new HashSet<(string Guid, uint Spell)>());
        foreach (var e in events)
        {
            if (e.Entry != entry || e.Guid == null)
                continue;
            if (e.Type == SniffEventType.Spawn)
            {
                ++spawns;
                spawned[e.Guid] = e.TimeMs;
                seen.RemoveWhere(s => s.Guid == e.Guid);
            }
            else if (e is { Type: SniffEventType.SpellCast, Spell: { } spell } && candidates.Contains(spell) && IsOnlyForItself(e) && spawned.TryGetValue(e.Guid, out var at) && e.TimeMs - at <= AtOnceMs && seen.Add((e.Guid, spell)))
                times[spell] = times.GetValueOrDefault(spell) + 1;
        }
        return spawns < FewestSpawns ? [] : times.Where(t => Amounts.IsAtLeast(t.Value, spawns, NearlyAll)).Select(t => t.Key);
    }
}
