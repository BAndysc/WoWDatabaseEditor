using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>How often creatures were seen in the middle of an endless channel: the player came and saw them do it already.</summary>
internal sealed class ChannelSights
{
    public HashSet<string> Units { get; } = [];
    public List<int> Packets { get; } = [];
    public Dictionary<uint, int> Targets { get; } = new();
    /// <summary>On itself, or without a target.</summary>
    public int OnSelf { get; set; }
    public int OnPlayers { get; set; }
    /// <summary>So many of them appeared in this moment, and the channel with them.</summary>
    public int AtSpawn { get; set; }
    /// <summary>By the creature which channels.</summary>
    public Dictionary<string, FartherTarget> Farther { get; } = new();
    /// <summary>The longest time in which the player saw a creature keep it up and not cast it again, in milliseconds.</summary>
    public long KeptMs { get; private set; }

    /// <summary>So many times it was over, and the creature neither fought nor was out of sight.</summary>
    public int Ends { get; set; }

    /// <summary>To the farthest target, null = not known.</summary>
    public float? TargetYards { get; private set; }

    public void AddYards(float yards) => TargetYards = Math.Max(TargetYards ?? 0, yards);

    public void AddKept(long ms) => KeptMs = Math.Max(KeptMs, ms);
}

/// <summary>A channeled spell without an end which creatures keep up outside of fights, e.g. a beam on another creature. Their script casts it when they spawn or come home, some do it again and again.</summary>
/// <param name="Spell">the spell</param>
/// <param name="Target">the creature which most of them have as the target, null = themselves</param>
/// <param name="Units">the creatures which do it</param>
/// <param name="Others">so many of the entry were seen without a fight, and channeled nothing or something else</param>
/// <param name="Casts">how many times they were seen beginning it</param>
/// <param name="Sights">how many times they did it already when the player came</param>
/// <param name="Repeat">the time between two casts, null = it is cast only once</param>
/// <param name="KeptMs">so long a creature kept it up in sight, without another cast</param>
/// <param name="Packets">where it is seen</param>
public sealed record EndlessChannel(uint Spell, uint? Target, IReadOnlyCollection<string> Units, int Others, int Casts, int Sights, TimeRange? Repeat, long KeptMs, IReadOnlyList<int> Packets)
{
    /// <summary>The scripts which cast it again do it that often.</summary>
    private const int UsualRepeatMs = 60_000;
    /// <summary>In milliseconds, around the usual time. Longer: the player was away for one of them.</summary>
    private const int RepeatSpread = 10_000;
    private const int MinTimes = 2;

    /// <summary>In percent of the creatures. The ones without the channel do something else, which it would stop.</summary>
    private const int MostUnits = 75;

    /// <summary>Whose target is not the closest one.</summary>
    public IReadOnlyCollection<FartherTarget> Farther { get; init; } = [];

    /// <summary>In milliseconds.</summary>
    private const int ShortMs = 30_000;

    /// <summary>The spell has no end, but the creature stops it after some seconds: a step of something, and nothing which it keeps up.</summary>
    public bool IsStopped { get; init; }

    /// <summary>How far away the farthest target is, null = not known.</summary>
    public float? TargetYards { get; init; }

    /// <summary>It always begins together with the life of the creature: a fight can begin right after it, so a timer outside of fights would come too late.</summary>
    public bool BeginsAtSpawn { get; init; }

    /// <summary>The spell which the creature casts right before it each time, e.g. it chains what it has just summoned: something makes it do both, and no spawn. null = there is none</summary>
    public uint? After { get; init; }

    public bool IsOfMost => Amounts.IsAtLeast(Units.Count, Units.Count + Others, MostUnits);

    /// <param name="spell">an endless channel</param>
    /// <param name="sights">null = never seen in the middle of it</param>
    /// <param name="casts">null = never seen beginning it</param>
    /// <param name="idle">the creatures of the entry which the player saw without a fight and without a channel</param>
    /// <returns>null = it is something else, e.g. a step of a scene or a spell of a short timer</returns>
    internal static EndlessChannel? Find(uint spell, ChannelSights? sights, AmbientObservation? casts, IReadOnlySet<string> idle)
    {
        var regular = casts?.Intervals.Where(pause => Math.Abs(pause - UsualRepeatMs) <= RepeatSpread).ToList() ?? [];
        // (now and then something interrupts it, but who walks around casts it at each place)
        if ((sights?.Packets.Count ?? 0) + (casts?.Count ?? 0) < MinTimes || casts is { Intervals.Count: > 0 } && CombatTimes.Median(casts.Intervals) < UsualRepeatMs - RepeatSpread)
            return null;
        var targets = new Dictionary<uint, int>();
        foreach (var (entry, times) in (sights?.Targets ?? []).Concat(casts?.TargetEntries ?? []))
            targets[entry] = targets.GetValueOrDefault(entry) + times;
        var onSelf = (sights?.OnSelf ?? 0) + (casts?.OnSelf ?? 0);
        if ((sights?.OnPlayers ?? 0) + (casts?.OnPlayers ?? 0) > 0)
            return null;
        HashSet<string> units = [.. sights?.Units ?? [], .. casts?.Units ?? []];
        return new EndlessChannel(spell, targets.Count > 0 && targets.Values.Sum() > onSelf ? targets.MaxBy(t => t.Value).Key : null, units, idle.Count(unit => !units.Contains(unit)),
            casts?.Count ?? 0, sights?.Packets.Count ?? 0, TimeRange.Of(regular), sights?.KeptMs ?? 0, [.. (sights?.Packets ?? []).Concat(casts?.Packets ?? []).Order()])
        {
            BeginsAtSpawn = casts is not { Count: > 0 } && sights is { AtSpawn: >= MinTimes } && sights.AtSpawn == sights.Packets.Count,
            IsStopped = regular.Count == 0 && sights is { Ends: > 0, KeptMs: < ShortMs },
            TargetYards = sights?.TargetYards is { } ofSight && casts?.TargetYards is { } ofCast ? Math.Max(ofSight, ofCast) : sights?.TargetYards ?? casts?.TargetYards,
            Farther = sights?.Farther.Values ?? (IReadOnlyCollection<FartherTarget>)[]
        };
    }
}
