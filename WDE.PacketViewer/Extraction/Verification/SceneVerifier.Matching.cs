using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Drafts;

namespace WDE.PacketViewer.Extraction.Verification;

/// <content>Finds which steps of the script and of the sniff are the same ones.</content>
public sealed partial class SceneVerifier
{
    private static long MiddleOf(TimeRange time) => ((long)time.Min + time.Max) / 2;

    /// <summary>There is no other one like it: it tells which moment of the script it is.</summary>
    private static bool IsDistinctive(SceneStepKind kind) => kind is SceneStepKind.Talk or SceneStepKind.Cast or SceneStepKind.Summon or SceneStepKind.Jump or SceneStepKind.Teleport
        or SceneStepKind.Faction or SceneStepKind.UpdateTemplate or SceneStepKind.Despawn or SceneStepKind.KillCredit or SceneStepKind.CompleteQuest or SceneStepKind.SummonObject;

    private static bool IsEmote(SceneStepKind kind) => kind is SceneStepKind.Emote or SceneStepKind.EmoteState;

    private static bool IsState(SceneStepKind kind) => kind is SceneStepKind.StandState or SceneStepKind.EmoteState or SceneStepKind.AnimKitState
        or SceneStepKind.AddNpcFlags or SceneStepKind.RemoveNpcFlags or SceneStepKind.AddUnitFlags or SceneStepKind.RemoveUnitFlags
        or SceneStepKind.Faction or SceneStepKind.UpdateTemplate or SceneStepKind.RemoveAura or SceneStepKind.Equip;

    /// <summary>One change in the sniff can be several steps of the script.</summary>
    private static bool IsOfFlags(SceneStepKind kind) => kind is SceneStepKind.AddNpcFlags or SceneStepKind.RemoveNpcFlags or SceneStepKind.AddUnitFlags or SceneStepKind.RemoveUnitFlags;

    private static bool IsSame(ScriptedStep script, SceneStep step)
    {
        // the sniff does not tell who does it
        if (script.Kind is SceneStepKind.KillCredit or SceneStepKind.CompleteQuest or SceneStepKind.SummonObject)
            return step.Kind == script.Kind && script.Ids.Contains(step.Id);
        if (script.Entry != step.Entry && !step.IsSummonerUnknown || script.Kind != step.Kind && !(IsEmote(script.Kind) && IsEmote(step.Kind)))
            return false;
        if (script.Route != null) // they are not paired one by one
            return false;
        return script.Kind switch
        {
            SceneStepKind.Talk => script.Texts.Any(t => SceneText.IsSameLine(t, step.Text) || step.OtherTexts.Any(other => SceneText.IsSameLine(t, other))),
            SceneStepKind.Move or SceneStepKind.Jump or SceneStepKind.Teleport => DistanceOf(script, step) <= SameMoveYards,
            _ when IsOfFlags(script.Kind) => script.Ids.Any(id => (id & step.Id) != 0),
            SceneStepKind.Turn or SceneStepKind.Despawn or SceneStepKind.Follow => true,
            SceneStepKind.Equip => script.Equipment == null || script.Equipment == step.Equipment,
            SceneStepKind.Attack => script.TargetEntry == step.TargetEntry,
            _ => script.Ids.Contains(step.Id)
        };
    }

    private static float DistanceOf(ScriptedStep script, SceneStep step) => script.Position is { } a && ScenePosition.Of(step.Position) is { } b ? a.DistanceTo(b) : 0;

    /// <summary>The scene can start before or after the script: most of the steps tell when.</summary>
    /// <param name="triggeredAt">then the script starts, when one of the steps agrees</param>
    private long FindStart(long? triggeredAt)
    {
        var offsets = new List<long>();
        foreach (var onlyDistinctive in new[] { true, false })
        {
            foreach (var script in scripted)
                if (!onlyDistinctive || IsDistinctive(script.Kind))
                    offsets.AddRange(seen.Where(s => IsSame(script, s) || !onlyDistinctive && IsGestureOf(script, s)).SelectMany(s => StartsFor(s, MiddleOf(script.Time))));
            if (offsets.Count > 0)
                break;
        }
        // nothing of the script can come before it starts
        if (triggeredAt is { } earliest && offsets.RemoveAll(o => o < earliest - TimeTolerance) > 0 && offsets.Count == 0)
            return earliest;
        if (offsets.Count == 0)
            return 0;
        if (triggeredAt is { } trigger && offsets.Exists(o => Math.Abs(o - trigger) <= TimeTolerance))
            offsets.RemoveAll(o => Math.Abs(o - trigger) > TimeTolerance);
        // the one with the most others around it, the closest ones count more; then the closest to the start
        return offsets.Distinct().OrderByDescending(o => offsets.Sum(other => Math.Max(0, TimeTolerance - Math.Abs(other - o)))).ThenBy(Math.Abs).First();
    }

