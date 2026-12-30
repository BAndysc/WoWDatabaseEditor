using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Extraction;

/// <summary>What the player had done of a quest.</summary>
public enum QuestStage
{
    NotTaken,
    /// <summary>Taken, and the objectives are not done.</summary>
    InProgress,
    /// <summary>The objectives are done.</summary>
    Done,
    Rewarded
}

/// <summary>A gossip option which was only shown while a quest was in some stages.</summary>
/// <param name="Quest">on which it depends</param>
/// <param name="Stages">in which it was shown</param>
/// <param name="HiddenIn">in which the same menu came without it</param>
/// <param name="ShownAt">the packet of a menu with it</param>
/// <param name="HiddenAt">the packet of the same menu without it</param>
public sealed record OptionQuest(uint Quest, IReadOnlyList<QuestStage> Stages, IReadOnlyList<QuestStage> HiddenIn, int ShownAt, int HiddenAt)
{
    /// <summary>For a condition. The player is seldom seen in all of them: when the option is there while the quest is taken, it is there until the reward, unless the sniff shows something else.</summary>
    public QuestStates States
    {
        get
        {
            var states = Stages.Aggregate((QuestStates)0, (all, stage) => all | StateOf(stage));
            if ((states & QuestStates.Taken) != 0)
                states |= QuestStates.Taken & ~HiddenIn.Aggregate((QuestStates)0, (all, stage) => all | StateOf(stage));
            return states;
        }
    }

    private static QuestStates StateOf(QuestStage stage) => stage switch
    {
        QuestStage.NotTaken => QuestStates.NotTaken,
        QuestStage.InProgress => QuestStates.Incomplete,
        QuestStage.Done => QuestStates.Complete,
        _ => QuestStates.Rewarded
    };

    /// <summary>For a note, with the place of the name of the quest.</summary>
    public string Describe(string option, string quest)
    {
        var when = Stages switch
        {
            [QuestStage.NotTaken] => $"before {quest} was taken",
            [QuestStage.InProgress] => $"while {quest} was in progress",
            [QuestStage.Done] => $"while {quest} was done, but not rewarded",
            [QuestStage.Rewarded] => $"after {quest} was rewarded",
            [QuestStage.InProgress, QuestStage.Done] => $"while {quest} was taken",
            _ => $"in some stages of {quest} ({string.Join(", ", Stages)})"
        };
        return $"The option \"{option}\" was only there {when} (packet {ShownAt}), and the same menu came without it at another time (packet {HiddenAt}): it needs a condition for the quest, or everybody sees it always";
    }
}

/// <summary>Finds the quests on which gossip options depend: the same menu came with and without the option.</summary>
internal sealed class OptionQuests
{
    /// <summary>More quests which would explain it tell nothing.</summary>
    private const int MostExplanations = 2;

    /// <summary>The packets of the steps, 0 = it was not seen.</summary>
    private sealed class Steps
    {
        public int Taken, Done, Rewarded;
        public bool IsOfTalker;

        public QuestStage At(int packet) => Rewarded != 0 && packet >= Rewarded ? QuestStage.Rewarded
            : Done != 0 && packet >= Done ? QuestStage.Done
            : Taken == 0 || packet >= Taken ? QuestStage.InProgress : QuestStage.NotTaken;
    }

    /// <param name="windows">of one sniff</param>
    /// <param name="events">of the same sniff</param>
    /// <param name="menu">which was shown</param>
    /// <param name="option">of the menu</param>
    /// <returns>empty = it was always there, or nothing explains it</returns>
    public static IReadOnlyList<OptionQuest> Find(IReadOnlyList<GossipWindow> windows, IReadOnlyList<SniffEvent> events, uint menu, uint option)
    {
        var shown = windows.Where(w => w.Menu == menu).ToLookup(w => w.Options.Any(o => o.Index == option));
        if (!shown[true].Any() || !shown[false].Any())
            return [];
        var talkers = windows.Where(w => w.Menu == menu).Select(w => w.Entry).ToHashSet();
        var found = new List<(OptionQuest Quest, bool IsOfTalker)>();
        foreach (var (quest, steps) in StepsOf(events, talkers))
        {
            var with = shown[true].Select(w => steps.At(w.Packet)).Distinct().Order().ToList();
            var without = shown[false].Select(w => steps.At(w.Packet)).Distinct().Order().ToList();
            if (!with.Exists(without.Contains))
                found.Add((new OptionQuest(quest, with, without, shown[true].First().Packet, shown[false].First().Packet), steps.IsOfTalker));
        }
        // the quests of who is talked to explain it better than what the player did meanwhile
        if (found.Exists(f => f.IsOfTalker))
            found.RemoveAll(f => !f.IsOfTalker);
        // everything which was finished meanwhile would explain it as well: mostly an option is a step of the quest in the log
        if (found.Count > MostExplanations)
            found.RemoveAll(f => (f.Quest.States & ~QuestStates.Taken) != 0);
        return found.Count <= MostExplanations ? [.. found.Select(f => f.Quest)] : [];
    }

    private static Dictionary<uint, Steps> StepsOf(IReadOnlyList<SniffEvent> events, HashSet<uint> talkers)
    {
        var result = new Dictionary<uint, Steps>();
        foreach (var e in events)
        {
            if (e.Quest is not { } quest || e.Type is not (SniffEventType.QuestAccept or SniffEventType.QuestObjectivesComplete or SniffEventType.QuestReward))
                continue;
            if (!result.TryGetValue(quest, out var steps))
                steps = result[quest] = new Steps();
            if (e.Type == SniffEventType.QuestAccept)
                steps.Taken = e.Packet;
            else if (e.Type == SniffEventType.QuestObjectivesComplete)
                steps.Done = e.Packet;
            else
                steps.Rewarded = e.Packet;
            steps.IsOfTalker |= e.Entry is { } entry && talkers.Contains(entry);
        }
        return result;
    }
}
