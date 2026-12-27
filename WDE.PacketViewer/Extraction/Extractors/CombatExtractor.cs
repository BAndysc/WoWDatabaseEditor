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
    /// <summary>Every creature dazes a target it hits from behind.</summary>
    private const uint SpellDazed = 1604;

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

    private sealed class Samples
    {
        public List<int> First { get; } = new();
        public List<int> Repeat { get; } = new();
        public int OnSelf;
        public int OnOther;
        public List<int> Packets { get; } = new();
    }

    private sealed class Fight
    {
        public long Start;
        public Dictionary<uint, long> LastCast { get; } = new();
    }

    public Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        var entries = new Dictionary<uint, (Dictionary<uint, Samples> spells, HashSet<string> units, int[] fights)>();
        var deathSpells = DeathSpell.Find(context.Sniffs.Select(sniff => sniff.Events));
        foreach (var sniff in context.Sniffs)
        {
            var fights = new Dictionary<string, Fight>();
            foreach (var e in sniff.Events)
            {
                if (e.Guid == null || e.Entry is not { } entry || e.ObjectType is not ("Creature" or "Vehicle") ||
                    context.OnlyEntry.HasValue && entry != context.OnlyEntry)
                    continue;
                switch (e.Type)
                {
                    case "combat_enter":
                        fights[e.Guid] = new Fight { Start = e.TimeMs };
                        if (!entries.TryGetValue(entry, out var data))
                            data = entries[entry] = (new(), new(), new int[1]);
                        data.units.Add(e.Guid);
                        data.fights[0]++;
                        break;
                    case "combat_exit" or "death" or "despawn" or "out_of_range":
                        fights.Remove(e.Guid);
                        break;
                    // the cast bar starts when the script casts, instant casts are only reported when they are done
                    case "spell_cast_start" or "spell_cast" when e.Spell is { } spell && spell != SpellDazed && !deathSpells.ContainsKey((entry, spell)) && fights.TryGetValue(e.Guid, out var fight):
                        AddCast(entries[entry].spells, fight, e, spell);
                        break;
                }
            }
        }

        foreach (var (entry, (casts, units, fights)) in entries)
        {
            token.ThrowIfCancellationRequested();
            var triggered = casts.Keys.SelectMany(spells.TriggeredSpells).ToHashSet();
            foreach (var spell in triggered)
                casts.Remove(spell);
            // a sniff of a newer client
            var unknown = spells.SpellCount > 0 ? casts.Keys.Where(s => !spells.Exists(s)).ToList() : new List<uint>();
            foreach (var spell in unknown)
                casts.Remove(spell);
            var onDeath = deathSpells.Where(d => d.Key.Entry == entry && !d.Value.OfPlayer && !triggered.Contains(d.Key.Spell) && (spells.SpellCount == 0 || spells.Exists(d.Key.Spell))).ToList();
            if (casts.Count == 0 && onDeath.Count == 0)
                continue;
            if (database.GetCachedCreatureTemplate(entry) is not { } template)
                continue;
            bool hasScript = !string.IsNullOrEmpty(template.AIName) || !string.IsNullOrEmpty(template.ScriptName);
            if (hasScript && !context.IncludeExisting)
                continue;

            var combat = casts.OrderBy(c => c.Value.First.DefaultIfEmpty(int.MaxValue).Min()).Select(c => new CombatSpell
            {
                Spell = c.Key, OnSelf = c.Value.OnSelf > c.Value.OnOther || IsSelfOnly(c.Key),
                FirstMin = Round(c.Value.First.Min(), false), FirstMax = Round(c.Value.First.Max(), true),
                RepeatMin = c.Value.Repeat.Count > 0 ? Round(c.Value.Repeat.Min(), false) : 0,
                RepeatMax = c.Value.Repeat.Count > 0 ? Round(c.Value.Repeat.Max(), true) : 0
            }).Concat(onDeath.Select(d => new CombatSpell
            {
                Spell = d.Key.Spell, OnSelf = d.Value.OnSelf || IsSelfOnly(d.Key.Spell), IsOnDeath = true, FirstMin = 0, FirstMax = 0, RepeatMin = 0, RepeatMax = 0
            })).ToList();

            var notes = new List<string> { $"{fights[0]} fights of {units.Count} creatures" };
            foreach (var (spell, samples) in casts.Where(c => c.Value.First.Count + c.Value.Repeat.Count < GoodSampleCount))
                notes.Add($"{spell} {spells.GetName(spell)}: only {samples.First.Count + samples.Repeat.Count} timing(s), widen the range");
            notes.Add("Health conditions can't be seen here: a spell cast late or once can be a 'health below' event. Check the target of every spell");
            foreach (var (key, death) in onDeath)
                notes.Add($"{key.Spell} {spells.GetName(key.Spell)}: cast in {death.Packets.Count} deaths");
            if (unknown.Count > 0)
                notes.Add($"Left out, the client has no such spells: {string.Join(", ", unknown)}");
            if (hasScript)
                notes.Add("The creature has a script already: merge, the tool replaces the whole script");

            if (context.PlayerSummons.NoteOf(entry, out var ofClass) is { } summon)
                notes.Insert(0, summon);

            result.Add(new SniffCandidate
            {
                Id = $"combat:{entry}", Kind = Kind, Entry = entry, SniffGuids = units.Take(20).ToList(), Notes = notes,
                Packets = casts.Values.SelectMany(s => s.Packets).Concat(onDeath.SelectMany(d => d.Value.Packets)).Order().Take(5).ToList(),
                Confidence = !ofClass && casts.Values.All(s => s.First.Count >= GoodSampleCount) ? ExtractionConfidence.Medium : ExtractionConfidence.Low,
                Title = $"{template.Name} ({entry}): casts {string.Join(", ", casts.Keys.Concat(onDeath.Select(d => d.Key.Spell)).Select(s => $"{s} {spells.GetName(s)}"))}",
                Details = casts.Select(c => new
                {
                    spell = c.Key, name = spells.GetName(c.Key), firstMs = c.Value.First.Order().Take(20).ToList(),
                    repeatMs = c.Value.Repeat.Order().Take(20).ToList(), onSelf = c.Value.OnSelf, onOthers = c.Value.OnOther
                }).ToList(),
                Draft = writers.Count > 0 ? writers[0].Combat(entry, combat) : null
            });
        }
        return Task.CompletedTask;
    }

    private void AddCast(Dictionary<uint, Samples> casts, Fight fight, SniffEvent e, uint spell)
    {
        // a cast with a cast bar comes twice: at its start and when it is done
        if (e.Type == "spell_cast" && fight.LastCast.TryGetValue(spell, out var started) &&
            spells.GetSpellCastingTime(spell) is { } castTime && castTime > TimeSpan.Zero && e.TimeMs - started <= castTime.TotalMilliseconds + 500)
            return;
        if (!casts.TryGetValue(spell, out var samples))
            samples = casts[spell] = new Samples();
        if (fight.LastCast.TryGetValue(spell, out var last))
        {
            // the same cast on many targets, or a pulse
            if (e.TimeMs - last < 500)
                return;
            samples.Repeat.Add((int)(e.TimeMs - last));
        }
        else
            samples.First.Add((int)(e.TimeMs - fight.Start));
        fight.LastCast[spell] = e.TimeMs;
        samples.Packets.Add(e.Packet);
        if (e.Target == null ? e.Targets is { Count: 1 } targets && targets[0] == e.Guid : e.Target == e.Guid)
            samples.OnSelf++;
        else
            samples.OnOther++;
    }

    private bool IsSelfOnly(uint spell)
    {
        if (!spells.Exists(spell))
            return false;
        var count = spells.GetSpellEffectsCount(spell);
        for (int i = 0; i < count; ++i)
            if (spells.GetSpellEffectTargetType(spell, i).a is not (SpellTarget.NoTarget or SpellTarget.UnitCaster))
                return false;
        return count > 0;
    }

    private static int Round(int ms, bool up) => (up ? (ms + 499) / 500 : ms / 500) * 500;
}
