using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.DBC;
using WDE.Common.Services;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Combat;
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

    private readonly ICachedDatabaseProvider database;
    private readonly IDbcSpellService spells;
    private readonly IReadOnlyList<ISniffScriptDraftWriter> writers;
    private readonly CombatObserver observer;
    private readonly ISniffScriptUsageProvider? scriptUsage;
    private readonly SpellsWithoutScript withoutScript;
    private readonly FightStarts fightStarts;

    public CombatExtractor(ICachedDatabaseProvider database, IDbcSpellService spells, IEnumerable<ISniffScriptDraftWriter> writers,
        IEnumerable<ISniffScriptUsageProvider> scriptUsage, SpellsWithoutScript withoutScript, IFactionTemplateStore factions)
    {
        this.withoutScript = withoutScript;
        fightStarts = new FightStarts(factions, database);
        this.database = database;
        this.spells = spells;
        this.writers = writers.ToList();
        this.scriptUsage = scriptUsage.FirstOrDefault();
        observer = new CombatObserver(database, spells);
    }

    public const string KindName = "combat";
    public string Kind => KindName;
    public string Description => "Spells cast in combat with their timers, as a draft for the script tool of the core";

    /// <summary>What was seen of one spell, for the reader of the suggestion.</summary>
    public sealed record SeenSpell(uint Spell, string Name, IReadOnlyList<int> FirstMs, IReadOnlyList<int> RepeatMs, int OnSelf, int OnOthers, IReadOnlyList<float> HealthPct, int LongestWithoutMs)
    {
        private const int Samples = 20;

        public static SeenSpell Of(CombatObservation seen, string name) => new(seen.Spell, name, seen.First.Order().Take(Samples).ToList(), seen.Repeat.Order().Take(Samples).ToList(),
            seen.OnSelf, seen.OnOthers, seen.Health.Order().Take(Samples).ToList(), seen.LongestWithout);
    }

    /// <summary>What of the spells of a creature goes to its script, besides the ones of its fights.</summary>
    /// <param name="Deaths">the draft casts them when it dies</param>
    /// <param name="ScriptedOfMany">the ones of them which others cast, too, but scripts do it</param>
    /// <param name="LeftOutOfMany">what others cast, too, and no script does</param>
    /// <param name="Spawns">the draft casts them when it spawns</param>
    /// <param name="Auras">the database gives it them already</param>
    private readonly record struct Moments(IReadOnlyList<DeathSpell> Deaths, IReadOnlyList<DeathSpell> ScriptedOfMany, IReadOnlyList<DeathSpell> LeftOutOfMany,
        IReadOnlyList<uint> Spawns, IReadOnlySet<uint> Auras)
    {
        public bool IsEmpty => Deaths.Count == 0 && Spawns.Count == 0;
    }

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        var records = context.CombatRecordsOf(observer, token);
        var precedents = writers.Count > 0 ? await writers[0]
            .PrecedentsOf(records.SelectMany(r => r.Spells.Keys.Concat(r.DeathSpells.Because(DeathSpellReason.OfMany).Select(d => d.Spell))).ToHashSet()) : null;
        var others = await ScriptsOfOthers.Load(scriptUsage, [], records.SelectMany(r => r.Lines).SelectMany(l => l.Line.Texts));

        foreach (var record in records)
        {
            token.ThrowIfCancellationRequested();
            if (context.HasNothingToScript(record.Entry))
                continue;
            var moments = await MomentsOf(record, context.Addons, precedents);
            if (record.Spells.Count == 0 && moments.IsEmpty && record.Lines.Count == 0 || database.GetCachedCreatureTemplate(record.Entry) is not { } template)
                continue;
            bool hasScript = !context.EntriesWithEmptyScript.Contains(record.Entry) && (!string.IsNullOrEmpty(template.AIName) || !string.IsNullOrEmpty(template.ScriptName));
            if (hasScript && !context.IncludeExisting)
                continue;
            result.Add(await Suggest(context, record, template, moments, precedents, others, hasScript));
        }
    }

    private async Task<Moments> MomentsOf(CombatRecord record, CreatureAddons addons, ILookup<uint, CombatPrecedent>? precedents)
    {
        // what many creatures cast when they die can come from the player, but not when a script does it, too
        var ofMany = record.UsualSpellsOfMany.ToLookup(d => precedents?[d.Spell].Any(p => p.Entry != record.Entry && p.Cast.Cast == CombatCast.Death) == true);
        var auras = (await addons.OfEntry(record.Entry)).AuraSpells().ToHashSet();
        return new Moments([.. record.DeathSpells.Because(DeathSpellReason.Death), .. ofMany[true]], [.. ofMany[true]], [.. ofMany[false]],
            [.. record.SpawnSpells.Values.Where(s => s.Kind == SpawnSpellKind.Script && !auras.Contains(s.Spell)).Select(s => s.Spell)], auras);
    }

    private async Task<SniffCandidate> Suggest(SniffExtractionContext context, CombatRecord record, ICreatureTemplate template, Moments moments,
        ILookup<uint, CombatPrecedent>? precedents, ScriptsOfOthers others, bool hasScript)
    {
        var (entry, casts) = (record.Entry, record.Spells);
        var notes = new List<string>();
        if (record.Fights.Count > 0)
            notes.Add($"{record.Fights.Count} fights of {record.Units.Count} creatures");
        var combat = PlanFights(record, precedents, notes).Concat(moments.Deaths.Select(d => OfDeath(record, d)))
            .Concat(moments.Spawns.Select(s => new CombatSpell { Spell = s, Cast = CombatCast.Spawn, Target = CombatTarget.Self })).ToList();
        AddNotes(record, combat, notes);
        AddNotes(record, moments, notes);
        await AddQuestsOfDeaths(context, record, notes);
        if (await withoutScript.NoteOf(combat.Select(s => s.Spell), context.HitLines, record) is { } idle)
            notes.Add(idle);
        // (when something changes the creature right before its fights, the notes tell that already)
        if (casts.Count > 0 && record.Enablers.Describe(record.SpawnFaction?.Faction) == null && fightStarts.NoteOf(template, record.TargetEntries.Values.SelectMany(creatures => creatures)) is { } starts)
            notes.Add(starts);
        var lines = others.Without(entry, record.Lines, notes);
        if (hasScript)
            notes.Add($"The creature has a script already: {SniffCandidate.MergeHint}");
        var summon = context.PlayerSummons.Of(entry);
        if (summon is { } ofPlayer)
            notes.Insert(0, ofPlayer.Note);

        return new SniffCandidate
        {
            Id = $"combat:{entry}", Kind = Kind, Entry = entry, SniffGuids = record.Units.Take(SniffCandidate.MaxGuids).ToList(), Notes = notes,
            Packets = casts.Keys.SelectMany(record.PacketsOf).Concat(moments.Deaths.SelectMany(d => d.Packets)).Order().Take(SniffCandidate.MaxPackets).ToList(),
            Confidence = summon is not { IsOfClass: true } && casts.Count > 0 && casts.Values.All(s => s.First.Count >= GoodSampleCount) && !casts.Keys.Any(s => IsForSomeWithoutEnd(record, s)) ? ExtractionConfidence.Medium : ExtractionConfidence.Low,
            Title = $"{template.Name} ({entry}): {string.Join("; ", WhatItDoes(record, lines, moments.Spawns))}",
            Details = casts.Select(c => SeenSpell.Of(c.Value, spells.GetName(c.Key))).ToList(),
            SpellsOnCreatures = casts.Values.Where(s => s.OnCreatures > 0).Select(s => s.Spell).ToHashSet(),
            Drafts = writers.Count > 0 ? await writers[0].Combat(entry, combat, lines, notes) : []
        };
    }

    /// <summary>One of several spells in a death: the player can have a quest each time.</summary>
    private async Task AddQuestsOfDeaths(SniffExtractionContext context, CombatRecord record, List<string> notes)
    {
        // (the packets of the spells don't tell their sniff)
        if (context.Sniffs is not [var sniff])
            return;
        var deaths = record.DeathSpells.Because(DeathSpellReason.Death).Where(d => d.IsOneOfSeveral).ToList();
        foreach (var death in deaths)
            if (QuestOfOutcome.Find(sniff.Events, death.Packets, [.. deaths.Where(d => d != death).SelectMany(d => d.Packets)]) is { } quest)
                notes.Add(DraftQuestion.Of($"{spells.Named(death.Spell)} came only while the player had the {await database.NamedQuest(quest)}, and the others never did then: rather a condition for this quest than a chance"));
    }

    /// <summary>The spells of the fights, the first ones first.</summary>
    private IEnumerable<CombatSpell> PlanFights(CombatRecord record, ILookup<uint, CombatPrecedent>? precedents, List<string> notes)
    {
        var isEverywhere = OnlyIn(record.Modes) == DungeonModes.None ? [] : spells.WithoutNamesake(record.Spells.Keys.ToList());
        isEverywhere.UnionWith(record.Spells.Keys.Where(spell => precedents?[spell].Any(p => p.Cast.OnlyIn == DungeonModes.None || p.Cast.OnlyIn.HasFlag(DungeonModes.Normal)) == true));

        foreach (var (spell, seen) in record.Spells.OrderBy(c => c.Value.First.DefaultIfEmpty(int.MaxValue).Min()))
        {
            var ofOthers = precedents?[spell].Where(p => p.Entry != record.Entry).ToList() ?? [];
            var plans = CombatPlanner.PlanAll(seen, ofOthers, notes, spells.Named(spell)).ToList();
            var steps = plans.Count > 1 && plans.TrueForAll(p => p.Cast == CombatCast.LowHealth) ? plans.ConvertAll(p => p.HealthPct) : null;
            foreach (var plan in plans)
                yield return plan with
                {
                    Lines = [.. record.SpellLines.OfSpells[spell].Select(line => steps == null ? line : HealthSteps.LineAt(line, plan.HealthPct, steps, record.SpellLines.HealthOf)).OfType<SceneStep>()],
                    Later = record.SpellLines.Before is { } before && before.Spell == spell ? new LaterLine(before.After, before.Line) : null,
                    OnlyIn = isEverywhere.Contains(spell) ? DungeonModes.None : OnlyIn(record.ModesOf(spell))
                };
        }
    }

    private CombatSpell OfDeath(CombatRecord record, DeathSpell death) => new()
    {
        Spell = death.Spell, Cast = CombatCast.Death, Target = death.OnSelf || spells.IsAroundCaster(death.Spell) ? CombatTarget.Self : CombatTarget.Victim,
        Chance = death.ChanceIn(record.Deaths), OnCreature = OnlyCreatureOf(record, death)
    };

    /// <summary>Of the casts at its spawn and its death.</summary>
    private void AddNotes(CombatRecord record, Moments moments, List<string> notes)
    {
        foreach (var spell in record.SpawnSpells.Values)
            notes.Add(spell.Describe(record, spells.Named(spell.Spell)) + (moments.Auras.Contains(spell.Spell) ? "creature_template_addon has the aura already"
                : spell.Kind switch
                {
                    SpawnSpellKind.Script => "the draft has an event of the spawn",
                    SpawnSpellKind.Aura => SpawnSpell.Aura,
                    _ => SpawnSpell.Unclear
                }));
        foreach (var death in moments.ScriptedOfMany)
            notes.Add($"{spells.Named(death.Spell)}: cast in {death.Deaths} of {record.Deaths} deaths. Other creatures cast it, too, and scripts of the database do it when they die");
        foreach (var death in moments.LeftOutOfMany)
            notes.Add($"Left out: {spells.Named(death.Spell)} was cast in {death.Deaths} of {record.Deaths} deaths (packet {death.Packets[0]}), " +
                "but also in the deaths of other creatures: from the class of the player, or all of them have it in their scripts");
    }

    private const int SureTargets = 3;

    /// <returns>the creature which it cast the spell on in all of its deaths, null = it can be the one who killed it</returns>
    private uint? OnlyCreatureOf(CombatRecord record, DeathSpell death) =>
        death.IsNeverOnSelf && death.Deaths >= SureTargets && !spells.IsAroundCaster(death.Spell) && !record.DeathSpellsOnEnemy.Contains(death.Spell) &&
        record.TargetEntries.TryGetValue(death.Spell, out var creatures) && creatures.Count == 1 ? creatures.First() : null;

    private IEnumerable<string> WhatItDoes(CombatRecord record, IReadOnlyList<CombatLine> lines, IEnumerable<uint> spawnSpells)
    {
        var casts = record.Spells.Keys.Concat(spawnSpells)
            .Concat(record.DeathSpells.Because(DeathSpellReason.Death).Select(d => d.Spell)).Select(s => spells.Named(s)).ToList();
        if (casts.Count > 0)
            yield return $"casts {string.Join(", ", casts)}";
        if (lines.FirstOrDefault(l => l.Line.Text != null) is { } said)
            yield return $"{(record.Fights.Count > 0 && said.When != CombatCast.Spawn ? "speaks in fights" : "says")}: \"{said.Line.Text}\"";
        if (record.Lines.Any(l => l.When == CombatCast.LowHealth))
            yield return "runs for help";
    }

    /// <summary>A note of all candidates with spells.</summary>
    public const string MomentsAreGuesses = "What made the creature cast is a guess: check the event, the health and the target of every spell";

    /// <summary>Heroic dungeons have many spells of their own. What is cast in normal ones can be the same everywhere.</summary>
    private static DungeonModes OnlyIn(DungeonModes? seen) => seen is { } modes && !modes.Overlaps(DungeonModes.Normal | DungeonModes.Outside) ? modes : DungeonModes.None;

    private const int ShownLines = 3;

    /// <summary>With less health a creature is in the middle of its fight.</summary>
    private const int SurelyHurtPct = 90;

    /// <summary>What it does to others lasts until a script ends it, and only the database knows who they are.</summary>
    private bool IsForSomeWithoutEnd(CombatRecord record, uint spell) => spells.NeedsConditions(spell) && record.Spells[spell] is { IsEndlessAura: true } seen && seen.OnOthers > seen.OnSelf;

    private static int TimesOf(CombatObservation seen) => seen.First.Count + seen.Repeat.Count;

    private void AddNotes(CombatRecord record, IReadOnlyList<CombatSpell> combat, List<string> notes)
    {
        if (record.NoCombatSpells.Where(s => !record.SpawnSpells.ContainsKey(s)).ToList() is { Count: > 0 } signals)
            notes.Add($"Left out, a credit, a signal or the way into a vehicle rather than an attack: {spells.Named(signals)}");
        if (record.SpellsOfAnyTime.Count > 0)
            notes.Add($"Left out, cast outside of fights as often: {spells.Named(record.SpellsOfAnyTime)}");
        foreach (var spell in record.EndlessChannels)
            notes.Add($"Left out: {spells.Named(spell)} (packet {record.PacketsOf(spell).First()}) is a channel without an end, which it keeps up outside of fights. With a timer of the fight it would stop to fight for it");
        if (record.CastByPlayer.Count > 0)
            notes.Add($"Left out, cast by the player who controls it: {spells.Named(record.CastByPlayer)}");
        foreach (var (spell, creatures) in record.TargetEntries.Where(c => record.Spells.ContainsKey(c.Key)))
            notes.Add($"{spells.Named(spell)}: cast on {creatures.First(ShownItems.InNote, c => $"{database.GetCachedCreatureTemplate(c)!.Name} ({c})")}");
        foreach (var spell in record.Spells.Keys.Where(spells.NeedsConditions))
            notes.Add(IsForSomeWithoutEnd(record, spell) ? DraftQuestion.Of($"{spells.Named(spell)}: conditions of the database choose whom it hits, and its aura never ends on its own. Without the conditions it can hit everybody around, " +
                    "and something has to remove the aura: rather a step of a scene than a spell of the fight")
                : SpellTargetCheck.AskForConditions(spells.Named(spell), "whom it hits"));
        if (record.Spells.Where(c => TimesOf(c.Value) < GoodSampleCount).Select(c => TimesOf(c.Value) is > 0 and var times ? $"{spells.Named(c.Key)} {times}"
            : $"{spells.Named(c.Key)} (its fights were not seen from the beginning)").ToList() is { Count: > 0 } rare)
            notes.Add($"Seen only a few times, so the times in the script are wider than that: {string.Join(", ", rare)}");
        if (combat.Where(c => c.Cast == CombatCast.Timed && record.Spells.GetValueOrDefault(c.Spell) is { First.Count: 0, Repeat.Count: > 0 }).Select(c => c.Spell).ToList() is { Count: > 0 } late)
            notes.Add($"The first cast of a fight was never seen, the fights ran already: {spells.Named(late)}. The time of the first one in the script is only a guess" +
                (late.Where(s => record.Spells[s].Health is { Count: > 0 } health && health.Max() < SurelyHurtPct).ToList() is { Count: > 0 } hurt
                    ? $". No cast of {spells.Named(hurt)} came above {hurt.Max(s => record.Spells[s].Health.Max()):0}% health: a limit of the health can be the reason just as well" : ""));
        if (combat.Count > 0)
            notes.Add(MomentsAreGuesses);
        foreach (var limited in combat.Where(spell => spell.OnlyIn != DungeonModes.None).GroupBy(spell => spell.OnlyIn))
            notes.Add($"{spells.Named(limited.Select(spell => spell.Spell))}: " +
                $"seen only in {limited.Key.Describe()}, and other spells have the same names, " +
                "so new events of the draft cast them only there. For the other difficulties the script needs the spells of the same names in events of their " +
                "own, with the same times. Take the difficulty flags away when the spell is the same everywhere");
        foreach (var spell in combat)
            if (spell.OnCreature is { } creature)
                notes.Add($"{spells.Named(spell.Spell)}: in its deaths it was cast on {database.GetCachedCreatureTemplate(creature)?.Name} ({creature}), which it did not fight with: not for the killer");
        foreach (var (spell, first, after, count) in SpellPairs.Find(record.Fights, combat.Select(c => c.Spell).ToHashSet()))
            notes.Add(DraftQuestion.Of($"{spells.Named(spell)} came {after} after {spells.Named(first)} each time ({count} times): rather one event which casts both, with a pause, than the two of the draft"));
        foreach (var (spell, other) in SpellNamesakes.Find(record.Fights, combat.Select(c => c.Spell).ToList(), spells))
            notes.Add(DraftQuestion.Of($"{spells.Named(spell)} and {spells.Named(other)} have the same name, and no creature cast both in one fight: rather one event which chooses one of them, than the two of the draft"));
        foreach (var (spell, first) in record.FollowingSpells)
            notes.Add(spells.TriggeredSpells(first).Contains(spell)
                ? $"Left out, {spells.Named(first)} casts it: {spells.Named(spell)}. It always begins at the same time"
                : spells.IsPartOf(spell, first)
                ? $"Left out: {spells.Named(spell)}. It always begins with {spells.Named(first)} (packet {record.PacketsOf(spell).First()}) and is a part of it, but the data of the spell does not cast it: " +
                  "check that the core has a script for that. If not, the event has to cast both, or the creature never does it"
                : DraftQuestion.Of($"Left out: {spells.Named(spell)}. {(record.PacketsOf(spell).Count() == 1 ? "The only cast came in the same moment as" : "It always comes at once after")} {spells.Named(first)} (packet {record.PacketsOf(spell).First()}). When that spell does not cast it, the event has to cast both"));
        foreach (var death in record.DeathSpells.Because(DeathSpellReason.KillsCreature))
            notes.Add($"Left out: {spells.Named(death.Spell)} comes with {death.Deaths} of {record.Deaths} deaths, " +
                "and kills the creature or belongs to what does. See what happens before it with sniff_events (packets " +
                $"{death.Packets.First(ShownItems.InNote)}) and make an event of it");
        notes.AddRange(CombatNotes.DescribeUnfinished(record, spells));
        notes.AddRange(record.LineNotes);
        if (record.SurrenderNote is { } surrender)
            notes.Add(surrender);
        var told = record.Lines.Select(l => l.Line).Concat(record.SpellLines.OfSpells.SelectMany(l => l)).SelectMany(l => l.Texts).Concat(record.SpellLines.Others.Select(l => l.Text))
            .Concat(record.LinesOfHits?.Line.Texts ?? []).ToHashSet();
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
