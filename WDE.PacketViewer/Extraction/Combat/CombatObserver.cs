using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Combat;

public readonly record struct FightCast(uint Spell, long TimeMs, int Packet, float? HealthPct, bool OnSelf);

/// <summary>One fight of one creature, as far as the player saw it.</summary>
public sealed class Fight
{
    public required string Guid { get; init; }
    public required int FirstPacket { get; init; }
    /// <summary>null = it was fighting already when the player came.</summary>
    public required long? StartMs { get; init; }
    public long EndMs { get; set; }
    public List<FightCast> Casts { get; } = new();
}

/// <summary>What the creatures of one entry did in their fights.</summary>
public sealed class CombatRecord
{
    public required uint Entry { get; init; }
    public List<Fight> Fights { get; } = new();
    public HashSet<string> Units { get; } = new();
    public int Deaths { get; internal set; }
    /// <summary>All its lines, with how many times it said them.</summary>
    public Dictionary<string, int> Said { get; } = new();
    /// <summary>What a script can cast in a fight.</summary>
    public IReadOnlyDictionary<uint, CombatObservation> Spells { get; internal set; } = new Dictionary<uint, CombatObservation>();
    /// <summary>What it casts in the moment of its death.</summary>
    public IReadOnlyDictionary<uint, DeathSpell> DeathSpells { get; internal set; } = new Dictionary<uint, DeathSpell>();
    public IReadOnlyList<CombatLine> Lines { get; internal set; } = [];
    public IReadOnlyList<string> LineNotes { get; internal set; } = [];
    /// <summary>What the player who controls the creature cast.</summary>
    public HashSet<uint> CastByPlayer { get; } = new();
    /// <summary>Credits of quests and such: no part of the fight.</summary>
    public IReadOnlyList<uint> NoCombatSpells { get; internal set; } = [];
    /// <summary>The spells which the client doesn't have, the sniff is of a newer one.</summary>
    public IReadOnlyList<uint> UnknownSpells { get; internal set; } = [];
    /// <summary>The creatures which a spell was cast on.</summary>
    public Dictionary<uint, HashSet<uint>> TargetEntries { get; } = new();

    public IEnumerable<int> PacketsOf(uint spell) => Fights.SelectMany(f => f.Casts).Where(c => c.Spell == spell).Select(c => c.Packet);
}

/// <summary>Finds the fights of the creatures and what they do in them.</summary>
public sealed class CombatObserver
{
    /// <summary>Two casts so close are one, on many targets, or a pulse.</summary>
    private const int SameCastMs = 500;
    /// <summary>Every creature dazes a target it hits from behind.</summary>
    public const uint SpellDazed = 1604;

    private readonly ICachedDatabaseProvider database;
    private readonly IDbcSpellService spells;

    public CombatObserver(ICachedDatabaseProvider database, IDbcSpellService spells)
    {
        this.database = database;
        this.spells = spells;
    }

    /// <summary>All creatures which fought, spoke or died.</summary>
    public IReadOnlyList<CombatRecord> Observe(IReadOnlyList<SniffEventCollector> sniffs, uint? onlyEntry, CancellationToken token)
    {
        var records = new Dictionary<uint, CombatRecord>();
        var talk = new CombatTalk();
        var deathSpells = DeathSpell.Find(sniffs.Select(sniff => sniff.Events));
        foreach (var sniff in sniffs)
        {
            token.ThrowIfCancellationRequested();
            Record(sniff, onlyEntry, deathSpells, talk, records);
            talk.EndOfSniff();
        }
        foreach (var record in records.Values)
        {
            token.ThrowIfCancellationRequested();
            Summarize(record, deathSpells, talk);
        }
        return records.Values.ToList();
    }

