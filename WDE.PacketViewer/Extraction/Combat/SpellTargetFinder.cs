using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.QueryGenerators.Base;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>How a spell finds its targets by their entry.</summary>
/// <param name="EffectMask">the effects which do it, 1 = the first one</param>
/// <param name="IsNearby">it takes the closest one, and fails when the database does not say which entry</param>
/// <param name="HasOtherTargets">its other effects hit somebody, too</param>
public readonly record struct SpellTargetSearch(uint EffectMask, bool IsNearby, bool HasOtherTargets)
{
    /// <returns>null = the spell does not look for an entry</returns>
    public static SpellTargetSearch? Of(IDbcSpellService spells, uint spell)
    {
        if (!spells.Exists(spell))
            return null;
        var (mask, isNearby, hasOthers) = (0u, false, false);
        for (int i = 0, count = spells.GetSpellEffectsCount(spell); i < count; ++i)
        {
            var (a, b) = spells.GetSpellEffectTargetType(spell, i);
            if (a.IsOfEntry() || b.IsOfEntry())
            {
                mask |= 1u << i;
                isNearby |= a.IsNearbyEntry() || b.IsNearbyEntry();
            }
            else if (a is not (SpellTarget.NoTarget or SpellTarget.UnitCaster or SpellTarget.SrcCaster or SpellTarget.DestCaster) || b != SpellTarget.NoTarget)
                hasOthers = true;
        }
        return mask == 0 ? null : new SpellTargetSearch(mask, isNearby, hasOthers);
    }
}

/// <param name="Caster">guid</param>
/// <param name="Target">guid of the one which it hit</param>
/// <param name="Entry">of the target</param>
public readonly record struct SpellHit(string Caster, string Target, SpellTargetEntry Entry);

/// <summary>Whom a spell hit which finds its targets by their entry.</summary>
public sealed class SeenSpellTargets
{
    public required uint Spell { get; init; }
    public required SpellTargetSearch Search { get; init; }
    public int Casts { get; set; }
    /// <summary>How many casts hit the entry, no matter how many of them at once.</summary>
    public Dictionary<SpellTargetEntry, int> Hits { get; } = new();
    /// <summary>It has no list of targets, only a place: they stood there.</summary>
    public bool IsFoundByPlace { get; set; }
    public HashSet<uint> Casters { get; } = new();
    /// <summary>The ones which look for the closest one: who hit whom.</summary>
    public HashSet<SpellHit> HitUnits { get; } = new();
    public List<int> Packets { get; } = new();
}

public static class SpellTargetFinder
{
    /// <summary>In yards, from the place where the spell went.</summary>
    private const float SamePlace = 1;

    /// <param name="sniffs">the events</param>
    /// <param name="spells">of the client</param>
    /// <param name="wanted">null = all spells</param>
    public static IReadOnlyCollection<SeenSpellTargets> Find(IReadOnlyList<SniffEventCollector> sniffs, IDbcSpellService spells, IReadOnlySet<uint>? wanted = null)
    {
        var searches = new Dictionary<uint, SpellTargetSearch?>();
        var summons = new Dictionary<uint, HashSet<SpellTargetEntry>>();
        var found = new Dictionary<uint, SeenSpellTargets>();
        foreach (var sniff in sniffs)
        {
            var objects = sniff.ObjectsByGuid();
            foreach (var cast in sniff.Events)
            {
                if (cast is not { Type: SniffEventType.SpellCast, Spell: > 0 and var spell } || wanted?.Contains(spell) == false)
                    continue;
                if (!searches.TryGetValue(spell, out var search))
                {
                    search = searches[spell] = SpellTargetSearch.Of(spells, spell);
                    summons[spell] = [.. spells.SummonedBy(spell).Select(entry => new SpellTargetEntry(SpellTargetKind.Creature, entry)), .. spells.ObjectsOf(spell).Select(entry => new SpellTargetEntry(SpellTargetKind.GameObject, entry))];
                }
                if (search is not { } how)
                    continue;
                if (!found.TryGetValue(spell, out var seen))
                    seen = found[spell] = new SeenSpellTargets { Spell = spell, Search = how };
                seen.Casts++;
                seen.Packets.Add(cast.Packet);
                if (cast.IsOfCreature && cast.Entry is > 0 and var caster)
                    seen.Casters.Add(caster);
                AddTargets(seen, cast, objects, summons[spell]);
            }
        }
        return found.Values;
    }

    /// <param name="seen">gets them</param>
    /// <param name="cast">of the spell</param>
    /// <param name="objects">all of the sniff by the guid</param>
    /// <param name="summoned">what the spell makes appear: it stands at the place because of the cast, and was no target of it</param>
    private static void AddTargets(SeenSpellTargets seen, SniffEvent cast, IReadOnlyDictionary<string, SniffObjectInfo> objects, HashSet<SpellTargetEntry> summoned)
    {
        var hits = new HashSet<SpellTargetEntry>();
        foreach (var guid in cast.Targets ?? [])
            if (guid != cast.Guid && objects.TryGetValue(guid, out var hit) && EntryOf(hit) is { } entry)
            {
                if (hits.Add(entry))
                    seen.Hits[entry] = seen.Hits.GetValueOrDefault(entry) + 1;
                if (seen.Search.IsNearby && cast.Guid is { } caster)
                    seen.HitUnits.Add(new SpellHit(caster, guid, entry));
            }
        if (hits.Count > 0 || !seen.Search.IsNearby || cast.Position is not { } place || StandsAt(place, cast, objects, summoned) is not { } there)
            return;
        seen.Hits[there] = seen.Hits.GetValueOrDefault(there) + 1;
        seen.IsFoundByPlace = true;
    }

    /// <returns>null = nothing, or something which moves</returns>
    private static SpellTargetEntry? StandsAt(float[] place, SniffEvent cast, IReadOnlyDictionary<string, SniffObjectInfo> objects, HashSet<SpellTargetEntry> summoned)
    {
        SpellTargetEntry? closest = null;
        var distance = SamePlace;
        foreach (var item in objects.Values)
            if (item.FirstPosition is { } at && item.Map == cast.Map && item.Guid != cast.Guid && item.FirstPacket <= cast.Packet && (item.DespawnPacket ?? item.LastPacket) >= cast.Packet &&
                MathF.Sqrt((at[0] - place[0]) * (at[0] - place[0]) + (at[1] - place[1]) * (at[1] - place[1]) + (at[2] - place[2]) * (at[2] - place[2])) is var away && away < distance &&
                EntryOf(item) is { Kind: not SpellTargetKind.Player } entry && !summoned.Contains(entry))
                (closest, distance) = (entry, away);
        return closest;
    }

    private static SpellTargetEntry? EntryOf(SniffObjectInfo item) => item switch
    {
        { IsCreature: true, Entry: > 0 } => new SpellTargetEntry(SpellTargetKind.Creature, item.Entry),
        { ObjectType: UniversalHighGuid.GameObject, Entry: > 0 } => new SpellTargetEntry(SpellTargetKind.GameObject, item.Entry),
        { ObjectType: UniversalHighGuid.Player } => new SpellTargetEntry(SpellTargetKind.Player, 0),
        _ => null
    };
}
