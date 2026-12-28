using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Managers;
using WDE.Common.Services;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Mcp.SniffEvents;

public class SniffCreatureDraftInput
{
    [Description("The 'index' of the open sniffs in packet_documents, a list. More sniffs with the creature = more fights to learn from")]
    public required List<int> DocumentIndexes { get; init; }
    [Description("Creature entries. Omitted = all creatures of the sniffs whose scripts can be made better, the pets, guardians and totems of players as the last ones")]
    public List<uint>? Entries { get; init; }
    [Description("True = a new script only from the sniffs, false (default) = the script which is there is kept, only what the sniffs show in another way is replaced and what is missing is added")]
    public bool IgnoreExisting { get; init; }
    [Description("Low, Medium or High (default Low = everything)")]
    public ExtractionConfidence MinConfidence { get; init; }
    [Description("True = without the scripts themselves: what the drafts do and change, their checks and notes. Good for an overview of many creatures, then ask for the ones you want")]
    public bool OnlySummary { get; init; }
    public int Offset { get; init; }
    [Description("Max creatures to return (default 10)")]
    public int Limit { get; init; } = 10;
}

public sealed record CreatureDraftDto
{
    public required uint Entry { get; init; }
    public string? Name { get; init; }
    public required ExtractionConfidence Confidence { get; init; }
    [Description("Where the script is from which was changed. None = the script is new")]
    public required ScriptOrigin Existing { get; init; }
    [Description("The score of the script which is there, see sniff_verify_creature")]
    public int? ScoreBefore { get; init; }
    [Description("What was changed, or what the events of a new script do: events are counted from 0")]
    public required IReadOnlyList<string> Changes { get; init; }
    [Description("Whole scripts for the named tools, in this order. Empty = the script which is there has problems, but they have to be changed by hand: see the notes. Omitted with onlySummary")]
    public required IReadOnlyList<SniffScriptDraft>? Drafts { get; init; }
    [Description("The check of the draft against the sniffs it was made from: what is still wrong or missing, and what they can't prove (CantTell, Plausible, or Confirmed with a why). Look these parts up before you use the draft, the score does not count them")]
    public required CreatureVerification Verification { get; init; }
    public required IReadOnlyList<string> Notes { get; init; }
}

public sealed class SniffCreatureDraftOutput
{
    public required int Total { get; init; }
    [Description("What makes all drafts less reliable. Omitted = nothing")]
    public string? Warning { get; init; }
    [Description("What is true for all drafts")]
    public required string Note { get; init; }
    public required IReadOnlyList<CreatureDraftDto> Creatures { get; init; }
    [Description("Only with 'entries': what the core does on its own for these creatures and the database lacks or has in another way (auras and emote states, equipment, flags, seats, " +
                 "paths, formations, gossip). It belongs into these tables and not into a script. Look at them with sniff_extract_candidates (kind, entry, details), write them with sniff_apply_candidates. Omitted = nothing")]
    public IReadOnlyList<NativeSuggestions>? WithoutScript { get; init; }
    [Description("The entries which were asked for and have no draft")]
    public IReadOnlyList<CreatureWithoutDraft>? WithoutDraft { get; init; }
}

/// <param name="Entry">of the creature</param>
/// <param name="Why">it has no draft</param>
/// <param name="Notes">what was seen, null = nothing to tell</param>
public sealed record CreatureWithoutDraft(uint Entry, string Why, IReadOnlyList<string>? Notes);

/// <param name="Entry">of the creature</param>
/// <param name="Kind">for sniff_extract_candidates</param>
/// <param name="Count">of the suggestions: spawns have their own ones</param>
/// <param name="First">the best of them</param>
public sealed record NativeSuggestions(uint Entry, string Kind, int Count, IReadOnlyList<NativeSuggestion> First);

/// <param name="Id">for sniff_apply_candidates</param>
/// <param name="Title">what is suggested</param>
/// <param name="Confidence">that it is right</param>
public sealed record NativeSuggestion(string Id, string Title, ExtractionConfidence Confidence);