    private void Record(SniffEventCollector sniff, uint? onlyEntry, IReadOnlyDictionary<(uint Entry, uint Spell), DeathSpell> deathSpells, CombatTalk talk, Dictionary<uint, CombatRecord> records)
    {
        var entryOf = sniff.Objects.GroupBy(o => o.Value.Guid).ToDictionary(o => o.Key, o => o.First().Key.Entry);
        var current = new Dictionary<string, Fight>();
        // the casts with a cast bar which are not done yet
        var started = new HashSet<(string guid, uint spell)>();

        CombatRecord RecordOf(uint entry) => records.TryGetValue(entry, out var record) ? record : records[entry] = new CombatRecord { Entry = entry };

        Fight Begin(string guid, uint entry, SniffEvent e, long? start)
        {
            var record = RecordOf(entry);
            started.RemoveWhere(s => s.guid == guid);
            record.Units.Add(guid);
            var fight = current[guid] = new Fight { Guid = guid, FirstPacket = e.Packet, StartMs = start, EndMs = e.TimeMs };
            record.Fights.Add(fight);
            return fight;
        }

        foreach (var e in sniff.Events)
        {
            if (e.Guid == null || e.Entry is not { } entry || !e.IsOfCreature || onlyEntry.HasValue && entry != onlyEntry)
                continue;
            talk.Add(e);
            if (current.TryGetValue(e.Guid, out var fight))
                fight.EndMs = e.TimeMs;
            else if (e.InCombat == true)
                fight = Begin(e.Guid, entry, e, null);
            if (e.Type == SniffEventType.Death)
                RecordOf(entry).Deaths++;
            switch (e.Type)
            {
                case SniffEventType.Chat when !string.IsNullOrEmpty(e.Text):
                    var said = RecordOf(entry).Said;
                    said[e.Text] = said.GetValueOrDefault(e.Text) + 1;
                    break;
                case SniffEventType.CombatEnter:
                    Begin(e.Guid, entry, e, e.TimeMs);
                    break;
                case SniffEventType.CombatExit or SniffEventType.Death or SniffEventType.Despawn or SniffEventType.OutOfRange:
                    current.Remove(e.Guid);
                    break;
                // an aura or another spell casts them too, a script must not
                case SniffEventType.SpellCastStart or SniffEventType.SpellCast when fight != null && e.Spell is { } spell and not SpellDazed && e.Triggered != true && !deathSpells.ContainsKey((entry, spell)):
                    if (e.ByPlayer == true)
                        records[entry].CastByPlayer.Add(spell);
                    // a cast with a cast bar comes twice, at its start and when it is done. So does one which waits for the next swing
                    else if (e.Type == SniffEventType.SpellCastStart)
                    {
                        started.Add((e.Guid, spell));
                        AddCast(records[entry], fight, e, spell, entryOf);
                    }
                    else if (!started.Remove((e.Guid, spell)))
                        AddCast(records[entry], fight, e, spell, entryOf);
                    break;
            }
        }
    }

    private void AddCast(CombatRecord record, Fight fight, SniffEvent e, uint spell, IReadOnlyDictionary<string, uint> entryOf)
    {
        for (int i = fight.Casts.Count - 1; i >= 0 && e.TimeMs - fight.Casts[i].TimeMs < SameCastMs; --i)
            if (fight.Casts[i].Spell == spell)
                return;
        var onSelf = e.Target == null ? e.Targets is { Count: 1 } targets && targets[0] == e.Guid : e.Target == e.Guid;
        fight.Casts.Add(new FightCast(spell, e.TimeMs, e.Packet, e.HealthPct, onSelf));
        if (onSelf)
            return;
        foreach (var target in e.Target != null ? [e.Target] : e.Targets ?? [])
            if (target != e.Guid && entryOf.TryGetValue(target, out var creature) && database.GetCachedCreatureTemplate(creature) != null)
            {
                if (!record.TargetEntries.TryGetValue(spell, out var creatures))
                    creatures = record.TargetEntries[spell] = new();
                creatures.Add(creature);
            }
    }

    private void Summarize(CombatRecord record, IReadOnlyDictionary<(uint Entry, uint Spell), DeathSpell> deathSpells, CombatTalk talk)
    {
        var cast = record.Fights.SelectMany(f => f.Casts).Select(c => c.Spell).ToHashSet();
        var triggered = cast.SelectMany(spells.TriggeredSpells).ToHashSet();
        record.NoCombatSpells = cast.Where(spells.IsNoCombatSpell).ToList();
        cast.ExceptWith(triggered);
        cast.ExceptWith(record.NoCombatSpells);
        record.UnknownSpells = spells.SpellCount > 0 ? cast.Where(s => !spells.Exists(s)).ToList() : [];
        cast.ExceptWith(record.UnknownSpells);
        record.Spells = cast.ToDictionary(spell => spell, spell => Observe(record.Fights, spell));
        record.DeathSpells = deathSpells
            .Where(d => d.Key.Entry == record.Entry && !d.Value.OfPlayer && !triggered.Contains(d.Key.Spell) && (spells.SpellCount == 0 || spells.Exists(d.Key.Spell)))
            .ToDictionary(d => d.Key.Spell, d => d.Value);
        var notes = new List<string>();
        record.Lines = talk.LinesOf(record.Entry, notes);
        record.LineNotes = notes;
    }

    private CombatObservation Observe(IReadOnlyList<Fight> fights, uint spell)
    {
        var seen = new CombatObservation
        {
            Spell = spell, IsHeal = spells.IsHeal(spell), IsForFriends = spells.IsForFriends(spell), IsAroundCaster = spells.IsAroundCaster(spell), IsShot = spells.IsShot(spell),
            DurationMs = spells.GetSpellDuration(spell) is { TotalMilliseconds: > 0 and < int.MaxValue } duration ? (int)duration.TotalMilliseconds : 0
        };
        foreach (var fight in fights)
        {
            long? last = null;
            foreach (var cast in fight.Casts)
            {
                if (cast.Spell != spell)
                    continue;
                if (last is { } before)
                    seen.Repeat.Add((int)(cast.TimeMs - before));
                else if (fight.StartMs is { } start)
                    seen.First.Add((int)(cast.TimeMs - start));
                last = cast.TimeMs;
                if (cast.HealthPct is { } health)
                    seen.Health.Add(health);
                if (cast.OnSelf)
                    seen.OnSelf++;
                else
                    seen.OnOthers++;
            }
            if (last is { } end)
                seen.LongestWithout = Math.Max(seen.LongestWithout, (int)(fight.EndMs - end));
        }
        return seen;
    }
}
