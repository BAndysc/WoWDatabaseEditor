using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>One dead creature in the moment of a credit.</summary>
/// <param name="Sniff">its position</param>
/// <param name="Guid">of the creature</param>
/// <param name="TimeMs">of its death</param>
/// <param name="CreditPacket">of the credit</param>
public readonly record struct CreditedDeath(int Sniff, string Guid, long TimeMs, int CreditPacket);

/// <summary>The death of a creature counts as one of another entry for a quest.</summary>
/// <param name="Entry">who dies</param>
/// <param name="Credit">for whom the player gets the credit</param>
/// <param name="Quest">which counts it</param>
/// <param name="Deaths">with a credit</param>
/// <param name="Credits">all of them which nothing else explains</param>
/// <param name="IsNamed">the server told with the credit who died, so nothing is guessed</param>
public sealed record DeathCredit(uint Entry, uint Credit, uint? Quest, IReadOnlyList<CreditedDeath> Deaths, int Credits, bool IsNamed)
{
    /// <summary>So many of the entry died between the first and the last of these credits and gave none.</summary>
    public int Uncredited { get; init; }
}

/// <summary>Finds creatures whose death gives the credit for another entry.</summary>
/// <param name="sniffs">to read</param>
/// <param name="isExplained">the credit in the sniff at that position comes from something else, e.g. from a spell</param>
/// <param name="countsFor">the template of the creature (the first one) gives the credit (the second one) already</param>
public sealed class DeathCredits(IReadOnlyList<IReadOnlyList<SniffEvent>> sniffs, Func<int, SniffEvent, bool> isExplained, Func<uint, uint, bool> countsFor)
{
    /// <summary>The death is told in the next update of the creature, and that one can come later than the credit.</summary>
    private const int DeathBeforeMs = 100, DeathAfterMs = 700;
    /// <summary>One can be chance.</summary>
    private const int LeastDeaths = 2;
    /// <summary>In a battle somebody dies all the time: so many times more than by chance.</summary>
    private const int MoreThanChance = 3;
    /// <summary>In percent of the credits.</summary>
    private const int LeastShare = 20;

    private readonly record struct Objective(uint Credit, uint? Quest);

    private readonly record struct Seen(int Sniff, SniffEvent Credit);

    /// <param name="Entry">what it was in that moment</param>
    /// <param name="Event">of the death</param>
    private readonly record struct Death(uint Entry, SniffEvent Event)
    {
        public long TimeMs => Event.TimeMs;
        public string Guid => Event.Guid!;
    }

    private readonly IReadOnlyList<Death[]> deaths = [.. sniffs.Select(DeathsOf)];

    /// <summary>A script can make another creature of it before it dies: then it is the death of that one.</summary>
    private static Death[] DeathsOf(IReadOnlyList<SniffEvent> events)
    {
        var found = new List<Death>();
        var became = new Dictionary<string, uint>();
        foreach (var e in events)
            if (e is { Type: SniffEventType.EntryChanged, Guid: { } changed, Id: { } entry })
                became[changed] = entry;
            else if (e is { Type: SniffEventType.Death, IsOfCreature: true, Entry: { } own, Guid: { } dead })
                found.Add(new Death(became.GetValueOrDefault(dead, own), e));
        return [.. found];
    }

    /// <summary>In the order of the credits.</summary>
    public List<DeathCredit> Find()
    {
        var result = new List<DeathCredit>();
        var credits = sniffs.SelectMany((events, i) => events.Where(e => e is { Type: SniffEventType.QuestKillCredit, Id: not null } && e.ObjectType != UniversalHighGuid.GameObject).Select(e => new Seen(i, e)));
        foreach (var objective in credits.GroupBy(c => new Objective(c.Credit.Id!.Value, c.Credit.Quest)))
        {
            var all = objective.ToList();
            var open = all.Where(c => !IsKnown(c, objective.Key.Credit)).ToList();
            if (open.Count * 2 < all.Count)
                continue;
            var unexplained = open.Count;
            while (BestOf(open) is { } best)
            {
                result.Add(new DeathCredit(best.Entry, objective.Key.Credit, objective.Key.Quest, best.Deaths, unexplained, best.IsNamed) { Uncredited = UncreditedOf(best, all) });
                open.RemoveAll(c => best.Deaths.Exists(d => d.Sniff == c.Sniff && d.CreditPacket == c.Credit.Packet));
            }
        }
        return result;
    }

