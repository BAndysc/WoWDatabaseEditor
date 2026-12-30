using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Utils;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>Where a spell went whose place is only on the server.</summary>
/// <param name="Spell">the spell</param>
/// <param name="Effects">the indexes of the ones which go there</param>
/// <param name="Places">each different one, the most seen first</param>
/// <param name="Casts">packets</param>
/// <param name="Actors">the entries of the creatures which cast it or came there by it</param>
/// <param name="Guids">of these</param>
public sealed record SeenSpellPlaces(uint Spell, IReadOnlyList<int> Effects, IReadOnlyList<SeenSpellPlace> Places, IReadOnlyList<int> Casts, IReadOnlySet<uint> Actors, IReadOnlyList<string> Guids);

/// <param name="Place">on its map</param>
/// <param name="Times">how many casts went there</param>
public readonly record struct SeenSpellPlace(SpellPlace Place, int Times)
{
    /// <summary>false = nobody saw who it took away arrive: the map of the place is the one where it was cast.</summary>
    public bool IsMapKnown { get; init; } = true;

    public bool IsAt(SpellPlace other) => SpellPlaceFinder.IsSame(IsMapKnown ? Place : Place with { Map = other.Map }, other);
}

public static class SpellPlaceFinder
{
    /// <summary>In yards.</summary>
    internal const float SamePlace = 1;
    /// <summary>So long a client can load the map to which a spell takes the player.</summary>
    private const int LoadingMs = 60000;

    /// <returns>the indexes of the effects whose place the database has to know</returns>
    public static IReadOnlyList<int> EffectsOf(IDbcSpellService spells, uint spell)
    {
        if (!spells.Exists(spell))
            return [];
        List<int> effects = [];
        for (int i = 0, count = spells.GetSpellEffectsCount(spell); i < count; ++i)
            if (spells.GetSpellEffectTargetType(spell, i) is (SpellTarget.DestDb, _) or (_, SpellTarget.DestDb))
                effects.Add(i);
        return effects;
    }

    public static IEnumerable<SeenSpellPlaces> Find(IEnumerable<SniffEventCollector> sniffs, IDbcSpellService spells)
    {
        var effectsOf = new Dictionary<uint, IReadOnlyList<int>>();
        var found = new Dictionary<uint, List<(SeenSpellPlace Place, int Packet)>>();
        var actors = new Dictionary<uint, Dictionary<string, uint>>();
        foreach (var sniff in sniffs)
        {
            var player = sniff.PlayerGuid is { } recorder ? recorder.ToHexString() : null;
            var summons = sniff.Objects.Values.Where(o => o is { IsCreature: true, Spawned: true, CreatedBySpell: > 0 }).ToLookup(o => o.CreatedBySpell!.Value);
            for (int i = 0; i < sniff.Events.Count; ++i)
            {
                if (sniff.Events[i] is not { Type: SniffEventType.SpellCast, Spell: > 0 and var spell, Position: [var x, var y, var z], Map: { } map } cast)
                    continue;
                if (!effectsOf.TryGetValue(spell, out var effects))
                    effectsOf[spell] = effects = EffectsOf(spells, spell);
                if (effects.Count == 0)
                    continue;
                var at = new Vector3(x, y, z);
                var arrived = summons[spell].FirstOrDefault(o => o.FirstPacket >= cast.Packet && IsAt(o, at));
                SniffEvent? teleport = null;
                var isMapKnown = true;
                if (spells.TeleportsSomebody(spell))
                {
                    teleport = TeleportAfter(sniff.Events, i, at);
                    var arrival = teleport?.Map ?? (player == null || cast.Guid == player || cast.IsOn(player) ? MapAfter(sniff.Events, i) : null);
                    isMapKnown = arrival != null;
                    map = arrival ?? map;
                }
                found.TryAdd(spell, []);
                found[spell].Add((new SeenSpellPlace(new SpellPlace(map, at, FacingOf(cast, teleport, arrived)), 1) { IsMapKnown = isMapKnown }, cast.Packet));
                actors.TryAdd(spell, []);
                if (cast is { IsOfCreature: true, Entry: > 0 and var caster, Guid: { } guid })
                    actors[spell][guid] = caster;
                if (arrived is { Entry: > 0 })
                    actors[spell][arrived.Guid] = arrived.Entry;
            }
        }
        foreach (var (spell, casts) in found)
            yield return new SeenSpellPlaces(spell, effectsOf[spell], Group(casts.Select(c => c.Place)), [.. casts.Select(c => c.Packet)], actors[spell].Values.ToHashSet(), [.. actors[spell].Keys]);
    }

    /// <summary>The cast tells the facing of the place, but not each server and client do. Who is summoned can have turned already.</summary>
    private static float FacingOf(SniffEvent cast, SniffEvent? teleport, SniffObjectInfo? arrived) => teleport?.Orientation ?? (cast.Orientation is { } facing and not 0 ? facing : arrived?.FirstOrientation ?? 0);

    private static bool IsAt(SniffObjectInfo item, Vector3 place) => item.FirstPosition is [var x, var y, _] && MathF.Abs(x - place.X) < SamePlace && MathF.Abs(y - place.Y) < SamePlace;

    /// <summary>What brings the player to the place: it tells the map and where they look.</summary>
    /// <returns>null = somebody else was teleported</returns>
    private static SniffEvent? TeleportAfter(IReadOnlyList<SniffEvent> events, int cast, Vector3 place)
    {
        for (int i = cast + 1; i < events.Count && events[i].TimeMs - events[cast].TimeMs <= LoadingMs; ++i)
            if (events[i] is { Type: SniffEventType.PlayerTeleported, Position: [var x, var y, _] } teleport)
                return MathF.Abs(x - place.X) < SamePlace && MathF.Abs(y - place.Y) < SamePlace ? teleport : null;
        return null;
    }

    /// <summary>The packet has no map: when the player comes to another one, the spell took it there.</summary>
    private static int? MapAfter(IReadOnlyList<SniffEvent> events, int cast)
    {
        for (int i = cast + 1; i < events.Count && events[i].TimeMs - events[cast].TimeMs <= LoadingMs; ++i)
            if (events[i].Map is { } map && map != events[cast].Map)
                return map;
        return null;
    }

    private static List<SeenSpellPlace> Group(IEnumerable<SeenSpellPlace> places)
    {
        List<SeenSpellPlace> result = [];
        foreach (var place in places.OrderByDescending(p => p.IsMapKnown))
        {
            var known = result.FindIndex(r => place.IsAt(r.Place));
            if (known >= 0)
                result[known] = result[known] with { Times = result[known].Times + 1 };
            else
                result.Add(place);
        }
        return [.. result.OrderByDescending(r => r.Times)];
    }

    public static bool IsSame(SpellPlace a, SpellPlace b) => a.Map == b.Map && Vector3.Distance(a.Position, b.Position) <= SamePlace;
}