[AutoRegister]
[SingleInstance]
public class SniffCreatureDraftTool : McpTool<SniffCreatureDraftInput, SniffCreatureDraftOutput>
{
    private static readonly string[] Kinds = ["combat", "ambient"];
    /// <summary>What needs no script.</summary>
    private static readonly string[] NativeKinds = ["addon", "equipment", "formation", "gossip", "pathscript", "patrol", "spellclick", "template", "vehicle", "visibility", "wander"];
    private const int MaxSuggestionsOfKind = 3;

    private readonly ICachedDatabaseProvider database;
    private readonly IDocumentManager documentManager;
    private readonly SniffEventIndexService index;
    private readonly Lazy<SniffExtractionService> service;
    private readonly Lazy<IDbcSpellService> spells;
    private readonly Lazy<SpellTargetCheck> spellTargets;
    private readonly ISniffScriptReader? reader;
    private readonly ISniffScriptComposer? composer;

    public SniffCreatureDraftTool(ICachedDatabaseProvider database, IDocumentManager documentManager, SniffEventIndexService index,
        Lazy<SniffExtractionService> service, Lazy<IDbcSpellService> spells, Lazy<SpellTargetCheck> spellTargets,
        IEnumerable<ISniffScriptReader> readers, IEnumerable<ISniffScriptComposer> composers)
    {
        this.database = database;
        this.documentManager = documentManager;
        this.index = index;
        this.service = service;
        this.spells = spells;
        this.spellTargets = spellTargets;
        reader = readers.FirstOrDefault();
        composer = composers.FirstOrDefault();
    }

    public override string Name => "sniff_creature_draft";
    public override string Description => "Writes the script of creatures from the sniffs in one step: " +
        "spells and lines of fights, running for help, and what they repeat outside of combat (SmartScript or EventAI). " +
        "A script which is there already is checked against the sniffs first (sniff_verify_creature): what is confirmed, or can't be seen in a sniff, stays; " +
        "what differs is replaced and what is missing is added. The result is checked again. Give the drafts to the named script tools, first with execute=false; " +
        "when you change one, check it with sniff_verify_creature (drafts). Creatures whose scripts have problems which can't be solved so come without drafts, " +
        "with notes. What needs no script but a row of a table (auras, equipment, paths...) is listed too when you ask for entries. Read the notes: what makes a creature cast can't be seen in a sniff, only guessed. Scenes are drafted with sniff_scene_draft.";

