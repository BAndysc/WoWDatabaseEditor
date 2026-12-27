using System;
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
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Extraction.Movement;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>What creatures do again and again outside of combat: random emotes, lines and spells, as a draft of a script.</summary>
[AutoRegister]
[SingleInstance]
public class AmbientExtractor : ISniffCandidateExtractor
{
    private const int MinIntervals = 3;
    private const int GoodIntervals = 8;
    private const int MaxTargetsTold = 5;
    /// <summary>After the spawn, or a fight.</summary>
    private const int BuffAfterMs = 1000;
    private const int MsPerMinute = 60_000;
    /// <summary>A timer is not that irregular: something else starts the action.</summary>
    private const int MaxSpread = AmbientObservation.MaxSpread;
    private readonly ICachedDatabaseProvider database;
    private readonly IDbcSpellService spells;
    private readonly IParameterFactory parameters;
    private readonly IReadOnlyList<ISniffScriptDraftWriter> writers;
    private readonly AmbientObserver observer;

    public AmbientExtractor(ICachedDatabaseProvider database, IDbcSpellService spells, IParameterFactory parameters, IEnumerable<ISniffScriptDraftWriter> writers)
    {
        this.parameters = parameters;
        this.database = database;
        this.spells = spells;
        this.writers = writers.ToList();
        observer = new AmbientObserver(spells);
    }

    public string Kind => "ambient";
    public string Description => "Emotes, spells and lines repeated outside of combat with their timers, as a draft for the script tool of the core";

