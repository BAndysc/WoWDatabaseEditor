using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>The spells creatures cast in combat with their timers, as a draft of a combat script.</summary>
[AutoRegister]
[SingleInstance]
public class CombatExtractor : ISniffCandidateExtractor
{
    private const int GoodSampleCount = 3;
    /// <summary>Two casts so close are one, on many targets, or a pulse.</summary>
    private const int SameCastMs = 500;
    /// <summary>Every creature dazes a target it hits from behind.</summary>
    public const uint SpellDazed = 1604;

    private readonly ICachedDatabaseProvider database;
    private readonly IDbcSpellService spells;
    private readonly IReadOnlyList<ISniffScriptDraftWriter> writers;

    public CombatExtractor(ICachedDatabaseProvider database, IDbcSpellService spells, IEnumerable<ISniffScriptDraftWriter> writers)
    {
        this.database = database;
        this.spells = spells;
        this.writers = writers.ToList();
    }

    public string Kind => "combat";
    public string Description => "Spells cast in combat with their timers, as a draft for the script tool of the core";

    private sealed class Fight
    {
        public required uint Entry;
        /// <summary>null = it was fighting already when the player came.</summary>
        public long? Start;
        public long End;
        public Dictionary<uint, long> LastCast { get; } = new();
        /// <summary>The casts which were started, and are not done yet.</summary>
        public HashSet<uint> Started { get; } = new();
    }

    private sealed class Casts
    {
        public Dictionary<uint, CombatObservation> Spells { get; } = new();
        public Dictionary<uint, List<int>> Packets { get; } = new();
        public HashSet<string> Units { get; } = new();
        /// <summary>What the player who controls the creature cast.</summary>
        public HashSet<uint> OfPlayer { get; } = new();
        /// <summary>The creatures which a spell was cast on.</summary>
        public Dictionary<uint, HashSet<uint>> Creatures { get; } = new();
        public int Fights;
    }

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        var entries = new Dictionary<uint, Casts>();
        var talk = new CombatTalk();
        var deathSpells = DeathSpell.Find(context.Sniffs.Select(sniff => sniff.Events));
        foreach (var sniff in context.Sniffs)
        {
            var entryOf = sniff.Objects.GroupBy(o => o.Value.Guid).ToDictionary(o => o.Key, o => o.First().Key.Entry);
            var fights = new Dictionary<string, Fight>();
            void End(string guid)
            {
                if (!fights.Remove(guid, out var fight))
                    return;
                foreach (var (spell, last) in fight.LastCast)
                    if (entries[fight.Entry].Spells.TryGetValue(spell, out var seen))
                        seen.LongestWithout = Math.Max(seen.LongestWithout, (int)(fight.End - last));
            }

            Fight Begin(string guid, uint entry, long? start, long now)
            {
                if (!entries.TryGetValue(entry, out var data))
                    data = entries[entry] = new Casts();
                data.Units.Add(guid);
                data.Fights++;
                return fights[guid] = new Fight { Entry = entry, Start = start, End = now };
            }

            foreach (var e in sniff.Events)
            {
                if (e.Guid == null || e.Entry is not { } entry || !e.IsOfCreature ||
                    context.OnlyEntry.HasValue && entry != context.OnlyEntry)
                    continue;
                talk.Add(e);
                if (fights.TryGetValue(e.Guid, out var current))
                    current.End = e.TimeMs;
                if (e.InCombat == true && current == null)
                    current = Begin(e.Guid, entry, null, e.TimeMs);
                switch (e.Type)
                {
                    case SniffEventType.CombatEnter:
                        End(e.Guid);
                        Begin(e.Guid, entry, e.TimeMs, e.TimeMs);
                        break;
                    case SniffEventType.CombatExit or SniffEventType.Death or SniffEventType.Despawn or SniffEventType.OutOfRange:
                        End(e.Guid);
                        break;
                    // the cast bar starts when the script casts, instant casts are only reported when they are done
                    case SniffEventType.SpellCastStart or SniffEventType.SpellCast when e.Spell is { } spell && spell != SpellDazed && !deathSpells.ContainsKey((entry, spell)) && current != null:
                        // an aura or another spell casts them too, a script must not
                        if (e.Triggered == true)
                            break;
                        if (e.ByPlayer == true)
                            entries[entry].OfPlayer.Add(spell);
                        else
                            AddCast(entries[entry], current, e, spell, entryOf);
                        break;
                }
            }
            foreach (var guid in fights.Keys.ToList())
                End(guid);
            talk.EndOfSniff();
        }
        foreach (var entry in talk.Entries)
            entries.TryAdd(entry, new Casts());

