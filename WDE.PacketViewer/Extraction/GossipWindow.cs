using System.Collections.Generic;

namespace WDE.PacketViewer.Extraction;

public sealed record GossipWindowOption(uint Index, int Npc, string Text, bool Coded = false, uint Money = 0, string? BoxText = null, int GossipOptionId = 0);

/// <summary>An option which the player took.</summary>
public readonly record struct GossipChoice(uint Menu, uint Option);

/// <summary>A gossip menu which the server showed to the player.</summary>
public sealed record GossipWindow(int Packet, uint Entry, bool IsCreature, uint Menu, uint Text, IReadOnlyList<GossipWindowOption> Options)
{
    /// <summary>The player has just begun to talk: it is the menu of the creature, not one which an option opened.</summary>
    public bool IsFirst { get; init; }
    /// <summary>The option which opened it</summary>
    public GossipChoice? OpenedBy { get; init; }
}