    /// <summary>A creature which stood on its way, e.g. because a player spoke to it, does the rest so much later than its script would.</summary>
    private IEnumerable<long> StartsFor(SceneStep step, long scriptedAt)
    {
        yield return step.Time - scriptedAt;
        if (PausesBefore(step) is > TimeTolerance and var stood)
            yield return step.Time - scriptedAt - stood;
    }

    private void Match(long start)
    {
        MatchThose(IsDistinctive, step => start);
        // the rest goes with the closest step which is known already: the times before it can be wrong
        var anchors = Enumerable.Range(0, scripted.Count).Where(i => matches[i] != -1).Select(i =>
            (at: MiddleOf(scripted[i].Time), offset: seen[matches[i]].Time - MiddleOf(scripted[i].Time))).ToList();
        MatchThose(kind => !IsDistinctive(kind), OffsetOfClosest);
        MatchGestures(OffsetOfClosest);
        for (int i = 0; i < scripted.Count; ++i)
            if (scripted[i].IsOfAll && matches[i] != -1)
                TakeSame(scripted[i], seen[matches[i]]);
        owner = FindOwner();

        long OffsetOfClosest(ScriptedStep step) => anchors.Count == 0 ? start : anchors.MinBy(a => Math.Abs(a.at - MiddleOf(step.Time))).offset;
    }

    /// <summary>An emote which is farther away from the time of the line can belong to something else.</summary>
    private const int MaxGestureShiftMs = 4000;
    private const string OnlyGesture = "The player was too far away to hear it, but the emote of the line was seen";

    /// <summary>The server plays the emote of a line also for those who are too far away to hear it.</summary>
    private static bool IsGestureOf(ScriptedStep line, SceneStep step) =>
        line is { Kind: SceneStepKind.Talk, LineEmotes: { } emotes } && step.Kind == SceneStepKind.Emote && step.Entry == line.Entry && emotes.Contains(step.Id);

    /// <param name="offsetOf">when the script of the step starts</param>
    private void MatchGestures(Func<ScriptedStep, long> offsetOf)
    {
        for (int i = 0; i < scripted.Count; ++i)
        {
            var (line, offset) = (scripted[i], offsetOf(scripted[i]));
            if (matches[i] != -1 || places?.IsOutOfEarshot(line.Entry, MiddleOf(line.Time) + offset, ActorPlaces.SurelyHeardYards) != true)
                continue;
            for (int j = 0; j < seen.Count && matches[i] == -1; ++j)
                if (!isTaken[j] && IsGestureOf(line, seen[j]) && IsInTime(line, seen[j], offset))
                    (matches[i], isTaken[j]) = (j, true);
            if (matches[i] == -1 && GestureAtOtherTime(i, MiddleOf(line.Time) + offset) is { } other)
                (matches[i], isTaken[other]) = (other, true);
        }
    }

    /// <summary>The line comes at another time than in the script, but still between the same steps of its speaker.</summary>
    private int? GestureAtOtherTime(int index, long expected)
    {
        var line = scripted[index];
        long from = expected - MaxGestureShiftMs, to = expected + MaxGestureShiftMs;
        for (int i = 0; i < scripted.Count; ++i)
            if (matches[i] != -1 && scripted[i].Entry == line.Entry && scripted[i].Place.Script == line.Place.Script)
            {
                if (scripted[i].Time.Max < line.Time.Min)
                    from = Math.Max(from, seen[matches[i]].Time);
                else if (scripted[i].Time.Min > line.Time.Max)
                    to = Math.Min(to, seen[matches[i]].Time);
            }
        return Enumerable.Range(0, seen.Count).Where(j => !isTaken[j] && seen[j].Time >= from && seen[j].Time <= to && IsGestureOf(line, seen[j]))
            .Cast<int?>().MinBy(j => Math.Abs(seen[j!.Value].Time - expected));
    }

