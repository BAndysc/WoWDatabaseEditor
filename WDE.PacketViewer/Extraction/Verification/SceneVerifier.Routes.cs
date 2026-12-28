using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Drafts;

namespace WDE.PacketViewer.Extraction.Verification;

/// <content>Walks on a path: the sniff can have one of them in several moves.</content>
public sealed partial class SceneVerifier
{
    /// <summary>A walk which starts much earlier or later than in the script is still the same walk.</summary>
    private const int MaxRouteShift = 20000;

    private SceneStepCheck CheckRoute(SceneStepCheck check, ScriptedStep step, IReadOnlyList<ScenePosition> route, long offset, bool canShift = true)
    {
        SceneStep? first = null;
        var way = new List<ScenePosition>();
        var walker = FindWalker(step, route, offset);
        for (int i = 0; i < seen.Count; ++i)
        {
            var move = seen[i];
            if (!IsOnRoute(i, step, route, offset) || first != null && move.Actor != first.Actor || walker != null && move.Actor != walker || ScenePosition.Of(move.Position) is not { } to)
                continue;
            isTaken[i] = true;
            if (first == null)
                way.Add(move.Route?.From ?? route[0]);
            first ??= move;
            if (move.Route is { } walked)
                way.AddRange(walked.Points);
            else
                way.Add(to);
        }
        if (first == null && canShift && FindShiftedWalk(step, route, offset) is { } shift)
        {
            var shifted = CheckRoute(check, step, route, offset + shift, false);
            if (shifted.SeenAt == null)
                return Unmatched(check, step, offset);
            var late = $"It comes {Math.Abs(shift).Seconds()} {(shift > 0 ? "later" : "earlier")} in the sniff";
            return shifted with { Result = VerificationResult.Differs, Why = shifted.Why is { } other ? $"{late}; {other}" : late };
        }
        if (first == null)
            return Unmatched(check, step, offset);
        // when the scene goes on after the walk, all of it was seen
        var isSeenToTheEnd = step.Arrival.Max + offset + TimeTolerance < seen[^1].Time;
        var why = first.Route is { } sniffed && sniffed.DistanceFrom(route) is > SameMoveYards and var away ? $"It goes another way in the sniff, up to {away:0} yd from this one"
            : SceneRoute.FindDetour(route, way, isSeenToTheEnd) is { Yards: > SameMoveYards } detour ? $"It does not come to {detour.Place} in the sniff, that is {detour.Yards:0} yd off its way"
            : step.Speed is { } speed && first.Route is { Speed: > 0 and var seenSpeed } && MathF.Abs(speed - seenSpeed) > seenSpeed * SpeedTolerance
                ? $"It moves {seenSpeed:0.#} yd/s in the sniff, the script says {speed:0.#}"
            : step is { Runs: { } runs, Speed: null } && runs != first.Runs ? first.Runs ? "It runs in the sniff" : "It walks in the sniff" : null;
        return check with
        {
            Result = why != null ? VerificationResult.Differs : VerificationResult.Confirmed, Why = why,
            SeenAt = first.Time, Packet = first.Packet != 0 ? first.Packet : null
        };
    }

    /// <returns>how much later than in the script the closest walk to the end of the route begins, null = there is none, or another walk of the script is at this time</returns>
    private long? FindShiftedWalk(ScriptedStep step, IReadOnlyList<ScenePosition> route, long offset)
    {
        long? closest = null;
        for (int i = 0; i < seen.Count; ++i)
            if (!isTaken[i] && seen[i] is { Kind: SceneStepKind.Move } move && move.Entry == step.Entry && ScenePosition.Of(move.Position) is { } to && to.DistanceTo(route[^1]) <= SameMoveYards && IsOn(route, to)
                && move.Time - offset - MiddleOf(step.Time) is var shift && Math.Abs(shift) <= MaxRouteShift && Math.Abs(shift) < Math.Abs(closest ?? long.MaxValue)
                && !scripted.Any(other => other != step && other.Route is { } way && IsOnRoute(i, other, way, offset)))
                closest = shift;
        return closest;
    }

    private bool IsOnRoute(int index, ScriptedStep step, IReadOnlyList<ScenePosition> route, long offset) =>
        !isTaken[index] && seen[index] is { Kind: SceneStepKind.Move } move && move.Entry == step.Entry && ScenePosition.Of(move.Position) is { } to && !IsOfLaterRoute(step, move, to, offset) &&
        move.Time >= step.Time.Min + offset - TimeTolerance && move.Time <= step.Arrival.Max + offset + TimeTolerance && IsOn(route, to);

    /// <summary>Several creatures of the entry can go at the same time, on ways which are close: the one whose way is the closest.</summary>
    /// <returns>null = nobody, or the sniff does not tell who</returns>
    private string? FindWalker(ScriptedStep step, IReadOnlyList<ScenePosition> route, long offset)
    {
        string? walker = null;
        var closest = float.MaxValue;
        for (int i = 0; i < seen.Count; ++i)
        {
            if (!IsOnRoute(i, step, route, offset))
                continue;
            var move = seen[i];
            var away = move.Route?.DistanceFrom(route) ?? ScenePosition.Of(move.Position)?.DistanceTo(route[^1]) ?? 0;
            var cost = away * YardMs + Math.Abs(move.Time - offset - MiddleOf(step.Time));
            if (cost < closest)
                (closest, walker) = (cost, move.Actor);
        }
        return walker;
    }

    /// <summary>The creature goes on another path by then, and the place is on both. (paths which begin together are of several creatures)</summary>
    private bool IsOfLaterRoute(ScriptedStep step, SceneStep move, ScenePosition to, long offset)
    {
        foreach (var other in scripted)
            if (other.Route is { } route && other.Entry == step.Entry && other.Time.Min > step.Time.Min + TimeTolerance && other.Time.Min + offset - TimeTolerance <= move.Time && IsOn(route, to))
                return true;
        return false;
    }

    private static bool IsOn(IReadOnlyList<ScenePosition> route, ScenePosition place)
    {
        for (int i = 1; i < route.Count; ++i)
            if (place.DistanceTo(route[i - 1], route[i]) <= OnPathYards)
                return true;
        return false;
    }
}
