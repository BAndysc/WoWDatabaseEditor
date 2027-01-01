using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.CoreVersion;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <param name="Entries">only these creatures, null = all of the sniffs</param>
/// <param name="IgnoreExisting">as if they had no scripts</param>
/// <param name="MinConfidence">of the drafts</param>
public readonly record struct CreatureDraftRequest(IReadOnlySet<uint>? Entries, bool IgnoreExisting = false, ExtractionConfidence MinConfidence = ExtractionConfidence.Low);

/// <summary>Writes whole scripts of creatures from sniffs: what they do in fights and outside of them goes into one script, and
/// what the script which is there does right stays.</summary>
[AutoRegister]
[SingleInstance]
public class CreatureDrafter
{
    /// <summary>The kinds of candidates whose drafts are parts of the script of a creature.</summary>
    public static readonly IReadOnlyList<string> Kinds = [CombatExtractor.KindName, AmbientExtractor.KindName];

    private readonly ICachedDatabaseProvider database;
    private readonly SniffExtractionService extraction;
    private readonly IDbcSpellService spells;
    private readonly EmoteNames emotes;
    private readonly SpellTargetCheck spellTargets;
    private readonly ICurrentCoreVersion core;
    private readonly ISniffScriptReader? reader;
    private readonly ISniffScriptComposer? composer;
    private readonly ILinesOfOthersProvider? linesOfOthers;
    private readonly ISniffScriptUsageProvider? scriptUsage;
    private readonly ICastsOfOtherScriptsProvider? castsOfOthers;

    public CreatureDrafter(ICachedDatabaseProvider database, SniffExtractionService extraction, IDbcSpellService spells, EmoteNames emotes, SpellTargetCheck spellTargets,
        IEnumerable<ISniffScriptReader> readers, IEnumerable<ISniffScriptComposer> composers, IEnumerable<ILinesOfOthersProvider> linesOfOthers, IEnumerable<ISniffScriptUsageProvider> scriptUsage,
        IEnumerable<ICastsOfOtherScriptsProvider> castsOfOthers, ICurrentCoreVersion core)
    {
        this.database = database;
        this.extraction = extraction;
        this.spells = spells;
        this.emotes = emotes;
        this.spellTargets = spellTargets;
        this.core = core;
        this.castsOfOthers = castsOfOthers.FirstOrDefault();
        this.scriptUsage = scriptUsage.FirstOrDefault();
        reader = readers.FirstOrDefault();
        composer = composers.FirstOrDefault();
        this.linesOfOthers = linesOfOthers.FirstOrDefault();
    }

    /// <summary>The core has scripts which can be drafted.</summary>
    public bool IsSupported => reader != null && composer != null;

    /// <exception cref="InvalidOperationException">it is not supported</exception>
    public async Task<CreatureDrafts> Draft(IReadOnlyList<SniffEventCollector> sniffs, CreatureDraftRequest request, CancellationToken token)
    {
        if (reader == null)
            throw new InvalidOperationException("No script system for this core");
        var entries = request.Entries;
        var only = entries is { Count: 1 } ? entries.First() : (uint?)null;
        var candidates = await Task.Run(() => extraction.ExtractToMerge(sniffs, Kinds, only, true, token), token);
        var checker = await CreatureChecker.Create(sniffs, only, database, spells, emotes, reader, scriptUsage, core, token);

        var summons = new PlayerSummons(sniffs, spells);
        var creatures = new List<CreatureDraft>();
        foreach (var candidate in candidates.Where(c => c.Drafts.Count > 0 && c.Confidence >= request.MinConfidence && (entries == null || entries.Contains(c.Entry!.Value))).GroupBy(c => c.Entry!.Value)
                     .OrderBy(c => summons.Of(c.Key) is { IsOfClass: true }).ThenBy(c => c.Key))
        {
            token.ThrowIfCancellationRequested();
            if (await Draft(candidate.Key, [.. candidate, .. candidates.Where(c => c.Entry == candidate.Key && c.Drafts.Count == 0)], checker, sniffs, request.IgnoreExisting) is { } creature)
                creatures.Add(creature);
        }
        var without = new List<CreatureWithoutDraft>();
        foreach (var entry in entries?.Except(creatures.Select(c => c.Entry)).Order() ?? Enumerable.Empty<uint>())
            without.Add(await WhyWithout(entry, [.. candidates.Where(c => c.Entry == entry)], summons.Of(entry), checker));
        return new CreatureDrafts(creatures, without);
    }