    protected override async Task<SniffCreatureDraftOutput> Execute(SniffCreatureDraftInput input, CancellationToken token)
    {
        if (reader == null || composer == null)
            throw new McpToolException("No script system for this core");
        if (input.DocumentIndexes.Count == 0)
            throw new McpToolException("Give at least one packet document index");
        var entries = input.Entries is { Count: > 0 } ? input.Entries.ToHashSet() : null;
        var only = entries is { Count: 1 } ? entries.First() : (uint?)null;
        var sniffs = new List<SniffEventCollector>();
        foreach (var document in input.DocumentIndexes.Distinct())
            sniffs.Add(await SniffQueryHelpers.Load(documentManager, index, document, token));
        var candidates = await Task.Run(() => service.Value.ExtractToMerge(sniffs, Kinds, only, true, token), token);
        var checker = await CreatureChecker.Create(sniffs, only, database, spells.Value, reader, token);

        var summons = new PlayerSummons(sniffs);
        var creatures = new List<CreatureDraftDto>();
        foreach (var candidate in candidates.Where(c => c.Drafts.Count > 0 && c.Confidence >= input.MinConfidence && (entries == null || entries.Contains(c.Entry!.Value))).GroupBy(c => c.Entry!.Value)
                     .OrderBy(c => summons.IsOfClass(c.Key)).ThenBy(c => c.Key))
        {
            token.ThrowIfCancellationRequested();
            if (await Draft(candidate.Key, [.. candidate, .. candidates.Where(c => c.Entry == candidate.Key && c.Drafts.Count == 0)], checker, sniffs, input.IgnoreExisting) is { } creature)
                creatures.Add(creature);
        }
        var found = candidates.Select(c => c.Entry!.Value).ToHashSet();
        var without = new List<CreatureWithoutDraft>();
        foreach (var entry in entries?.Except(creatures.Select(c => c.Entry)).Order() ?? Enumerable.Empty<uint>())
        {
            var checkedNotes = checker.Verify(entry, await checker.Read(entry, null, ScriptDrafts.None)).Notes;
            var notes = candidates.Where(c => c.Entry == entry).SelectMany(c => c.Notes).Concat(checkedNotes)
                .Where(n => !n.EndsWith(SniffCandidate.MergeHint, StringComparison.Ordinal)).Distinct().ToList();
            var why = !found.Contains(entry) && notes.Count == 0 ? "The sniffs show no spells or lines of fights, and nothing which it repeats"
                : candidates.Any(c => c.Entry == entry && c.Drafts.Count > 0)
                    ? "The sniffs show nothing which its script does in another way, or only with less confidence"
                    : "It does something, but nothing which can be drafted: the notes tell why";
            without.Add(new CreatureWithoutDraft(entry, why, notes.Count > 0 ? notes : null));
        }
        IReadOnlyList<NativeSuggestions> native = entries == null ? [] : await NativeSuggestionsOf(sniffs, entries, input.MinConfidence, token);
        return new SniffCreatureDraftOutput
        {
            Total = creatures.Count, Warning = spells.Value.WarningOfMissingData(), Note = CombatExtractor.MomentsAreGuesses,
            Creatures = [.. creatures.Skip(input.Offset).Take(input.Limit).Select(c => input.OnlySummary ? c with { Drafts = null } : c)], WithoutDraft = without.Count > 0 ? without : null,
            WithoutScript = native.Count > 0 ? native : null
        };
    }

    private async Task<IReadOnlyList<NativeSuggestions>> NativeSuggestionsOf(IReadOnlyList<SniffEventCollector> sniffs, HashSet<uint> entries, ExtractionConfidence minConfidence, CancellationToken token)
    {
        var only = entries.Count == 1 ? entries.First() : (uint?)null;
        var candidates = await Task.Run(() => service.Value.Extract(sniffs, NativeKinds, only, false, token), token);
        return [.. candidates.Where(c => c.Entry is { } entry && entries.Contains(entry) && c.Confidence >= minConfidence)
            .GroupBy(c => (Entry: c.Entry!.Value, c.Kind)).OrderBy(g => g.Key.Entry)
            .Select(g => new NativeSuggestions(g.Key.Entry, g.Key.Kind, g.Count(),
                [.. g.OrderByDescending(c => c.Confidence).Take(MaxSuggestionsOfKind).Select(c => new NativeSuggestion(c.Id, c.Title, c.Confidence))]))];
    }

