using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>Creatures which give up in a fight instead of dying, when their script does not do it, or not with that health.</summary>
internal sealed class SurrenderReader(ICachedDatabaseProvider database, CombatObserver observer, ISniffScriptReader? scripts)
{
    /// <summary>Who stays there: what it does so long after it gave up belongs to it.</summary>
    private const int EndingMs = 12000;
    /// <summary>Who despawns later than that does it for another reason.</summary>
    private const int LongestMs = 60000;
    /// <summary>Between two plays of the same scene the player is not always near.</summary>
    private const int EnoughPlays = 2;

    /// <summary>One time when it gave up, with all what it did then.</summary>
    /// <param name="Sniff">its index</param>
    /// <param name="Surrender">as the fights show it</param>
    /// <param name="FromPacket">the first thing which it did in that moment, e.g. it casts the aura which lets it lie there</param>
    /// <param name="ToPacket">the last thing which it did</param>
    /// <param name="Lines">what it said</param>
    private readonly record struct Ending(int Sniff, Surrender Surrender, int FromPacket, int ToPacket, IReadOnlyList<string> Lines);

    public async Task<List<SniffCandidate>> Find(SniffExtractionContext context, IReadOnlyList<SeenScene> scenes, CancellationToken token)
    {
        var result = new List<SniffCandidate>();
        foreach (var record in context.CombatRecordsOf(observer, token))
        {
            token.ThrowIfCancellationRequested();
            if (record.Surrenders.Count == 0 || database.GetCachedCreatureTemplate(record.Entry) is not { } template || context.HasNothingToScript(record.Entry))
                continue;
            var endings = record.Surrenders.Select(s => EndingOf(context.Sniffs, s)).OfType<Ending>().ToList();
            // (a longer talk afterwards is a scene of its own, which starts with it)
            if (endings.Count == 0 || endings.Exists(e => scenes.Any(s => s.Sniff == e.Sniff && s.FromPacket <= e.ToPacket && s.ToPacket >= e.Surrender.Packet && s.Actors.Contains(e.Surrender.Guid))))
                continue;
            // nobody hears what it says from far away
            var ending = endings.OrderByDescending(e => e.Lines.Count).ThenBy(e => e.Surrender.Yards ?? float.MaxValue).First();
            var (isScripted, note) = await Compare(context, template, ending);
            if (!isScripted || context.IncludeExisting)
                result.Add(Suggest(template, record, ending, endings.Count, note));
        }
        return result;
    }

    private static Ending? EndingOf(IReadOnlyList<SniffEventCollector> sniffs, Surrender surrender)
    {
        for (int sniff = 0; sniff < sniffs.Count; ++sniff)
        {
            var events = sniffs[sniff].Events;
            var first = events.FirstOfPacket(surrender.Packet);
            while (first < events.Count && events[first].Packet == surrender.Packet && events[first].Guid != surrender.Guid)
                ++first;
            if (first == events.Count || events[first].Packet != surrender.Packet)
                continue;
            var (to, lines, isOver) = (surrender.Packet, new List<string>(), false);
            for (int i = first; i < events.Count && events[i].TimeMs - events[first].TimeMs <= (events[i].Packet <= surrender.LastPacket ? LongestMs : EndingMs); ++i)
            {
                // (after its own faction is back it does what it always does)
                if (events[i].Packet > to && isOver)
                    break;
                if (events[i].Guid != surrender.Guid)
                    continue;
                if (events[i].Type == SniffEventType.CombatEnter)
                    break;
                isOver |= events[i].Type is SniffEventType.Despawn or SniffEventType.OutOfRange || events[i].Type == SniffEventType.FactionChanged && events[i].Packet != surrender.Packet;
                to = Math.Max(to, events[i].Packet);
                if (events[i] is { Type: SniffEventType.Chat, Text: { Length: > 0 } text })
                    lines.Add(text);
            }
            return new Ending(sniff, surrender, FirstPacketOf(events, first), DespawnOf(events, first)?.Packet is { } gone ? Math.Max(to, gone) : to, lines);
        }
        return null;
    }

