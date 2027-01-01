using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>What one creature did, in one sniff.</summary>
/// <param name="Sniff">which one it is</param>
/// <param name="Guid">of the creature</param>
/// <param name="Events">of the creature, in order</param>
internal readonly record struct DeedsOfUnit(int Sniff, string Guid, IReadOnlyList<SniffEvent> Events)
{
    /// <summary>Its ways away from home and back. null = it stays where it is, or its ways have nothing to do with what it does</summary>
    public HomeTrips? Trips { get; init; }
}

/// <summary>A step which comes always as long after the first one.</summary>
/// <param name="Step">what it does</param>
/// <param name="After">since the first step</param>
/// <param name="Times">how often it was seen like that</param>
internal readonly record struct RoutineStep(StepKind Step, TimeRange After, int Times)
{
    /// <summary>In percent of the times.</summary>
    private const int EachTime = 75;

    /// <summary>It does not come each time, e.g. only when there is a catch.</summary>
    public bool IsRare(SilentRoutine of) => !Amounts.IsAtLeast(Times, of.Plays.Count, EachTime);
}

/// <summary>One time from the first to the last step.</summary>
/// <param name="Sniff">which one it is</param>
/// <param name="Guid">of the creature</param>
/// <param name="FromPacket">of the first step</param>
/// <param name="ToPacket">of the last step, or of the way on right after it</param>
/// <param name="Steps">so many of them were seen</param>
internal readonly record struct RoutinePlay(int Sniff, string Guid, int FromPacket, int ToPacket, int Steps)
{
    /// <summary>So many steps come after them, also in another play, but too few plays were seen to the end to call them steps of the routine.</summary>
    public int More { get; init; }
    /// <summary>So many lines were heard, the player can be too far away for them.</summary>
    public int Lines { get; init; }
}

/// <summary>Several different things which the creatures of an entry do without a word, again and again in the same order with the same pauses, e.g. to fish and to eat the catch: one list of actions, and no timers.</summary>
/// <param name="First">the step with which it begins</param>
/// <param name="Steps">the others, in order</param>
/// <param name="Plays">all of them, the best one first</param>
/// <param name="Creatures">so many did it</param>
internal sealed record SilentRoutine(StepKind First, IReadOnlyList<RoutineStep> Steps, IReadOnlyList<RoutinePlay> Plays, int Creatures)
{
    /// <summary>What it casts and plays, without the poses.</summary>
    public IReadOnlyList<StepKind> Deeds => [.. Steps.Select(s => s.Step).Prepend(First).Where(s => s.Kind is SceneStepKind.Cast or SceneStepKind.Emote)];

    /// <summary>Where to look for more.</summary>
    public string Hint => $"It does the same {Steps.Count + 1} things in the same order {Plays.Count} times: a scene, and no timers. " +
                          $"sniff_scene_draft drafts it from the packets {Plays[0].FromPacket} - {Plays[0].ToPacket} with the actor {Plays[0].Guid}";

    /// <summary>What comes later is another thing.</summary>
    private const int LongestMs = 40_000;
    /// <summary>What happens so soon is one step.</summary>
    private const int SameMomentMs = 300;
    /// <summary>The same step of a script comes so exactly, and a cast or a way in between adds a tenth of the time.</summary>
    private const int SameDelayMs = 700, PartOfDelay = 10;
    /// <summary>The server looks only now and then if a creature has arrived.</summary>
    private const int SameDelayOfErrandMs = 1500;
    private const int LeastPlays = 3;
    /// <summary>In percent, of the times at which it was in sight long enough.</summary>
    private const int NearlyAlways = 75;
    /// <summary>In percent as well: a step which does not come every time, e.g. only when there is a catch. Then its pause has to be the same nearly each time.</summary>
    private const int Often = 40, SamePause = 90;
    /// <summary>Two things which come together are a timer with an answer.</summary>
    private const int LeastSteps = 2;
    /// <summary>It goes on its way so soon after the last step.</summary>
    private const int WayOnMs = 3000;

    /// <param name="Step">what it does</param>
    /// <param name="TimeMs">in the sniff</param>
    /// <param name="Packet">of it</param>
    /// <param name="Emote">of it, or of its line: who is too far away for the line sees only that. 0 = none</param>
    private readonly record struct Deed(StepKind Step, long TimeMs, int Packet, int Emote)
    {
        public bool IsLike(Deed other) => Step == other.Step || Emote != 0 && Emote == other.Emote;
        public bool IsLine => Step.Kind == SceneStepKind.Talk;
    }

