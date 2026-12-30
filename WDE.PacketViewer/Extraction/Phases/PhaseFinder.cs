using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.QueryGenerators.Models;

namespace WDE.PacketViewer.Extraction.Phases;

public enum PhaseStepKind
{
    Accept,
    Objective,
    Complete,
    Reward
}

/// <summary>What a quest did when a phase changed. Credit = the object of a finished objective.</summary>
public readonly record struct PhaseStep(uint Quest, PhaseStepKind Kind, uint Credit)
{
    public override string ToString() => Describe($"quest {Quest}");

    public string Describe(string quest) => Kind switch
    {
        PhaseStepKind.Accept => $"{quest} taken",
        PhaseStepKind.Objective => $"objective {Credit} of {quest} done",
        PhaseStepKind.Complete => $"{quest} complete" + (Credit != 0 ? $" (objective {Credit}, the last one seen)" : ""),
        _ => $"{quest} rewarded"
    };
}

/// <summary>Credit != 0 = the objective is done, else the quest is in one of the states.</summary>
public readonly record struct FoundPhaseCondition(uint Quest, PhaseQuestStates States, uint Credit, bool Negated);

public sealed class FoundPhase
{
    public uint Phase { get; init; }
    public int Zone { get; set; }
    /// <summary>The player had it when the sniff started.</summary>
    public bool FromTheStart { get; set; }
    public PhaseStep? Begin { get; set; }
    public PhaseStep? End { get; set; }
    /// <summary>It came or went, but no quest did anything then.</summary>
    public int Unexplained { get; set; }
    /// <summary>It came or went together with a step of a quest.</summary>
    public int Explained { get; set; }
    /// <summary>It was active though the found conditions were not met.</summary>
    public int Contradictions { get; set; }
    /// <summary>It was not there though the found conditions were met, at a place where the player had the same other phases as with it.</summary>
    public int Missing { get; set; }
    /// <summary>Nothing happened to the quest when it came: that it needs the quest is only known because it was not there before the quest was taken.</summary>
    public bool IsBeginDeduced { get; set; }
    /// <summary>The quest which ends it was taken before it was seen for the first time, null = it was there earlier.</summary>
    public uint? OnlySeenWithQuest { get; set; }
    /// <summary>The guid of a creature: the player got on it right before it had the phase for the first time, null = it did not: its script gives the phase, e.g. for a cutscene.</summary>
    public string? Vehicle { get; set; }
    /// <summary>The player came into it in the moment in which the phase came for the first time. null = no change of the area</summary>
    public int? EnteredArea { get; set; }
    public List<int> Packets { get; } = new();
    public List<FoundPhaseCondition> Conditions { get; set; } = new();

    /// <summary>No quest switches it.</summary>
    public void ForgetQuests()
    {
        Begin = End = null;
        OnlySeenWithQuest = null;
        Conditions = [];
        (Unexplained, Explained, Contradictions, Missing) = (Unexplained + Explained, 0, 0, 0);
    }
}

/// <summary>Finds the quest steps which switch the phases of the player.</summary>
public static class PhaseFinder
{
    /// <summary>The server updates the phases together with the quest.</summary>
    private const int SameMomentMs = 1500;
    /// <summary>A script answers to a quest step a moment later.</summary>
    private const int AnswerMs = 4000;
    /// <summary>Of two steps which are that close to each other the kind decides, and not the time.</summary>
    private const int AboutSameMs = 250;

    private readonly record struct TimedStep(long TimeMs, PhaseStep Step);

    private enum State
    {
        None,
        Taken,
        Complete,
        Rewarded
    }

