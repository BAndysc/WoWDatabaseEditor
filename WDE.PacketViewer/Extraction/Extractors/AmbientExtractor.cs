using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Parameters;
using WDE.Common.Services;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>What creatures do again and again outside of combat: random emotes, lines and spells, as a draft of a script.</summary>
[AutoRegister]
[SingleInstance]
public class AmbientExtractor : ISniffCandidateExtractor
{
    private const int MinIntervals = 3;
    private const int GoodIntervals = 8;
    private readonly ICachedDatabaseProvider database;
    private readonly IDbcSpellService spells;
    private readonly AmbientNamer namer;
    private readonly EmoteNames emotes;
    private readonly IReadOnlyList<ISniffScriptDraftWriter> writers;
    private readonly AmbientObserver observer;
    private readonly ISniffScriptUsageProvider? scriptUsage;
    private readonly SpellsWithoutScript withoutScript;
    private readonly ICastsOfOtherScriptsProvider? castsOfOthers;

    public AmbientExtractor(ICachedDatabaseProvider database, IDbcSpellService spells, EmoteNames emotes, IEnumerable<ISniffScriptDraftWriter> writers,
        IEnumerable<ISniffScriptUsageProvider> scriptUsage, SpellsWithoutScript withoutScript, IEnumerable<ICastsOfOtherScriptsProvider> castsOfOthers)
    {
        this.castsOfOthers = castsOfOthers.FirstOrDefault();
        this.withoutScript = withoutScript;
        namer = new AmbientNamer(spells, emotes);
        this.emotes = emotes;
        this.database = database;
        this.spells = spells;
        this.writers = writers.ToList();
        this.scriptUsage = scriptUsage.FirstOrDefault();
        observer = new AmbientObserver(spells);
    }

    public const string KindName = "ambient";
    public string Kind => KindName;
    public string Description => "Emotes, spells and lines repeated outside of combat with their timers, as a draft for the script tool of the core";

    /// <summary>What was seen of one repeated thing, for the reader of the suggestion.</summary>
    public sealed record SeenAction(AmbientKind Kind, uint Spell, IReadOnlyDictionary<uint, int> Emotes, IReadOnlyDictionary<string, int> Lines,
        IReadOnlyList<int> IntervalsMs, IReadOnlyDictionary<uint, int> Targets)
    {
        private const int Samples = 30;

        public static SeenAction Of(AmbientKey what, AmbientObservation seen) =>
            new(what.Kind, what.Spell, seen.Emotes, seen.Lines.ToDictionary(l => l.Key, l => l.Value.Count), seen.Intervals.Order().Take(Samples).ToList(), seen.TargetEntries);
    }

    private bool IsSeenOften(AmbientRecord record, AmbientKey key, AmbientObservation seen) => record.OnceAfterSpawn(key, seen, spells) != null
        ? seen.Count >= GoodIntervals
        : record.ShareOf(seen) == AmbientShare.Most && seen.Intervals.Count >= GoodIntervals;

    private IEnumerable<string> WhatItDoes(AmbientRecord record, IReadOnlyCollection<EndlessChannel> beams, IReadOnlyCollection<KeyValuePair<AmbientKey, AmbientObservation>> repeated,
        IReadOnlyCollection<uint> afterHits)
    {
        if (afterHits.Count > 0)
            yield return $"casts {spells.Named(afterHits)} after hits";
        if (beams.Count > 0)
            yield return $"channels {spells.Named(beams.Select(c => c.Spell))}";
        if (repeated.Count > 0)
        {
            var once = repeated.ToLookup(r => record.OnceAfterSpawn(r.Key, r.Value, spells) != null, r => namer.NameOf(r.Key, r.Value));
            if (once[true].Any())
                yield return $"casts {string.Join(", ", once[true])} after its spawn";
            if (once[false].Any())
                yield return $"repeats {string.Join(", ", once[false])}";
        }
        if (record.LinesOfHits is { } said)
            yield return $"says {said.Line.Lines.Count()} different line(s) after hits of {spells.Named(said.To)}";
        if (record.EndsOfHits.Count > 0)
            yield return $"goes away after hits of {spells.Named(record.EndsOfHits.Select(e => e.Hit))}";
        if (repeated.Count == 0 && (record.Answers.Count > 0 || record.AnswersToSeveral.Count > 0 || record.EmotesOfHits != null))
        {
            var answers = record.Answers.Keys.Concat(record.AnswersToSeveral.Select(a => a.Reaction.Spell)).Distinct().Select(s => spells.Named(s)).ToList();
            if (record.EmotesOfHits is { } played)
                answers.Add(namer.NameOf(AmbientKey.Emotes, played.Seen));
            yield return $"answers to spells with {string.Join(", ", answers)}";
        }
    }

