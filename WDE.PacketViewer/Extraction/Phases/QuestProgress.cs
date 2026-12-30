using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Phases;

/// <summary>When the player of a sniff had quests whose objectives were not done yet. Only of the ones which the sniff shows from the accept on.</summary>
internal sealed class QuestProgress
{
    /// <param name="Quest">which was taken</param>
    /// <param name="FromMs">the accept</param>
    /// <param name="ToMs">the last objective, or what else ended the work on it</param>
    /// <param name="IsDone">the objectives were done</param>
    private readonly record struct Work(uint Quest, long FromMs, long ToMs, bool IsDone);

    private readonly List<Work> works = [];
    private readonly int sameMomentMs;

    /// <param name="events">of the sniff, in the order of time</param>
    /// <param name="sameMomentMs">what comes so close to a step of a quest comes with it</param>
    public QuestProgress(IReadOnlyList<SniffEvent> events, int sameMomentMs)
    {
        this.sameMomentMs = sameMomentMs;
        var taken = new Dictionary<uint, long>();
        foreach (var e in events)
            if (e is { Quest: { } quest, Type: SniffEventType.QuestAccept })
                taken[quest] = e.TimeMs;
            else if (e is { Quest: { } ended, Type: SniffEventType.QuestObjectivesComplete or SniffEventType.QuestReward or SniffEventType.QuestFailed } && taken.Remove(ended, out var from))
                works.Add(new Work(ended, from, e.TimeMs, e.Type == SniffEventType.QuestObjectivesComplete));
        works.AddRange(taken.Select(t => new Work(t.Key, t.Value, long.MaxValue, false)));
    }

    public IEnumerable<uint> InProgressAt(long timeMs) => works.Where(w => w.FromMs - sameMomentMs <= timeMs && timeMs < w.ToMs).Select(w => w.Quest);

    /// <returns>the quests whose last objective was done in that moment</returns>
    public IEnumerable<uint> DoneAt(long timeMs) => works.Where(w => w.IsDone && Math.Abs(w.ToMs - timeMs) <= sameMomentMs).Select(w => w.Quest);
}