    /// <param name="events">of the sniff</param>
    /// <param name="areas">where the player was</param>
    /// <param name="player">the guid, null = not known</param>
    public static List<FoundPhase> Find(IReadOnlyList<SniffEvent> events, IReadOnlyList<AreaChange> areas, string? player = null)
    {
        var shifts = events.Where(e => e is { Type: SniffEventType.PhaseShift, Phases: not null }).ToList();
        var steps = new List<TimedStep>();
        foreach (var e in events)
            if (e.Quest is { } quest && ToStep(e, quest) is { } step)
                steps.Add(new TimedStep(e.TimeMs, step));

        MarkLastObjectives(steps);

        var found = new Dictionary<uint, FoundPhase>();
        HashSet<uint>? previous = null;
        foreach (var shift in shifts)
        {
            var current = shift.Phases!.ToHashSet();
            foreach (var phase in current)
            {
                if (previous?.Contains(phase) == true)
                    continue;
                if (!found.TryGetValue(phase, out var item))
                    item = found[phase] = new FoundPhase { Phase = phase, FromTheStart = previous == null, Vehicle = previous == null ? null : VehicleBefore(shift), EnteredArea = AreaEnteredAt(shift.TimeMs), Zone = areas.LastOrDefault(a => a.Packet <= shift.Packet).Zone };
                Changed(item, shift, previous == null ? null : StepAt(steps, shift.TimeMs), previous == null, true);
            }
            if (previous != null)
                foreach (var phase in previous)
                    if (!current.Contains(phase))
                        Changed(found[phase], shift, StepAt(steps, shift.TimeMs), false, false);
            previous = current;
        }

        int? AreaEnteredAt(long timeMs)
        {
            for (int i = 1; i < areas.Count; ++i)
                if (areas[i].Area != areas[i - 1].Area && Math.Abs(areas[i].TimeMs - timeMs) <= AboutSameMs)
                    return areas[i].Area;
            return null;
        }

        string? VehicleBefore(SniffEvent shift)
        {
            for (int i = events.FirstAt(shift.TimeMs - AnswerMs); i < events.Count && events[i].Packet < shift.Packet; ++i)
                if (events[i] is { Type: SniffEventType.VehicleEnter, Target: { } vehicle } enter && enter.Guid == player)
                    return vehicle;
            return null;
        }

        foreach (var phase in found.Values)
        {
            if (phase.Begin != null && phase.Begin == phase.End)
            {
                // it only went away for a moment
                phase.Begin = phase.End = null;
                phase.Unexplained += 2;
                phase.Explained -= 2;
            }
            phase.Conditions = ToConditions(phase.Begin, phase.End);
            if (phase is { Begin: null, FromTheStart: false, End: { Kind: not PhaseStepKind.Accept } end } &&
                events.Any(e => e.Type == SniffEventType.QuestAccept && e.Quest == end.Quest && e.Packet < phase.Packets[0]))
                phase.OnlySeenWithQuest = end.Quest;
            foreach (var shift in shifts)
                if (shift.Phases!.Contains(phase.Phase) && phase.Conditions.Any(c =>
                        // the quest changes a moment before or after the phases
                        !IsMet(c, steps, shift.TimeMs - SameMomentMs) && !IsMet(c, steps, shift.TimeMs + SameMomentMs)))
                    phase.Contradictions++;
            // (it was there before the quest could switch it, and mostly it changes on its own: the quest did something in that moment by chance)
            if (phase.Contradictions > 0 && phase.Unexplained > phase.Explained)
                phase.ForgetQuests();
        }
        var ofQuests = found.Values.Where(p => p.Conditions.Count > 0).Select(p => p.Phase).ToHashSet();
        foreach (var phase in found.Values)
            FindMissing(phase, shifts, steps, ofQuests);
        return found.Values.OrderBy(p => p.Phase).ToList();
    }

