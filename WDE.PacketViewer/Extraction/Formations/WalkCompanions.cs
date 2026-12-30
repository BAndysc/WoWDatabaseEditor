using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Movement;

namespace WDE.PacketViewer.Extraction.Formations;

/// <summary>With whom a creature walks.</summary>
/// <param name="Guid">of the creature</param>
/// <param name="Other">whom it goes with</param>
/// <param name="Offset">where the other one is, seen from it</param>
/// <param name="Yards">how far they were seen</param>
public readonly record struct WalkCompanion(string Guid, SniffedObject Other, FormationOffset Offset, float Yards)
{
    /// <summary>In yards: closer they go side by side.</summary>
    private const float SideBySide = 1;

    /// <summary>The other one has the path of both: it is in the database already, or it walks in front.</summary>
    public bool IsFollower => Other.DatabaseGuid != null || (MathF.Abs(Offset.Ahead) > SideBySide ? Offset.Ahead > 0 : string.CompareOrdinal(Guid, Other.GuidString) > 0);

    private string Place => Offset.Ahead > SideBySide ? $"{Offset.Yards:0.#} yd behind" : Offset.Ahead < -SideBySide ? $"{Offset.Yards:0.#} yd in front of" : $"{Offset.Yards:0.#} yd beside";

    /// <param name="hasPath">a path of its own was found</param>
    public string Describe(bool hasPath)
    {
        var spawn = Other.DatabaseGuid is { } guid ? $", spawn {guid}" : ", which has no spawn yet either";
        return $"It walks together with {Other.Name} ({Other.Entry}{spawn}), {Place} it, seen for {Yards:0} yd (packet {Other.First.FirstPacket}). " +
               (!IsFollower ? "The other one gets no path of its own, or the two would come apart. " : hasPath ? "With a path of its own the two would come apart, so it gets none. " : "") +
               $"When both have a spawn, the suggestions of kind '{FormationExtractor.KindName}' let one follow the other";
    }
}

/// <summary>Creatures without a spawn in the database which walk together with another one. No formation can be written for them yet.</summary>
public sealed class WalkCompanions
{
    private readonly Dictionary<string, WalkCompanion> companions = [];

    /// <returns>null = it goes alone, or the database has both, and the suggestion of the formation tells it</returns>
    public WalkCompanion? Of(string guid) => companions.TryGetValue(guid, out var companion) ? companion : null;

    /// <param name="context">the sniffs</param>
    public static WalkCompanions Find(SniffExtractionContext context)
    {
        var result = new WalkCompanions();
        var walkers = context.Creatures.Where(c => c is { IsSummon: false, IsPassenger: false, Moves: > 0 }).ToList();
        var pairs = new List<WalkingPair>();
        foreach (var sniff in context.Sniffs)
            foreach (var map in walkers.Select((unit, index) => (unit, index)).Where(w => sniff.Waypoints.State.ContainsKey(w.unit.Guid)).GroupBy(w => w.unit.Map))
                if (map.Any(w => w.unit.DatabaseCreature == null))
                    FormationFinder.FindPairs([.. map.Select(w => new FormationFinder.Unit((uint)w.index, new WalkTimeline(sniff.Waypoints.State[w.unit.Guid]))).Where(u => !u.Walk.IsEmpty)], pairs);
        foreach (var of in pairs.Where(p => p.IsSure && walkers[(int)p.Unit].DatabaseCreature == null).GroupBy(p => p.Unit))
        {
            // (the ones which have a spawn come first: the others are added next to them)
            var best = of.OrderByDescending(p => walkers[(int)p.Other].DatabaseCreature != null).ThenByDescending(p => p.Weight).First();
            var guid = walkers[(int)of.Key].GuidString;
            result.companions[guid] = new WalkCompanion(guid, walkers[(int)best.Other], best.Offset, best.Yards);
        }
        return result;
    }
}
