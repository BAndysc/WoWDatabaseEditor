using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Movement;

/// <summary>The creatures of an entry do it at the stops of their paths, whichever stop it is.</summary>
/// <param name="Step">a state, or an emote</param>
/// <param name="Ms">so long after they come, or before they go</param>
/// <param name="IsBeforeLeaving">false = the time runs from the arrival</param>
/// <param name="Times">how many times it was seen</param>
public readonly record struct StopHabit(StepKind Step, int Ms, bool IsBeforeLeaving, int Times);

/// <summary>Finds what the creatures of an entry do at all their stops: one of them alone is often not seen long enough to tell it.</summary>
internal static class StopHabits
{
    private const int FewestTimes = 4;
    /// <summary>What only one does is no habit of the entry.</summary>
    private const int FewestCreatures = 2;
    /// <summary>In percent of the stops which were long enough and seen.</summary>
    private const int MostStops = 60;
    /// <summary>A script does it at the same time after the arrival, a timer doesn't.</summary>
    private const int SameTimeMs = 750;
    private const int LongestMs = 6000;
    /// <summary>With a shorter stay the creature only passes.</summary>
    private const int LeastStayMs = 3000;
    /// <summary>The packets come a bit too early.</summary>
    private const int EarlyMs = 250;

    private sealed class Seen
    {
        public List<int> Times { get; } = [];
        public HashSet<int> Creatures { get; } = [];
    }

    /// <summary>All that was seen at one end of the stops.</summary>
    private sealed class Side(bool isBeforeLeaving)
    {
        private readonly Dictionary<StepKind, Seen> steps = [];
        /// <summary>The stops whose this end was seen.</summary>
        public int Stops { get; set; }

        public void Add(StepKind step, int creature, long ms)
        {
            if (ms > LongestMs)
                return;
            if (!steps.TryGetValue(step, out var seen))
                steps[step] = seen = new Seen();
            seen.Times.Add((int)Math.Max(ms, 0));
            seen.Creatures.Add(creature);
        }

        public IEnumerable<StopHabit> Habits()
        {
            foreach (var (step, seen) in steps)
            {
                var usual = CombatTimes.Median(seen.Times);
                var same = seen.Times.Count(time => Math.Abs(time - usual) <= SameTimeMs);
                if (same >= FewestTimes && seen.Creatures.Count >= FewestCreatures && Amounts.IsAtLeast(same, Math.Max(Stops, seen.Times.Count), MostStops))
                    yield return new StopHabit(step, usual, isBeforeLeaving, same);
            }
        }
    }

    private readonly record struct StepAtStop(StepKind Step, long TimeMs);

    /// <param name="creatures">the events of each creature of the entry, in the order of time</param>
    public static IReadOnlyList<StopHabit> Find(IEnumerable<IEnumerable<SniffEvent>> creatures)
    {
        Side after = new(false), before = new(true);
        var steps = new List<StepAtStop>();
        var index = 0;
        foreach (var events in creatures)
        {
            // since when it stands there for sure, and when it came, null = not known
            long? stands = null, came = null;
            steps.Clear();
            foreach (var e in events)
                switch (e.Type)
                {
                    case SniffEventType.Move:
                        if (e.TimeMs - stands >= LeastStayMs && e.InCombat != true)
                        {
                            before.Stops++;
                            foreach (var (step, time) in steps)
                                before.Add(step, index, e.TimeMs - time);
                        }
                        Leave(e.TimeMs);
                        (stands, came) = e.DurationMs is { } duration && e.InCombat != true ? (e.TimeMs + duration, e.TimeMs + duration) : ((long?)null, (long?)null);
                        break;
                    case SniffEventType.Spawn or SniffEventType.InRange:
                        Leave(null);
                        (stands, came) = (e.TimeMs, null);
                        break;
                    case SniffEventType.OutOfRange or SniffEventType.Despawn or SniffEventType.Death or SniffEventType.CombatEnter:
                        Leave(e.TimeMs);
                        (stands, came) = (null, null);
                        break;
                    default:
                        if (stands is { } since && e.TimeMs >= since - EarlyMs && StepOf(e) is { } done)
                            steps.Add(new StepAtStop(done, e.TimeMs));
                        break;
                }
            index++;

            void Leave(long? timeMs)
            {
                if (came is { } arrival && timeMs - arrival >= LeastStayMs)
                {
                    after.Stops++;
                    foreach (var (step, time) in steps)
                        after.Add(step, index, time - arrival);
                }
                steps.Clear();
            }
        }
        // (in a short stay the same step is near both ends)
        return [.. after.Habits().Concat(before.Habits()).GroupBy(h => h.Step).Select(same => same.MaxBy(h => h.Times))];
    }

    private static StepKind? StepOf(SniffEvent e) => e.Type switch
    {
        SniffEventType.StandState => new StepKind(SceneStepKind.StandState, e.Id ?? 0),
        SniffEventType.EmoteState => new StepKind(SceneStepKind.EmoteState, e.Id ?? 0),
        SniffEventType.Emote => new StepKind(SceneStepKind.Emote, (uint)(e.Emote ?? 0)),
        _ => null
    };
}
