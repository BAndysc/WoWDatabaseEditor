using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>An aura of the player which begins or ends right before the lines of a scene: a script of the aura says them.</summary>
/// <param name="Spell">of the aura</param>
/// <param name="Lines">before how many lines it began or ended</param>
/// <param name="IsStart">it began before the first of them, else it ended</param>
internal readonly record struct AuraBeforeLines(uint Spell, int Lines, bool IsStart)
{
    /// <summary>The script does both in the same update of the server.</summary>
    private const int SameUpdateMs = 250;

    /// <param name="events">of the sniff</param>
    /// <param name="player">who recorded it</param>
    /// <param name="lines">when they were said, in order</param>
    /// <returns>null = none before the first line</returns>
    public static AuraBeforeLines? Find(IReadOnlyList<SniffEvent> events, string player, IReadOnlyList<long> lines)
    {
        if (lines.Count == 0)
            return null;
        var changes = new Dictionary<uint, (HashSet<int> Lines, bool IsStart)>();
        for (int i = events.FirstAt(lines[0] - SameUpdateMs); i < events.Count && events[i].TimeMs <= lines[^1]; ++i)
        {
            if (events[i] is not { Type: SniffEventType.AuraApplied or SniffEventType.AuraRemoved, Spell: { } spell } e || e.Guid != player)
                continue;
            for (int line = 0; line < lines.Count; ++line)
                if (lines[line] - e.TimeMs is >= 0 and <= SameUpdateMs)
                {
                    if (!changes.TryGetValue(spell, out var change))
                        changes[spell] = change = ([], e.Type == SniffEventType.AuraApplied);
                    change.Lines.Add(line);
                }
        }
        return changes.Where(c => c.Value.Lines.Contains(0)).OrderByDescending(c => c.Value.Lines.Count).Select(c => (AuraBeforeLines?)new AuraBeforeLines(c.Key, c.Value.Lines.Count, c.Value.IsStart)).FirstOrDefault();
    }

    public string Describe(IDbcSpellService spells) => Lines > 1
        ? $"The aura {spells.Named(Spell)} of the player began or ended right before {Lines} of the lines: a script of the aura says them"
        : $"The aura {spells.Named(Spell)} of the player {(IsStart ? "began" : "ended")} right before the first line: look whether a script of the aura plays the scene";
}
