using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Movement;

/// <summary>A place on a path where the creature stands and does something each time.</summary>
/// <param name="Position">of the place</param>
/// <param name="Visits">how many times it was seen there from its coming to its going</param>
/// <param name="Steps">what it does, in the time since it came</param>
/// <param name="Packets">of all the times it did that</param>
/// <param name="Facing">where it looks each time as soon as it is there, null = where it came to, or not always to the same side</param>
public sealed record PathStop(Vector3 Position, int Visits, IReadOnlyList<SceneStep> Steps, IReadOnlyList<PathStopPacket> Packets, float? Facing = null)
{
    /// <summary>The same steps can be so much apart at two stops.</summary>
    private const int SameTimeMs = 1000;

    /// <summary>How long it usually stays.</summary>
    public long StayMs { get; init; }
    /// <summary>When the last thing happens, since it came.</summary>
    public long LastStepMs => Steps.Count == 0 ? 0 : Steps.Max(s => s.Time);

    public string DescribeSteps() => string.Join(", ", Steps.Select(s => $"{s.Kind}{(s.Kind == SceneStepKind.Talk ? "" : $" {s.Id}")} after {s.Time.Seconds()}"));

    /// <summary>With round times, and with the end of what it does as long as it stays: it walks on like it came, and not kneeling or working.</summary>
    /// <param name="waitMs">the stay at the point in the database</param>
    internal PathStop ForScript(uint waitMs)
    {
        List<SceneStep> steps = [.. Steps.Select(s => s.At(TimeRounding.Pause(s.Time), s.AppearedAt))];
        var last = steps.Count == 0 ? 0 : steps.Max(s => s.Time);
        // when the point has no time for all of it, it needs the one of the sniff
        var end = waitMs > last ? waitMs : System.Math.Max(TimeRounding.Nearest(StayMs), last);
        var ends = steps.Where(s => s.Kind is SceneStepKind.StandState or SceneStepKind.EmoteState).GroupBy(s => s.Kind)
            .Select(same => (Last: same.MaxBy(s => s.Time)!, Before: same.MinBy(s => s.Time)!.Previous)).Where(s => s.Last.Id != s.Before)
            .Select(s => new SceneStep { Kind = s.Last.Kind, Entry = s.Last.Entry, Actor = s.Last.Actor, Time = end, Id = s.Before, Previous = s.Last.Id });
        return this with { Steps = [.. steps, .. ends] };
    }

    /// <returns>null = nothing is left of it</returns>
    internal PathStop? Without(IReadOnlySet<StepKind> kinds)
    {
        var left = Steps.Where(s => !kinds.Contains(StepKind.Of(s))).ToList();
        return left.Count == Steps.Count ? this : left.Count == 0 && Facing == null ? null : this with { Steps = left, Packets = [.. Packets.Where(p => !kinds.Contains(p.Step))] };
    }

    public bool IsSameAs(PathStop other) => Steps.Count == other.Steps.Count && Steps.Zip(other.Steps).All(steps => IsSame(steps.First, steps.Second));

    // (a turn is to another place each time)
    private static bool IsSame(SceneStep a, SceneStep b) => a.Kind == b.Kind && a.Id == b.Id && a.Kind != SceneStepKind.Turn && System.Math.Abs(a.Time - b.Time) <= SameTimeMs
        && a.TargetEntry == b.TargetEntry && a.Texts.ToHashSet().SetEquals(b.Texts);
}

/// <param name="Sniff">its index</param>
/// <param name="Number">of the packet</param>
public readonly record struct SniffPacket(int Sniff, int Number);

/// <param name="Packet">which tells the step</param>
/// <param name="Step">what the creature did then</param>
public readonly record struct PathStopPacket(SniffPacket Packet, StepKind Step);

/// <summary>What a creature does, whenever it does it. All lines are one: it can say another one each time.</summary>
/// <param name="Kind">of the step</param>
/// <param name="Id">of the emote, the spell and so on</param>
public readonly record struct StepKind(SceneStepKind Kind, uint Id)
{
    public static StepKind Of(SceneStep step) => new(step.Kind, step.Kind == SceneStepKind.Talk ? 0 : step.Id);

    /// <returns>null = it is no step which can come by a timer</returns>
    public static StepKind? Of(SniffEvent e) => e.Type switch
    {
        SniffEventType.Chat => new StepKind(SceneStepKind.Talk, 0),
        SniffEventType.Emote => new StepKind(SceneStepKind.Emote, (uint)(e.Emote ?? 0)),
        SniffEventType.SpellCast => new StepKind(SceneStepKind.Cast, e.Spell ?? 0),
        _ => null
    };
}