    /// <summary>Where it should have been, but was not: so it needs something else, too.</summary>
    /// <param name="phase">gets how often</param>
    /// <param name="shifts">all changes of the phases</param>
    /// <param name="steps">of the quests</param>
    /// <param name="ofQuests">the phases with conditions: they tell nothing about the place</param>
    private static void FindMissing(FoundPhase phase, List<SniffEvent> shifts, List<TimedStep> steps, HashSet<uint> ofQuests)
    {
        if (phase.Conditions.Count == 0)
            return;
        // (the phases of the area: without them the player was only somewhere else in the zone. The sniff tells the area itself too seldom)
        HashSet<uint>? together = null;
        foreach (var shift in shifts)
            if (shift.Phases!.Contains(phase.Phase))
            {
                if (together == null)
                    together = [.. shift.Phases!];
                else
                    together.IntersectWith(shift.Phases!);
            }
        together?.ExceptWith(ofQuests);
        // (phases which are everywhere tell no place)
        if (together == null || !together.Any(p => shifts.Exists(s => !s.Phases!.Contains(p))))
            return;
        var missing = shifts.Where(s => !s.Phases!.Contains(phase.Phase) && together.IsSubsetOf(s.Phases!)
            && phase.Conditions.All(c => IsMet(c, steps, s.TimeMs - AnswerMs) && IsMet(c, steps, s.TimeMs + AnswerMs))).ToList();
        if (phase.OnlySeenWithQuest is { } quest && missing.Count > 0 && steps.Find(s => s.Step.Quest == quest && s.Step.Kind == PhaseStepKind.Accept) is { TimeMs: var taken } && missing.Exists(s => s.TimeMs < taken))
        {
            phase.Begin = new PhaseStep(quest, PhaseStepKind.Accept, 0);
            phase.Conditions = ToConditions(phase.Begin, phase.End);
            (phase.OnlySeenWithQuest, phase.IsBeginDeduced) = (null, true);
            missing.RemoveAll(s => s.TimeMs < taken);
        }
        phase.Missing = missing.Count;
    }

    private static void Changed(FoundPhase phase, SniffEvent shift, PhaseStep? step, bool first, bool added)
    {
        phase.Packets.Add(shift.Packet);
        if (first)
            return;
        if (step == null)
        {
            phase.Unexplained++;
            return;
        }
        phase.Explained++;
        if (added)
            phase.Begin ??= step;
        else
            phase.End ??= step;
    }

    private static PhaseStep? ToStep(SniffEvent e, uint quest) => e.Type switch
    {
        SniffEventType.QuestAccept => new PhaseStep(quest, PhaseStepKind.Accept, 0),
        SniffEventType.QuestObjectivesComplete => new PhaseStep(quest, PhaseStepKind.Complete, 0),
        SniffEventType.QuestReward => new PhaseStep(quest, PhaseStepKind.Reward, 0),
        SniffEventType.QuestKillCredit when e.Id is { } credit && e.Count >= e.Required => new PhaseStep(quest, PhaseStepKind.Objective, credit),
        _ => null
    };

    /// <summary>Not every server tells that a quest is complete: then it is when the last objective before the reward is done.</summary>
    private static void MarkLastObjectives(List<TimedStep> steps)
    {
        foreach (var quest in steps.Where(s => s.Step.Kind == PhaseStepKind.Reward).Select(s => s.Step.Quest).ToHashSet())
        {
            if (steps.Any(s => s.Step.Quest == quest && s.Step.Kind == PhaseStepKind.Complete))
                continue;
            var last = steps.FindLastIndex(s => s.Step.Quest == quest && s.Step.Kind == PhaseStepKind.Objective);
            if (last != -1)
                steps[last] = steps[last] with { Step = steps[last].Step with { Kind = PhaseStepKind.Complete } };
        }
    }

    /// <summary>The closest step. Of the ones at the same moment, the one which says more: the last objective also
    /// completes the quest.</summary>
    private static PhaseStep? StepAt(List<TimedStep> steps, long time)
    {
        PhaseStep? best = null;
        (long, int) bestKey = default;
        foreach (var (at, step) in steps)
        {
            var distance = Math.Abs(at - time);
            if (distance > SameMomentMs)
                continue;
            var key = (distance / AboutSameMs, step.Kind == PhaseStepKind.Objective ? 1 : 0);
            if (best != null && key.CompareTo(bestKey) >= 0)
                continue;
            best = step;
            bestKey = key;
        }
        return best ?? LastBefore(steps, time);
    }

