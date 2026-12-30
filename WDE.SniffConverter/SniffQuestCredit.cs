using WDE.Common.Database;
using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

/// <summary>A thing which a quest asks for, as the server told the client. Without a description it is named after the
/// object.</summary>
public readonly record struct SniffQuestObjective(QuestObjectiveType Type, int ObjectId, int Amount, string? Description);

/// <summary>The player got further with a quest: Count is how many there are now, of Required. Both are 0 when the server
/// only told that something was done.</summary>
public sealed record SniffQuestCredit(QuestObjectiveType Type, uint ObjectId, uint Count, uint Required, UniversalGuid Victim);

/// <summary>An item which the player got, and how many of them there are in the bags now. What isn't from a loot is a
/// reward, bought, or made by a spell.</summary>
public sealed record SniffItemGain(SniffLootItem Item, uint InInventory, bool FromLoot);