    /// <param name="entry">of the creature</param>
    /// <param name="candidates">also the ones without a draft: their notes tell why</param>
    /// <param name="checker">of the sniffs</param>
    /// <param name="sniffs">the events</param>
    /// <param name="ignoreExisting">as if it had no script</param>
    /// <returns>null = the script is good already</returns>
    private async Task<CreatureDraftDto?> Draft(uint entry, IReadOnlyList<SniffCandidate> candidates, CreatureChecker checker, IReadOnlyList<SniffEventCollector> sniffs, bool ignoreExisting)
    {
        var drafts = composer!.Join([.. candidates.SelectMany(c => c.Drafts)]);
        var onCreatures = candidates.SelectMany(c => c.SpellsOnCreatures).ToHashSet();
        var existing = await checker.Read(entry, null, ScriptDrafts.None);
        var before = checker.Verify(entry, existing);
        IReadOnlyList<string> changes, planNotes = [];
        NativeDrafts native;
        if (!ignoreExisting && !existing.IsEmpty)
        {
            var drafted = await checker.Read(entry, null, ScriptDrafts.Of(drafts));
            var kept = await WithNewTexts(entry, new KeptScript(existing, before, [], []), drafts, checker);
            var plan = CreatureScriptMerger.Plan(checker.OfSeenDifficulties(entry, kept.Script), kept.Check, drafted);
            if (plan.IsEmpty && !before.HasProblems)
                return null;
            drafts = plan.IsEmpty ? kept.TextDrafts : await composer.Merge(CreatureChecker.ScriptIdOf(entry, null), drafts, plan);
            var merged = plan.IsEmpty ? drafted : await checker.Read(entry, null, ScriptDrafts.Of(drafts));
            var added = existing.Events;
            List<ChangedEvent> changed = [.. plan.Taken.Select(t => new ChangedEvent(t.InsteadOf ?? added++, t))];
            native = await composer.UseNative(new NativeRequest(entry, existing.Events > 0, false, changed.Select(c => c.Index).ToHashSet()) { SpellsOnCreatures = onCreatures }, drafts);
            changes = [.. kept.NewTexts.Select(t => $"New text of a group which the script says already: '{t}'"),
                .. plan.Lines.Select(l => $"Event {l.Event} now says {string.Join(" or ", l.Texts.Select(t => $"'{t}'"))}, too"),
                .. changed.Select(c => $"{NameOf(native.PlaceOf(c.Index))} {(c.Taken.IsCorrection ? "corrected" : "added")}: {Describe(merged, c.Index, c.Taken.Subjects)}" +
                    (c.Taken.IsCorrection ? $". Before: {c.Taken.Why}" : ""))];
            planNotes = plan.Notes;
        }
        else
        {
            var script = await checker.Read(entry, null, ScriptDrafts.Of(drafts));
            native = await composer.UseNative(new NativeRequest(entry, existing.Events > 0, true) { SpellsOnCreatures = onCreatures }, drafts);
            changes = [.. Enumerable.Range(0, script.Events).Select(i => (Place: NameOf(native.PlaceOf(i)), Does: Describe(script, i, []))).Where(e => e.Does.Length > 0).Select(e => $"{e.Place}: {e.Does}")];
        }
        drafts = native.Drafts;
        var final = await checker.Read(entry, null, ScriptDrafts.Of(drafts));
        var targetNotes = await spellTargets.Value.NotesOf(sniffs, final.AllCasts);
        return new CreatureDraftDto
        {
            Entry = entry, Name = database.GetCachedCreatureTemplate(entry)?.Name, Confidence = candidates.Where(c => c.Drafts.Count > 0).Min(c => c.Confidence),
            Existing = existing.Origin, ScoreBefore = existing.IsEmpty ? null : before.Score,
            Changes = changes, Drafts = drafts, Verification = checker.Verify(entry, final).OnlyDoubts(),
            Notes = [.. ServerScript.NoteOf(await database.GetCreatureTemplate(entry)) is { } onServer ? [onServer] : Array.Empty<string>(), .. planNotes, .. native.Notes,
                .. targetNotes, .. candidates.SelectMany(c => c.Notes).Where(n => !n.EndsWith(SniffCandidate.MergeHint) && n != CombatExtractor.MomentsAreGuesses)
                .Distinct()]
        };
    }

    /// <param name="Index">in the merged script</param>
    /// <param name="Taken">from the draft</param>
    private readonly record struct ChangedEvent(int Index, TakenEvent Taken);

    private static string NameOf(ScriptPlace place) => place.Part == ScriptPart.Event ? $"Event {place.Index}" : $"Position {place.Index} of the spell list";

    /// <summary>The script of the database, which can say more when its groups get new texts.</summary>
    /// <param name="Script">read together with the new texts</param>
    /// <param name="Check">what the sniff tells about it</param>
    /// <param name="TextDrafts">which add the texts</param>
    /// <param name="NewTexts">which it says then</param>
    private readonly record struct KeptScript(ScriptedCreature Script, CreatureVerification Check, IReadOnlyList<SniffScriptDraft> TextDrafts, IReadOnlyList<string> NewTexts);

