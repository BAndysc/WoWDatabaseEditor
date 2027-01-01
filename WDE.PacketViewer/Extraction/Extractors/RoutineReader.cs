using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>Creatures which do several things without a word, again and again in the same order: scenes, which a timer for each thing would tear apart.</summary>
internal sealed class RoutineReader(ICachedDatabaseProvider database, IDbcSpellService spells, EmoteNames emotes, ISniffScriptReader? scripts)
{
    private const int Many = 6;
    /// <summary>One of so many did it: the others do something else.</summary>
    private const int FewOf = 3;
    /// <summary>In percent, of the casts and emotes: a script which has so many of them plays it already.</summary>
    private const int MostOfIt = 60;

    /// <param name="context">the sniffs</param>
    /// <param name="scenes">with lines, they have what their speakers do</param>
    /// <param name="token">to stop</param>
    public async Task<List<SniffCandidate>> Find(SniffExtractionContext context, IReadOnlyList<SeenScene> scenes, CancellationToken token)
    {
        var result = new List<SniffCandidate>();
        var speakers = scenes.SelectMany(s => s.Actors).ToHashSet();
        foreach (var group in context.Creatures.GroupBy(c => c.Entry))
        {
            token.ThrowIfCancellationRequested();
            if (database.GetCachedCreatureTemplate(group.Key) is not { } template || !string.IsNullOrEmpty(template.ScriptName) || context.HasNothingToScript(group.Key) ||
                context.RoutineOf(group.Key) is not { } routine || routine.Plays.All(p => speakers.Contains(p.Guid)))
                continue;
            var existing = context.ScriptsOf(template);
            var known = existing == null || scripts == null ? [] : KnownOf(routine, await scripts.ReadCreature(template.Entry, template.Entry, ScriptDrafts.None));
            if (existing != null && (scripts == null || Amounts.IsAtLeast(known.Count, routine.Deeds.Count, MostOfIt)) && !context.IncludeExisting)
                continue;
            var candidate = Suggest(template, routine, group.Count());
            // (not all were seen for long, but more of them would have done it)
            if (routine.Creatures * FewOf <= group.Count())
                candidate.Notes.Add($"Only {routine.Creatures} of the {group.Count()} seen creatures did it: with a script of the entry all of them do" +
                                    ScriptOwners.Of(group, routine.Plays.Select(p => p.Guid).ToHashSet()).Describe(spell => spells.Named(spell)));
            if (known.Count > 0)
                candidate.Notes.Add($"Its script does {string.Join(", ", known.Select(NameOf))} already: take that out of the script, or it does it twice");
            result.Add(candidate);
        }
        return result;
    }

    /// <summary>What of it a script does at any time.</summary>
    private static List<StepKind> KnownOf(SilentRoutine routine, ScriptedCreature script)
    {
        var emotesOfScript = script.EmotesElsewhere.Concat(script.Ambient.SelectMany(a => a.Action.Emotes)).ToHashSet();
        return [.. routine.Deeds.Where(d => d.Kind == SceneStepKind.Cast ? script.AllCasts.Contains(d.Id) : emotesOfScript.Contains(d.Id))];
    }

    private SniffCandidate Suggest(ICreatureTemplate template, SilentRoutine routine, int seen)
    {
        var best = routine.Plays[0];
        List<string> notes =
        [
            $"{routine.Plays.Count} times by {routine.Creatures} of {seen.Creatures()}: {NameOf(routine.First)}, then {string.Join(", ", routine.Steps.Select(s => $"{NameOf(s.Step)} after {s.After}{(s.IsRare(routine) ? " (not each time)" : "")}"))}",
            "One list of actions plays all of it: a timer for each of them would tear them apart"
        ];
        if (best.More > 0)
            notes.Add($"{(best.More == 1 ? "One more step comes" : $"{best.More} more steps come")} after them (packet {best.ToPacket} is the last one), seen fewer times: the creature was often out of sight by then");
        return new SniffCandidate
        {
            Id = $"{SceneExtractor.KindName}:{template.Entry}:routine", Kind = SceneExtractor.KindName, Entry = template.Entry,
            SniffGuids = [best.Guid, .. routine.Plays.Select(p => p.Guid).Distinct().Where(g => g != best.Guid).Take(SniffCandidate.MaxGuids - 1)],
            Packets = [best.FromPacket, best.ToPacket], Scene = new SniffSceneRange(best.Sniff, best.FromPacket, best.ToPacket, [best.Guid]),
            Confidence = routine.Plays.Count >= Many && routine.Creatures > 1 ? ExtractionConfidence.High : ExtractionConfidence.Medium,
            Title = $"{template.Name} ({template.Entry}): the same {routine.Steps.Count + 1} steps {routine.Plays.Count} times, first {NameOf(routine.First)}",
            Notes = notes, Details = new { sniff = best.Sniff, fromPacket = best.FromPacket, toPacket = best.ToPacket, actors = new[] { best.Guid } }
        };
    }

    private string NameOf(StepKind step) => step.Kind switch
    {
        SceneStepKind.Cast => spells.Named(step.Id),
        SceneStepKind.Emote => $"emote {emotes.Of(step.Id)}",
        SceneStepKind.EmoteState => step.Id == 0 ? "no emote state" : $"emote state {emotes.Of(step.Id)}",
        SceneStepKind.StandState => $"stand state {step.Id}",
        SceneStepKind.Move => step.Id == HomeTrips.Home ? "its way back home" : "its way to another place",
        _ => "a line"
    };
}
