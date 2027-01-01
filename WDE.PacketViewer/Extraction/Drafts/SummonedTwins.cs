using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Several creatures of one entry which one spell summons together and which do the same: they need one script, which starts with the summon.
/// A signal for each of them would always reach the closest one.</summary>
public static class SummonedTwins
{
    /// <summary>In percent of what they do: one of them can choose another spell of the same kind.</summary>
    private const int MostlySame = 50;
    /// <summary>In percent: one of many can take another way, e.g. when it meets an enemy.</summary>
    private const int MostOfThem = 75;
    /// <summary>So close to the way of the other one it is the same way.</summary>
    private const float SameWayYards = 8;

    /// <param name="steps">of the scene, only with the one afterwards who shows the most</param>
    /// <param name="actors">the guids, the main one first: without the others afterwards</param>
    /// <param name="objects">all objects of the sniff by the guid</param>
    /// <param name="spells">for the names</param>
    /// <returns>what the reader has to know</returns>
    public static List<string> Remove(List<SceneStep> steps, List<string> actors, IReadOnlyDictionary<string, SniffObjectInfo> objects, IDbcSpellService spells)
    {
        var notes = new List<string>();
        foreach (var together in actors.Skip(1).Where(a => objects[a].CreatedBySpell is > 0).GroupBy(a => (objects[a].Entry, objects[a].CreatedBySpell)).Where(g => g.Count() > 1).ToList())
        {
            var parts = together.Select(actor => steps.Where(s => s.Actor == actor).ToList()).Where(part => part.Count > 0)
                .OrderByDescending(part => part.Sum(s => s.MovesMs)).ThenByDescending(part => part.Count).ToList();
            if (parts.Count < 2)
                continue;
            // (the one who went the longest way can be the one who lost its way)
            var best = parts.MaxBy(one => parts.Count(part => IsSame(one, part)))!;
            var strays = parts.Where(part => part != best && !IsSame(best, part)).ToList();
            if (!Amounts.IsAtLeast(parts.Count - strays.Count, parts.Count, MostOfThem))
                continue;
            var kept = best[0].Actor;
            var casts = CastsOf(best);
            var others = parts.SelectMany(CastsOf).Except(casts).ToList();
            actors.RemoveAll(a => a != kept && together.Contains(a));
            steps.RemoveAll(s => s.Actor is { } actor && actor != kept && together.Contains(actor));
            if (FlightOf(best) is { } flight && parts.Exists(part => FlightOf(part) is { } its && !IsOnWay(flight, ScenePosition.Of(its.Position)!.Value)))
                notes.Add($"At the end each of the creatures {together.Key.Entry} goes somewhere else before it is gone (packet {flight.Packet}): the draft sends all of them to the place of one, let them flee or choose a random place instead");
            notes.Add($"{parts.Count} creatures {together.Key.Entry} are summoned together by {spells.Named(together.Key.CreatedBySpell!.Value)} and do the same: the draft has one script for all of them, with the steps of {kept}" +
                      (others.Count > 0 ? $". Others cast {string.Join(", ", others.Select(spells.Named))} instead: let the script choose between them" : "") +
                      (strays.Count > 0 ? $". {strays.Count} of them did something else as well, first in packet {strays.Min(part => FirstOwn(best, part))}: that is not in the draft" : ""));
        }
        return notes;
    }

    private static HashSet<uint> CastsOf(IEnumerable<SceneStep> part) => part.Where(s => s.Kind == SceneStepKind.Cast).Select(s => s.Id).ToHashSet();

    /// <summary>The first packet which the other one does not have.</summary>
    private static int FirstOwn(List<SceneStep> one, List<SceneStep> other) => (other.Find(step => !IsSame(one, [step])) ?? other[0]).Packet;

    private static bool IsSame(List<SceneStep> one, List<SceneStep> other)
    {
        var ways = one.Where(s => s.Kind == SceneStepKind.Move).ToList();
        // they scatter and are gone: where each of them goes is chance
        var flight = FlightOf(one) is { } way && FlightOf(other) is { } its && Math.Abs(way.Time - its.Time) <= SceneBuilder.SameMomentMs ? its : null;
        // (nobody goes to a place of its own)
        if (!other.Where(s => s.Kind == SceneStepKind.Move).All(move => move == flight || ScenePosition.Of(move.Position) is { } end && ways.Exists(way => IsOnWay(way, end))))
            return false;
        var deeds = other.Where(s => s.Kind != SceneStepKind.Move).ToList();
        return Amounts.IsAtLeast(deeds.Count(d => one.Exists(s => s.Kind == d.Kind && (s.Id == d.Id || s.Kind == SceneStepKind.Talk))), deeds.Count, MostlySame);
    }

    /// <summary>Its last way, after which it only despawns.</summary>
    private static SceneStep? FlightOf(List<SceneStep> part) =>
        part is [.., { Kind: SceneStepKind.Move } way, { Kind: SceneStepKind.Despawn }] ? way : null;

    private static bool IsOnWay(SceneStep way, ScenePosition place)
    {
        if ((way.Route ?? way.StraightWay) is not { } route)
            return ScenePosition.Of(way.Position) is { } end && end.DistanceTo(place) <= SameWayYards;
        var from = route.From;
        foreach (var to in route.Points)
        {
            if (place.DistanceTo(from, to) <= SameWayYards)
                return true;
            from = to;
        }
        return false;
    }
}