    /// <summary>What it did again and again, or after each spawn.</summary>
    private List<KeyValuePair<AmbientKey, AmbientObservation>> RepeatedOf(AmbientRecord record)
    {
        var triggered = record.Actions.Keys.Where(t => t.Kind == AmbientKind.Spell).SelectMany(t => spells.TriggeredSpells(t.Spell)).ToHashSet();
        bool IsOfScript(AmbientKey key, AmbientObservation seen) =>
            seen.Intervals.Count >= MinIntervals || key.Kind == AmbientKind.Spell && record.Choices.Any(c => c.Round.Contains(key.Spell)) || record.OnceAfterSpawn(key, seen, spells) != null || record.BuffDurationOf(key, seen, spells) != null;
        var repeated = record.Actions.Where(t => IsOfScript(t.Key, t.Value) && t.Key.Kind switch
            {
                AmbientKind.Spell => !triggered.Contains(t.Key.Spell) && (spells.SpellCount == 0 || spells.Exists(t.Key.Spell)),
                AmbientKind.Lines => !t.Value.IsScene,
                _ => true
            })
            .OrderByDescending(t => t.Key.Kind).ThenBy(t => t.Key.Spell).ToList();
        if (record.LinesOfHits != null)
            repeated.RemoveAll(t => t.Key.Kind == AmbientKind.Lines);
        return repeated;
    }

    private enum TalkScript
    {
        /// <summary>The author has to write it.</summary>
        None,
        Drafted,
        /// <summary>The draft of the partner has it.</summary>
        OfPartner
    }

    /// <summary>The script of one of the two plays the gestures of both, when they have one timer.</summary>
    private async Task<TalkScript> FindScriptOfTalk(uint entry, TalkPartner? talk)
    {
        if (talk is not { Clock: not null, Gestures: not null } both || both.Entry == entry || writers is not [{ PlaysEmotesOfPartner: true }, ..])
            return TalkScript.None;
        // (with more spawns the closest one can be of another pair)
        foreach (var one in (uint[])[entry, both.Entry])
            if ((await database.GetSpawnsOfCreatureAsync(one)).Count() > 1)
                return TalkScript.None;
        return both.Entry < entry ? TalkScript.OfPartner : TalkScript.Drafted;
    }

    private static void AddTalk(AmbientObservation own, TalkPartner talk, TalkScript script, List<AmbientAction> actions, List<string> notes)
    {
        if (script == TalkScript.OfPartner)
        {
            notes.Insert(0, $"{talk.DescribePair()} The draft of {talk.Entry} plays the gestures of both, this one has none. When the script of this one has a timer of gestures, take that out");
            return;
        }
        var clock = talk.Clock!.Value;
        actions.Add(new AmbientAction
        {
            Kind = AmbientKind.Emotes, Emotes = [.. own.Emotes.OrderByDescending(e => e.Value).Select(e => e.Key)], EmoteTimes = own.Emotes, OrPartner = new EmotePartner(talk.Entry, talk.Gestures!, talk.Yards),
            RepeatMin = (int)TimeRounding.Nearest(clock.Min), RepeatMax = (int)TimeRounding.Nearest(clock.Max)
        });
        notes.Insert(0, $"{talk.DescribePair()} A gesture of one of them comes every {clock}: the draft has one timer, which plays a gesture of this one or of {talk.Entry}. " +
                        $"When the script of {talk.Entry} has a timer of gestures, take that out");
    }

