using System.Collections.Generic;
using System.Linq;
using System.Threading;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>Creatures without a script which wait for the death of somebody, e.g. prisoners for the one of their jailer: scenes which begin with that death.</summary>
internal sealed class DeathSceneReader(ICachedDatabaseProvider database)
{
    /// <summary>In the details.</summary>
    private const int ShownPlays = 10;
    /// <summary>After a longer pause it does something else.</summary>
    private const int MaxPauseMs = 10_000;
    private const int LongestMs = 60_000;
    private const int ManyAnswers = 5;

    /// <summary>Of the suggestion.</summary>
    public static string IdOf(uint entry, uint dead) => $"{SceneExtractor.KindName}:{entry}:death:{dead}";

    public List<SniffCandidate> Find(SniffExtractionContext context, CancellationToken token)
    {
        var result = new List<SniffCandidate>();
        foreach (var entry in context.Creatures.Select(c => c.Entry).Distinct())
        {
            token.ThrowIfCancellationRequested();
            if (context.OnlyEntry is { } only && only != entry || database.GetCachedCreatureTemplate(entry) is not { } template || context.ScriptsOf(template) != null && !context.IncludeExisting
                || context.HasNothingToScript(entry) || context.DeathAnswers.Of(entry) is not { } answers)
                continue;
            result.Add(Suggest(context, template, answers));
        }
        return result;
    }

    private SniffCandidate Suggest(SniffExtractionContext context, ICreatureTemplate template, AnswersToDeath answers)
    {
        var plays = answers.Answers.Select(a => PlayOf(context.Sniffs[a.Sniff], a)).OrderByDescending(p => p.IsWhole).ThenBy(p => p.IsWhole ? p.DurationMs : -p.DurationMs).ToList();
        var best = plays[0];
        var dead = $"{database.GetCachedCreatureTemplate(answers.Dead)?.Name} ({answers.Dead})";
        var texts = answers.Answers.Select(a => a.Line.Text!).Distinct().ToList();
        var whole = plays.Count(p => p.IsWhole);
        List<string> notes =
        [
            $"The death of {dead} next to it starts all of it: after {answers.Answered} of {answers.Deaths} deaths it did something, {answers.Answers.Count} times it said a line ({texts.Count} different). The draft gives the event to {answers.Dead}, which sends a signal to the closest {template.Entry}",
            whole > 0 ? $"{whole} of {plays.Count} plays were seen up to the end{(whole > 1 ? ", the scene is the shortest one of them" : ", that one is the scene")}" : "No play was seen up to the end: look at what it does last"
        ];
        if (context.ScriptsOf(template) is { } existing)
            notes.Add($"The creature acts by a script already ({existing}): {SniffCandidate.MergeHint}");
        return new SniffCandidate
        {
            Id = IdOf(template.Entry, answers.Dead), Kind = SceneExtractor.KindName, Entry = template.Entry, Notes = notes,
            SniffGuids = [.. plays.Select(p => p.Guid).Distinct().Take(SniffCandidate.MaxGuids)], Packets = [best.FromPacket, best.ToPacket],
            Scene = new SniffSceneRange(best.Sniff, best.FromPacket, best.ToPacket, [best.Guid]) { StartedByDeathOf = answers.Dead },
            Confidence = answers.Answers.Count >= ManyAnswers ? ExtractionConfidence.High : ExtractionConfidence.Medium,
            Title = $"{template.Name} ({template.Entry}): the death of {dead} sets it off, it says \"{SceneText.Shorten(answers.Answers.First(a => a.Line.Guid == best.Guid).Line.Text!)}\"",
            Summary = texts,
            Details = new
            {
                sniff = best.Sniff, fromPacket = best.FromPacket, toPacket = best.ToPacket, actors = new[] { best.Guid },
                plays = plays.Skip(1).Take(ShownPlays).Select(p => new { sniff = p.Sniff, guid = p.Guid, fromPacket = p.FromPacket, toPacket = p.ToPacket, isWhole = p.IsWhole }).ToList()
            }
        };
    }

    private static HitPlay PlayOf(SniffEventCollector sniff, DeathAnswer answer)
    {
        var (last, end, isWhole) = (answer.Line, answer.Line.TimeMs, false);
        foreach (var e in sniff.EventsByGuid[answer.Line.Guid!])
        {
            if (e.Packet <= answer.Line.Packet)
                continue;
            if (e.Type is SniffEventType.Death or SniffEventType.CombatEnter or SniffEventType.OutOfRange || e.TimeMs - end > MaxPauseMs || e.TimeMs - answer.Death.TimeMs > LongestMs)
                break;
            isWhole = e.Type == SniffEventType.Despawn;
            if (!isWhole && !SceneBuilder.IsStep(e))
                continue;
            last = e;
            if (isWhole)
                break;
            end = e.TimeMs + (e.Type == SniffEventType.Move ? e.DurationMs ?? 0 : 0);
        }
        return new HitPlay(answer.Sniff, answer.Line.Guid!, answer.Death.Packet, last.Packet, last.TimeMs - answer.Death.TimeMs, isWhole);
    }
}
