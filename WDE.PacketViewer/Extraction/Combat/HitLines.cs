using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>What creatures say when a spell hits them, e.g. the one of a quest item. Also in fights.</summary>
/// <param name="To">the spell</param>
/// <param name="AllBefore">all spells which hit them each time, e.g. also the one which that casts</param>
/// <param name="Count">of the lines</param>
/// <param name="Hits">how many times it hit them</param>
/// <param name="Line">with all others which are said instead of it</param>
/// <param name="Packets">of the lines</param>
public sealed record HitLines(uint To, IReadOnlyList<uint> AllBefore, int Count, int Hits, SceneStep Line, IReadOnlyList<int> Packets)
{
    private const int ManyLines = 5;
    /// <summary>In percent of the hits.</summary>
    private const int MostlyAnswered = 50;

    /// <summary>The hit starts a fight, too: they are no lines of all other fights.</summary>
    public bool StartsFight { get; init; }

    /// <summary>Others answer the same spell, too: their answers make it sure, and it can have other lines of its own.</summary>
    public bool IsOfGroup { get; init; }

    /// <summary>What comes after the line each time, null = nothing.</summary>
    public Aftermath? Then { get; init; }

    /// <summary>The time from the hit to the line, zero = at once.</summary>
    public TimeRange After { get; init; }

    public bool IsSure => (Count >= ManyLines || IsOfGroup) && IsMostlyAnswered;
    /// <summary>Otherwise it is said only sometimes.</summary>
    public bool IsMostlyAnswered => Amounts.IsAtLeast(Count, Hits, MostlyAnswered);
}

/// <summary>Finds the spells which make creatures speak.</summary>
internal sealed class HitLineFinder
{
    private const int MinLines = 3;
    /// <summary>In percent of the hits: who is hit all the time says everything after a hit.</summary>
    private const int LeastAnswered = 20;
    /// <summary>Between the line and the begin of a fight or a death: these have lines of their own.</summary>
    private const int BeforeMs = 500, AfterMs = 1000;

    /// <summary>A line can come later, e.g. when the creature has stood up. Then it has to come always, and after nearly the same time.</summary>
    private const int LaterMs = 6000, LaterSpreadMs = 1500, LaterLines = 5, LaterAnswered = 80;

    /// <summary>So many fights have to begin without the spell and without a line. Otherwise the player only opens them with it.</summary>
    private const int LeastSilentFights = 5;

    private readonly record struct Unit(int Sniff, string Guid);

    private readonly IReadOnlyList<SniffEventCollector> sniffs;
    private readonly ILookup<uint, Unit> units;
    private readonly SeenHits hits;
    private readonly HitEndFinder ends;

    public HitLineFinder(IReadOnlyList<SniffEventCollector> sniffs)
    {
        this.sniffs = sniffs;
        hits = new SeenHits(sniffs.Select(s => s.Events));
        ends = new HitEndFinder(sniffs, hits);
        units = sniffs.SelectMany((sniff, i) => sniff.Events.Where(e => e is { IsOfCreature: true, Guid: not null, Entry: not null }).DistinctBy(e => (e.Guid, e.Entry)).Select(e => (Entry: e.Entry!.Value, Unit: new Unit(i, e.Guid!))))
            .ToLookup(u => u.Entry, u => u.Unit);
    }

    /// <param name="entry">of the creatures</param>
    /// <returns>null = not all of their lines come after the same spell</returns>
    public HitLines? Find(uint entry) => FindOutsideOfTurns(entry) ?? FindAtAggro(entry) ?? OfGroups.GetValueOrDefault(entry);

    private Dictionary<uint, HitLines> OfGroups => field ??= FindOfGroups();

    /// <summary>The entries of a group whose members speak when the spell hits them.</summary>
    /// <param name="spell">of their leader</param>
    public IReadOnlyList<uint> GroupAnswering(uint spell) => [.. OfGroups.Where(g => g.Value.To == spell).Select(g => g.Key).Order()];

