using System.Collections.Generic;
using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

public readonly record struct SniffLootItem(int Item, bool IsCurrency, uint Count);

/// <summary>What the player found in a corpse or in a chest.</summary>
public sealed record SniffLoot(UniversalGuid Owner, uint Coins, IReadOnlyList<SniffLootItem> Items);