    /// <summary>What was seen of one repeated thing, for the reader of the suggestion.</summary>
    public sealed record SeenAction(AmbientKind Kind, uint Spell, IReadOnlyDictionary<uint, int> Emotes, IReadOnlyDictionary<string, int> Lines,
        IReadOnlyList<int> IntervalsMs, IReadOnlyDictionary<uint, int> Targets)
    {
        private const int Samples = 30;

        public static SeenAction Of(AmbientKey what, AmbientObservation seen) =>
            new(what.Kind, what.Spell, seen.Emotes, seen.Lines.ToDictionary(l => l.Key, l => l.Value.Count), seen.Intervals.Order().Take(Samples).ToList(), seen.TargetEntries);
    }

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        foreach (var record in observer.Observe(context.Sniffs, context.OnlyEntry))
        {
            var (entry, things) = (record.Entry, record.Actions);
            token.ThrowIfCancellationRequested();
            var triggered = things.Keys.Where(t => t.Kind == AmbientKind.Spell).SelectMany(t => spells.TriggeredSpells(t.Spell)).ToHashSet();
            var repeated = things.Where(t => (t.Value.Intervals.Count >= MinIntervals || BuffDurationOf(record, t.Key, t.Value) != null) && t.Key.Kind switch
                {
                    AmbientKind.Spell => !triggered.Contains(t.Key.Spell) && (spells.SpellCount == 0 || spells.Exists(t.Key.Spell)),
                    AmbientKind.Lines => !t.Value.IsScene,
                    _ => true
                })
                .OrderByDescending(t => t.Key.Kind).ThenBy(t => t.Key.Spell).ToList();
            if (repeated.Count == 0 && record.Answers.Count == 0 || database.GetCachedCreatureTemplate(entry) is not { } template)
                continue;
            var existing = context.ScriptsOf(template);
            if (existing != null && !context.IncludeExisting)
                continue;

            var actions = new List<AmbientAction>();
            var isDrafted = repeated.Where(r => record.IsOfEntry(r.Key, r.Value) && BuffDurationOf(record, r.Key, r.Value) == null).ToDictionary(r => r.Key, r => r.Value);
            var next = record.Follows.Where(f => isDrafted.ContainsKey(AmbientKey.Of(f.Key)) && isDrafted.ContainsKey(AmbientKey.Of(f.Value.First)))
                .ToLookup(f => f.Value.First, f => (Spell: f.Key, f.Value.DelayMs, f.Value.Times));
            var follows = next.SelectMany(n => n).Select(n => AmbientKey.Of(n.Spell)).ToHashSet();
            // the others are cast instead of the first one
            var choices = record.Choices.Where(c => c.Spells.All(s => isDrafted.ContainsKey(AmbientKey.Of(s)) && !follows.Contains(AmbientKey.Of(s))
                && !next.Contains(s))).ToDictionary(c => c.Spells[0]);
            var others = choices.Values.SelectMany(c => c.Spells.Skip(1)).Select(AmbientKey.Of).ToHashSet();
            var notes = new List<string>();
            foreach (var answer in record.Answers.Values)
            {
                var (spell, to, _, count, _, hits, _) = answer.Reaction;
                var after = answer.Reaction.After;
                var when = $"{spells.Named(spell)}. It comes {answer.Reaction.Describe(spells.Named(to))} ({count} of {hits} times)";
                if (!answer.IsOfScript(spells))
                {
                    notes.Add($"Not in the draft: {when}" + (answer.IsOfSpell(spells) ? ": that spell casts it on its own" : answer.Reaction.GoesOn
                        ? ", and then again and again: an event of that hit begins with it, and no timer" : ": an event of that hit casts it, and no timer"));
                    continue;
                }
                notes.Add($"{when}: the draft has an event of that hit");
                actions.Add(new AmbientAction
                {
                    Kind = AmbientKind.Spell, Spell = spell, TargetEntry = answer.Seen.MostFrequentTarget, NeedsTarget = spells.NeedsTarget(spell), RepeatMin = 0, RepeatMax = 0,
                    Answers = new SpellAnswer(to, new TimeRange(TimeRounding.Down(after.Min), TimeRounding.Up(after.Max)))
                });
            }
            foreach (var (key, item) in repeated)
            {
                if (BuffDurationOf(record, key, item) is { } duration)
                {
                    actions.Add(new AmbientAction { Kind = key.Kind, Spell = key.Spell, FirstMs = BuffAfterMs, RepeatMin = duration, RepeatMax = duration });
                    notes.Add($"{NameOf(key, item)}: {item.Units.Count} creatures cast it on themselves, once each. " +
                        $"It is a buff of {duration / MsPerMinute} minutes, the draft casts it at once and again when it is over");
                    continue;
                }
                var choice = key.Kind == AmbientKind.Spell ? choices.GetValueOrDefault(key.Spell) : null;
                var regular = choice == null ? item.RegularPauses : null;
                var (min, max) = regular is { } pauses ? (TimeRounding.Down(pauses.Min), TimeRounding.Up(pauses.Max)) : Range(choice?.Pauses ?? item.Intervals);
                var target = item.MostFrequentTarget;
                if (!record.IsOfEntry(key, item))
                {
                    notes.Add($"Not in the draft: {NameOf(key, item)}. Only {item.Units.Count} of {record.UnitsWithTimeFor(item)} creatures did it, " +
                        "so it belongs to some spawns or to something near them: a script of the spawns, or a condition");
                    continue;
                }
                if (key.Kind == AmbientKind.Emotes && item.IsIrregular)
                {
                    notes.Add($"Not in the draft: {NameOf(key, item)}. {item.Count} times with pauses of {item.Intervals.Min() / 1000f:0.#} - " +
                        $"{item.Intervals.Max() / 1000f:0.#} s: rather gestures of a talk (sniff_scene_draft) or a reaction to something, no timer");
                    continue;
                }
                if (choice == null && !others.Contains(key) && item.Stops)
                {
                    notes.Add($"Not in the draft: {NameOf(key, item)}. {item.Count} times by {item.Units.Count} creature(s) with pauses of " +
                        $"{item.Intervals.Min() / 1000f:0.#} - {item.Intervals.Max() / 1000f:0.#} s, " +
                        $"but then nothing for up to {item.LongestSilence / 1000f:0.#} s: something starts it, and no timer. " +
                        "See sniff_events for what comes before");
                    continue;
                }
                if (follows.Contains(key) || others.Contains(key))
                    continue;
                if (choice != null)
                    notes.Add($"{string.Join(" or ", choice.Spells.Select(s => spells.Named(s)))}: " +
                        $"one of them comes every {min / 1000f:0.#} - {max / 1000f:0.#} s, each alone has no regular pauses. " +
                              (choice.Round.Count > 0 ? $"They come in the same order again and again ({string.Join(", ", choice.Round)}): " +
                                  "a list of these casts is closer to it than the draft, which casts a random one" : "So one timer casts a random one"));
                var after = key.Kind == AmbientKind.Spell ? next[key.Spell].OrderBy(n => n.DelayMs).ToList() : [];
                foreach (var (spell, delay, times) in after)
                    notes.Add($"{spells.Named(spell)} always comes {delay / 1000f:0.#} s after {spells.Named(key.Spell)} ({times} times): one event does both");
                actions.Add(new AmbientAction
                {
                    Kind = key.Kind, Spell = key.Spell, Line = key.Kind == AmbientKind.Lines ? LineOf(entry, item) : null,
                    Emotes = item.Emotes.OrderByDescending(e => e.Value).Select(e => e.Key).ToList(),
                    TargetEntry = target, NeedsTarget = key.Kind == AmbientKind.Spell && spells.NeedsTarget(key.Spell), RepeatMin = min, RepeatMax = max,
                    OrElse = choice == null ? [] : [.. choice.Spells.Skip(1).Select(s => new AmbientSpell(s, isDrafted[AmbientKey.Of(s)].MostFrequentTarget, spells.NeedsTarget(s)))],
                    Then = [.. after.Select(n => new AmbientFollower(n.Spell, n.DelayMs, isDrafted[AmbientKey.Of(n.Spell)].MostFrequentTarget, spells.NeedsTarget(n.Spell)))]
                });
                if (regular is { } usual)
                    notes.Add($"{NameOf(key, item)}: {item.Intervals.Count(pause => pause > usual.Max)} of {item.Intervals.Count} pauses were longer than the " +
                        $"timer, up to {item.Intervals.Max() / 1000f:0.#} s. The creature was busy then, or a condition stops it");
                if (max > min * MaxSpread && choice == null)
                    notes.Add("The pauses are too different for a timer: rather a scene (sniff_scene_draft), or a reaction to something");
                var what = NameOf(key, item);
                if (item.Units.Count * 2 < record.UnitsWithTimeFor(item))
                    notes.Add($"{what}: only {item.Units.Count} of {record.UnitsWithTimeFor(item)} creatures did it. Check if they have something in common, with the draft all of them do it");
                notes.Add($"{what}: {item.Count} times by {item.Units.Count} creature(s), every {item.Intervals.Min() / 1000f:0.#} - {item.Intervals.Max() / 1000f:0.#} s" +
                          (target.HasValue ? $", on {target} {database.GetCachedCreatureTemplate(target.Value)?.Name}" : ""));
                if (item.UnitsWithOwnLines() is { Count: > 0 } different)
                    notes.Add($"{what}: the creatures {string.Join(", ", different.Take(MaxTargetsTold))} have no line in common, " +
                        "with the draft each of them says all. Give each spawn a script with its own lines, or keep them apart with a condition");
                if (item.TargetEntries.Count > 1)
                {
                    var targets = item.TargetEntries.OrderByDescending(t => t.Value).Take(MaxTargetsTold)
                        .Select(t => $"{t.Key} {database.GetCachedCreatureTemplate(t.Key)?.Name} ({t.Value} times)");
                    notes.Add($"{what}: the draft casts it on {target?.ToString() ?? "itself"}, but the targets were {string.Join(", ", targets)}");
                }
            }
            if (things.ContainsKey(AmbientKey.Emotes))
                notes.Add("Emotes can belong to a talk of two creatures or to the stops of a path: check with sniff_events if they come at the same places or as answers");
            if (existing != null)
                notes.Add($"The creature acts by a script already ({existing}): {SniffCandidate.MergeHint}");

            if (context.PlayerSummons.NoteOf(entry, out var ofClass) is { } summon)
                notes.Insert(0, summon);

            result.Add(new SniffCandidate
            {
                Id = $"ambient:{entry}", Kind = Kind, Entry = entry, Notes = notes,
                SniffGuids = repeated.SelectMany(r => r.Value.Units).Distinct().Take(20).ToList(),
                Packets = repeated.SelectMany(r => r.Value.Packets).Order().Take(5).ToList(),
                Confidence = !ofClass && repeated.Count > 0
                    && repeated.All(r => record.ShareOf(r.Value) == AmbientShare.Most && r.Value.Intervals.Count >= GoodIntervals)
                    && actions.All(a => a.RepeatMax <= a.RepeatMin * MaxSpread) ? ExtractionConfidence.Medium : ExtractionConfidence.Low,
                Title = $"{template.Name} ({entry}): " + (repeated.Count > 0 ? $"repeats {string.Join(", ", repeated.Select(r => NameOf(r.Key, r.Value)))}"
                    : $"answers to spells with {string.Join(", ", record.Answers.Keys.Select(s => spells.Named(s)))}"),
                Details = repeated.Select(r => SeenAction.Of(r.Key, r.Value)).ToList(),
                Drafts = writers.Count > 0 && actions.Count > 0 ? await writers[0].Ambient(entry, actions, notes) : []
            });
        }
    }

    /// <returns>null = it is no buff which the creatures cast on themselves</returns>
    private int? BuffDurationOf(AmbientRecord record, AmbientKey key, AmbientObservation seen) =>
        key.Kind == AmbientKind.Spell && spells.BuffDurationOf(key.Spell) is { } duration && record.IsOwnBuff(seen, duration) ? duration : null;

    private string NameOf(AmbientKey key, AmbientObservation seen) => key.Kind switch
    {
        AmbientKind.Spell => spells.Named(key.Spell),
        AmbientKind.Emotes => "emotes " + string.Join(", ", seen.Emotes.Keys.Select(e => parameters.Named("EmoteParameter", e))),
        _ => $"'{seen.Lines.MaxBy(l => l.Value.Count).Key}'" + (seen.Lines.Count > 1 ? $" and {seen.Lines.Count - 1} other line(s)" : "")
    };

    /// <summary>The most frequent line, with the others.</summary>
    private static SceneStep LineOf(uint entry, AmbientObservation seen) => SceneStep.Saying(entry, seen.Lines.Values.OrderByDescending(l => l.Count).Select(l => l.First));

    /// <summary>Without the rare extremes: an action which was not seen makes one interval twice as long.</summary>
    public static (int min, int max) Range(IReadOnlyCollection<int> intervals)
    {
        var sorted = intervals.Order().ToList();
        var cut = sorted.Count / 10;
        var min = TimeRounding.Down(sorted[cut]);
        var max = TimeRounding.Up(sorted[^(1 + cut)]);
        return (Math.Max(min, AmbientObserver.MinInterval), Math.Max(max, AmbientObserver.MinInterval));
    }
}
