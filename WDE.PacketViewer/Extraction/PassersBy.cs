using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Extraction;

/// <summary>Tells the creatures which were only passing: a player drives them, a herd runs by, or a battle was brought there by a script.</summary>
internal sealed class PassersBy
{
    /// <summary>A herd has so many at least.</summary>
    private const int LeastTogether = 4;
    /// <summary>They run next to each other, in yards.</summary>
    private const float NextToEachOther = 20;
    /// <summary>They come into sight one after the other.</summary>
    private const long SameTimeMs = 5 * Amounts.MsPerSecond;

    /// <summary>In percent.</summary>
    private const float FullHealth = 100;
    /// <summary>After it came into sight: nobody of the group of the player reaches it so fast.</summary>
    private const long SoonMs = 2 * Amounts.MsPerSecond;

    /// <summary>A running creature when it came into sight.</summary>
    private readonly record struct Runner(int Sniff, int Map, long TimeMs, Vector3 Position);

    private readonly HashSet<UniversalGuid> driven;
    private readonly ILookup<uint, Runner> runners;
    private readonly Func<SniffedObject, Runner?> runnerOf;
    private readonly Predicate<SniffedObject> wasHurtAtFirst;

    public PassersBy(IReadOnlyList<SniffEventCollector> sniffs, IEnumerable<SniffedObject> creatures)
    {
        driven = sniffs.SelectMany(s => s.Objects.Values).Where(o => o is { ObjectType: UniversalHighGuid.Player, RidesOn: not null }).Select(o => o.RidesOn!.Value).ToHashSet();
        runnerOf = RunnerOf;
        wasHurtAtFirst = creature => creature.First is { Spawned: false } && sniffs[creature.Sightings[0].Sniff].EventsByGuid[creature.GuidString].ToList() is [var first, ..] events
            && events.Exists(e => e.Type is SniffEventType.AiReaction && e.HealthPct < FullHealth && e.TimeMs - first.TimeMs <= SoonMs);
        runners = creatures.Select(c => (c.Entry, Runner: RunnerOf(c))).Where(c => c.Runner != null).ToLookup(c => c.Entry, c => c.Runner!.Value);

        Runner? RunnerOf(SniffedObject creature)
        {
            var (sniff, info) = creature.Sightings[0];
            return creature.Position is { } position && creature.Tracks.FirstOrDefault() is { IsCyclic: false, MoveSeconds: > 0 } track && track.Length / track.MoveSeconds > PatrolPath.RunSpeed
                && sniffs[sniff].Events.TimeOfPacket(info.FirstPacket) is { } time ? new Runner(sniff, creature.Map, time, position) : null;
        }
    }

    /// <returns>why it does not live there, null = nothing tells that</returns>
    public string? Find(SeenPlace place)
    {
        if (place.Units.TrueForAll(u => driven.Contains(u.Guid)))
            return "A player was driving it when it came into sight: its home is somewhere else";
        if (place.Units.TrueForAll(FoughtAndVanished))
            return "It fought and then vanished alive: rather a script brings it for a battle";
        if (place.Units.TrueForAll(wasHurtAtFirst))
            return "It was hurt already when it came into sight: it was fighting, and its home can be somewhere else";
        return place.Units.TrueForAll(u => TogetherWith(u) >= LeastTogether) ? $"{TogetherWith(place.Units[0])} of them ran by together: a group which passes, their home is not there" : null;
    }

    // (what a player attacked can be taken away by a quest)
    private static bool FoughtAndVanished(SniffedObject creature) => Visitors.Left(creature) && creature.First.FoughtAtFirst;

    private int TogetherWith(SniffedObject creature) => runnerOf(creature) is not { } one ? 0
        : runners[creature.Entry].Count(o => o.Sniff == one.Sniff && o.Map == one.Map && Math.Abs(o.TimeMs - one.TimeMs) <= SameTimeMs && Vector3.Distance(o.Position, one.Position) <= NextToEachOther);
}
