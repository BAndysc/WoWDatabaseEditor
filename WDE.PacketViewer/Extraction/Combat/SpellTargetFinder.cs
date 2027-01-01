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
    /// <summary>It goes to a random point around the found one.</summary>
    public bool Scatters { get; init; }

    /// <returns>null = the spell does not look for an entry</returns>
    public static SpellTargetSearch? Of(IDbcSpellService spells, uint spell)
    {
        if (!spells.Exists(spell))
            return null;
        var (mask, isNearby, hasOthers, scatters) = (0u, false, false, false);
        for (int i = 0, count = spells.GetSpellEffectsCount(spell); i < count; ++i)
        {
            var (a, b) = spells.GetSpellEffectTargetType(spell, i);
            if (a.IsOfEntry() || b.IsOfEntry())
            {
                mask |= 1u << i;
                isNearby |= a.IsNearbyEntry() || b.IsNearbyEntry();
                scatters |= b == SpellTarget.DestDestRandom;
            }
            else if (a is not (SpellTarget.NoTarget or SpellTarget.UnitCaster or SpellTarget.SrcCaster or SpellTarget.DestCaster) || b != SpellTarget.NoTarget)
                hasOthers = true;
        }
        return mask == 0 ? null : new SpellTargetSearch(mask, isNearby, hasOthers) { Scatters = scatters };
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
    /// <summary>Where it went though the client knew nobody there, each place once: its target is invisible, or a script of the server chooses the place.</summary>
    public List<SpellPlace> EmptyPlaces { get; } = [];
    /// <summary>An area spell which left out others of the same entry, though they stood closer to the caster: a script or a limit of the spell chooses.</summary>
    public HashSet<SpellTargetEntry> OnlySome { get; } = [];
    public HashSet<uint> Casters { get; } = new();
    /// <summary>The guids of who takes part: the casters which are no players, whom it hit and what it summoned.</summary>
    public HashSet<string> Units { get; } = [];
    /// <summary>The ones which look for the closest one: who hit whom.</summary>
    public HashSet<SpellHit> HitUnits { get; } = new();
    public List<int> Packets { get; } = new();
}