    /// <summary>What else can be the reason of what the draft does.</summary>
    private void AddNotes(SniffExtractionContext context, AmbientRecord record, IReadOnlyList<AmbientAction> actions, TalkPartner? talk, TalkScript script, IReadOnlyDictionary<uint, HitCause> causes, List<string> notes)
    {
        var (entry, things) = (record.Entry, record.Actions);
        if (talk is { } partner)
        {
            if (script == TalkScript.None)
                notes.Insert(0, DraftQuestion.Of(partner.Describe()));
        }
        else if (things.ContainsKey(AmbientKey.Emotes) && CrowdGesture.Find(context.EmotesAndLines, entry) is { } crowd)
            notes.Insert(0, DraftQuestion.Of(crowd.Describe(database.GetCachedCreatureTemplate(crowd.Speaker)?.Name ?? "a creature", emotes.Of(crowd.Emote))));
        else if (things.ContainsKey(AmbientKey.Emotes) && SynchronousGesture.Find(context.EmotesAndLines, entry, context.AreNear) is { } together)
            notes.Insert(0, DraftQuestion.Of(together.Describe(database.GetCachedCreatureTemplate(together.Partner)?.Name ?? "another creature")));
        else if (things.ContainsKey(AmbientKey.Emotes))
            notes.Add("Emotes can belong to a talk of two creatures: check with sniff_events if they come as answers");
        if (actions.Where(a => a.Kind == AmbientKind.Spell).Select(a => a.Spell).Distinct().ToList() is { Count: > 0 } drafted &&
            SpawnsElsewhere.Find(context.CreatureSpawns.GetValueOrDefault(entry) ?? [], [.. context.Creatures.Where(c => c.Entry == entry)],
                drafted.Select(AmbientKey.Of).Where(things.ContainsKey).SelectMany(k => things[k].Units).ToHashSet()) is { } elsewhere)
            notes.Add(DraftQuestion.Of(elsewhere.Describe(spells.Named(drafted))));
        if (actions.Where(a => a.Kind == AmbientKind.Spell).Select(a => a.Spell).ToHashSet() is { Count: > 0 } casts && SynchronousGesture.FindCasts(context.Casts, entry, casts) is { } duet)
            notes.Insert(0, DraftQuestion.Of(duet.DescribeCasts(duet.Partner == entry ? "Another one of the entry" : $"{database.GetCachedCreatureTemplate(duet.Partner)?.Name ?? "Another creature"} ({duet.Partner})")));
        foreach (var spell in actions.Where(a => a.Kind == AmbientKind.Spell).Select(a => a.Spell).Distinct().Where(spells.NeedsConditions))
            notes.Add($"{SpellTargetCheck.AskForConditions(spells.Named(spell), "whom it hits or where it goes")}. Without them it takes anything which is near, or fails");
        if (CoverageExtractor.RoundOf(context, context.Creatures.Where(c => c.Entry == entry)) is { } round)
            notes.Insert(0, DraftQuestion.Of(round.Describe()));
        if (context.RoutineOf(entry) is { } routine)
            notes.Insert(0, DraftQuestion.Of(routine.Hint));
        foreach (var (spell, cause) in causes)
            notes.Insert(0, DraftQuestion.Of($"{spells.Named(spell)} is not in the draft. {cause.Describe(spells)}"));
    }

    /// <summary>The spells which come after hits, though each hit has not the same answer.</summary>
    private static Dictionary<uint, HitCause> CausesOf(SniffExtractionContext context, uint entry, IEnumerable<KeyValuePair<AmbientKey, AmbientObservation>> repeated)
    {
        var causes = new Dictionary<uint, HitCause>();
        var units = context.Creatures.Where(c => c.Entry == entry).SelectMany(c => c.Sightings.Select(s => s.Sniff).Distinct().Select(s => (Sniff: s, c.GuidString))).ToList();
        foreach (var (key, _) in repeated)
            if (key.Kind == AmbientKind.Spell && context.Hits.CauseOf([.. units.Select(u => new SeenHits.Deeds(u.Sniff, u.GuidString,
                    [.. context.Sniffs[u.Sniff].EventsByGuid[u.GuidString].Where(e => e.Type == SniffEventType.SpellCast && e.Spell == key.Spell && e.InCombat != true).Select(e => e.TimeMs)]))
                    .Where(d => d.TimesMs.Count > 0)]) is { } cause)
                causes[key.Spell] = cause;
        return causes;
    }

