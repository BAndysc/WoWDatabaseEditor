using System.Collections.Generic;
using System.Linq;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <summary>Which credits need no step of their own: of other quests all but the first one of each objective, of the quest itself those in the middle when there are many.</summary>
public sealed class RepeatedCredits
{
    /// <summary>Of the quest itself: enough to look at what gives them.</summary>
    private const int ShownFirst = 3;
    /// <summary>With fewer of them each one is a step.</summary>
    private const int Many = 8;

    private readonly record struct Objective(uint Quest, uint? Id);

    private readonly HashSet<SniffEvent> hidden = [];
    private readonly Dictionary<SniffEvent, string> rests = [];

    /// <param name="window">the events</param>
    /// <param name="quest">which the reader wants to know about, null = all of them</param>
    public static RepeatedCredits Of(IEnumerable<SniffEvent> window, uint? quest)
    {
        var repeated = new RepeatedCredits();
        if (quest != null)
            foreach (var same in window.Where(e => e.Type == SniffEventType.QuestKillCredit && e.Quest != null).GroupBy(e => new Objective(e.Quest!.Value, e.Id)))
                if (same.Key.Quest != quest)
                    repeated.Hide([.. same], 1, 0);
                else if (same.Count() >= Many)
                    repeated.Hide([.. same], ShownFirst, 1);
        return repeated;
    }

    /// <param name="credits">of one objective</param>
    /// <param name="first">so many are shown at the beginning</param>
    /// <param name="last">and so many at the end</param>
    private void Hide(IReadOnlyList<SniffEvent> credits, int first, int last)
    {
        var middle = credits.Skip(first).SkipLast(last).ToList();
        if (middle.Count == 0)
            return;
        hidden.UnionWith(middle);
        rests.Add(credits[first - 1], $", then {middle.Count} more until {middle[^1].Count}/{middle[^1].Required} (packet {middle[^1].Packet})");
    }

    /// <summary>An earlier one tells about it.</summary>
    public bool IsHidden(SniffEvent e) => hidden.Contains(e);

    /// <returns>what comes after it and is no step, empty = nothing</returns>
    public string RestOf(SniffEvent e) => rests.GetValueOrDefault(e, "");
}