    private async Task<CreatureWithoutDraft> WhyWithout(uint entry, IReadOnlyList<SniffCandidate> candidates, PlayerSummon? summon, CreatureChecker checker)
    {
        if (summon is { Kind: PlayerSummonKind.OfClass } ofClass)
            return new CreatureWithoutDraft(entry, "It belongs to a class of players, a draft has to be asked for this entry alone", [ofClass.Note]);
        var verification = checker.Verify(entry, await checker.Read(entry, null, ScriptDrafts.None));
        var checkedNotes = verification.Missing.Where(m => m.Text != null).Select(m => $"Its script lacks {m.What}: '{m.Text}'").Concat(verification.Notes);
        var notes = candidates.SelectMany(c => c.Notes).Concat(checkedNotes).Where(n => !n.EndsWith(SniffCandidate.MergeHint, StringComparison.Ordinal)).Distinct().ToList();
        var drafted = candidates.Any(c => c.Drafts.Count > 0) ? (await checker.Read(entry, null, ScriptDrafts.Of(composer!.Join([.. candidates.SelectMany(c => c.Drafts)])))).AllCasts.ToList() : [];
        if (await OthersOf(entry, drafted) is { Text: { } others })
            notes.Insert(0, others);
        var why = candidates.Count == 0 && notes.Count == 0 ? "The sniffs show nothing for a draft: no spells or lines of fights which its script lacks, and nothing which it repeats"
            : candidates.Any(c => c.Drafts.Count > 0)
                ? "The sniffs show nothing which its script does in another way, or only with less confidence"
                : "It does something, but nothing which can be drafted: the notes tell why";
        return new CreatureWithoutDraft(entry, why, notes.Count > 0 ? notes : null);
    }

    /// <param name="Scripts">of the spawns of the entry, and of others which make it cast</param>
    /// <param name="Text">null = there is nothing to tell</param>
    private readonly record struct ScriptsBeside(OtherScripts Scripts, string? Text);

    private async Task<ScriptsBeside> OthersOf(uint entry, IReadOnlyCollection<uint> newSpells)
    {
        if (castsOfOthers == null)
            return new ScriptsBeside(OtherScripts.None, null);
        var spawns = (await database.GetCreaturesByEntryAsync(entry)).Select(s => s.Guid).ToList();
        var scripts = await castsOfOthers.Of(entry, spawns, newSpells);
        return new ScriptsBeside(scripts, scripts.Describe(spawns.Count, spells));
    }

    /// <summary>A line of creature_text plays its emote as well: when only the emote is in the sniff, it can be the trace of the line.</summary>
    /// <param name="entry">of the creature</param>
    /// <param name="existing">the script which says the lines</param>
    /// <param name="final">with the new emotes</param>
    /// <returns>null = no line which it says again and again has such an emote</returns>
    private async Task<string?> EmotesOfLines(uint entry, ScriptedCreature existing, ScriptedCreature final)
    {
        var played = existing.Ambient.SelectMany(a => a.Action.Emotes).ToHashSet();
        var added = final.Ambient.SelectMany(a => a.Action.Emotes).Where(e => !played.Contains(e)).ToHashSet();
        var spoken = existing.Ambient.Where(a => a.Action is { Kind: AmbientKind.Lines, Line: not null }).ToList();
        if (added.Count == 0 || spoken.Count == 0)
            return null;
        var texts = (await database.GetCreatureTextsByEntryAsync(entry)).Where(t => added.Contains(t.Emote)).ToList();
        return spoken.Find(a => a.Action.Line!.Texts.Any(line => texts.Exists(t => SceneText.IsSameLine(t.Text, line)))) is { } speaker
            ? DraftQuestion.Of($"{NameOf(speaker.Place)} says lines which play {emotes.Of([.. added])} as well: probably the emotes are the trace of these lines. Then correct the times of that event, and add no second one") : null;
    }

