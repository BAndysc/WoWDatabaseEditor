using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Utils;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Movement;
using WDE.SqlQueryGenerator;

namespace WDE.PacketViewer.Extraction;

/// <summary>The path of a creature without a spawn in the database: the spawn is added together with it.</summary>
/// <param name="Path">the whole one</param>
/// <param name="IsOnlyOne">no other creature of the entry was seen, and the database has none: the path can be of the entry</param>
internal sealed record NewSpawnPath(PatrolPath Path, bool IsOnlyOne);

/// <summary>The paths of the creatures which get a new spawn.</summary>
internal sealed class NewSpawnPaths(SniffExtractionContext context, PatrolPathWriter writer)
{
    /// <summary>So close to the path a creature is on it, in yards.</summary>
    private const float OnPath = 4;

    private readonly List<(SeenPlace Place, PatrolPath Path)> found = [];

    /// <param name="place">of the creature</param>
    /// <param name="area">where it wandered, null = it did not</param>
    /// <returns>null = it has none, or only a part of it was seen</returns>
    public NewSpawnPath? Of(SeenPlace place, WanderArea? area)
    {
        var item = place.Units[0];
        if (item.IsGameObject || area != null || item.RandomRatio > PatrolExtractor.RandomMovementRatio || context.EscortedEntries.Contains(item.Entry)
            || PatrolPathFinder.Find([.. place.Units.SelectMany(u => u.Tracks)]) is not { Shape: not PatrolShape.Partial, Confidence: > ExtractionConfidence.Low } path
            || path.Confidence != ExtractionConfidence.High && context.WanderDistances.Explains(place.Units))
            return null;
        found.Add((place, path));
        return new NewSpawnPath(path, !context.SpawnsOf(item).Any() && !context.Creatures.Exists(c => c.Entry == item.Entry && !place.Units.Contains(c)));
    }

    /// <summary>Another new spawn on whose path the creature stood, though the two were never seen at once: where a walker is seen depends on the time.</summary>
    /// <returns>null = there is none</returns>
    public SeenPlace? SameWalker(SeenPlace place)
    {
        var item = place.Units[0];
        foreach (var (other, path) in found)
            if (other != place && other.Units[0].Entry == item.Entry && other.Units[0].Map == item.Map && item.Moves > 0 && PatrolPathFinder.DistanceTo(path.Points, place.Position) <= OnPath
                && !place.Units.Exists(u => other.Units.Exists(o => SniffExtractionContext.Overlap(u, o))))
                return other;
        return null;
    }

    public IEnumerable<string> NotesOf(NewSpawnPath path, uint entry)
    {
        yield return $"It gets its path as well, {path.Path.Length:0} yd: {path.Path.Reason}. The 3D view shows only the spawn";
        if (writer.SpeedNote(path.Path, entry) is { } speed)
            yield return speed;
    }

    /// <param name="path">to write</param>
    /// <param name="spawn">which was just added</param>
    /// <param name="name">of the creature</param>
    /// <param name="hasAddon">the spawn has got an addon row of its own</param>
    public async Task<IQuery?> Write(NewSpawnPath path, ICreature spawn, string? name, bool hasAddon) =>
        await writer.Write(spawn, path.Path, name, path.IsOnlyOne && !hasAddon && await writer.IsOfEntry(spawn, [spawn]), hasAddon);
}

/// <summary>A spawn which is only going to be in the database.</summary>
internal sealed class NewCreature(uint guid, SniffedObject item, Vector3 position) : ICreature
{
    public uint Guid => guid;
    public uint Entry => item.Entry;
    public int Map => item.Map;
    public uint? PhaseMask => null;
    public SmallReadOnlyList<int>? PhaseId => null;
    public int? PhaseGroup => null;
    public int EquipmentId => 0;
    public uint Model => 0;
    public MovementType MovementType => MovementType.Idle;
    public float WanderDistance => 0;
    public float X => position.X;
    public float Y => position.Y;
    public float Z => position.Z;
    public float O => 0;
}
