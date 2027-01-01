using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>The times between the starts of the plays of a scene. When the actor was out of sight in between, plays can be missing in the sniff: such a pause is too long.</summary>
/// <param name="Repeat">by the pauses with the actor in sight, or by all when there is none</param>
/// <param name="Unseen">how many pauses had the actor out of sight</param>
/// <param name="IsSeen">false = the actor was out of sight in all pauses</param>
public readonly record struct PlayPauses(SceneRepeat Repeat, int Unseen, bool IsSeen)
{
    private const int MsPerSecond = Amounts.MsPerSecond;
    /// <summary>A line after so much silence begins another talk.</summary>
    private const int SilenceMs = 30_000;
    /// <summary>A line of the scene always comes at the same time.</summary>
    private const int SameTimeMs = 2000;

    /// <summary>The longest pause of one timer compared with its shortest one.</summary>
    private const int MaxTimesLonger = 2;

    private readonly record struct Pause(long Start, int Ms, bool IsSeen);

    /// <summary>The first line of another talk of the actor between the plays, null = there is none.</summary>
    public SniffEvent? OtherTalk { get; init; }

    /// <param name="actor">the guid of who plays it</param>
    /// <param name="starts">at least two, the first one first</param>
    /// <param name="events">of the sniff</param>
    public static PlayPauses Of(string actor, IReadOnlyList<long> starts, IReadOnlyList<SniffEvent> events)
    {
        var gone = events.Where(e => e.Guid == actor && e.Type is (SniffEventType.OutOfRange or SniffEventType.Despawn)).Select(e => e.TimeMs).ToList();
        var pauses = PausesOf(starts, gone);
        SniffEvent? other = null;
        if (OtherTalks(actor, starts, events) is { Count: > 0 } others)
        {
            // one timer starts all of its talks, each time another one. Without a pause between two plays nothing tells that it is the same timer
            var all = PausesOf([.. starts.Concat(others.Select(o => o.TimeMs)).Order()], gone);
            var inSight = all.Where(p => p.IsSeen).Select(p => p.Ms).ToList();
            if (pauses.Exists(p => p.IsSeen && all.Contains(p)) && inSight.Max() <= inSight.Min() * MaxTimesLonger)
                (pauses, other) = (all, others[0]);
        }
        var seen = pauses.Where(p => p.IsSeen).ToList();
        var used = seen.Count > 0 ? seen : pauses;
        return new PlayPauses(new SceneRepeat(used.Min(p => p.Ms) / MsPerSecond * MsPerSecond, (used.Max(p => p.Ms) + MsPerSecond - 1) / MsPerSecond * MsPerSecond),
            pauses.Count - seen.Count, seen.Count > 0) { OtherTalk = other };
    }

    private static List<Pause> PausesOf(IReadOnlyList<long> starts, IReadOnlyList<long> gone) =>
        [.. starts.Zip(starts.Skip(1), (start, next) => new Pause(start, (int)(next - start), !gone.Any(time => time > start && time < next)))];

    private static List<SniffEvent> OtherTalks(string actor, IReadOnlyList<long> starts, IReadOnlyList<SniffEvent> events)
    {
        var own = events.Where(e => e.Guid == actor && e.Type is (SniffEventType.Chat or SniffEventType.CombatEnter) && e.TimeMs >= starts[0]).ToList();
        var lines = own.Where(e => e.Type == SniffEventType.Chat && e.Text != null).Select(e => (Line: e, AfterStart: e.TimeMs - starts.Last(s => s <= e.TimeMs))).ToList();
        var found = new List<SniffEvent>();
        for (int i = 1; i < lines.Count && lines[i].Line.TimeMs < starts[^1]; ++i)
        {
            var (line, after) = lines[i];
            if (line.TimeMs - lines[i - 1].Line.TimeMs >= SilenceMs && after >= SilenceMs
                && !lines.Exists(l => l.Line != line && l.Line.Text == line.Text && Math.Abs(l.AfterStart - after) <= SameTimeMs)
                // (what it says in a fight)
                && !own.Exists(e => e.Type == SniffEventType.CombatEnter && Math.Abs(e.TimeMs - line.TimeMs) <= SilenceMs))
                found.Add(line);
        }
        return found;
    }

    /// <summary>E.g. "every 156 - 157 s".</summary>
    public string Describe()
    {
        var every = $"every {Repeat.Min / MsPerSecond} - {Repeat.Max / MsPerSecond} s";
        if (OtherTalk is { Text: { } text } other)
            every += $" together with another talk of it, e.g. '{SceneText.Shorten(text)}' (packet {other.Packet}): rather one timer which starts one of its talks by chance, while this is only one of them";
        return Unseen == 0 ? every
            : IsSeen ? $"{every} (pauses left out in which the actor was out of sight: {Unseen}, plays can be missing there)"
            : $"but the actor was out of sight in between: that says nothing about how often it is played";
    }
}
