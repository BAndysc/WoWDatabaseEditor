using System.Collections.Generic;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <summary>The player came to another area.</summary>
/// <param name="Packet">its number</param>
/// <param name="TimeMs">since the start of the sniff</param>
/// <param name="Map">the id</param>
/// <param name="Zone">the id</param>
/// <param name="Area">the id</param>
public readonly record struct AreaChange(int Packet, long TimeMs, int Map, int Zone, int Area);

/// <summary>One of the texts of a gossip menu.</summary>
/// <param name="BroadcastText">the id</param>
/// <param name="Probability">of the text</param>
public readonly record struct NpcTextOption(uint BroadcastText, float Probability);

/// <summary>What a vendor sells.</summary>
/// <param name="Packet">its number</param>
/// <param name="Entry">of the vendor</param>
/// <param name="Items">all of them</param>
public readonly record struct VendorWindow(int Packet, uint Entry, IReadOnlyList<VendorItemRow> Items);

/// <summary>A window of a quest.</summary>
/// <param name="Packet">its number</param>
/// <param name="Kind">of the window</param>
/// <param name="Quest">the id</param>
/// <param name="Row">its texts and emotes</param>
public readonly record struct QuestWindow(int Packet, QuestTextKind Kind, uint Quest, QuestTextRow Row);
