using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>A spell which a creature casts only in the moment it dies.</summary>
public sealed class DeathSpell
{
    /// <summary>From the cast to the death which made it.</summary>
    private const int DeathMs = 250;
    /// <summary>Different creatures which cast the same in their death: it comes from the class of the player.</summary>
    private const int FewCreatures = 3;
    /// <summary>So many times it was no accident.</summary>
    private const int ManyDeaths = 3;

    private int others;

    public List<int> Packets { get; } = new();
    public bool OnSelf { get; private set; }
    /// <summary>Not of the creature: many different ones cast it, e.g. what a demon hunter gets from the dead.</summary>
    public bool OfPlayer { get; private set; }
    /// <summary>It comes only with some deaths, so the death doesn't make it: rather it kills the creature, or despawns it.</summary>
    public bool KillsCreature { get; private set; }

    /// <summary>Every cast was in the moment of a death, but too few to tell why: the fight can have ended just then.</summary>
    public bool IsUnclear { get; private set; }

    public static Dictionary<(uint Entry, uint Spell), DeathSpell> Find(IEnumerable<IReadOnlyList<SniffEvent>> sniffs)
    {
        var result = new Dictionary<(uint Entry, uint Spell), DeathSpell>();
        var deathsOfEntry = new Dictionary<uint, int>();
        foreach (var events in sniffs)
        {
            var deaths = events.Where(e => e.Type == SniffEventType.Death && e.Guid != null).ToLookup(e => e.Guid!, e => e.TimeMs);
            foreach (var e in events)
            {
                if (e.Guid == null || e.Entry is not { } entry || !e.IsOfCreature)
                    continue;
                if (e.Type == SniffEventType.Death)
                    deathsOfEntry[entry] = deathsOfEntry.GetValueOrDefault(entry) + 1;
                else if (e is { Type: SniffEventType.SpellCastStart or SniffEventType.SpellCast, Spell: { } spell })
                {
                    if (!result.TryGetValue((entry, spell), out var found))
                        found = result[(entry, spell)] = new DeathSpell();
                    if (deaths[e.Guid].Any(time => Math.Abs(time - e.TimeMs) <= DeathMs))
                    {
                        found.Packets.Add(e.Packet);
                        found.OnSelf = e.Target == e.Guid || e.Target == null && e.Targets is null or { Count: 0 };
                    }
                    else
                        found.others++;
                }
            }
        }

        foreach (var bySpell in result.Where(r => r.Value.others == 0).GroupBy(r => r.Key.Spell).Where(g => g.Count() >= FewCreatures))
            foreach (var (_, death) in bySpell)
                death.OfPlayer = true;
        var ofDeaths = result.Where(r => r.Value.others == 0).ToDictionary(r => r.Key, r => r.Value);
        foreach (var (key, death) in ofDeaths)
        {
            var isInMostDeaths = death.Packets.Count > 1 && death.Packets.Count * 2 >= deathsOfEntry[key.Entry];
            death.KillsCreature = !death.OfPlayer && !isInMostDeaths && death.Packets.Count >= ManyDeaths;
            death.IsUnclear = !death.OfPlayer && !isInMostDeaths && !death.KillsCreature;
        }
        return ofDeaths;
    }
}
