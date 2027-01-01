using System.Collections.Generic;
using WDE.PacketViewer.Extraction.Combat;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <summary>ListId is the place in the list of the loot.</summary>
public readonly record struct SniffedLootItem(int Item, bool IsCurrency, uint Quantity, uint ListId);

/// <summary>The owner is the corpse or the chest, a loot object is one part of its loot (new clients only).
/// Both are guids.</summary>
public sealed record SniffedLoot(int Packet, long TimeMs, uint Entry, bool IsGameObject, string Owner, string LootObject, uint Reason, uint Coins, IReadOnlyList<SniffedLootItem> Items)
{
    /// <summary>The difficulty of the dungeon it was in, null = not known.</summary>
    public DungeonModes? Mode { get; init; }

    /// <summary>The same as an id of Difficulty.db2, 0 = in no dungeon, null = not known.</summary>
    public uint? Difficulty { get; init; }

    public const uint ReasonCorpse = 1;
    public const uint ReasonPickpocketing = 2;
    public const uint ReasonFishing = 3;
    public const uint ReasonSkinning = 6;
}