    /// <summary>What a creature did while it was in sight, without a fight.</summary>
    /// <param name="Of">whose deeds</param>
    /// <param name="Deeds">in order</param>
    /// <param name="EndMs">until then it was seen</param>
    private readonly record struct Watch(DeedsOfUnit Of, List<Deed> Deeds, long EndMs);

    private readonly record struct Start(int Watch, int Index);

    /// <param name="units">the creatures of an entry</param>
    /// <returns>null = they do nothing like that</returns>
    public static SilentRoutine? Find(IReadOnlyList<DeedsOfUnit> units) => FindSame(units) ?? FindErrand([.. units.Where(u => u.Trips is { HasTimer: true })]);

    /// <summary>It leaves its home, does something somewhere else, and comes back.</summary>
    private static SilentRoutine? FindErrand(IReadOnlyList<DeedsOfUnit> units)
    {
        var watches = units.SelectMany(WatchesOf).ToList();
        return watches.SelectMany((watch, index) => watch.Deeds.Select((deed, i) => (deed.Step, Start: new Start(index, i))))
            .Where(d => d.Step is { Kind: SceneStepKind.Move, Id: not HomeTrips.Home }).GroupBy(d => d.Step, d => d.Start).Where(starts => starts.Count() >= LeastPlays)
            .Select(starts => Of(starts.Key, [.. starts], watches)).Where(found => found is { Deeds.Count: > 0 } && found.Steps[^1].Step == WayHome).MaxBy(found => found!.Plays.Count);
    }

    private static readonly StepKind WayHome = new(SceneStepKind.Move, HomeTrips.Home);

    private static SilentRoutine? FindSame(IEnumerable<DeedsOfUnit> all)
    {
        var units = all.Select(u => u with { Trips = null });
        var watches = units.SelectMany(WatchesOf).ToList();
        SilentRoutine? best = null;
        foreach (var starts in watches.SelectMany((watch, index) => watch.Deeds.Select((deed, i) => (deed.Step, Start: new Start(index, i)))).GroupBy(d => d.Step, d => d.Start))
            if (starts.Count() >= LeastPlays && Of(starts.Key, [.. starts], watches) is { } found && (best == null || found.Steps.Count > best.Steps.Count))
                best = found;
        return best;
    }

    private static SilentRoutine? Of(StepKind first, List<Start> starts, List<Watch> watches)
    {
        var delays = new Dictionary<StepKind, List<int>>();
        var watched = 0;
        foreach (var start in starts)
        {
            var watch = watches[start.Watch];
            if (watch.EndMs - watch.Deeds[start.Index].TimeMs >= LongestMs)
                ++watched;
            foreach (var next in After(watch, start).DistinctBy(d => d.Step))
            {
                if (!delays.TryGetValue(next.Step, out var known))
                    delays[next.Step] = known = [];
                known.Add((int)(next.TimeMs - watch.Deeds[start.Index].TimeMs));
            }
        }
        var steps = new List<RoutineStep>();
        foreach (var (step, times) in delays)
            if (MostAlike(times, first.Kind == SceneStepKind.Move ? SameDelayOfErrandMs : SameDelayMs) is { Times: >= LeastPlays } alike && Math.Max(watched, times.Count) is var all && (Amounts.IsAtLeast(alike.Times, all, NearlyAlways) ||
                    Amounts.IsAtLeast(alike.Times, all, Often) && Amounts.IsAtLeast(alike.Times, times.Count, SamePause)))
                steps.Add(alike with { Step = step });
        steps.Sort((a, b) => a.After.Min.CompareTo(b.After.Min));
        if (MomentsOf(steps) < LeastSteps)
            return null;
        var plays = starts.Select(start => PlayOf(start, steps, starts, watches)).OfType<RoutinePlay>().OrderByDescending(p => p.Steps).ThenByDescending(p => p.More).ThenByDescending(p => p.Lines).ToList();
        return plays.Count(p => p.Steps == steps.Count) < LeastPlays ? null : new SilentRoutine(first, steps, plays, plays.DistinctBy(p => p.Guid).Count());
    }

