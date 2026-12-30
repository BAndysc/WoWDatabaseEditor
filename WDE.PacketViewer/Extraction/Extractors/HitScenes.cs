using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>What a creature does from the hit of a spell on.</summary>
/// <param name="Sniff">its index</param>
/// <param name="Guid">of the creature</param>
/// <param name="FromPacket">the hit</param>
/// <param name="ToPacket">the last thing which it does</param>
/// <param name="DurationMs">from the first to the last one</param>
/// <param name="IsWhole">it was in sight until it was back at its place, or gone</param>
internal readonly record struct HitPlay(int Sniff, string Guid, int FromPacket, int ToPacket, long DurationMs, bool IsWhole);

/// <summary>A spell sets off a creature, which speaks and then goes somewhere, e.g. back to its work: more than an answer on the spot.</summary>
/// <param name="Lines">what it says, and after which spell</param>
/// <param name="Plays">the best one first</param>
internal sealed record HitScene(HitLines Lines, IReadOnlyList<HitPlay> Plays)
{
    /// <summary>To what they go, the most visited first.</summary>
    public IReadOnlyList<VisitedTarget> Things { get; init; } = [];
}

/// <summary>Finds what creatures do from the hit of a spell on.</summary>
internal sealed class HitScenes(IReadOnlyList<SniffEventCollector> sniffs, HitLineFinder lines)
{
    /// <summary>After a longer pause it does something else.</summary>
    private const int MaxPauseMs = 8000;
    /// <summary>Who comes back to its place can work for some minutes before.</summary>
    private const int LongestRoundMs = 300_000, LongestMs = 60_000;
    /// <summary>What it does as soon as it is back.</summary>
    private const int AtHomeMs = 1500;
    /// <summary>The line comes so long after its usual time.</summary>
    private const int LateMs = 500;

    private readonly Dictionary<uint, HitScene?> found = new();

    /// <param name="entry">of the creatures</param>
    /// <returns>null = no spell makes them go anywhere</returns>
    public HitScene? Of(uint entry) => found.TryGetValue(entry, out var known) ? known : found[entry] = Find(entry);

    private HitScene? Find(uint entry)
    {
        if (lines.Find(entry) is not { StartsFight: false, Then.WalksAfterMs: not null } answers)
            return null;
        var texts = answers.Line.Texts.ToHashSet();
        var plays = new List<HitPlay>();
        for (int i = 0; i < sniffs.Count; ++i)
        {
            var visits = sniffs[i].Visits.Of(entry);
            foreach (var line in sniffs[i].Events)
                if (line is { Type: SniffEventType.Chat, Guid: { } guid, Text: { } text } && line.Entry == entry && texts.Contains(text) && HitBefore(sniffs[i].Events, line, answers) is { } hit
                    && PlayOf(i, guid, hit, line, visits is { AreItsWay: true } ? visits : null) is { } play)
                    plays.Add(play);
        }
        return plays.Count == 0 ? null : new HitScene(answers, [.. plays.OrderByDescending(p => p.IsWhole).ThenBy(p => p.IsWhole ? p.DurationMs : -p.DurationMs)])
        {
            Things = sniffs.Select(s => s.Visits.Of(entry)).OfType<EntryVisits>().Where(v => v.AreItsWay).MaxBy(v => v.Moves)?.Targets ?? []
        };
    }

    private static SniffEvent? HitBefore(IReadOnlyList<SniffEvent> events, SniffEvent line, HitLines answers)
    {
        SniffEvent? hit = null;
        for (int i = events.FirstAt(line.TimeMs - answers.After.Max - LateMs); i < events.Count && events[i].Packet < line.Packet; ++i)
            if (events[i] is { Type: SniffEventType.SpellCast } cast && cast.Spell == answers.To && cast.IsOn(line.Guid!))
                hit = cast;
        return hit;
    }

    /// <param name="sniff">its index</param>
    /// <param name="guid">of the creature</param>
    /// <param name="hit">which sets it off</param>
    /// <param name="line">what it says then</param>
    /// <param name="visits">it works at things and comes back to its place then, null = it doesn't come back</param>
    private HitPlay? PlayOf(int sniff, string guid, SniffEvent hit, SniffEvent line, EntryVisits? visits)
    {
        var last = line;
        long end = line.TimeMs;
        bool isWhole = false, hasWorked = false;
        foreach (var e in sniffs[sniff].EventsByGuid[guid])
        {
            if (e.Packet <= line.Packet && e.TimeMs < line.TimeMs)
                continue;
            if (e.Type is SniffEventType.Death or SniffEventType.CombatEnter or SniffEventType.OutOfRange
                || e.Type == SniffEventType.Chat && e.Packet > line.Packet && line.Text == e.Text
                || e.TimeMs - hit.TimeMs > (visits != null ? LongestRoundMs : LongestMs) || visits == null && e.TimeMs - end > MaxPauseMs)
                break;
            if (isWhole && (e.Type == SniffEventType.Move || e.TimeMs - end > AtHomeMs))
                break;
            if (e.Type == SniffEventType.Despawn)
                isWhole = true;
            else if (!SceneBuilder.IsStep(e))
                continue;
            last = e;
            if (!isWhole || e.TimeMs > end)
                end = e.TimeMs + (e.Type == SniffEventType.Move ? e.DurationMs ?? 0 : 0);
            if (e.Type == SniffEventType.Despawn)
                break;
            if (e.Type == SniffEventType.Move && visits != null)
            {
                // (a place which it goes to twice can also be another thing)
                isWhole = hasWorked && visits.Returns.Contains(e.Packet);
                hasWorked |= visits.Of(e.Packet) != null;
            }
        }
        return last.Packet == line.Packet ? null : new HitPlay(sniff, guid, hit.Packet, last.Packet, last.TimeMs - hit.TimeMs, isWhole);
    }
}