        var precedents = writers.Count > 0 ? await writers[0].PrecedentsOf(entries.Values.SelectMany(e => e.Spells.Keys).ToHashSet()) : null;

        foreach (var (entry, data) in entries)
        {
            var casts = data.Spells;
            token.ThrowIfCancellationRequested();
            var triggered = casts.Keys.SelectMany(spells.TriggeredSpells).ToHashSet();
            var credits = casts.Keys.Where(spells.IsNoCombatSpell).ToList();
            foreach (var spell in triggered.Concat(credits))
                casts.Remove(spell);
            // a sniff of a newer client
            var unknown = spells.SpellCount > 0 ? casts.Keys.Where(s => !spells.Exists(s)).ToList() : new List<uint>();
            foreach (var spell in unknown)
                casts.Remove(spell);
            var onDeath = deathSpells.Where(d => d.Key.Entry == entry && !d.Value.OfPlayer && !triggered.Contains(d.Key.Spell) && (spells.SpellCount == 0 || spells.Exists(d.Key.Spell))).ToList();
            var lineNotes = new List<string>();
            var lines = talk.LinesOf(entry, lineNotes);
            if (casts.Count == 0 && onDeath.Count == 0 && lines.Count == 0)
                continue;
            if (database.GetCachedCreatureTemplate(entry) is not { } template)
                continue;
            bool hasScript = !string.IsNullOrEmpty(template.AIName) || !string.IsNullOrEmpty(template.ScriptName);
            if (hasScript && !context.IncludeExisting)
                continue;

            var notes = new List<string> { $"{data.Fights} fights of {data.Units.Count} creatures" };
            var combat = casts.OrderBy(c => c.Value.First.DefaultIfEmpty(int.MaxValue).Min())
                .Select(c => CombatPlanner.Plan(c.Value, precedents?[c.Key].Where(p => p.Entry != entry).ToList() ?? new(), notes, spells.Named(c.Key)))
                .Concat(onDeath.Select(d => new CombatSpell
                {
                    Spell = d.Key.Spell, Cast = CombatCast.Death, Target = d.Value.OnSelf || spells.IsAroundCaster(d.Key.Spell) ? CombatTarget.Self : CombatTarget.Victim
                })).ToList();
            if (credits.Count > 0)
                notes.Add($"Left out, no part of the fight: {string.Join(", ", credits.Select(s => spells.Named(s)))}");
            if (data.OfPlayer.Count > 0)
                notes.Add($"Left out, cast by the player who controls it: {string.Join(", ", data.OfPlayer.Select(s => spells.Named(s)))}");
            foreach (var (spell, creatures) in data.Creatures.Where(c => casts.ContainsKey(c.Key)))
                notes.Add($"{spells.Named(spell)}: cast on {string.Join(", ", creatures.Take(5).Select(c => $"{database.GetCachedCreatureTemplate(c)!.Name} ({c})"))}");
            foreach (var (spell, samples) in casts.Where(c => c.Value.First.Count + c.Value.Repeat.Count < GoodSampleCount))
                notes.Add($"{spells.Named(spell)}: only {samples.First.Count + samples.Repeat.Count} timing(s) seen, the times are wider than that");
            if (combat.Count > 0)
                notes.Add("What made the creature cast is a guess: check the event, the health and the target of every spell");
            notes.AddRange(lineNotes);
            foreach (var (key, death) in onDeath)
                notes.Add($"{spells.Named(key.Spell)}: cast in {death.Packets.Count} deaths");
            if (unknown.Count > 0)
                notes.Add($"Left out, the client has no such spells: {string.Join(", ", unknown)}");
            if (hasScript)
                notes.Add("The creature has a script already: merge, the tool replaces the whole script");

            if (context.PlayerSummons.NoteOf(entry, out var ofClass) is { } summon)
                notes.Insert(0, summon);

            var does = casts.Keys.Concat(onDeath.Select(d => d.Key.Spell)).Select(s => spells.Named(s)).ToList();
            var title = new List<string>();
            if (does.Count > 0)
                title.Add($"casts {string.Join(", ", does)}");
            if (lines.Any(l => l.Line.Text != null))
                title.Add($"speaks in fights: \"{lines[0].Line.Text}\"");
            if (lines.Any(l => l.When == CombatCast.LowHealth))
                title.Add("runs for help");
            result.Add(new SniffCandidate
            {
                Id = $"combat:{entry}", Kind = Kind, Entry = entry, SniffGuids = data.Units.Take(20).ToList(), Notes = notes,
                Packets = casts.Keys.SelectMany(s => data.Packets[s]).Concat(onDeath.SelectMany(d => d.Value.Packets)).Order().Take(5).ToList(),
                Confidence = !ofClass && casts.Count > 0 && casts.Values.All(s => s.First.Count >= GoodSampleCount) ? ExtractionConfidence.Medium : ExtractionConfidence.Low,
                Title = $"{template.Name} ({entry}): {string.Join("; ", title)}",
                Details = casts.Select(c => new
                {
                    spell = c.Key, name = spells.GetName(c.Key), firstMs = c.Value.First.Order().Take(20).ToList(),
                    repeatMs = c.Value.Repeat.Order().Take(20).ToList(), onSelf = c.Value.OnSelf, onOthers = c.Value.OnOthers,
                    healthPct = c.Value.Health.Order().Take(20).ToList(), longestWithoutMs = c.Value.LongestWithout
                }).ToList(),
                Drafts = writers.Count > 0 ? await writers[0].Combat(entry, combat, lines, notes) : Array.Empty<SniffScriptDraft>()
            });
        }
    }

    private void AddCast(Casts data, Fight fight, SniffEvent e, uint spell, Dictionary<string, uint> entryOf)
    {
        // a cast with a cast bar comes twice, at its start and when it is done. So does one which waits for the next swing
        if (e.Type == SniffEventType.SpellCastStart)
            fight.Started.Add(spell);
        else if (fight.Started.Remove(spell))
            return;
        if (!data.Spells.TryGetValue(spell, out var samples))
        {
            samples = data.Spells[spell] = new CombatObservation
            {
                Spell = spell, IsHeal = spells.IsHeal(spell), IsForFriends = spells.IsForFriends(spell), IsAroundCaster = spells.IsAroundCaster(spell), IsShot = spells.IsShot(spell),
                DurationMs = spells.GetSpellDuration(spell) is { TotalMilliseconds: > 0 and < int.MaxValue } duration ? (int)duration.TotalMilliseconds : 0
            };
            data.Packets[spell] = new();
        }
        if (fight.LastCast.TryGetValue(spell, out var last))
        {
            if (e.TimeMs - last < SameCastMs)
                return;
            samples.Repeat.Add((int)(e.TimeMs - last));
        }
        else if (fight.Start is { } start)
            samples.First.Add((int)(e.TimeMs - start));
        fight.LastCast[spell] = e.TimeMs;
        data.Packets[spell].Add(e.Packet);
        if (e.HealthPct is { } health)
            samples.Health.Add(health);
        if (e.Target == null ? e.Targets is { Count: 1 } targets && targets[0] == e.Guid : e.Target == e.Guid)
            samples.OnSelf++;
        else
        {
            samples.OnOthers++;
            foreach (var target in e.Target != null ? new[] { e.Target } : e.Targets?.ToArray() ?? Array.Empty<string>())
                if (target != e.Guid && entryOf.TryGetValue(target, out var creature) && database.GetCachedCreatureTemplate(creature) != null)
                {
                    if (!data.Creatures.TryGetValue(spell, out var creatures))
                        creatures = data.Creatures[spell] = new();
                    creatures.Add(creature);
                }
        }
    }
}
