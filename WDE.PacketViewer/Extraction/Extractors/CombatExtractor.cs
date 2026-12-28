using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Movement;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>The spells creatures cast in combat with their timers, as a draft of a combat script.</summary>
[AutoRegister]
[SingleInstance]
public class CombatExtractor : ISniffCandidateExtractor
{
    private const int GoodSampleCount = 3;

    private readonly ICachedDatabaseProvider database;
    private readonly IDbcSpellService spells;
    private readonly IReadOnlyList<ISniffScriptDraftWriter> writers;
    private readonly CombatObserver observer;

    public CombatExtractor(ICachedDatabaseProvider database, IDbcSpellService spells, IEnumerable<ISniffScriptDraftWriter> writers)
    {
        this.database = database;
        this.spells = spells;
        this.writers = writers.ToList();
        observer = new CombatObserver(database, spells);
    }

    public string Kind => "combat";
    public string Description => "Spells cast in combat with their timers, as a draft for the script tool of the core";

    /// <summary>What was seen of one spell, for the reader of the suggestion.</summary>
    public sealed record SeenSpell(uint Spell, string Name, IReadOnlyList<int> FirstMs, IReadOnlyList<int> RepeatMs, int OnSelf, int OnOthers, IReadOnlyList<float> HealthPct, int LongestWithoutMs)
    {
        private const int Samples = 20;

        public static SeenSpell Of(CombatObservation seen, string name) => new(seen.Spell, name, seen.First.Order().Take(Samples).ToList(), seen.Repeat.Order().Take(Samples).ToList(),
            seen.OnSelf, seen.OnOthers, seen.Health.Order().Take(Samples).ToList(), seen.LongestWithout);
    }

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        var records = context.CombatRecordsOf(observer, token);
        var precedents = writers.Count > 0 ? await writers[0]
            .PrecedentsOf(records.SelectMany(r => r.Spells.Keys.Concat(r.DeathSpells.Because(DeathSpellReason.OfMany).Select(d => d.Spell))).ToHashSet()) : null;

