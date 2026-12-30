using System.Collections.Generic;

namespace WDE.SniffRenderer.Rendering;

public readonly record struct SniffGossipOption(uint Index, string Text);

/// <summary>What the player was shown when they talked to somebody.</summary>
/// <param name="Menu">its id</param>
/// <param name="Text">the id of what the npc says, see <see cref="SniffReplay.NpcTexts"/></param>
/// <param name="Options">to choose from</param>
/// <param name="Quests">which are offered or taken back</param>
public sealed record SniffGossipMenu(uint Menu, uint Text, IReadOnlyList<SniffGossipOption> Options, IReadOnlyList<uint> Quests)
{
    public string? FindOption(uint index)
    {
        foreach (var option in Options)
            if (option.Index == index)
                return option.Text;
        return null;
    }

    public bool IsSameAs(SniffGossipMenu other) =>
        Menu == other.Menu && Text == other.Text && Options.SequenceEqual(other.Options) && Quests.SequenceEqual(other.Quests);
}
