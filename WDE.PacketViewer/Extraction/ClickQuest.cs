using System.Collections.Generic;
using WDE.PacketViewer.Mcp.SniffEvents;
using static WDE.Common.Database.GameDefines;

namespace WDE.PacketViewer.Extraction;

/// <summary>Finds the quest without which nobody can click a creature: the server gives the flag to each player on his own.</summary>
public static class ClickQuest
{
    /// <summary>The next update of the creature comes that soon.</summary>
    private const int SoonMs = 1500;

    /// <param name="sniffs">the events of each, in the order of time</param>
    /// <param name="entry">of the creature</param>
    /// <returns>null = none, or it is not sure</returns>
    public static uint? Find(IEnumerable<IReadOnlyList<SniffEvent>> sniffs, uint entry)
    {
        uint? found = null;
        foreach (var events in sniffs)
        {
            SniffEvent? accepted = null;
            HashSet<uint> taken = [];
            foreach (var e in events)
            {
                if (e is { Type: SniffEventType.QuestAccept, Quest: { } quest })
                {
                    accepted = e;
                    taken.Add(quest);
                }
                else if (e.Entry != entry)
                    continue;
                else if (e.Type == SniffEventType.PlayerSpellClick && found is { } needed && !taken.Contains(needed))
                    return null;
                else if (e.Type == SniffEventType.NpcFlagsChanged && IsUnlocked(e))
                {
                    // something else unlocks it, too: a script, or its spawn
                    if (accepted == null || e.TimeMs - accepted.TimeMs > SoonMs || found is { } other && other != accepted.Quest)
                        return null;
                    found = (uint?)accepted.Quest;
                }
            }
        }
        return found;
    }

    private static bool IsUnlocked(SniffEvent change) => ((NpcFlags)(change.Id ?? 0) & ~(NpcFlags)(change.OldValue ?? 0) & NpcFlags.SpellClick) != 0;
}