    /// <summary>New texts of a group which the script says already: it needs no other change to say them.</summary>
    private static async Task<KeptScript> WithNewTexts(uint entry, KeptScript existing, IReadOnlyList<SniffScriptDraft> drafts, CreatureChecker checker)
    {
        var texts = drafts.Where(d => d.Tool == ScriptTools.TableChange).ToList();
        if (texts.Count == 0)
            return existing;
        var script = await checker.Read(entry, null, ScriptDrafts.Of(texts));
        var check = checker.Verify(entry, script);
        var stillMissing = check.Missing.Select(m => m.Text).ToHashSet();
        var saidNow = existing.Check.Missing.Select(m => m.Text).OfType<string>().Where(text => !stillMissing.Contains(text)).Distinct().ToList();
        return saidNow.Count > 0 ? new KeptScript(script, check, texts, saidNow) : existing;
    }

    /// <summary>What the event does, with the times and the texts.</summary>
    private string Describe(ScriptedCreature script, int index, IReadOnlyList<ScriptSubject> subjects)
    {
        var place = new ScriptPlace(ScriptPart.Event, index);
        var casts = script.Casts.Where(c => c.Place == place).ToList();
        var ambient = script.Ambient.Where(a => a.Place == place).Select(a => a.Action.Describe(spells.Value))
            .Concat(script.EmotesOfHits.Where(e => e.Place == place).Select(e => e.Describe(spells.Value))).ToList();
        var does = casts.Select(c => $"{c.Describe()} {spells.Value.Named(c.Spell)}")
            .Concat(ambient).Concat(subjects.Where(s => s.Kind is not (ScriptSubjectKind.Spell or ScriptSubjectKind.Credit) && !(ambient.Count > 0 && IsAmbient(s.Kind))).Select(Describe)).Distinct();
        var lines = script.Lines.Where(l => l.Place == place).ToList();
        if (subjects.Count == 0)
            does = does.Concat(lines.Select(l => l.When is { } when ? $"a line {CombatLine.NameOf(when)}" : l.RepeatInFights is { } repeat ? $"every {repeat} in fights a line" : "a line").Distinct());
        if (script.Started.TryGetValue(place, out var started) && started.Casts.Count > 0)
            does = does.Append($"starts scripts which cast {string.Join(", ", started.Casts.Select(s => spells.Value.Named(s)))}");
        var texts = lines.SelectMany(l => l.Texts).Distinct().Select(t => $"'{t}'").ToList();
        return string.Join(", ", does) + (texts.Count > 0 ? $": {string.Join(" or ", texts)}" : "") + (script.EventModes.TryGetValue(index, out var modes) ? $" (only in {modes.Describe()})" : "");
    }

    private static bool IsAmbient(ScriptSubjectKind kind) => kind is ScriptSubjectKind.AmbientSpell or ScriptSubjectKind.AmbientEmotes or ScriptSubjectKind.AmbientLines;

    private string Describe(ScriptSubject subject) => subject.Kind switch
    {
        ScriptSubjectKind.Spell => $"casts {spells.Value.Named(subject.Id)}",
        ScriptSubjectKind.AmbientSpell => $"casts {spells.Value.Named(subject.Id)} outside of fights",
        ScriptSubjectKind.AmbientEmotes => "emotes outside of fights",
        ScriptSubjectKind.AmbientLines => "lines outside of fights",
        ScriptSubjectKind.AggroLine => $"a line {CombatLine.NameOf(CombatCast.Aggro)}",
        ScriptSubjectKind.DeathLine => $"a line {CombatLine.NameOf(CombatCast.Death)}",
        ScriptSubjectKind.SpawnLine => $"a line {CombatLine.NameOf(CombatCast.Spawn)}",
        ScriptSubjectKind.FightLine => $"a line {CombatLine.NameOf(CombatCast.Timed)}",
        ScriptSubjectKind.Credit => $"gives the credit for {subject.Id}",
        _ => "runs for help"
    };
}
