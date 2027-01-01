using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>The quests which a script completes ("event happened"): nobody died, no item and no object explains it, and an actor does something in this moment.</summary>
public static class QuestCompletions
{
    /// <summary>The server sends the credits of a quest one by one. When it completes a quest without one, something else than a kill does it.</summary>
    private const int WithCreditMs = 1000;
    /// <summary>The script does both at once.</summary>
    private const int SameMomentMs = 300;
    /// <summary>What the player does so shortly before can be the reason.</summary>
    private const int CauseBeforeMs = 1000;

    /// <summary>The quests which are complete in the scene without a credit.</summary>
    /// <param name="events">of the sniff</param>
    /// <param name="fromPacket">the first packet of the scene</param>
    /// <param name="toPacket">the last packet of the scene</param>
    public static IEnumerable<SniffEvent> WithoutCredit(IReadOnlyList<SniffEvent> events, int fromPacket, int toPacket)
    {
        SniffEvent? credit = null, item = null;
        foreach (var e in events)
        {
            if (e.Packet > toPacket)
                yield break;
            if (e.Type == SniffEventType.QuestKillCredit)
                credit = e;
            else if (e.Type == SniffEventType.ItemReceived)
                item = e; // (it can be what the quest wants)
            else if (e is { Type: SniffEventType.QuestObjectivesComplete, Quest: not null } && e.Packet >= fromPacket && !(credit?.Quest == e.Quest && e.TimeMs - credit.TimeMs <= WithCreditMs) && !(e.TimeMs - item?.TimeMs <= WithCreditMs))
                yield return e;
        }
    }

    /// <summary>Adds a step for each quest which an actor completes: the one which gave it, or the one which speaks then.</summary>
    /// <param name="steps">of the scene, in their order</param>
    /// <param name="sceneStart">the time of the first step in the sniff</param>
    /// <param name="actors">the guids</param>
    /// <param name="events">of the sniff</param>
    /// <param name="fromPacket">the first packet of the scene</param>
    /// <param name="toPacket">the last packet of the scene</param>
    /// <param name="notes">each step is explained</param>
    public static void Add(List<SceneStep> steps, long sceneStart, IReadOnlyCollection<string> actors, IReadOnlyList<SniffEvent> events, int fromPacket, int toPacket, List<string> notes)
    {
        foreach (var e in WithoutCredit(events, fromPacket, toPacket).ToList())
        {
            var time = e.TimeMs - sceneStart;
            var quest = e.Quest!.Value;
            var givenBy = events.LastOrDefault(g => g.Type == SniffEventType.QuestAccept && g.Quest == quest && g.Packet < e.Packet)?.Guid is { } giver && actors.Contains(giver) ? giver : null;
            if (steps.Where(s => s.Actor != null && Math.Abs(s.Time - time) <= SameMomentMs && (givenBy != null || s.Kind == SceneStepKind.Talk))
                    .OrderByDescending(s => s.Actor == givenBy).ThenBy(s => Math.Abs(s.Time - time)).FirstOrDefault() is not { } with || HasOtherCause(e, events))
                continue;
            // (the line is often sent a moment later)
            var at = steps.IndexOf(with);
            steps.Insert(with.Time < time ? at + 1 : at, new SceneStep { Kind = SceneStepKind.CompleteQuest, Entry = with.Entry, Actor = with.Actor, AppearedAt = with.AppearedAt,
                Time = with.Time, Packet = e.Packet, Id = quest, TargetsPlayer = true });
            notes.Add($"The quest {quest} is complete at {time} ms (packet {e.Packet}) without a credit: the draft does it with the script of {with.Entry}");
        }
    }

    /// <summary>A script can only complete a quest which waits for that.</summary>
    /// <param name="quest">of the database</param>
    /// <param name="isInFlags">see <see cref="ISniffScriptDraftWriter.HasEventInQuestFlags"/></param>
    /// <returns>null = it waits</returns>
    public static string? NoteOfFlag(IQuestTemplate quest, bool isInFlags) => !isInFlags
        ? $"The quest {quest.Entry} needs the special flag 2 (exploration or event), else it is complete as soon as it is accepted"
        : (quest.Flags & (QuestFlags.CompletionEvent | QuestFlags.CompletionAreaTrigger)) != 0 ? null
        : $"The quest {quest.Entry} lacks the flag 2 (completed by an event) in quest_template.Flags: without it, it is complete as soon as it is accepted";

    private static bool HasOtherCause(SniffEvent complete, IReadOnlyList<SniffEvent> events)
    {
        for (int i = events.FirstAt(complete.TimeMs - CauseBeforeMs); i < events.Count && events[i].TimeMs <= complete.TimeMs; ++i)
            if (events[i].Type is SniffEventType.Loot or SniffEventType.PlayerUseItem or SniffEventType.PlayerEnterAreatrigger or SniffEventType.GameobjectState || SceneTrigger.IsSpellOfOwnPlayer(events[i]))
                return true;
        return false;
    }
}
