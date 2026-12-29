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

    /// <param name="actor">the guid of who plays it</param>
    /// <param name="starts">at least two, the first one first</param>
    /// <param name="events">of the sniff</param>
    public static PlayPauses Of(string actor, IReadOnlyList<long> starts, IReadOnlyList<SniffEvent> events)
    {
        var gone = events.Where(e => e.Guid == actor && e.Type is (SniffEventType.OutOfRange or SniffEventType.Despawn)).Select(e => e.TimeMs).ToList();
        var pauses = starts.Zip(starts.Skip(1), (start, next) => (Ms: (int)(next - start), IsSeen: !gone.Any(time => time > start && time < next))).ToList();
        var seen = pauses.Where(p => p.IsSeen).ToList();
        var used = seen.Count > 0 ? seen : pauses;
        return new PlayPauses(new SceneRepeat(used.Min(p => p.Ms) / MsPerSecond * MsPerSecond, (used.Max(p => p.Ms) + MsPerSecond - 1) / MsPerSecond * MsPerSecond),
            pauses.Count - seen.Count, seen.Count > 0);
    }

    /// <summary>E.g. "every 156 - 157 s".</summary>
    public string Describe()
    {
        var every = $"every {Repeat.Min / MsPerSecond} - {Repeat.Max / MsPerSecond} s";
        return Unseen == 0 ? every
            : IsSeen ? $"{every} (pauses left out in which the actor was out of sight: {Unseen}, plays can be missing there)"
            : $"but the actor was out of sight in between: that says nothing about how often it is played";
    }
}
