using System.Collections.Generic;
using WDE.Common.Database;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Looks;

/// <summary>How a unit looked.</summary>
/// <param name="Unit">that was seen</param>
/// <param name="State">when it came into sight</param>
/// <param name="Own">the addon of the spawn itself, null = it has none</param>
/// <param name="Difference">to what the database gives it</param>
public sealed record CreatureLook(SniffedObject Unit, SniffCreatureState State, ICreatureAddon? Own, LookDifference Difference)
{
    /// <summary>A script draws what they do each time they spawn.</summary>
    public static bool AreRandom(IEnumerable<CreatureLook> looks) => RandomStates.AreRandom(looks, l => l.Unit, l => (l.Difference.Emote, l.Difference.StandState, l.Difference.Auras));
}
