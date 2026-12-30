using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>A hit of a spell ends the creature: it despawns right after it, alive. Mostly the player gets a credit for it.</summary>
/// <param name="Hit">the spell</param>
/// <param name="Count">how many hits ended with a despawn</param>
/// <param name="Hits">how many times it hit them</param>
/// <param name="After">from the hit to the despawn</param>
/// <param name="Credit">the entry for which the player gets a credit in the same moment, null = none</param>
/// <param name="Packets">of the despawns</param>
public sealed record HitEnd(uint Hit, int Count, int Hits, TimeRange After, uint? Credit, IReadOnlyList<int> Packets);

/// <summary>Finds the spells which end creatures.</summary>
internal sealed class HitEndFinder
{
    private const int LeastEnds = 3;
    /// <summary>The same for an entry, when the spell ends others, too: e.g. all creatures of a camp.</summary>
    private const int LeastEndsOfKnown = 2;
    /// <summary>In percent of the hits.</summary>
    private const int NearlyEach = 80;
    /// <summary>From the hit to the despawn.</summary>
    private const int LatestMs = 1000;
    /// <summary>Between the hit and the credit.</summary>
    private const int CreditMs = 300;

    private readonly IReadOnlyList<SniffEventCollector> sniffs;
    private readonly SeenHits hits;
    /// <summary>By the entry. (The ones for objects are given by what the player does with the object.)</summary>
    private readonly IReadOnlyList<ILookup<uint, long>> credits;
    /// <summary>The spells which end creatures of any entry.</summary>
    private readonly Lazy<IReadOnlySet<uint>> known;

    /// <param name="sniffs">to read</param>
    /// <param name="hits">of these sniffs</param>
    public HitEndFinder(IReadOnlyList<SniffEventCollector> sniffs, SeenHits hits)
    {
        (this.sniffs, this.hits) = (sniffs, hits);
        credits = [.. sniffs.Select(s => s.Events.Where(e => e.Type == SniffEventType.QuestKillCredit && e.ObjectType != UniversalHighGuid.GameObject && (e.Entry ?? e.Id) != null).ToLookup(e => (e.Entry ?? e.Id)!.Value, e => e.TimeMs))];
        known = new Lazy<IReadOnlySet<uint>>(FindKnown);
    }

    private IReadOnlySet<uint> FindKnown()
    {
        var units = sniffs.SelectMany((sniff, i) => sniff.Events.Where(e => e is { Type: SniffEventType.Despawn, IsOfCreature: true, Guid: not null }).Select(e => (Sniff: i, Guid: e.Guid!)).Distinct());
        return units.SelectMany(u => EndsOf(u.Sniff, u.Guid)).SelectMany(e => hits.SpellsBefore(e.Sniff, e.Guid, e.Despawn.TimeMs, LatestMs)).GroupBy(spell => spell).Where(g => g.Count() >= LeastEnds).Select(g => g.Key).ToHashSet();
    }

    /// <summary>One despawn.</summary>
    private readonly record struct End(int Sniff, string Guid, SniffEvent Despawn);

    /// <param name="units">the creatures of an entry: the sniff, and the guid</param>
    /// <returns>the most frequent one first</returns>
    public IReadOnlyList<HitEnd> Find(IReadOnlyList<(int Sniff, string Guid)> units)
    {
        var open = units.SelectMany(u => EndsOf(u.Sniff, u.Guid)).ToList();
        var result = new List<HitEnd>();
        while (open.Count >= LeastEndsOfKnown && BestOf(open, units) is { } spell)
        {
            var ofSpell = open.Where(e => hits.LastBefore(e.Sniff, e.Guid, spell.Id, e.Despawn.TimeMs, LatestMs) != null).ToList();
            var times = ofSpell.Select(e => hits.LastBefore(e.Sniff, e.Guid, spell.Id, e.Despawn.TimeMs, LatestMs)!.Value).ToList();
            result.Add(new HitEnd(spell.Id, ofSpell.Count, spell.Hits, TimeRange.Of([.. ofSpell.Zip(times, (end, hit) => (int)(end.Despawn.TimeMs - hit))])!.Value,
                CreditOf([.. ofSpell.Zip(times, (end, hit) => (end.Sniff, hit))]), [.. ofSpell.Select(e => e.Despawn.Packet).Order()]));
            open.RemoveAll(ofSpell.Contains);
        }
        return result;
    }

    /// <summary>The despawns of living creatures.</summary>
    private IEnumerable<End> EndsOf(int sniff, string guid)
    {
        var isDead = false;
        foreach (var e in sniffs[sniff].EventsByGuid[guid])
            if (e.Type == SniffEventType.Death)
                isDead = true;
            else if (e.Type == SniffEventType.Spawn)
                isDead = false;
            else if (e.Type == SniffEventType.Despawn && !isDead)
                yield return new End(sniff, guid, e);
    }

    private readonly record struct Spell(uint Id, int Ends, int Hits);

    private Spell? BestOf(List<End> ends, IReadOnlyList<(int Sniff, string Guid)> units)
    {
        var ending = ends.SelectMany(e => hits.SpellsBefore(e.Sniff, e.Guid, e.Despawn.TimeMs, LatestMs)).GroupBy(spell => spell)
            .Select(g => new Spell(g.Key, g.Count(), units.Sum(u => hits.CountOf(u.Sniff, u.Guid, g.Key))))
            .Where(s => s.Ends >= (known.Value.Contains(s.Id) ? LeastEndsOfKnown : LeastEnds) && Amounts.IsAtLeast(s.Ends, s.Hits, NearlyEach)).ToList();
        return ending.Count == 0 ? null : ending.OrderByDescending(s => s.Ends).ThenBy(s => s.Hits).ThenBy(s => s.Id).First();
    }

    /// <summary>The player only sees the credits of their own hits.</summary>
    private uint? CreditOf(IReadOnlyList<(int Sniff, long TimeMs)> times)
    {
        var best = credits.SelectMany(c => c.Select(g => g.Key)).Distinct()
            .Select(id => (Id: id, Count: times.Count(t => credits[t.Sniff][id].Any(at => Math.Abs(at - t.TimeMs) <= CreditMs)))).OrderByDescending(c => c.Count).ThenBy(c => c.Id).FirstOrDefault();
        return best.Count * 2 > times.Count ? best.Id : null;
    }
}