    /// <summary>What it does until it begins again.</summary>
    private static IEnumerable<Deed> After(Watch watch, Start start)
    {
        var first = watch.Deeds[start.Index];
        return watch.Deeds.Skip(start.Index + 1).TakeWhile(d => d.Step != first.Step && d.TimeMs - first.TimeMs <= LongestMs);
    }

    /// <summary>Steps in the same moment are one.</summary>
    private static int MomentsOf(List<RoutineStep> steps)
    {
        var (moments, last) = (0, (double)0);
        foreach (var step in steps)
            if (step.After.Middle - last > SameMomentMs)
                (moments, last) = (moments + 1, step.After.Middle);
        return moments;
    }

    /// <returns>the most delays which are nearly the same</returns>
    private static RoutineStep MostAlike(List<int> delays, int same)
    {
        delays.Sort();
        var best = default(RoutineStep);
        for (int first = 0, last = 0; last < delays.Count; ++last)
        {
            while (delays[last] - delays[first] > Math.Max(same, delays[last] / PartOfDelay))
                ++first;
            if (last - first + 1 > best.Times)
                best = new RoutineStep(default, new TimeRange(delays[first], delays[last]), last - first + 1);
        }
        return best;
    }

    /// <returns>null = nothing of it was seen but the first step</returns>
    private static RoutinePlay? PlayOf(Start start, List<RoutineStep> steps, List<Start> starts, List<Watch> watches)
    {
        var watch = watches[start.Watch];
        var first = watch.Deeds[start.Index];
        var (seen, last) = (0, first);
        foreach (var next in After(watch, start).DistinctBy(d => d.Step))
            if (steps.Exists(s => s.Step == next.Step && next.TimeMs - first.TimeMs >= s.After.Min && next.TimeMs - first.TimeMs <= s.After.Max))
                (seen, last) = (seen + 1, next);
        if (seen == 0)
            return null;
        var more = 0;
        foreach (var next in After(watch, start).SkipWhile(d => d.TimeMs <= last.TimeMs).ToList())
        {
            if (!starts.Exists(other => other != start && HasAfter(other, next, next.TimeMs - first.TimeMs)))
                break;
            (more, last) = (more + 1, next);
        }
        // (at home it turns to where it looked before)
        var goesOn = last.Step == WayHome ? SniffEventType.Turn : SniffEventType.Move;
        var wayOn = watch.Of.Events.FirstOrDefault(e => e.TimeMs > last.TimeMs && e.TimeMs - last.TimeMs <= WayOnMs && e.Type == goesOn);
        return new RoutinePlay(watch.Of.Sniff, watch.Of.Guid, first.Packet, wayOn?.Packet ?? last.Packet, seen) { More = more, Lines = After(watch, start).Count(d => d.IsLine && d.Packet <= last.Packet) };

        bool HasAfter(Start other, Deed deed, long delay) => After(watches[other.Watch], other).Any(d =>
            d.IsLike(deed) && Math.Abs(d.TimeMs - watches[other.Watch].Deeds[other.Index].TimeMs - delay) <= SameDelayMs);
    }

    private static IEnumerable<Watch> WatchesOf(DeedsOfUnit unit)
    {
        var deeds = new List<Deed>();
        long last = 0;
        foreach (var e in unit.Events)
        {
            if (e.Type is SniffEventType.OutOfRange or SniffEventType.InRange or SniffEventType.Spawn or SniffEventType.Despawn or SniffEventType.Death or SniffEventType.CombatEnter || e.InCombat == true)
            {
                if (deeds.Count > 1)
                    yield return new Watch(unit, deeds, e.TimeMs);
                deeds = [];
            }
            else if ((unit.Trips is { } trips && trips.Places.TryGetValue(e.Packet, out var place) ? new StepKind(SceneStepKind.Move, place) : StepOf(e)) is { } step)
                deeds.Add(new Deed(step, e.TimeMs, e.Packet, e.Emote ?? 0));
            last = e.TimeMs;
        }
        if (deeds.Count > 1)
            yield return new Watch(unit, deeds, last);
    }

    /// <summary>What a spell or a player makes it do is of that one.</summary>
    private static StepKind? StepOf(SniffEvent e) => e.Triggered == true || e.ByPlayer == true ? null : e.Type switch
    {
        SniffEventType.EmoteState => new StepKind(SceneStepKind.EmoteState, e.Id ?? 0),
        SniffEventType.StandState => new StepKind(SceneStepKind.StandState, e.Id ?? 0),
        _ => StepKind.Of(e)
    };
}