    /// <summary>The spells which end the creatures.</summary>
    /// <param name="entry">of the creatures</param>
    public IReadOnlyList<HitEnd> FindEnds(uint entry) => ends.Find([.. units[entry].Select(u => (u.Sniff, u.Guid))]);

    /// <summary>The spell makes it attack and speak, and in the fights which begin without it the creature says nothing.</summary>
    private HitLines? FindAtAggro(uint entry)
    {
        var (lines, deeds, packets, silent) = (new SeenLines(), new List<SeenHits.Deeds>(), new List<int>(), 0);
        foreach (var (sniff, guid) in units[entry])
        {
            var events = sniffs[sniff].EventsByGuid[guid].ToList();
            var deaths = events.Where(e => e.Type == SniffEventType.Death).Select(e => e.TimeMs).ToList();
            var said = events.Where(e => IsLine(e) && !IsAtTurn(e, deaths)).ToList();
            foreach (var line in said)
            {
                lines.Add(line);
                packets.Add(line.Packet);
            }
            deeds.Add(new SeenHits.Deeds(sniff, guid, [.. said.Select(l => l.TimeMs)]));
            silent += events.Count(e => e.Type == SniffEventType.CombatEnter && !said.Exists(l => Math.Abs(l.TimeMs - e.TimeMs) <= AfterMs));
        }
        if (lines.Times < MinLines || silent < LeastSilentFights)
            return null;
        var before = hits.SpellsBeforeAll(deeds);
        foreach (var spell in before)
            if (deeds.Sum(d => hits.CountOf(d, spell)) is var count && Amounts.IsAtLeast(lines.Times, count, LaterAnswered))
                return new HitLines(spell, before, Math.Min(lines.Times, count), count, StepOf(entry, lines), packets) { StartsFight = true };
        return null;
    }

    /// <summary>In percent of the hits, whomever they reach.</summary>
    private const int GroupAnswered = 80;

    /// <summary>A leader makes one of its group speak with a spell, each time another one: nobody says enough to tell it from its own lines alone.</summary>
    /// <returns>by the entry of who speaks</returns>
    private Dictionary<uint, HitLines> FindOfGroups()
    {
        var hitsOf = new Dictionary<uint, List<(uint Entry, SniffEvent? Line)>>();
        foreach (var sniff in sniffs)
        {
            var lines = sniff.Events.Where(e => e.IsOfCreature && e.Guid != null && IsLine(e)).ToLookup(e => e.Guid!);
            if (lines.Count == 0)
                continue;
            var objects = sniff.ObjectsByGuid();
            foreach (var cast in sniff.Events)
                if (cast is { Type: SniffEventType.SpellCast, IsOfCreature: true, Spell: { } spell, Targets: [var target] } && target != cast.Guid && objects.TryGetValue(target, out var hit) && hit.IsCreature)
                    (CollectionsMarshal.GetValueRefOrAddDefault(hitsOf, spell, out _) ??= []).Add((hit.Entry, lines[target].FirstOrDefault(l => l.TimeMs - cast.TimeMs is >= 0 and <= SeenHits.AtOnceMs)));
        }

        var found = new Dictionary<uint, HitLines>();
        foreach (var (spell, all) in hitsOf)
        {
            var answered = all.Where(h => h.Line != null).ToLookup(h => h.Entry, h => h.Line!);
            if (answered.Count < 2 || !Amounts.IsAtLeast(answered.Sum(a => a.Count()), all.Count, GroupAnswered) || answered.Sum(a => a.Count()) < MinLines)
                continue;
            foreach (var ofEntry in answered)
            {
                var said = new SeenLines();
                foreach (var line in ofEntry)
                    said.Add(line);
                found.TryAdd(ofEntry.Key, new HitLines(spell, [spell], ofEntry.Count(), all.Count(h => h.Entry == ofEntry.Key), StepOf(ofEntry.Key, said), [.. ofEntry.Select(l => l.Packet)]) { IsOfGroup = true });
            }
        }
        return found;
    }

