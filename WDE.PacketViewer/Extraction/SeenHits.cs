using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction;

/// <summary>What the creatures do mostly comes right after spells which hit them: an event of the hit starts it, and no timer.</summary>
/// <param name="Spells">which hit them before, the most frequent first</param>
/// <param name="Answers">how many of the deeds come after such a hit</param>
/// <param name="Deeds">all of them</param>
/// <param name="Packet">of one of the hits</param>
/// <param name="InSeries">in the middle, the creature does it so many times after one hit</param>
public sealed record HitCause(IReadOnlyList<uint> Spells, int Answers, int Deeds, int Packet, int InSeries = 1)
{
    public string Describe(IDbcSpellService names) =>
        $"{Answers} of {Deeds} times {(InSeries > 1 ? $"a series of about {InSeries}" : "it")} comes right after {names.Named(Spells)} hit the creature (e.g. packet {Packet}): the event for the hit of a spell starts it, and no timer";
}

/// <summary>The casts of others which hit each creature.</summary>
/// <param name="sniffs">the events of each sniff</param>
public sealed class SeenHits(IEnumerable<IReadOnlyList<SniffEvent>> sniffs)
{
    private readonly record struct Hit(long TimeMs, uint Spell, int Packet);

    /// <summary>From the hit to what it causes.</summary>
    private const int AnswerMs = 2000;
    /// <summary>The same for a whole series: something can come before it, e.g. a creature falls first.</summary>
    private const int SeriesAnswerMs = 3500;
    /// <summary>The same, when it was only seen a few times.</summary>
    internal const int AtOnceMs = 500;
    /// <summary>One spell of an enemy, and the same one of its neighbours.</summary>
    private const int MostSpells = 2;
    /// <summary>With fewer it can be chance.</summary>
    private const int LeastDeeds = 5;
    /// <summary>A whole series is less chance.</summary>
    private const int LeastSeries = 3;
    /// <summary>In percent of the deeds.</summary>
    private const int MostDeeds = 80;
    /// <summary>In percent of the time: who is hit all the time does everything after a hit.</summary>
    private const int LongestShare = 40;

    private readonly List<Dictionary<string, List<Hit>>> ofSniffs = [.. sniffs.Select(Read)];

    private static Dictionary<string, List<Hit>> Read(IReadOnlyList<SniffEvent> events)
    {
        var hits = new Dictionary<string, List<Hit>>();
        foreach (var e in events)
        {
            if (e is not { Type: SniffEventType.SpellCast, Spell: { } spell, Targets: { } targets })
                continue;
            foreach (var target in targets)
                if (target != e.Guid)
                {
                    if (!hits.TryGetValue(target, out var ofTarget))
                        hits[target] = ofTarget = [];
                    ofTarget.Add(new Hit(e.TimeMs, spell, e.Packet));
                }
        }
        return hits;
    }

    /// <param name="Sniff">its position</param>
    /// <param name="Guid">who does it</param>
    /// <param name="TimesMs">when, in order</param>
    public readonly record struct Deeds(int Sniff, string Guid, IReadOnlyList<long> TimesMs);

    /// <param name="all">the same deed of the creatures of an entry</param>
    /// <returns>null = most of them come without a hit</returns>
    public HitCause? CauseOf(IReadOnlyList<Deeds> all)
    {
        if (CauseOfEach(all, AnswerMs, LeastDeeds) is { } ofEach)
            return ofEach;
        // one hit can start many
        List<Deeds> starts = [.. all.Select(d => d with { TimesMs = StartsOf(d.TimesMs) })];
        int deeds = all.Sum(d => d.TimesMs.Count), series = starts.Sum(d => d.TimesMs.Count);
        return deeds >= series * LeastInSeries && CauseOfEach(starts, SeriesAnswerMs, LeastSeries) is { } ofSeries ? ofSeries with { InSeries = deeds / series } : null;
    }

    /// <summary>Fewer can be single ones.</summary>
    private const int LeastInSeries = 3;
    /// <summary>A pause which is so many times longer than the usual one ends a series.</summary>
    private const int LongerPause = 5;

    /// <summary>The first deed of each series.</summary>
    private static List<long> StartsOf(IReadOnlyList<long> times)
    {
        if (times.Count <= 1)
            return [.. times];
        var pauses = times.Skip(1).Zip(times, (next, last) => next - last).Order().ToList();
        var usual = System.Math.Max(pauses[pauses.Count / 2], AnswerMs / LongerPause);
        return [.. times.Where((time, i) => i == 0 || time - times[i - 1] > usual * LongerPause)];
    }

