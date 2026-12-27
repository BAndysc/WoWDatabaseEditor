using TheMaths;
using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

/// <summary>The visual of a spell which the server showed without a cast, e.g. a stone which falls on a marked place.</summary>
/// <param name="Time">when it starts to fly, milliseconds since the start of the sniff</param>
/// <param name="Visual">SpellVisual</param>
/// <param name="Source">who it comes from, empty = from the place</param>
/// <param name="From">the place it comes from when there is no source</param>
/// <param name="Target">who it flies to, empty = to the place</param>
/// <param name="To">the place it goes to, zero = none was told</param>
/// <param name="Speed">yards per second, 0 when the time is told</param>
/// <param name="TravelMs">how long it flies, 0 when the speed is told</param>
public readonly record struct SniffSpellVisual(long Time, uint Visual, UniversalGuid Source, Vector3 From, UniversalGuid Target, Vector3 To,
    float Speed, uint TravelMs);