    internal static int FirstPacketOf(IReadOnlyList<SniffEvent> events, int change)
    {
        var from = change;
        for (int i = change - 1; i >= 0 && events[change].TimeMs - events[i].TimeMs <= SceneBuilder.SameMomentMs; --i)
            if (events[i].Guid == events[change].Guid && (events[i].Type == SniffEventType.Chat || events[i].Type == SniffEventType.SpellCast && events[i].IsOn(events[change].Guid!)))
                from = i;
        return events[from].Packet;
    }

    /// <summary>It goes, unless it fights again or gets its faction back before that. The player can have been away for a while</summary>
    internal static SniffEvent? DespawnOf(IReadOnlyList<SniffEvent> events, int change)
    {
        for (int i = change + 1; i < events.Count && events[i].TimeMs - events[change].TimeMs <= LongestMs; ++i)
            if (events[i].Guid != events[change].Guid || events[i].Packet == events[change].Packet)
                continue;
            else if (events[i].Type == SniffEventType.Despawn)
                return events[i];
            else if (events[i].Type is SniffEventType.CombatEnter or SniffEventType.Death or SniffEventType.FactionChanged)
                return null;
        return null;
    }

    /// <returns>whether its script does it already, and what the reader has to know about it</returns>
    private async Task<(bool IsScripted, string? Note)> Compare(SniffExtractionContext context, ICreatureTemplate template, Ending ending)
    {
        if (context.ScriptsOf(template) is not { } existing)
            return (false, null);
        if (scripts == null || !string.IsNullOrEmpty(template.ScriptName))
            return (true, $"It has {existing}, which can do it already");
        var script = await scripts.ReadCreature(template.Entry, template.Entry, ScriptDrafts.None);
        var atHealth = script.Lines.Where(l => l.Health != null && l.Texts.Any(text => ending.Lines.Any(said => SceneText.IsSameLine(text, said)))).ToList();
        if (atHealth.Count == 0)
            return ending.Lines.Any(script.Says) ? (true, "Its script says the line at another moment") : (false, "Its script has nothing of it with the health");
        var highest = atHealth.Max(l => l.Health!.Value.Max);
        return ending.Surrender.HealthPct is { } seen && highest > seen + VerificationLimits.HealthTolerance
            ? (false, $"Its script does it {atHealth[0].Health!.Value} already, in the sniff it fought on until it had {seen:0.#}%: the draft replaces that event")
            : (true, "Its script does it already");
    }

    private static SniffCandidate Suggest(ICreatureTemplate template, CombatRecord record, Ending ending, int plays, string? note)
    {
        var surrender = ending.Surrender;
        var health = surrender.HealthPct is { } pct ? $" with {pct:0.#}% health" : "";
        return new SniffCandidate
        {
            Id = $"{SceneExtractor.KindName}:{template.Entry}:surrender", Kind = SceneExtractor.KindName, Entry = template.Entry, SniffGuids = [surrender.Guid], Packets = [ending.FromPacket, ending.ToPacket],
            Scene = new SniffSceneRange(ending.Sniff, ending.FromPacket, ending.ToPacket, [surrender.Guid]),
            Confidence = plays >= EnoughPlays && plays * 2 >= record.Fights.Count ? ExtractionConfidence.High : ending.Lines.Count > 0 ? ExtractionConfidence.Medium : ExtractionConfidence.Low,
            Title = $"{template.Name} ({template.Entry}): gives up{health} instead of dying{(ending.Lines is [var line, ..] ? $", \"{SceneText.Shorten(line)}\"" : "")}",
            Notes = [.. note == null ? Array.Empty<string>() : [note], $"It gave up in {plays} of {record.Fights.Count} fights" + (surrender.Faction is { } faction ? $" and took the faction {faction}" : ", nobody could attack it any more"),
                .. surrender.HealthPct == null ? ["How much health it had left is not in the sniff: it got all of it back in that moment. The draft waits for 1%"] : Array.Empty<string>()],
            Summary = [.. ending.Lines],
            Details = new { sniff = ending.Sniff, fromPacket = ending.FromPacket, toPacket = ending.ToPacket, actors = new[] { surrender.Guid }, faction = surrender.Faction, healthPct = surrender.HealthPct, lines = ending.Lines }
        };
    }
}