    private int UncreditedOf(Giver giver, List<Seen> credits)
    {
        var count = 0;
        foreach (var ofSniff in credits.GroupBy(c => c.Sniff))
        {
            var credited = ofSniff.SelectMany(DeathsAt).Select(d => d.Guid).ToHashSet();
            var (from, to) = (ofSniff.Min(c => c.Credit.TimeMs), ofSniff.Max(c => c.Credit.TimeMs));
            count += deaths[ofSniff.Key].Count(d => d.Entry == giver.Entry && d.TimeMs >= from && d.TimeMs <= to && !credited.Contains(d.Guid));
        }
        return count;
    }

    private bool IsKnown(Seen seen, uint credit) => isExplained(seen.Sniff, seen.Credit) || DeathsAt(seen).Any(d => d.Entry == credit || countsFor(d.Entry, credit));

    /// <summary>The creature of which the server tells with the credit.</summary>
    private static string? VictimOf(Seen seen) => seen.Credit.IsOfCreature ? seen.Credit.Guid : null;

    /// <summary>Who dies in the moment of the credit, only the victim when the server names it.</summary>
    private IEnumerable<Death> DeathsAt(Seen seen)
    {
        var victim = VictimOf(seen);
        foreach (var death in deaths[seen.Sniff])
            if (death.TimeMs - seen.Credit.TimeMs is >= -DeathBeforeMs and <= DeathAfterMs && (victim == null || death.Guid == victim))
                yield return death;
    }

    private readonly record struct Giver(uint Entry, List<CreditedDeath> Deaths, bool IsNamed);

    private Giver? BestOf(List<Seen> open)
    {
        var named = open.Where(c => VictimOf(c) != null).Select(c => (c.Sniff, c.Credit.Packet)).ToHashSet();
        // (several can die at once: each credit counts once for an entry)
        var givers = open.SelectMany(c => DeathsAt(c).DistinctBy(d => d.Entry).Select(d => (d.Entry, Death: new CreditedDeath(c.Sniff, d.Guid, d.TimeMs, c.Credit.Packet))))
            .GroupBy(d => d.Entry, d => d.Death).Select(g => new Giver(g.Key, [.. g], g.Any(d => named.Contains((d.Sniff, d.CreditPacket)))));
        return givers.Where(g => g.IsNamed || g.Deaths.Count >= LeastDeaths && Amounts.IsAtLeast(g.Deaths.Count, open.Count, LeastShare) && g.Deaths.Count >= MoreThanChance * ByChance(g.Entry, open))
            .OrderByDescending(g => g.Deaths.Count).ThenBy(g => g.Entry).Select(g => (Giver?)g).FirstOrDefault();
    }

    /// <summary>In the moment of so many credits one of the entry would die anyway.</summary>
    private double ByChance(uint entry, List<Seen> credits)
    {
        var expected = 0.0;
        foreach (var ofSniff in credits.GroupBy(c => c.Sniff))
        {
            var (from, to) = (ofSniff.Min(c => c.Credit.TimeMs), ofSniff.Max(c => c.Credit.TimeMs));
            // (the ones with a credit are no chance)
            var others = deaths[ofSniff.Key].Count(d => d.Entry == entry && d.TimeMs >= from && d.TimeMs <= to) - ofSniff.Count(c => DeathsAt(c).Any(d => d.Entry == entry));
            if (to > from && others > 0)
                expected += ofSniff.Count() * Math.Min(1, others * (double)(DeathBeforeMs + DeathAfterMs) / (to - from));
        }
        return expected;
    }
}