    /// <summary>The scripts of single spawns channel already.</summary>
    private async Task TakeOutChannelsOfSpawns(SniffExtractionContext context, AmbientRecord record)
    {
        if (castsOfOthers == null || record.EndlessChannels.Count == 0 || context.CreatureSpawns.GetValueOrDefault(record.Entry) is not { Count: > 0 } spawns)
            return;
        var others = await castsOfOthers.Of(record.Entry, [.. spawns.Select(s => s.Guid)], [.. record.EndlessChannels.Select(c => c.Spell).Distinct()]);
        record.EndlessChannels = [.. record.EndlessChannels.Where(c => !others.Cast([c.Spell], c.Units.Count))];
    }

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        var partners = new TalkPartners(context.Sniffs, context.Creatures, entry => database.GetCachedCreatureTemplate(entry)?.Name);
        var atStops = new PathStopReader(context.Sniffs, spells, context.StopHabitsOf).PacketsOf(context.Creatures);
        var records = observer.Observe(context.Sniffs, context.OnlyEntry, atStops);
        await CoreSpellScripts.TakeOut(records, database);
        (await ScriptsOfOthers.Load(scriptUsage, records, [])).TakeOut(records);
        foreach (var record in records)
        {
            var entry = record.Entry;
            token.ThrowIfCancellationRequested();
            var auras = (await database.GetCreatureTemplateAddon(entry)).AuraSpells().ToHashSet();
            record.TakeOutCastsOf(auras, spells);
            await TakeOutChannelsOfSpawns(context, record);
            record.FindScattered(context.Creatures, spells);
            // (a scene has the lines and all what comes then)
            if (context.HitScenes.Of(entry) != null)
                record.LinesOfHits = null;
            var repeated = RepeatedOf(record);
            var talk = repeated.Exists(t => t.Key == AmbientKey.Emotes) ? partners.Of(entry) : null;
            if (talk is { Role: TalkRole.Answers })
                repeated.RemoveAll(t => t.Key == AmbientKey.Emotes);
            var causes = CausesOf(context, entry, repeated);
            repeated.RemoveAll(t => t.Key.Kind == AmbientKind.Spell && causes.ContainsKey(t.Key.Spell));
            var beams = record.EndlessChannels.Where(c => c is { Target: not null, After: null }).ToList();
            if (repeated.Count == 0 && record.Answers.Count == 0 && record.AnswersToSeveral.Count == 0 && record.EmotesOfHits == null && record.LinesOfHits == null && record.EndsOfHits.Count == 0 && beams.Count == 0 && causes.Count == 0 || database.GetCachedCreatureTemplate(entry) is not { } template)
                continue;
            var existing = context.ScriptsOf(template);
            if (existing != null && !context.IncludeExisting || context.HasNothingToScript(entry))
                continue;

            var script = await FindScriptOfTalk(entry, talk);
            var (actions, notes) = new AmbientPlanner(record, script == TalkScript.None ? repeated : [.. repeated.Where(r => r.Key != AmbientKey.Emotes)], namer, spells, database, auras, context.CreatureSpawns.GetValueOrDefault(entry)?.Count ?? 0,
                [.. context.Creatures.Where(c => c.Entry == entry)]).Plan();
            // (the auras are suggested as an addon, there is nothing to script)
            if (context.OnlyEntry == null && actions.Count == 0 && beams.Count == 0 && causes.Count == 0 && repeated.Count > 0 && record.LinesOfHits == null
                && repeated.TrueForAll(r => r.Key.Kind == AmbientKind.Spell && r.Value.OnSelf == r.Value.Count && spells.IsOnlyEndlessAura(r.Key.Spell)))
                continue;
            if (script != TalkScript.None)
                AddTalk(record.Actions[AmbientKey.Emotes], talk!.Value, script, actions, notes);
            AddNotes(context, record, actions, talk, script, causes, notes);
            if (await withoutScript.NoteOf(actions.Where(a => a.Kind == AmbientKind.Spell).Select(a => a.Spell), context.HitLines) is { } idle)
                notes.Add(idle);
            if (existing != null)
                notes.Add($"The creature acts by a script already ({existing}): {SniffCandidate.MergeHint}");
            var summon = context.PlayerSummons.Of(entry);
            if (summon is { } ofPlayer)
                notes.Insert(0, ofPlayer.Note);

            result.Add(new SniffCandidate
            {
                Id = $"ambient:{entry}", Kind = Kind, Entry = entry, Notes = notes,
                SniffGuids = beams.SelectMany(c => c.Units).Concat(repeated.SelectMany(r => r.Value.Units)).Distinct().Take(SniffCandidate.MaxGuids).ToList(),
                Packets = beams.SelectMany(c => c.Packets).Concat(repeated.SelectMany(r => r.Value.Packets)).Concat(causes.Values.Select(c => c.Packet)).Concat(record.LinesOfHits?.Packets ?? []).Concat(record.EndsOfHits.SelectMany(e => e.Packets)).Order().Take(SniffCandidate.MaxPackets).ToList(),
                Confidence = (talk == null || script == TalkScript.Drafted) && summon is not { IsOfClass: true } && (repeated.Count + beams.Count > 0 || record.LinesOfHits is { IsSure: true }) && beams.All(c => c.IsOfMost) && repeated.All(r => IsSeenOften(record, r.Key, r.Value))
                    && actions.All(a => a.RepeatMax <= a.RepeatMin * AmbientObservation.MaxSpread) ? ExtractionConfidence.Medium : ExtractionConfidence.Low,
                Title = $"{template.Name} ({entry}): {string.Join("; ", WhatItDoes(record, beams, repeated, causes.Keys))}",
                Details = repeated.Select(r => SeenAction.Of(r.Key, r.Value)).ToList(),
                Drafts = writers.Count > 0 && actions.Count > 0 ? await writers[0].Ambient(entry, actions, notes) : []
            });
        }
    }
}