    private HitCause? CauseOfEach(IReadOnlyList<Deeds> all, int answerMs, int least)
    {
        var open = all.SelectMany(d => HitsOf(d) is var hits ? d.TimesMs.Select(time => hits.Where(h => time - h.TimeMs is >= 0 && time - h.TimeMs <= answerMs).DistinctBy(h => h.Spell).ToList()) : []).ToList();
        var count = open.Count;
        if (count < least)
            return null;
        var spells = new List<uint>();
        var packet = 0;
        while (spells.Count < MostSpells && open.SelectMany(h => h).GroupBy(h => h.Spell).MaxBy(g => g.Count()) is { } best)
        {
            if (spells.Count == 0)
                packet = best.First().Packet;
            // one which explains only a few more is chance
            else if (!Amounts.IsAtLeast(best.Count(), count, 100 - MostDeeds))
                break;
            spells.Add(best.Key);
            open.RemoveAll(h => h.Exists(x => x.Spell == best.Key));
        }
        var answers = count - open.Count;
        return Amounts.IsAtLeast(answers, count, MostDeeds) && !IsHitAllTheTime(all, spells, answerMs) ? new HitCause(spells, answers, count, packet) : null;
    }

    /// <summary>The spell which hits the creatures right before each of a few deeds, e.g. the lines of a scene.</summary>
    /// <param name="all">at least two</param>
    /// <returns>null = there is none</returns>
    public uint? SpellBeforeAll(IReadOnlyList<Deeds> all) => SpellsBeforeAll(all) is { Count: > 0 } common ? common[0] : null;

    /// <summary>All such spells, in the order of their ids.</summary>
    /// <param name="all">at least two</param>
    /// <param name="withinMs">the longest time from the hit to the deed</param>
    public IReadOnlyList<uint> SpellsBeforeAll(IReadOnlyList<Deeds> all, int withinMs = AtOnceMs)
    {
        HashSet<uint>? common = null;
        foreach (var deeds in all)
            foreach (var time in deeds.TimesMs)
            {
                var before = HitsOf(deeds).Where(h => time - h.TimeMs >= 0 && time - h.TimeMs <= withinMs).Select(h => h.Spell);
                if (common == null)
                    common = [.. before];
                else
                    common.IntersectWith(before);
                if (common.Count == 0)
                    return [];
            }
        return all.Sum(d => d.TimesMs.Count) > 1 && common != null ? [.. common.Order()] : [];
    }

    /// <summary>A spell without an effect of its own, which hits the creatures right before each of a few casts: what they do then is all that it is for.</summary>
    /// <param name="all">of the same spell</param>
    /// <param name="spells">the client data</param>
    /// <returns>null = there is none</returns>
    public uint? SignalBeforeAll(IReadOnlyList<Deeds> all, IDbcSpellService spells) => SpellBeforeAll(all) is { } spell && spells.Exists(spell) && spells.IsOnlyForScripts(spell) ? spell : null;

    /// <summary>So long before it the signal must not have hit already: who is hit again and again reacts to the first time.</summary>
    private const int SilenceMs = 20000;
    /// <summary>The packet of the hit can come after what it causes.</summary>
    private const int SameMomentMs = 50;

    /// <summary>A spell which only a script can answer hit one of them in the moment in which something begins, and not before.</summary>
    /// <param name="sniff">its position</param>
    /// <param name="guids">who can be hit</param>
    /// <param name="timeMs">when it begins</param>
    /// <param name="spells">the client data</param>
    /// <returns>null = there is none</returns>
    public Signal? SignalAt(int sniff, IEnumerable<string> guids, long timeMs, IDbcSpellService spells)
    {
        foreach (var guid in guids)
        {
            var hits = ofSniffs[sniff].GetValueOrDefault(guid) ?? [];
            foreach (var hit in hits)
                if (timeMs - hit.TimeMs is >= -SameMomentMs and <= AtOnceMs && spells.Exists(hit.Spell) && spells.IsOnlyForScripts(hit.Spell)
                    && !hits.Exists(h => h.Spell == hit.Spell && hit.TimeMs - h.TimeMs is > 0 and <= SilenceMs))
                    return new Signal(hit.Spell, guid, hit.Packet);
        }
        return null;
    }

