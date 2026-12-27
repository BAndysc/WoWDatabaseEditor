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
    /// <summary>A fight which began so shortly before: the creature can have cast because of its enemy.</summary>
    private const int OpeningMs = 500;

    private int others;
    private bool isAlwaysTriggered = true;
    /// <summary>How many of the casts are on somebody else, closer to the beginning of the fight than to the death.</summary>
    private int openings;
    /// <summary>The creatures in whose death it was cast.</summary>
    private readonly HashSet<string> dead = new();

    /// <summary>In so many deaths it was cast, at least once.</summary>
    public int Deaths => dead.Count;

    public List<int> Packets { get; } = new();
    public bool OnSelf { get; private set; }
    /// <summary>Not of the creature: many different ones cast it, e.g. what a demon hunter gets from the dead.</summary>
    public bool OfPlayer { get; private set; }
    /// <summary>It comes only with some deaths, so the death doesn't make it: rather it kills the creature, or despawns it.</summary>
    public bool KillsCreature { get; private set; }

    /// <summary>Every cast was in the moment of a death, but nothing tells why: they are too few, or the fight had just begun, too.</summary>
    public bool IsUnclear { get; private set; }

    public static Dictionary<(uint Entry, uint Spell), DeathSpell> Find(IEnumerable<IReadOnlyList<SniffEvent>> sniffs, Func<uint, bool> isSuicide)
    {
        var result = new Dictionary<(uint Entry, uint Spell), DeathSpell>();
        var deathsOfEntry = new Dictionary<uint, int>();
        foreach (var events in sniffs)
        {
            var deaths = events.Where(e => e.Type == SniffEventType.Death && e.Guid != null).ToLookup(e => e.Guid!, e => e.TimeMs);
            var reactions = new Dictionary<string, long>();
            foreach (var e in events)
            {
                if (e.Guid == null || e.Entry is not { } entry || !e.IsOfCreature)
                    continue;
                if (e.Type == SniffEventType.Death)
                    deathsOfEntry[entry] = deathsOfEntry.GetValueOrDefault(entry) + 1;
                else if (e.Type is SniffEventType.AiReaction or SniffEventType.CombatEnter)
                    reactions[e.Guid] = e.TimeMs;
                else if (e is { Type: SniffEventType.SpellCastStart or SniffEventType.SpellCast, Spell: { } spell })
                {
                    if (!result.TryGetValue((entry, spell), out var found))
                        found = result[(entry, spell)] = new DeathSpell();
                    // the dead have no cast bar
                    if (e.CastTimeMs is not > 0 && deaths[e.Guid].Select(time => Math.Abs(time - e.TimeMs)).DefaultIfEmpty(long.MaxValue).Min() is <= DeathMs and var toDeath)
                    {
                        found.Packets.Add(e.Packet);
                        if (e.Target != null && e.Target != e.Guid && reactions.TryGetValue(e.Guid, out var reaction) && e.TimeMs - reaction <= OpeningMs && e.TimeMs - reaction < toDeath)
                            found.openings++;
                        found.dead.Add(e.Guid);
                        found.isAlwaysTriggered &= e.Triggered == true;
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
            if (!death.OfPlayer && death.openings == death.Packets.Count)
            {
                death.IsUnclear = true;
                continue;
            }
            var isInMostDeaths = death.Deaths > 1 && death.Deaths * 2 >= deathsOfEntry[key.Entry];
            death.KillsCreature = !death.OfPlayer && !isInMostDeaths && death.Deaths >= ManyDeaths;
            death.IsUnclear = !death.OfPlayer && !isInMostDeaths && !death.KillsCreature;
        }
        // it kills itself: the spells which come only with that belong to the same event, and not to a death
        foreach (var (key, suicide) in ofDeaths.Where(d => !d.Value.OfPlayer && isSuicide(d.Key.Spell)).ToList())
            foreach (var (other, death) in ofDeaths.Where(d => d.Key.Entry == key.Entry && d.Value.dead.IsSubsetOf(suicide.dead)).ToList())
            {
                (death.KillsCreature, death.IsUnclear) = (true, false);
                // another spell of the event casts them
                if (death.isAlwaysTriggered && other != key)
                    ofDeaths.Remove(other);
            }
        return ofDeaths;
    }
}