    private static PhaseStep? LastBefore(List<TimedStep> steps, long time)
    {
        foreach (var (at, step) in Enumerable.Reverse(steps))
            if (at <= time)
                return time - at <= AnswerMs && step.Kind != PhaseStepKind.Objective ? step : null;
        return null;
    }

    private static State After(PhaseStepKind kind) => kind switch
    {
        PhaseStepKind.Accept or PhaseStepKind.Objective => State.Taken,
        PhaseStepKind.Complete => State.Complete,
        _ => State.Rewarded
    };

    /// <summary>The states from the first one on, up to the last one without it.</summary>
    private static PhaseQuestStates Between(State from, State to)
    {
        PhaseQuestStates states = 0;
        if (from <= State.Taken && to > State.Taken)
            states |= PhaseQuestStates.Taken;
        if (from <= State.Complete && to > State.Complete)
            states |= PhaseQuestStates.Complete;
        if (to > State.Rewarded)
            states |= PhaseQuestStates.Rewarded;
        return states;
    }

    private const State Never = State.Rewarded + 1;

    public static List<FoundPhaseCondition> ToConditions(PhaseStep? begin, PhaseStep? end)
    {
        var result = new List<FoundPhaseCondition>();
        // a quest which is given back and taken again: the end is before the begin, they are two separate conditions
        bool oneQuest = begin is { } b && end is { } e && b.Quest == e.Quest &&
                        (After(b.Kind) < After(e.Kind) || After(b.Kind) == State.Taken && e.Kind == PhaseStepKind.Objective && b != e);
        if (oneQuest)
        {
            // an objective ends it: the state is Taken until then
            var until = end!.Value.Kind == PhaseStepKind.Objective ? State.Complete : After(end.Value.Kind);
            result.Add(new FoundPhaseCondition(begin!.Value.Quest, Between(After(begin.Value.Kind), until), 0, false));
            if (begin.Value.Kind == PhaseStepKind.Objective)
                result.Add(new FoundPhaseCondition(begin.Value.Quest, 0, begin.Value.Credit, false));
            if (end.Value.Kind == PhaseStepKind.Objective)
                result.Add(new FoundPhaseCondition(end.Value.Quest, 0, end.Value.Credit, true));
            return result;
        }
        if (begin is { } start)
            result.Add(start.Kind == PhaseStepKind.Objective
                ? new FoundPhaseCondition(start.Quest, 0, start.Credit, false)
                : new FoundPhaseCondition(start.Quest, Between(After(start.Kind), Never), 0, false));
        if (end is { } stop)
        {
            if (stop.Kind == PhaseStepKind.Objective)
            {
                result.Add(new FoundPhaseCondition(stop.Quest, 0, stop.Credit, true));
                // the objectives of a finished quest are not kept
                result.Add(new FoundPhaseCondition(stop.Quest, PhaseQuestStates.Complete | PhaseQuestStates.Rewarded, 0, true));
            }
            else
                result.Add(new FoundPhaseCondition(stop.Quest, Between(After(stop.Kind), Never), 0, true));
        }
        return result;
    }

    private static bool IsMet(FoundPhaseCondition condition, List<TimedStep> steps, long time)
    {
        bool objective = false, known = false;
        var state = State.None;
        foreach (var (at, step) in steps)
        {
            if (step.Quest != condition.Quest)
                continue;
            // it was taken before the sniff
            if (!known && step.Kind != PhaseStepKind.Accept)
                state = State.Taken;
            known = true;
            if (at > time)
                break;
            // the credit of the last objective can come after the completion
            if (step.Kind != PhaseStepKind.Objective || state == State.None)
                state = After(step.Kind);
            objective |= step.Credit != 0 && step.Credit == condition.Credit;
        }
        bool met = condition.Credit != 0
            ? objective
            : state switch
            {
                State.Taken => condition.States.HasFlag(PhaseQuestStates.Taken),
                State.Complete => condition.States.HasFlag(PhaseQuestStates.Complete),
                State.Rewarded => condition.States.HasFlag(PhaseQuestStates.Rewarded),
                _ => false
            };
        return met != condition.Negated;
    }
}