    /// <summary>It only adds casts to the script which is there.</summary>
    private static bool OnlyAddsCasts(ScriptedCreature before, ScriptedCreature after, bool corrects) =>
        !corrects && after.Lines.Count == before.Lines.Count && !after.Ambient.Exists(a => a.Action.Kind != AmbientKind.Spell && !before.Ambient.Contains(a));

    /// <param name="entry">of the creature</param>
    /// <param name="candidates">also the ones without a draft: their notes tell why</param>
    /// <param name="checker">of the sniffs</param>
    /// <param name="sniffs">the events</param>
    /// <param name="ignoreExisting">as if it had no script</param>
    /// <returns>null = the script is good already</returns>
    private async Task<CreatureDraft?> Draft(uint entry, IReadOnlyList<SniffCandidate> candidates, CreatureChecker checker, IReadOnlyList<SniffEventCollector> sniffs, bool ignoreExisting)
    {
        var drafts = composer!.Join([.. candidates.SelectMany(c => c.Drafts)]);
        var onCreatures = candidates.SelectMany(c => c.SpellsOnCreatures).ToHashSet();
        var existing = await checker.Read(entry, null, ScriptDrafts.None);
        var before = checker.Verify(entry, existing);
        IReadOnlyList<string> changes, shortChanges, planNotes = [];
        var corrects = false;
        NativeDrafts native;
        // null = all are drafted
        HashSet<ScriptPlace>? draftedPlaces = null;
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
            draftedPlaces = [.. changed.Select(c => native.PlaceOf(c.Index))];
            changes = [.. kept.NewTexts.Select(t => $"New text of a group which the script says already: '{t}'"),
                .. plan.Lines.Select(l => $"Event {l.Event} now says {string.Join(" or ", l.Texts.Select(t => $"'{t}'"))}, too"),
                .. changed.Select(c => $"{NameOf(native.PlaceOf(c.Index))} {(c.Taken.IsCorrection ? "corrected" : "added")}: {Describe(merged, c.Index, c.Taken.Subjects)}{NewTarget(merged, c)}" +
                    (c.Taken.IsCorrection ? CreatureDraft.Before + c.Taken.Why : "")),
                .. MovedLines(existing, merged, changed.Select(c => c.Index).ToHashSet())];
            shortChanges = [.. changed.GroupBy(c => c.Taken.IsCorrection).OrderByDescending(c => c.Key)
                .Select(c => $"{(c.Key ? "corrects" : "adds")} {string.Join(", ", c.SelectMany(e => e.Taken.Subjects).Select(NameOf).Distinct())}"),
                .. kept.NewTexts.Count + plan.Lines.Count > 0 ? ["adds texts"] : Array.Empty<string>()];
            planNotes = plan.Notes;
            corrects = changed.Exists(c => c.Taken.IsCorrection);
        }
        else
        {
            var script = await checker.Read(entry, null, ScriptDrafts.Of(drafts));
            native = await composer.UseNative(new NativeRequest(entry, existing.Events > 0, true) { SpellsOnCreatures = onCreatures }, drafts);
            changes = [.. Enumerable.Range(0, script.Events).Select(i => (Place: NameOf(native.PlaceOf(i)), Does: Describe(script, i, []))).Where(e => e.Does.Length > 0).Select(e => $"{e.Place}: {e.Does}")];
            shortChanges = [.. script.AllCasts.Select(spells.Named), .. script.Lines.Count > 0 ? ["lines"] : Array.Empty<string>(),
                .. script.Ambient.Exists(a => a.Action.Emotes.Count > 0) ? ["emotes"] : Array.Empty<string>()];
        }
        drafts = native.Drafts;
        var final = await checker.Read(entry, null, ScriptDrafts.Of(drafts));
        List<uint> newSpells = [.. final.AllCasts.Except(existing.AllCasts)];
        var others = await OthersOf(entry, newSpells);
        if (!ignoreExisting && others.Scripts.Cast(newSpells, candidates.SelectMany(c => c.SniffGuids).Distinct().Count()) && OnlyAddsCasts(existing, final, corrects))
            return null;
        var targetNotes = await spellTargets.NotesOf(sniffs, final.AllCasts);
        List<string> castNames = [.. final.AllCasts.Select(spells.Named)];
        var serverScript = new ServerScripts(sniffs, database).NoteOf(entry, !existing.IsEmpty);
        var swapped = ignoreExisting ? null
            : SwappedSpells.NoteOf([.. existing.AllCasts], [.. final.AllCasts], spells, sniffs.Select(s => new SniffAge(s.ClientMajorVersion, (uint)core.Current.Version.Major)));
        var saidTwice = linesOfOthers == null ? null : LineOfOther.NoteOf(ScriptDrafts.Of(drafts).Of<SmartScriptDraft>(ScriptTools.SmartScriptUpdate).Where(d => d.EntryOrGuid == entry && d.ScriptType == SmartScriptType.Creature)
            .SelectMany(d => d.Script.Events).Where((_, i) => draftedPlaces?.Contains(new ScriptPlace(ScriptPart.Event, i)) != false), [.. (await linesOfOthers.Of([entry]))[entry]]);
        var ofLines = ignoreExisting ? null : await EmotesOfLines(entry, existing, final);
        // (what other scripts cast already has to be decided, the rest is only good to know)
        var beside = ignoreExisting || others.Text is not { } text ? null : others.Scripts is { Casts.Count: > 0 } or { Spawns.Count: > 0, RunsBoth: false } ? DraftQuestion.Of(text) : text;
        string?[] first = [ofLines, beside, saidTwice, swapped, serverScript];
        string[] all = [.. first.OfType<string>(), .. planNotes, .. native.Notes, .. targetNotes,
            .. candidates.SelectMany(c => c.Notes).Where(n => !n.EndsWith(SniffCandidate.MergeHint) && n != CombatExtractor.MomentsAreGuesses && !SpellTargetCheck.IsAnswered(n, targetNotes, castNames))];
        List<string> notes = [.. all.Distinct()];
        var verification = checker.Verify(entry, final);
        IReadOnlyList<string> questions = [.. DraftQuestion.In(notes), .. verification.Contradictions(draftedPlaces)];
        return new CreatureDraft
        {
            HasServerScript = serverScript != null,
            SniffGuids = [.. candidates.SelectMany(c => c.SniffGuids).Distinct().Take(SniffCandidate.MaxGuids)],
            Packets = [.. candidates.SelectMany(c => c.Packets).Distinct().Order().Take(SniffCandidate.MaxPackets)],
            Entry = entry, Name = database.GetCachedCreatureTemplate(entry)?.Name, 
            // (the server hardly runs what is drafted)
            Confidence = serverScript != null ? ExtractionConfidence.Low : candidates.Where(c => c.Drafts.Count > 0).Min(c => c.Confidence),
            Existing = existing.Origin, ScoreBefore = existing.IsEmpty ? null : before.Score,
            Changes = changes, ShortChanges = shortChanges, Drafts = drafts, Verification = verification.OnlyDoubts(),
            OpenQuestions = questions.Count > 0 ? questions : null, Notes = [.. notes.Where(n => !DraftQuestion.Is(n))]
        };
    }

    /// <summary>Lines in events of their own which have to come together with a corrected one.</summary>
    /// <param name="before">the script which is there</param>
    /// <param name="after">with the corrections</param>
    /// <param name="told">the events whose changes are listed already</param>
    private static IEnumerable<string> MovedLines(ScriptedCreature before, ScriptedCreature after, IReadOnlySet<int> told)
    {
        var old = before.Lines.ToLookup(l => l.Place);
        return after.Lines.Where(l => l.Health != null && l.Place.Part == ScriptPart.Event && !told.Contains(l.Place.Index))
            .Select(l => (Line: l, Before: old[l.Place].FirstOrDefault()?.Health)).Where(l => l.Before != null && l.Before != l.Line.Health)
            .Select(l => $"{NameOf(l.Line.Place)} goes with it: a line {l.Line.Health}: {string.Join(" or ", l.Line.Texts.Select(t => $"'{t}'"))}{CreatureDraft.Before}{l.Before}");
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

    /// <summary>The rest of the event can be the same.</summary>
    private static string NewTarget(ScriptedCreature script, ChangedEvent changed) =>
        changed.Taken.Faults.HasFlag(ScriptFaults.Target) && script.Casts.Find(c => c.Place == new ScriptPlace(ScriptPart.Event, changed.Index))?.How is { } how ? $" on {how.Target.Describe()}" : "";

    /// <summary>What the event does, with the times and the texts.</summary>
    private string Describe(ScriptedCreature script, int index, IReadOnlyList<ScriptSubject> subjects)
    {
        var place = new ScriptPlace(ScriptPart.Event, index);
        var casts = script.Casts.Where(c => c.Place == place).ToList();
        var ambient = script.Ambient.Where(a => a.Place == place).Select(a => a.Action.Describe(spells, emotes))
            .Concat(script.EmotesOfHits.Where(e => e.Place == place).Select(e => e.Describe(spells, emotes))).ToList();
        var does = casts.Select(c => $"{c.Describe()} {spells.Named(c.Spell)}")
            .Concat(ambient).Concat(subjects.Where(s => s.Kind is not (ScriptSubjectKind.Spell or ScriptSubjectKind.Credit) && !(ambient.Count > 0 && IsAmbient(s.Kind))).Select(Describe)).Distinct();
        var lines = script.Lines.Where(l => l.Place == place).ToList();
        does = does.Concat(script.Credits.Where(c => c.Place == place).Select(c => $"gives the credit for {c.Creature}"));
        if (subjects.Count == 0)
            does = does.Concat(script.EndsOfHits.Where(e => e.Place == place).Select(e => $"goes away when {spells.Named(e.Hit)} hits it"))
                .Concat(lines.Select(l => l.When is { } when ? $"a line {CombatLine.NameOf(when)}" : l.RepeatInFights is { } repeat ? $"every {repeat} in fights a line" : l.Hit is { } hit ? $"a line when {spells.Named(hit)} hits it" : "a line").Distinct());
        if (script.Started.TryGetValue(place, out var started) && started.Casts.Count > 0)
            does = does.Append($"{(started.AfterSpawn is { } after ? $"once {after} after its spawn casts" : "starts scripts which cast")} {spells.Named(started.Casts)}");
        // each action says one of its texts, and all actions say something
        var texts = lines.Select(l => string.Join(" or ", l.Texts.Distinct().Select(t => $"'{t}'"))).Distinct().ToList();
        return string.Join(", ", does) + (texts.Count > 0 ? $": {string.Join(lines.TrueForAll(l => l.Chance == CombatSpell.Always) ? " and " : " or ", texts)}" : "") + (script.EventModes.TryGetValue(index, out var modes) && !modes.HasFlag(DungeonModesExtensions.Everywhere) ? $" (only in {modes.Describe()})" : "");
    }

    private static bool IsAmbient(ScriptSubjectKind kind) => kind is ScriptSubjectKind.AmbientSpell or ScriptSubjectKind.AmbientEmotes or ScriptSubjectKind.AmbientLines;

    private string NameOf(ScriptSubject subject) => subject.Kind is ScriptSubjectKind.Spell or ScriptSubjectKind.AmbientSpell ? spells.Named(subject.Id) : Describe(subject);

    private string Describe(ScriptSubject subject) => subject.Kind switch
    {
        ScriptSubjectKind.Spell => $"casts {spells.Named(subject.Id)}",
        ScriptSubjectKind.AmbientSpell => $"casts {spells.Named(subject.Id)} outside of fights",
        ScriptSubjectKind.AmbientEmotes => "emotes outside of fights",
        ScriptSubjectKind.AmbientLines => "lines outside of fights",
        ScriptSubjectKind.AggroLine => $"a line {CombatLine.NameOf(CombatCast.Aggro)}",
        ScriptSubjectKind.DeathLine => $"a line {CombatLine.NameOf(CombatCast.Death)}",
        ScriptSubjectKind.SpawnLine => $"a line {CombatLine.NameOf(CombatCast.Spawn)}",
        ScriptSubjectKind.FightLine => $"a line {CombatLine.NameOf(CombatCast.Timed)}",
        ScriptSubjectKind.HitLine => $"a line when {spells.Named(subject.Id)} hits it",
        ScriptSubjectKind.HitEnd => $"goes away when {spells.Named(subject.Id)} hits it",
        ScriptSubjectKind.Credit => $"gives the credit for {subject.Id}",
        _ => "runs for help"
    };
}
