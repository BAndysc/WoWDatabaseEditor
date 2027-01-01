using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>The script of a spell in the database gives a credit.</summary>
/// <param name="Spell">which has the script</param>
/// <param name="Creature">of the credit, 0 = the one which is hit</param>
/// <param name="DelayMs">after the hit</param>
public readonly record struct ScriptedSpellCredit(uint Spell, uint Creature, int DelayMs);

/// <summary>The credits in the sniff which the script of a spell gives already, often some seconds after the hit.</summary>
/// <param name="scripted">of the spells in the scene</param>
/// <param name="objects">all objects of the sniff by the guid</param>
public sealed class SpellScriptCredits(IReadOnlyList<ScriptedSpellCredit> scripted, IReadOnlyDictionary<string, SniffObjectInfo> objects)
{
    /// <summary>The delay in the database can be that much shorter than the one in the sniff.</summary>
    private const int LaterMs = 6000;

    /// <summary>Casts before the scene can give a credit in it.</summary>
    private const int BeforeMs = 15000;

    /// <param name="Script">of the database</param>
    /// <param name="AfterMs">so long after the hit the credit came in the sniff</param>
    public readonly record struct Found(ScriptedSpellCredit Script, long AfterMs);

    /// <param name="provider">null = the core has no such scripts</param>
    /// <param name="events">of the sniff</param>
    /// <param name="fromPacket">the first packet of the scene</param>
    /// <param name="toPacket">the last packet of the scene</param>
    /// <param name="objects">all objects of the sniff by the guid</param>
    public static async Task<SpellScriptCredits> Load(IHitScriptsProvider? provider, IReadOnlyList<SniffEvent> events, int fromPacket, int toPacket, IReadOnlyDictionary<string, SniffObjectInfo> objects)
    {
        if (provider == null || !events.Any(e => e.Type == SniffEventType.QuestKillCredit && e.Packet >= fromPacket && e.Packet <= toPacket))
            return new SpellScriptCredits([], objects);
        var from = events.TimeOfPacket(fromPacket) - BeforeMs;
        HashSet<uint> spells = [.. events.Where(e => e.TimeMs >= from && e.Packet <= toPacket && IsCast(e)).Select(e => e.Spell!.Value)];
        return new SpellScriptCredits(spells.Count == 0 ? [] : await provider.CreditsOf(spells), objects);
    }

    /// <returns>what gives the credit, null = no script of a spell does</returns>
    public Found? Of(SniffEvent credit, IReadOnlyList<SniffEvent> events)
    {
        if (scripted.Count == 0)
            return null;
        Found? found = null;
        for (int i = events.FirstAt(credit.TimeMs - scripted.Max(s => s.DelayMs) - LaterMs); i < events.Count && events[i].TimeMs <= credit.TimeMs; ++i)
            if (events[i] is var cast && IsCast(cast))
                foreach (var script in scripted)
                    if (script.Spell == cast.Spell && credit.TimeMs - cast.TimeMs <= script.DelayMs + LaterMs && (script.Creature != 0 ? script.Creature == credit.Id : Hits(cast, credit.Id)))
                        found = new Found(script, credit.TimeMs - cast.TimeMs);
        return found;
    }

    private static bool IsCast(SniffEvent e) => e is { Type: SniffEventType.SpellCast, Spell: > 0 } && SceneTrigger.IsAimedByOwnPlayer(e);

    private bool Hits(SniffEvent cast, uint? entry) => (cast.Targets ?? []).Prepend(cast.Target).OfType<string>().Any(guid => objects.GetValueOrDefault(guid) is { IsCreature: true } hit && hit.Entry == entry);
}