        foreach (var record in records)
        {
            token.ThrowIfCancellationRequested();
            var (entry, casts) = (record.Entry, record.Spells);
            // what many creatures cast when they die can come from the player, but not when a script does it, too
            var ofMany = record.UsualSpellsOfMany.ToLookup(d => precedents?[d.Spell].Any(p => p.Entry != entry && p.Cast.Cast == CombatCast.Death) == true);
            var deathSpells = record.DeathSpells.Because(DeathSpellReason.Death).Concat(ofMany[true]).ToList();
            var auras = (await database.GetCreatureTemplateAddon(entry)).AuraSpells();
            var spawnSpells = record.SpawnSpells.Values.Where(s => s.Kind == SpawnSpellKind.Script && !auras.Contains(s.Spell)).Select(s => s.Spell).ToList();
            if (casts.Count == 0 && deathSpells.Count == 0 && spawnSpells.Count == 0 && record.Lines.Count == 0)
                continue;
            if (database.GetCachedCreatureTemplate(entry) is not { } template)
                continue;
            bool hasScript = !string.IsNullOrEmpty(template.AIName) || !string.IsNullOrEmpty(template.ScriptName);
            if (hasScript && !context.IncludeExisting)
                continue;

            var isEverywhere = OnlyIn(record.Modes) == DungeonModes.None ? [] : spells.WithoutNamesake(casts.Keys.ToList());
            isEverywhere.UnionWith(casts.Keys.Where(spell => precedents?[spell].Any(p => p.Cast.OnlyIn == DungeonModes.None || p.Cast.OnlyIn.HasFlag(DungeonModes.Normal)) == true));

            var notes = new List<string> { $"{record.Fights.Count} fights of {record.Units.Count} creatures" };
            var combat = casts.OrderBy(c => c.Value.First.DefaultIfEmpty(int.MaxValue).Min())
                .SelectMany(c => CombatPlanner.PlanAll(c.Value, precedents?[c.Key].Where(p => p.Entry != entry).ToList() ?? new(), notes, spells.Named(c.Key))
                    .Select(plan => plan with { Lines = record.SpellLines.OfSpells[c.Key].ToList(),
                        Later = record.SpellLines.Before is { } before && before.Spell == c.Key ? new LaterLine(before.After, before.Line) : null,
                        OnlyIn = isEverywhere.Contains(c.Key) ? DungeonModes.None : OnlyIn(record.ModesOf(c.Key)) }))
                .Concat(deathSpells.Select(d => new CombatSpell
                {
                    Spell = d.Spell, Cast = CombatCast.Death, Target = d.OnSelf || spells.IsAroundCaster(d.Spell) ? CombatTarget.Self : CombatTarget.Victim,
                    Chance = d.ChanceIn(record.Deaths), OnCreature = OnlyCreatureOf(record, d)
                }))
                .Concat(spawnSpells.Select(s => new CombatSpell { Spell = s, Cast = CombatCast.Spawn, Target = CombatTarget.Self })).ToList();
            AddNotes(record, combat, notes);
            foreach (var spell in record.SpawnSpells.Values)
                notes.Add(spell.Describe(record, spells.Named(spell.Spell)) + (auras.Contains(spell.Spell) ? "creature_template_addon has the aura already"
                    : spell.Kind switch
                    {
                        SpawnSpellKind.Script => "the draft has an event of the spawn",
                        SpawnSpellKind.Aura => SpawnSpell.Aura,
                        _ => SpawnSpell.Unclear
                    }));
            foreach (var death in ofMany[true])
                notes.Add($"{spells.Named(death.Spell)}: cast in {death.Deaths} of {record.Deaths} deaths. Other creatures cast it, too, and scripts of the database do it when they die");
            foreach (var death in ofMany[false])
                notes.Add($"Left out: {spells.Named(death.Spell)} was cast in {death.Deaths} of {record.Deaths} deaths (packet {death.Packets[0]}), " +
                    "but also in the deaths of other creatures: from the class of the player, or all of them have it in their scripts");
            if (hasScript)
                notes.Add($"The creature has a script already: {SniffCandidate.MergeHint}");
            if (context.PlayerSummons.NoteOf(entry, out var ofClass) is { } summon)
                notes.Insert(0, summon);

            result.Add(new SniffCandidate
            {
                Id = $"combat:{entry}", Kind = Kind, Entry = entry, SniffGuids = record.Units.Take(SniffCandidate.MaxGuids).ToList(), Notes = notes,
                Packets = casts.Keys.SelectMany(record.PacketsOf).Concat(deathSpells.SelectMany(d => d.Packets)).Order().Take(SniffCandidate.MaxPackets).ToList(),
                Confidence = !ofClass && casts.Count > 0 && casts.Values.All(s => s.First.Count >= GoodSampleCount) ? ExtractionConfidence.Medium : ExtractionConfidence.Low,
                Title = $"{template.Name} ({entry}): {string.Join("; ", WhatItDoes(record, spawnSpells))}",
                Details = casts.Select(c => SeenSpell.Of(c.Value, spells.GetName(c.Key))).ToList(),
                Drafts = writers.Count > 0 ? await writers[0].Combat(entry, combat, record.Lines, notes) : []
            });
        }
    }

    private const int SureTargets = 3;

    /// <returns>the creature which it cast the spell on in all of its deaths, null = it can be the one who killed it</returns>
    private uint? OnlyCreatureOf(CombatRecord record, DeathSpell death) =>
        death.IsNeverOnSelf && death.Deaths >= SureTargets && !spells.IsAroundCaster(death.Spell) && !record.DeathSpellsOnEnemy.Contains(death.Spell) &&
        record.TargetEntries.TryGetValue(death.Spell, out var creatures) && creatures.Count == 1 ? creatures.First() : null;

    private IEnumerable<string> WhatItDoes(CombatRecord record, IEnumerable<uint> spawnSpells)
    {
        var casts = record.Spells.Keys.Concat(spawnSpells)
            .Concat(record.DeathSpells.Because(DeathSpellReason.Death).Select(d => d.Spell)).Select(s => spells.Named(s)).ToList();
        if (casts.Count > 0)
            yield return $"casts {string.Join(", ", casts)}";
        if (record.Lines.Any(l => l.Line.Text != null))
            yield return $"speaks in fights: \"{record.Lines[0].Line.Text}\"";
        if (record.Lines.Any(l => l.When == CombatCast.LowHealth))
            yield return "runs for help";
    }

    /// <summary>A note of all candidates with spells.</summary>
    public const string MomentsAreGuesses = "What made the creature cast is a guess: check the event, the health and the target of every spell";

    /// <summary>Heroic dungeons have many spells of their own. What is cast in normal ones can be the same everywhere.</summary>
    private static DungeonModes OnlyIn(DungeonModes? seen) => seen is { } modes && !modes.Overlaps(DungeonModes.Normal | DungeonModes.Outside) ? modes : DungeonModes.None;

    private const int ShownLines = 3;

    private static int TimesOf(CombatObservation seen) => seen.First.Count + seen.Repeat.Count;

    private void AddNotes(CombatRecord record, IReadOnlyList<CombatSpell> combat, List<string> notes)
    {
        if (record.NoCombatSpells.Count > 0)
            notes.Add($"Left out, no part of the fight: {string.Join(", ", record.NoCombatSpells.Select(s => spells.Named(s)))}");
        if (record.SpellsOfAnyTime.Count > 0)
            notes.Add($"Left out, cast outside of fights as often: {string.Join(", ", record.SpellsOfAnyTime.Select(s => spells.Named(s)))}");
        if (record.CastByPlayer.Count > 0)
            notes.Add($"Left out, cast by the player who controls it: {string.Join(", ", record.CastByPlayer.Select(s => spells.Named(s)))}");
        foreach (var (spell, creatures) in record.TargetEntries.Where(c => record.Spells.ContainsKey(c.Key)))
            notes.Add($"{spells.Named(spell)}: cast on {creatures.First(ShownItems.InNote, c => $"{database.GetCachedCreatureTemplate(c)!.Name} ({c})")}");
        if (record.Spells.Where(c => TimesOf(c.Value) < GoodSampleCount).Select(c => TimesOf(c.Value) is > 0 and var times ? $"{spells.Named(c.Key)} {times}"
            : $"{spells.Named(c.Key)} (its fights were not seen from the beginning)").ToList() is { Count: > 0 } rare)
            notes.Add($"Seen only a few times, so the times in the script are wider than that: {string.Join(", ", rare)}");
        if (combat.Count > 0)
            notes.Add(MomentsAreGuesses);
        if (combat.Where(spell => spell.OnlyIn != DungeonModes.None).ToList() is { Count: > 0 } limited)
            notes.Add($"{string.Join(", ", limited.Select(spell => spells.Named(spell.Spell)))}: " +
                $"seen only in {limited.Aggregate(DungeonModes.None, (all, spell) => all | spell.OnlyIn).Describe()}, and other spells have the same names, " +
                "so new events of the draft cast them only there. For the other difficulties the script needs the spells of the same names in events of their " +
                "own, with the same times. Take the difficulty flags away when the spell is the same everywhere");
        foreach (var spell in combat)
            if (spell.OnCreature is { } creature)
                notes.Add($"{spells.Named(spell.Spell)}: in its deaths it was cast on {database.GetCachedCreatureTemplate(creature)?.Name} ({creature}), which it did not fight with: not for the killer");
        foreach (var (spell, first) in record.FollowingSpells)
            notes.Add(spells.IsPartOf(spell, first)
                ? $"Left out, {spells.Named(first)} casts it: {spells.Named(spell)}. It always comes at the same time"
                : $"Left out: {spells.Named(spell)}. It always comes at once after {spells.Named(first)} (packet {record.PacketsOf(spell).First()}). When that spell does not cast it, the event has to cast both");
        foreach (var death in record.DeathSpells.Because(DeathSpellReason.KillsCreature))
            notes.Add($"Left out: {spells.Named(death.Spell)} comes with {death.Deaths} of {record.Deaths} deaths, " +
                "and kills the creature or belongs to what does. See what happens before it with sniff_events (packets " +
                $"{death.Packets.First(ShownItems.InNote)}) and make an event of it");
        notes.AddRange(record.LineNotes);
        if (record.SurrenderNote is { } surrender)
            notes.Add(surrender);
        var told = record.Lines.Select(l => l.Line).Concat(record.SpellLines.OfSpells.SelectMany(l => l)).SelectMany(l => l.Texts).Concat(record.SpellLines.Others.Select(l => l.Text)).ToHashSet();
        if (record.Said.Keys.Where(text => !told.Contains(text) && text != CombatTalk.FleeText).ToList() is { Count: > 0 } others)
            notes.Add($"Left out, said outside of fights: {string.Join(", ", others.Take(ShownLines).Select(t => $"'{t}'"))}" +
                      $"{(others.Count > ShownLines ? $" and {others.Count - ShownLines} more" : "")}. A scene of its own (sniff_extract_candidates), or before the fight");
        foreach (var death in record.DeathSpells.Because(DeathSpellReason.Death))
            notes.Add($"{spells.Named(death.Spell)}: cast in {death.Deaths} of {record.Deaths} deaths" + (death.IsOneOfSeveral
                ? ", never together with the other ones. The chances of the draft stand for that, but they are drawn on their own: " +
                "with a random phase set at the spawn exactly one of them comes" : ""));
        if (record.UnknownSpells.Count > 0)
            notes.Add($"Left out, the client has no such spells: {string.Join(", ", record.UnknownSpells)}");
    }
}