    /// <param name="Spell">it does nothing by itself</param>
    /// <param name="Guid">whom it hit</param>
    /// <param name="Packet">of the cast</param>
    public readonly record struct Signal(uint Spell, string Guid, int Packet);

    /// <summary>A spell of somebody else throws the creature right then: the jump is no deed of its own.</summary>
    /// <param name="deeds">jumps</param>
    /// <param name="spells">the client data</param>
    /// <returns>how many of the jumps are such ones</returns>
    public int ThrownIn(Deeds deeds, IDbcSpellService spells)
    {
        var hits = HitsOf(deeds).Where(h => spells.ThrowsTarget(h.Spell)).ToList();
        return hits.Count == 0 ? 0 : deeds.TimesMs.Count(time => hits.Exists(h => time - h.TimeMs is >= 0 and <= AtOnceMs));
    }

    /// <summary>The time from the last hit of the spell to each deed.</summary>
    /// <param name="all">a hit comes before each of them</param>
    /// <param name="spell">of the hits</param>
    public TimeRange? TimeSince(IReadOnlyList<Deeds> all, uint spell) =>
        TimeRange.Of([.. all.SelectMany(deeds => deeds.TimesMs.Select(time => (int)(time - HitsOf(deeds).Last(h => h.Spell == spell && h.TimeMs <= time).TimeMs)))]);

    /// <summary>How many times the spell hit the creature.</summary>
    public int CountOf(Deeds deeds, uint spell) => CountOf(deeds.Sniff, deeds.Guid, spell);

    /// <param name="sniff">its position</param>
    /// <param name="guid">of the creature</param>
    /// <param name="spell">which hits it</param>
    public int CountOf(int sniff, string guid, uint spell) => HitsOf(sniff, guid).Count(h => h.Spell == spell);

    /// <summary>The spells which hit the creature right before that time.</summary>
    /// <param name="sniff">its position</param>
    /// <param name="guid">of the creature</param>
    /// <param name="timeMs">of what comes after the hits</param>
    /// <param name="withinMs">the longest time from the hit to it</param>
    public IReadOnlyList<uint> SpellsBefore(int sniff, string guid, long timeMs, int withinMs) =>
        [.. HitsOf(sniff, guid).Where(h => timeMs - h.TimeMs is >= 0 and var since && since <= withinMs).Select(h => h.Spell).Distinct()];

    /// <summary>When the spell hit the creature last before that time, null = not so soon before it.</summary>
    /// <param name="sniff">its position</param>
    /// <param name="guid">of the creature</param>
    /// <param name="spell">which hits it</param>
    /// <param name="timeMs">of what comes after the hit</param>
    /// <param name="withinMs">the longest time from the hit to it</param>
    public long? LastBefore(int sniff, string guid, uint spell, long timeMs, int withinMs) =>
        HitsOf(sniff, guid).Where(h => h.Spell == spell && timeMs - h.TimeMs is >= 0 and var since && since <= withinMs).Select(h => (long?)h.TimeMs).LastOrDefault();

    private List<Hit> HitsOf(Deeds deeds) => HitsOf(deeds.Sniff, deeds.Guid);

    private List<Hit> HitsOf(int sniff, string guid) => ofSniffs[sniff].GetValueOrDefault(guid) ?? [];

    private bool IsHitAllTheTime(IReadOnlyList<Deeds> all, List<uint> spells, int answerMs)
    {
        long after = 0, time = 0;
        foreach (var deeds in all)
        {
            var hits = HitsOf(deeds).Where(h => spells.Contains(h.Spell)).ToList();
            if (hits.Count == 0)
                continue;
            for (int i = 0; i < hits.Count; ++i)
                after += i + 1 < hits.Count ? System.Math.Min(answerMs, hits[i + 1].TimeMs - hits[i].TimeMs) : answerMs;
            time += System.Math.Max(hits[^1].TimeMs, deeds.TimesMs[^1]) - System.Math.Min(hits[0].TimeMs, deeds.TimesMs[0]) + answerMs;
        }
        // (one hit and its answer alone fill all of their time)
        return all.Any(d => d.TimesMs.Count > 1) && Amounts.IsAtLeast(after, time, LongestShare);
    }
}
