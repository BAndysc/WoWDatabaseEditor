using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>Whom the spells of the creatures hit in the sniff: many spells choose their targets on their own, the script does not name them.</summary>
public sealed class SpellHits
{
    private readonly record struct Cast(uint Caster, uint Spell);

    private readonly ILookup<Cast, uint> hits;

    private SpellHits(IEnumerable<(Cast Cast, uint Target)> hits) => this.hits = hits.Distinct().ToLookup(h => h.Cast, h => h.Target);

    public static readonly SpellHits None = new([]);

    /// <param name="events">of the sniff</param>
    /// <param name="actors">the guids of the ones who cast, and can be hit</param>
    /// <param name="objects">all objects of the sniff by the guid</param>
    public static SpellHits Of(IEnumerable<SniffEvent> events, IReadOnlyCollection<string> actors, IReadOnlyDictionary<string, SniffObjectInfo> objects) =>
        new(from e in events
            where e is { Type: SniffEventType.SpellCast, Spell: > 0, Guid: not null } && actors.Contains(e.Guid)
            from target in e.Targets ?? (e.Target is { } only ? [only] : [])
            where actors.Contains(target)
            select (new Cast(objects[e.Guid!].Entry, e.Spell!.Value), objects[target].Entry));

    /// <summary>All creatures which the spells of an entry hit.</summary>
    /// <param name="sniffs">to look in</param>
    /// <param name="caster">the entry</param>
    public static SpellHits Of(IEnumerable<SniffEventCollector> sniffs, uint caster) =>
        new(from sniff in sniffs
            let objects = sniff.ObjectsByGuid()
            from e in sniff.Events
            where e is { Type: SniffEventType.SpellCast, Spell: > 0 } && e.Entry == caster
            from target in e.Targets ?? (e.Target is { } only ? [only] : [])
            where objects.TryGetValue(target, out var hit) && hit.IsCreature
            select (new Cast(caster, e.Spell!.Value), objects[target].Entry));

    /// <returns>the entries of the creatures which were hit</returns>
    public IEnumerable<uint> By(uint caster, uint spell) => hits[new Cast(caster, spell)];
}