    private string? FindOwner()
    {
        var own = Enumerable.Range(0, scripted.Count).Where(i => matches[i] != -1 && scripted[i] is { IsByAnother: false, IsOfAll: false })
            .Select(i => seen[matches[i]].Actor).OfType<string>().ToList();
        var most = own.GroupBy(a => a).MaxBy(g => g.Count());
        return most != null && most.Count() * 2 > own.Count ? most.Key : null;
    }

    /// <summary>The script has two creatures of one entry, and gives the step to the wrong one of them.</summary>
    private string? WhyOtherActor(ScriptedStep step, SceneStep match, long offset)
    {
        // (the sniff does not always tell who summons, and never who gives a credit)
        if (owner == null || match.Kind == SceneStepKind.KillCredit || step.IsOfAll || match.IsSummonerUnknown || match.Actor is not { } actor || step.IsByAnother is not { } isByAnother || isByAnother != (actor == owner))
            return null;
        // the right one can do the same, then only the pair is wrong
        for (int i = 0; i < seen.Count; ++i)
            if (!isTaken[i] && seen[i].Actor is { } other && isByAnother != (other == owner) && IsSame(step, seen[i]) && IsInTime(step, seen[i], offset))
                return null;
        return isByAnother ? $"In the sniff the {step.Entry} with the script does it itself, not another one"
            : $"Another {step.Entry} does it in the sniff, not the one with the script: use it as the buddy or the target";
    }

    /// <summary>The others do the same in this moment, each once.</summary>
    private void TakeSame(ScriptedStep script, SceneStep first)
    {
        var done = new HashSet<string?> { first.Actor };
        for (int i = 0; i < seen.Count; ++i)
            if (!isTaken[i] && Math.Abs(seen[i].Time - first.Time) <= TimeTolerance && IsSame(script, seen[i]) && done.Add(seen[i].Actor))
                isTaken[i] = true;
    }

    private void MatchThose(Func<SceneStepKind, bool> isIt, Func<ScriptedStep, long> offsetOf)
    {
        var pairs = new List<Pair>();
        for (int i = 0; i < scripted.Count; ++i)
        {
            if (!isIt(scripted[i].Kind))
                continue;
            for (int j = 0; j < seen.Count; ++j)
                if (IsSame(scripted[i], seen[j]))
                    pairs.Add(new Pair(i, j, CostOf(i, j)));
        }
        foreach (var pair in pairs.OrderBy(p => p.Cost))
        {
            if (matches[pair.Scripted] != -1 || isTaken[pair.Seen])
                continue;
            matches[pair.Scripted] = pair.Seen;
            isTaken[pair.Seen] = true;
        }
        Uncross();

        float CostOf(int script, int step) =>
            Math.Abs(seen[step].Time - MiddleOf(scripted[script].Time) - offsetOf(scripted[script])) + DistanceOf(scripted[script], seen[step]) * YardMs;

        // the same step several times: the first one of the script is the first one of the sniff
        void Uncross()
        {
            for (int i = 0; i < scripted.Count; ++i)
                for (int j = i + 1; j < scripted.Count; ++j)
                    if (matches[i] is var first && matches[j] is var second && first != -1 && second != -1 && isIt(scripted[i].Kind) && isIt(scripted[j].Kind) &&
                        IsCrossed(i, j) && IsSame(scripted[i], seen[second]) && IsSame(scripted[j], seen[first]) && CostOf(i, second) + CostOf(j, first) <= CostOf(i, first) + CostOf(j, second))
                        (matches[i], matches[j]) = (second, first);
        }

        bool IsCrossed(int i, int j) =>
            Math.Sign(MiddleOf(scripted[i].Time) - MiddleOf(scripted[j].Time)) is not 0 and var order && Math.Sign(seen[matches[i]].Time - seen[matches[j]].Time) == -order;
    }
}
