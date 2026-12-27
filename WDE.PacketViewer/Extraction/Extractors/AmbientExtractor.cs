using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Parameters;
using WDE.Common.Services;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;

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
    /// <summary>The same thing sooner is the same action: a spell on many targets.</summary>
    private const int MinInterval = 500;
    /// <summary>What a creature does right after the player spoke with it is an answer.</summary>
    private const int AnswerTime = 5000;

    private readonly ICachedDatabaseProvider database;
    private readonly IDbcSpellService spells;
    private readonly IParameterFactory parameters;
    private readonly IReadOnlyList<ISniffScriptDraftWriter> writers;

    public AmbientExtractor(ICachedDatabaseProvider database, IDbcSpellService spells, IParameterFactory parameters, IEnumerable<ISniffScriptDraftWriter> writers)
    {
        this.parameters = parameters;
        this.database = database;
        this.spells = spells;
        this.writers = writers.ToList();
    }

    public string Kind => "ambient";
    public string Description => "Emotes and spells repeated outside of combat with their timers, as a draft for the script tool of the core";

    /// <summary>One repeated thing of an entry. Spell 0 = the emotes, they share one timer.</summary>
    private sealed class Repeated
    {
        public List<int> Intervals { get; } = new();
        public Dictionary<uint, int> Emotes { get; } = new();
        public Dictionary<uint, int> TargetEntries { get; } = new();
        public HashSet<string> Units { get; } = new();
        public List<int> Packets { get; } = new();
        public int Count;
        public int OnSelf;
    }

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        var entries = new Dictionary<uint, Dictionary<uint, Repeated>>();
        foreach (var sniff in context.Sniffs)
        {
            var entryOf = sniff.Objects.GroupBy(o => o.Value.Guid).ToDictionary(o => o.Key, o => o.First().Key.Entry);
            var last = new Dictionary<(string guid, uint spell), long>();
            var inCombat = new HashSet<string>();
            var answersUntil = new Dictionary<string, long>();
            foreach (var e in sniff.Events)
            {
                if (e.Guid == null || e.Entry is not { } entry || !e.IsOfCreature ||
                    context.OnlyEntry.HasValue && entry != context.OnlyEntry)
                    continue;
                switch (e.Type)
                {
                    case SniffEventType.CombatEnter:
                        inCombat.Add(e.Guid);
                        Forget(last, e.Guid);
                        break;
                    case SniffEventType.CombatExit:
                        inCombat.Remove(e.Guid);
                        break;
                    case SniffEventType.Death or SniffEventType.Despawn or SniffEventType.OutOfRange:
                        inCombat.Remove(e.Guid);
                        Forget(last, e.Guid);
                        break;
                    case SniffEventType.Emote when e.Emote is > 0 and var emote && e.InCombat != true && !inCombat.Contains(e.Guid) &&
                                      e.TimeMs >= answersUntil.GetValueOrDefault(e.Guid):
                    {
                        if (Add(e, entry, 0) is { } item)
                            item.Emotes[(uint)emote] = item.Emotes.GetValueOrDefault((uint)emote) + 1;
                        break;
                    }
                    case SniffEventType.SpellCast when e.Spell is { } spell and not CombatExtractor.SpellDazed && e.InCombat != true && e.Triggered != true && e.ByPlayer != true && !spells.IsNoCombatSpell(spell) && !inCombat.Contains(e.Guid):
                    {
                        if (Add(e, entry, spell) is not { } item)
                            break;
                        var target = e.Target ?? (e.Targets is { Count: 1 } targets ? targets[0] : null);
                        if (target == null || target == e.Guid)
                            item.OnSelf++;
                        else if (entryOf.TryGetValue(target, out var targetEntry) && targetEntry != 0)
                            item.TargetEntries[targetEntry] = item.TargetEntries.GetValueOrDefault(targetEntry) + 1;
                        break;
                    }
                    default:
                        if (e.Type.IsQuest() || e.Type.IsGossip())
                            answersUntil[e.Guid] = e.TimeMs + AnswerTime;
                        break;
                }
            }

            Repeated? Add(SniffEvent e, uint entry, uint spell)
            {
                bool again = last.TryGetValue((e.Guid!, spell), out var before);
                if (again && e.TimeMs - before < MinInterval)
                    return null;
                last[(e.Guid!, spell)] = e.TimeMs;
                if (!entries.TryGetValue(entry, out var things))
                    things = entries[entry] = new();
                if (!things.TryGetValue(spell, out var item))
                    item = things[spell] = new Repeated();
                if (again)
                    item.Intervals.Add((int)(e.TimeMs - before));
                item.Count++;
                item.Units.Add(e.Guid!);
                item.Packets.Add(e.Packet);
                return item;
            }
        }

        foreach (var (entry, things) in entries)
        {
            token.ThrowIfCancellationRequested();
            var triggered = things.Keys.SelectMany(spells.TriggeredSpells).ToHashSet();
            var repeated = things.Where(t => t.Value.Intervals.Count >= MinIntervals && !triggered.Contains(t.Key) &&
                                             (t.Key == 0 || spells.SpellCount == 0 || spells.Exists(t.Key)))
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
                uint? target = item.TargetEntries.Count > 0 && item.TargetEntries.Values.Sum() > item.OnSelf
                    ? item.TargetEntries.MaxBy(t => t.Value).Key : null;
                actions.Add(new AmbientAction
                {
                    Spell = spell, Emotes = item.Emotes.OrderByDescending(e => e.Value).Select(e => e.Key).ToList(),
                    TargetEntry = target, NeedsTarget = spell != 0 && spells.NeedsTarget(spell), RepeatMin = min, RepeatMax = max
                });
                if (max > min * MaxSpread)
                    notes.Add("The pauses are too different for a timer: rather a scene (sniff_scene_draft), or a reaction to something");
                var what = spell == 0 ? "emotes" : spells.Named(spell);
                notes.Add($"{what}: {item.Count} times by {item.Units.Count} creature(s), every {item.Intervals.Min() / 1000f:0.#} - {item.Intervals.Max() / 1000f:0.#} s" +
                          (target.HasValue ? $", on {target} {database.GetCachedCreatureTemplate(target.Value)?.Name}" : ""));
            }
            if (things.ContainsKey(0))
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
                Title = $"{template.Name} ({entry}): repeats {string.Join(", ", repeated.Select(r => r.Key == 0 ? "emotes " + string.Join(", ", r.Value.Emotes.Keys.Select(e => parameters.Named("EmoteParameter", e))) : spells.Named(r.Key)))}",
                Details = repeated.Select(r => new
                {
                    spell = r.Key, emotes = r.Value.Emotes, intervalsMs = r.Value.Intervals.Order().Take(30).ToList(), targets = r.Value.TargetEntries
                }).ToList(),
                Drafts = writers.Count > 0 ? await writers[0].Ambient(entry, actions) : Array.Empty<SniffScriptDraft>()
            });
        }
    }

    private static void Forget(Dictionary<(string guid, uint spell), long> last, string guid)
    {
        foreach (var key in last.Keys.Where(k => k.guid == guid).ToList())
            last.Remove(key);
    }

    /// <summary>Without the rare extremes: an action which was not seen makes one interval twice as long.</summary>
    public static (int min, int max) Range(List<int> intervals)
    {
        var sorted = intervals.Order().ToList();
        var cut = sorted.Count / 10;
        var min = sorted[cut] / 500 * 500;
        var max = (sorted[sorted.Count - 1 - cut] + 499) / 500 * 500;
        return (Math.Max(min, MinInterval), Math.Max(max, MinInterval));
    }
}
