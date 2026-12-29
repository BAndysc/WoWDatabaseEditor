using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.Module.Attributes;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <summary>In dungeons the cores replace a spell by the one of the difficulty on their own: scripts cast the normal one, and the sniff shows the other.</summary>
[AutoRegister]
[SingleInstance]
public class SpellsOfDifficulties(IDatabaseProvider database, IDbcSpellService spells)
{
    /// <summary>Puts the normal spells in the place of the others.</summary>
    /// <param name="sniff">all of its events</param>
    public async Task UseNormal(SniffEventCollector sniff)
    {
        var normal = NormalOf([.. spells.SpellDifficulties, .. await database.GetSpellDifficultiesAsync()]);
        if (normal.Count > 0)
            foreach (var e in sniff.Events)
                if (e is { Spell: { } spell, Map: not null } && normal.TryGetValue(spell, out var known) && sniff.IsInDungeon(e))
                    (e.Spell, e.SpellOfDifficulty) = (known, spell);
    }

    /// <param name="difficulties">the later ones win, like the rows of the world database on the server</param>
    /// <returns>the normal spells by the ones of the other difficulties</returns>
    internal static Dictionary<uint, uint> NormalOf(IEnumerable<SpellDifficulty> difficulties)
    {
        var result = new Dictionary<uint, uint>();
        // (the cores leave out the ones without the first two)
        foreach (var spell in difficulties.Where(d => d is { Normal: > 0, Heroic: > 0 }))
            foreach (var other in (uint[])[spell.Heroic, spell.HeroicOf10, spell.HeroicOf25])
                if (other > 0 && other != spell.Normal)
                    result[other] = spell.Normal;
        return result;
    }
}
