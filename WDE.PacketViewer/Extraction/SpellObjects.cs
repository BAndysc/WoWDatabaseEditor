using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Extraction;

/// <summary>The spell which made a game object appear.</summary>
/// <param name="Spell">which summons objects of its entry</param>
/// <param name="Packet">of the cast</param>
/// <param name="Map">of the object</param>
/// <param name="Position">where it appeared</param>
internal readonly record struct ObjectSummon(uint Spell, int Packet, int Map, Vector3 Position);

/// <summary>Game objects which appear in the moment of a spell which summons them, though the object itself does not name who made it.</summary>
internal sealed class SpellObjects(IReadOnlyList<SniffEventCollector> sniffs, IDbcSpellService spells)
{
    /// <summary>Both are in the same update of the server.</summary>
    private const int SameUpdateMs = 250;
    /// <summary>The same place, in yards.</summary>
    private const float SamePlace = 1;

    private readonly ILookup<uint, ObjectSummon> summons = sniffs.SelectMany(sniff => Read(sniff, spells)).ToLookup(s => s.Entry, s => s.Summon);

    /// <returns>null = no spell was seen which does it there</returns>
    public ObjectSummon? At(uint entry, int map, Vector3 position)
    {
        foreach (var summon in summons[entry])
            if (summon.Map == map && Vector3.Distance(summon.Position, position) <= SamePlace)
                return summon;
        return null;
    }

    private static IEnumerable<(uint Entry, ObjectSummon Summon)> Read(SniffEventCollector sniff, IDbcSpellService spells)
    {
        var objects = sniff.Objects.Values.Where(o => o is { ObjectType: UniversalHighGuid.GameObject, Spawned: true }).ToDictionary(o => o.Guid);
        if (objects.Count == 0)
            yield break;
        var objectsOf = new Dictionary<uint, HashSet<uint>>();
        var last = new Dictionary<uint, SniffEvent>();
        foreach (var e in sniff.Events)
        {
            if (e is { Type: SniffEventType.SpellCast, Spell: { } spell })
            {
                if (!objectsOf.TryGetValue(spell, out var made))
                    objectsOf[spell] = made = [.. spells.ObjectsOf(spell)];
                foreach (var entry in made)
                    last[entry] = e;
            }
            else if (e is { Type: SniffEventType.Spawn, Guid: { } guid } && objects.GetValueOrDefault(guid) is { FirstPosition: [var x, var y, var z] } item
                     && last.GetValueOrDefault(item.Entry) is { } cast && e.TimeMs - cast.TimeMs <= SameUpdateMs)
                yield return (item.Entry, new ObjectSummon(cast.Spell!.Value, cast.Packet, item.Map ?? 0, new Vector3(x, y, z)));
        }
    }
}
