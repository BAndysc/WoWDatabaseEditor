using System.Collections.Generic;
using WDE.PacketViewer.Extraction.Movement;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>A stop with the points of the path where it is made.</summary>
/// <param name="Points">their numbers</param>
/// <param name="Stop">what the creature does there</param>
public sealed record StopOnPath(IReadOnlyList<uint> Points, PathStop Stop);

/// <summary>A path of the database with the stops where something is done.</summary>
/// <param name="Path">which the creature walks on its own</param>
/// <param name="Stops">without a script yet</param>
/// <param name="Spawn">the guid of the one who walks it</param>
public sealed record PathWithStops(SpawnPath Path, IReadOnlyList<StopOnPath> Stops, uint Spawn);