public static class SpellTargetFinder
{
    /// <summary>In yards, from the place where the spell went.</summary>
    private const float SamePlace = 1;
    /// <summary>In yards: the spell can go to the middle of a big thing, exactly above the place where it stands.</summary>
    private const float MostAbove = 3, ExactlyAbove = 0.25f;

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
            var summoned = sniff.Objects.Values.Where(o => o is { Spawned: true, CreatedBySpell: > 0 }).ToLookup(o => o.CreatedBySpell!.Value, o => o.Guid);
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
                seen.Units.UnionWith(summoned[spell]);
                seen.Casts++;
                seen.Packets.Add(cast.Packet);
                if (cast.IsOfCreature && cast.Entry is > 0 and var caster)
                    seen.Casters.Add(caster);
                if (cast is { IsOfCreature: true, Guid: { } guid })
                    seen.Units.Add(guid);
                AddTargets(seen, cast, objects, sniff.HitOutOfSight, summons[spell]);
            }
        }
        return found.Values;
    }

    /// <param name="seen">gets them</param>
    /// <param name="cast">of the spell</param>
    /// <param name="objects">all of the sniff by the guid</param>
    /// <param name="outOfSight">whom spells hit though the client did not know them</param>
    /// <param name="summoned">what the spell makes appear: it stands at the place because of the cast, and was no target of it</param>
    private static void AddTargets(SeenSpellTargets seen, SniffEvent cast, IReadOnlyDictionary<string, SniffObjectInfo> objects,
        IReadOnlyDictionary<string, UniversalGuid> outOfSight, HashSet<SpellTargetEntry> summoned)
    {
        var hits = new HashSet<SpellTargetEntry>();
        foreach (var guid in cast.Targets ?? [])
            if (guid != cast.Guid && (objects.TryGetValue(guid, out var hit) ? EntryOf(hit) : outOfSight.TryGetValue(guid, out var unknown) ? EntryOf(unknown) : null) is { } entry)
            {
                if (entry.Kind != SpellTargetKind.Player)
                    seen.Units.Add(guid);
                if (hits.Add(entry))
                    seen.Hits[entry] = seen.Hits.GetValueOrDefault(entry) + 1;
                if (seen.Search.IsNearby && cast.Guid is { } caster)
                    seen.HitUnits.Add(new SpellHit(caster, guid, entry));
            }
        if (!seen.Search.IsNearby)
            seen.OnlySome.UnionWith(hits.Where(entry => LeftOutCloser(entry, cast, objects)));
        if (hits.Count > 0 || !seen.Search.IsNearby || cast.Position is not { } place)
            return;
        if (StandsAt(place, cast, objects, summoned) is not { } there)
        {
            var empty = new SpellPlace(cast.Map ?? 0, new Vector3(place[0], place[1], place[2]), cast.Orientation ?? 0);
            if (cast.Map != null && !seen.EmptyPlaces.Exists(p => SpellPlaceFinder.IsSame(p, empty)))
                seen.EmptyPlaces.Add(empty);
            return;
        }
        seen.Hits[there] = seen.Hits.GetValueOrDefault(there) + 1;
        seen.IsFoundByPlace = true;
    }

    /// <summary>One of the entry stood closer to the caster than another one which was hit. (only those which never moved, so that the places are right)</summary>
    private static bool LeftOutCloser(SpellTargetEntry entry, SniffEvent cast, IReadOnlyDictionary<string, SniffObjectInfo> objects)
    {
        if (cast.Guid == null || objects.GetValueOrDefault(cast.Guid) is not { } caster || PlaceOf(caster) is not { } from)
            return false;
        float farthestHit = 0;
        foreach (var guid in cast.Targets!)
            if (objects.GetValueOrDefault(guid) is { } hit && EntryOf(hit) == entry && PlaceOf(hit) is { } at)
                farthestHit = Math.Max(farthestHit, Vector3.Distance(from, at));
        foreach (var other in objects.Values)
            if (EntryOf(other) == entry && other.Map == caster.Map && other.FirstPacket <= cast.Packet && (other.DespawnPacket ?? other.LastAlivePacket) >= cast.Packet
                && PlaceOf(other) is { } place && Vector3.Distance(from, place) < farthestHit && !cast.Targets.Contains(other.Guid))
                return true;
        return false;
    }

    private static Vector3? PlaceOf(SniffObjectInfo item) => item.FirstPosition is [var x, var y, var z] && !item.EventCounts.ContainsKey(SniffEventType.Move) ? new Vector3(x, y, z) : null;

    /// <returns>null = nothing, or something which moves</returns>
    private static SpellTargetEntry? StandsAt(float[] place, SniffEvent cast, IReadOnlyDictionary<string, SniffObjectInfo> objects, HashSet<SpellTargetEntry> summoned)
    {
        SpellTargetEntry? closest = null;
        var distance = float.MaxValue;
        foreach (var item in objects.Values)
            if (item.FirstPosition is [var x, var y, var z, ..] && item.Map == cast.Map && item.Guid != cast.Guid && item.FirstPacket <= cast.Packet && (item.DespawnPacket ?? item.LastPacket) >= cast.Packet &&
                new Vector3(place[0] - x, place[1] - y, place[2] - z) is var offset && (float)offset.Length() is var away && away < distance && (away < SamePlace || IsAbove(offset)) &&
                EntryOf(item) is { Kind: not SpellTargetKind.Player } entry && !summoned.Contains(entry))
                (closest, distance) = (entry, away);
        return closest;

        static bool IsAbove(Vector3 offset) => offset.Z is > 0 and < MostAbove && offset.X * offset.X + offset.Y * offset.Y < ExactlyAbove * ExactlyAbove;
    }

    internal static SpellTargetEntry? EntryOf(UniversalGuid guid) => guid.Type switch
    {
        UniversalHighGuid.Creature or UniversalHighGuid.Vehicle when guid.Entry > 0 => new SpellTargetEntry(SpellTargetKind.Creature, guid.Entry),
        UniversalHighGuid.GameObject when guid.Entry > 0 => new SpellTargetEntry(SpellTargetKind.GameObject, guid.Entry),
        UniversalHighGuid.Player => new SpellTargetEntry(SpellTargetKind.Player, 0),
        _ => null
    };

    /// <returns>null = a spell can't look for it</returns>
    internal static SpellTargetEntry? EntryOf(SniffObjectInfo item) => item switch
    {
        { IsCreature: true, Entry: > 0 } => new SpellTargetEntry(SpellTargetKind.Creature, item.Entry),
        { ObjectType: UniversalHighGuid.GameObject, Entry: > 0 } => new SpellTargetEntry(SpellTargetKind.GameObject, item.Entry),
        { ObjectType: UniversalHighGuid.Player } => new SpellTargetEntry(SpellTargetKind.Player, 0),
        _ => null
    };
}