    private HitLines? FindOutsideOfTurns(uint entry)
    {
        var (lines, deeds) = (new SeenLines(), new List<SeenHits.Deeds>());
        var packets = new List<int>();
        var answers = new List<Aftermath.Answer>();
        // (another hit after the line ends it: that is no end of the line)
        var endsOfHits = FindEnds(entry).SelectMany(e => e.Packets.Select(packet => (packet, e.Hit))).ToLookup(e => e.packet, e => e.Hit);
        foreach (var (sniff, guid) in units[entry])
        {
            var events = sniffs[sniff].EventsByGuid[guid].ToList();
            var said = LinesOf(events);
            answers.AddRange(said.Select(line => new Aftermath.Answer([.. events.Where(e => e.Type != SniffEventType.Despawn || !IsEndOfLaterHit(sniff, guid, e, line))], line)));
            foreach (var line in said)
            {
                lines.Add(line);
                packets.Add(line.Packet);
            }
            deeds.Add(new SeenHits.Deeds(sniff, guid, [.. said.Select(l => l.TimeMs)]));
        }
        if (lines.Times < MinLines)
            return null;
        if (hits.SpellsBeforeAll(deeds) is not { Count: > 0 } before)
            return lines.Times >= LaterLines && FindLater(entry, lines, deeds, packets) is { } later ? later with { Then = Aftermath.Find(answers) } : null;
        // the one which hits them without a line, too, does something else
        var (spell, count) = before.Select(s => (Spell: s, Hits: deeds.Sum(d => hits.CountOf(d, s)))).MinBy(s => (s.Hits, s.Spell));
        return Amounts.IsAtLeast(lines.Times, count, LeastAnswered)
            ? new HitLines(spell, before, lines.Times, count, StepOf(entry, lines), packets) { Then = Aftermath.Find(answers) } : null;

        bool IsEndOfLaterHit(int sniff, string guid, SniffEvent end, SniffEvent line) => end.TimeMs > line.TimeMs &&
            endsOfHits[end.Packet].Any(spell => hits.LastBefore(sniff, guid, spell, end.TimeMs, (int)(end.TimeMs - line.TimeMs - 1)) != null);
    }

    private HitLines? FindLater(uint entry, SeenLines lines, List<SeenHits.Deeds> deeds, List<int> packets)
    {
        var before = hits.SpellsBeforeAll(deeds, LaterMs);
        foreach (var spell in before)
            if (hits.TimeSince(deeds, spell) is { Length: <= LaterSpreadMs } after && deeds.Sum(d => hits.CountOf(d, spell)) is var count && Amounts.IsAtLeast(lines.Times, count, LaterAnswered))
                return new HitLines(spell, before, lines.Times, count, StepOf(entry, lines), packets) { After = after };
        return null;
    }

    private static SceneStep StepOf(uint entry, SeenLines lines) => SceneStep.Saying(entry, lines.Values.OrderByDescending(l => l.Count).Select(l => l.First));

    private static List<SniffEvent> LinesOf(IReadOnlyList<SniffEvent> events)
    {
        var turns = events.Where(e => e.Type is SniffEventType.CombatEnter or SniffEventType.AiReaction or SniffEventType.Death).Select(e => e.TimeMs).ToList();
        return events.Where(e => IsLine(e) && !IsAtTurn(e, turns)).ToList();
    }

    private static bool IsLine(SniffEvent e) => e is { Type: SniffEventType.Chat, Text.Length: > 0 } && SpellLines.IsForAll(e) && e.Text != CombatTalk.FleeText;

    private static bool IsAtTurn(SniffEvent line, List<long> turns) => turns.Exists(turn => turn - line.TimeMs is >= -BeforeMs and <= AfterMs);
}
