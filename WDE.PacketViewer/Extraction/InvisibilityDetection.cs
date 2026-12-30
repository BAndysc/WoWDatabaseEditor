using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Utils;

namespace WDE.PacketViewer.Extraction;

/// <summary>An invisible creature is only seen by the players with an aura which detects its type of invisibility: the one is of no use without the other.</summary>
[AutoRegister]
[SingleInstance]
public class InvisibilityDetection(IDbcSpellService spells, IMySqlExecutor executor)
{
    /// <summary>What the auras of the player let appear is there at once.</summary>
    private const int AtOnceMs = 1000;
    /// <summary>One alone can have come into sight by chance.</summary>
    private const int ManyAtOnce = 3;
    /// <summary>Nothing so close to the player comes into sight because the player goes there.</summary>
    private const float NearPlayerYards = 45;

    /// <summary>The types which the spell hides, or detects.</summary>
    private IEnumerable<uint> TypesOf(uint spell, SpellAuraType aura)
    {
        for (int i = 0, count = spells.Exists(spell) ? spells.GetSpellEffectsCount(spell) : 0; i < count; ++i)
            if (spells.GetSpellAuraType(spell, i) == aura)
                yield return spells.GetSpellEffectMiscValueA(spell, i);
    }

    /// <summary>What is wrong with auras which make a creature invisible.</summary>
    /// <param name="sniffs">the events</param>
    /// <param name="units">the creatures</param>
    /// <param name="auras">which they get</param>
    /// <returns>null = none of them does it, or the database gives players an aura there which detects them</returns>
    public async Task<string?> DoubtOf(IReadOnlyList<SniffEventCollector> sniffs, IEnumerable<SniffedObject> units, IEnumerable<uint> auras)
    {
        var hiding = auras.SelectMany(a => TypesOf(a, SpellAuraType.ModInvisibility).Select(type => (Aura: a, Type: type))).ToList();
        if (hiding.Count == 0)
            return null;
        var rows = await executor.ExecuteSelectSql("SELECT DISTINCT `spell`, `area` FROM `spell_area`");
        var places = PlacesOf(sniffs, units);
        var detected = rows.Where(row => places.Count == 0 || places.Contains(Convert.ToInt32(rows.Value(row, 1)))).Select(row => Convert.ToUInt32(rows.Value(row, 0))).SelectMany(DetectedBy).ToHashSet();
        if (hiding.Find(h => !detected.Contains(h.Type)) is not { Aura: > 0 } hidden)
            return null;
        var seen = sniffs.SelectMany(s => s.Events).Where(e => e is { Type: SniffEventType.AuraApplied, Spell: > 0 }).Select(e => e.Spell!.Value).Distinct().Where(s => DetectedBy(s).Contains(hidden.Type)).ToList();
        return $"{spells.Named(hidden.Aura)} hides it from everybody who does not detect invisibility of the type {hidden.Type}, and no row of spell_area gives players such an aura there: with this change nobody sees it" +
               (seen.Count > 0 ? $". In the sniff there was {spells.Named(seen)}: give that to the players first" : "");
    }

    /// <summary>The zones where the creatures were seen, with all their areas in which the player was: the area of a creature itself is not known.</summary>
    /// <returns>empty = the sniffs don't tell</returns>
    private static HashSet<int> PlacesOf(IReadOnlyList<SniffEventCollector> sniffs, IEnumerable<SniffedObject> units)
    {
        var places = new HashSet<int>();
        foreach (var (sniff, info) in units.SelectMany(u => u.Sightings))
            if (sniffs[sniff].Areas.LastOrDefault(a => a.Packet <= info.FirstPacket) is { Zone: > 0 and var zone } && places.Add(zone))
                places.UnionWith(sniffs[sniff].Areas.Where(a => a.Zone == zone).Select(a => a.Area));
        return places;
    }

    private IEnumerable<uint> DetectedBy(uint spell) => TypesOf(spell, SpellAuraType.ModInvisibilityDetect);

    /// <param name="Spell">with which the player saw them</param>
    /// <param name="Type">of the invisibility</param>
    /// <param name="IsAlone">it was the only one of its entry</param>
    public readonly record struct Revealed(uint Spell, uint Type, bool IsAlone);

    /// <summary>The objects which came into sight together, in the moment in which the player began to detect invisible ones.</summary>
    /// <param name="sniffs">the events</param>
    /// <returns>by the guid</returns>
    public IReadOnlyDictionary<string, Revealed> FindRevealed(IReadOnlyList<SniffEventCollector> sniffs)
    {
        var revealed = new Dictionary<string, Revealed>();
        foreach (var sniff in sniffs)
        {
            if (sniff.PlayerGuid is not { } guid)
                continue;
            var player = guid.ToHexString();
            var events = sniff.Events;
            bool IsNearPlayer(SniffEvent e) => sniff.PlayerTrack.PlaceAt(e.TimeMs) is { } at && ScenePosition.Of(e.Position) is { } place && at.DistanceTo(place) <= NearPlayerYards;
            foreach (var aura in events)
            {
                // (when the player just came to the map everything comes into sight)
                if (aura is not { Type: SniffEventType.AuraApplied, Spell: { } spell } || aura.Guid != player || DetectedBy(spell).ToList() is not [var type, ..]
                    || sniff.Areas.Any(a => Math.Abs(a.TimeMs - aura.TimeMs) <= AtOnceMs))
                    continue;
                var appeared = new List<SniffEvent>();
                for (int i = events.FirstOfPacket(aura.Packet); i < events.Count && events[i].TimeMs <= aura.TimeMs + AtOnceMs; ++i)
                    if (events[i] is { Type: SniffEventType.InRange, Entry: > 0 })
                        appeared.Add(events[i]);
                foreach (var ofEntry in appeared.GroupBy(e => e.Entry).Select(g => g.ToList()))
                    if (ofEntry.Count >= ManyAtOnce || ofEntry.Exists(IsNearPlayer))
                        foreach (var e in ofEntry)
                            revealed.TryAdd(e.Guid!, new Revealed(spell, type, ofEntry.Count == 1));
            }
        }
        return revealed;
    }

    public string Describe(Revealed how, bool isGameObject) =>
        $"It came into sight {(how.IsAlone ? "right next to the player" : "together with others")} in the moment in which the player got {spells.Named(how.Spell)}: it is invisible (type {how.Type}) for everybody else, " +
        (isGameObject ? "and with the spawn alone everybody always sees it. Give its addon row this type of invisibility, where the core has it" : "and the spawn alone does not make it so");
}
