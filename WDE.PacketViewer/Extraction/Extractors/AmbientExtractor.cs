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
using WDE.PacketViewer.Extraction.Movement;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>What creatures do again and again outside of combat: random emotes and spells, as a draft of a script.</summary>
[AutoRegister]
[SingleInstance]
public class AmbientExtractor : ISniffCandidateExtractor
{
    private const int MinIntervals = 3;
    private const int GoodIntervals = 8;
    /// <summary>A timer is not that irregular: something else starts the action.</summary>
    private const int MaxSpread = 10;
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
    public string Description => "Emotes and spells repeated outside of combat with their timers, as a draft for the script tool of the core";

    /// <summary>What was seen of one repeated thing, for the reader of the suggestion.</summary>
    public sealed record SeenAction(uint Spell, IReadOnlyDictionary<uint, int> Emotes, IReadOnlyList<int> IntervalsMs, IReadOnlyDictionary<uint, int> Targets)
    {
        private const int Samples = 30;

        public static SeenAction Of(uint spell, AmbientObservation seen) => new(spell, seen.Emotes, seen.Intervals.Order().Take(Samples).ToList(), seen.TargetEntries);
    }

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        foreach (var record in observer.Observe(context.Sniffs, context.OnlyEntry))
        {
            var (entry, things) = (record.Entry, record.Actions);
            token.ThrowIfCancellationRequested();
            var triggered = things.Keys.SelectMany(spells.TriggeredSpells).ToHashSet();
            var repeated = things.Where(t => t.Value.Intervals.Count >= MinIntervals && !triggered.Contains(t.Key) &&
                                             (t.Key == AmbientRecord.Emotes || spells.SpellCount == 0 || spells.Exists(t.Key)))
                .OrderBy(t => t.Key).ToList();
            if (repeated.Count == 0 || database.GetCachedCreatureTemplate(entry) is not { } template)
                continue;
            var existing = context.ScriptsOf(template);
            if (existing != null && !context.IncludeExisting)
                continue;

            var actions = new List<AmbientAction>();
            var notes = new List<string>();
            foreach (var (spell, item) in repeated)
            {
                var (min, max) = Range(item.Intervals);
                var target = item.MostFrequentTarget;
                actions.Add(new AmbientAction
                {
                    Spell = spell, Emotes = item.Emotes.OrderByDescending(e => e.Value).Select(e => e.Key).ToList(),
                    TargetEntry = target, NeedsTarget = spell != AmbientRecord.Emotes && spells.NeedsTarget(spell), RepeatMin = min, RepeatMax = max
                });
                if (max > min * MaxSpread)
                    notes.Add("The pauses are too different for a timer: rather a scene (sniff_scene_draft), or a reaction to something");
                var what = spell == AmbientRecord.Emotes ? "emotes" : spells.Named(spell);
                notes.Add($"{what}: {item.Count} times by {item.Units.Count} creature(s), every {item.Intervals.Min() / 1000f:0.#} - {item.Intervals.Max() / 1000f:0.#} s" +
                          (target.HasValue ? $", on {target} {database.GetCachedCreatureTemplate(target.Value)?.Name}" : ""));
            }
            if (things.ContainsKey(AmbientRecord.Emotes))
                notes.Add("Emotes can belong to a talk of two creatures or to the stops of a path: check with sniff_events if they come at the same places or as answers");
            if (existing != null)
                notes.Add($"The creature acts by a script already ({existing}): merge, the tool replaces the whole script");

            if (context.PlayerSummons.NoteOf(entry, out var ofClass) is { } summon)
                notes.Insert(0, summon);

            result.Add(new SniffCandidate
            {
                Id = $"ambient:{entry}", Kind = Kind, Entry = entry, Notes = notes,
                SniffGuids = repeated.SelectMany(r => r.Value.Units).Distinct().Take(20).ToList(),
                Packets = repeated.SelectMany(r => r.Value.Packets).Order().Take(5).ToList(),
                Confidence = !ofClass && repeated.All(r => r.Value.Intervals.Count >= GoodIntervals) && actions.All(a => a.RepeatMax <= a.RepeatMin * MaxSpread) ? ExtractionConfidence.Medium : ExtractionConfidence.Low,
                Title = $"{template.Name} ({entry}): repeats {string.Join(", ", repeated.Select(r => r.Key == AmbientRecord.Emotes ? "emotes " + string.Join(", ", r.Value.Emotes.Keys.Select(e => parameters.Named("EmoteParameter", e))) : spells.Named(r.Key)))}",
                Details = repeated.Select(r => SeenAction.Of(r.Key, r.Value)).ToList(),
                Drafts = writers.Count > 0 ? await writers[0].Ambient(entry, actions) : []
            });
        }
    }

    /// <summary>Without the rare extremes: an action which was not seen makes one interval twice as long.</summary>
    public static (int min, int max) Range(List<int> intervals)
    {
        var sorted = intervals.Order().ToList();
        var cut = sorted.Count / 10;
        var min = sorted[cut] / 500 * 500;
        var max = (sorted[sorted.Count - 1 - cut] + 499) / 500 * 500;
        return (Math.Max(min, AmbientObserver.MinInterval), Math.Max(max, AmbientObserver.MinInterval));
    }
}
