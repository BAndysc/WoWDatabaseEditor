using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Movement;

namespace WDE.PacketViewer.Extraction.Formations;

/// <summary>Spawns which walk together in the sniffs.</summary>
/// <param name="Group">their places, by the guids of the spawns</param>
/// <param name="Units">what was seen of each spawn, by its guid</param>
public sealed record SeenFormation(WalkingGroup Group, IReadOnlyDictionary<uint, List<SniffedObject>> Units)
{
    /// <summary>They were seen together for so long that it was not only once, e.g. in a script.</summary>
    public const float LongWay = 150;

    public List<SniffedObject> Leader => Units[Group.Leader];
    public IEnumerable<uint> Spawns => Group.Followers.Select(f => f.Unit).Prepend(Group.Leader);
    public ICreature SpawnOf(uint guid) => Units[guid][0].DatabaseCreature!;

    /// <summary>The way of the leader, null = it can't be told from what was seen.</summary>
    public PatrolPath? Path { get; } = PatrolPathFinder.Find([.. Units[Group.Leader].SelectMany(u => u.Tracks)]);

    /// <summary>False = it is not known well enough where they go.</summary>
    private bool HasWay => HasPath(SpawnOf(Group.Leader)) || Path != null && (Path.Confidence != ExtractionConfidence.Low || Group.Yards >= LongWay);

    private static bool HasPath(ICreature spawn) => spawn.MovementType.HasPath();

    /// <summary>Looks for them in all sniffs: a pair counts by the longest way which was seen of it.</summary>
    public static IReadOnlyList<SeenFormation> Find(SniffExtractionContext context)
    {
        // the ones which wander in the database go together only in a script
        var walkers = context.Creatures.Where(c => c is { IsSummon: false, IsPassenger: false, Moves: > 0, DatabaseCreature.MovementType: not MovementType.Random }).ToList();
        var pairs = new List<WalkingPair>();
        var walks = new List<IReadOnlyList<FormationFinder.Unit>>();
        foreach (var sniff in context.Sniffs)
            foreach (var map in walkers.Where(c => sniff.Waypoints.State.ContainsKey(c.Guid)).GroupBy(c => c.Map))
                walks.Add([.. map.Select(c => new FormationFinder.Unit(c.DatabaseCreature!.Guid, new WalkTimeline(sniff.Waypoints.State[c.Guid]))).Where(u => !u.Walk.IsEmpty)]);
        foreach (var together in walks)
            FormationFinder.FindPairs(together, pairs);
        var units = walkers.GroupBy(c => c.DatabaseCreature!.Guid).ToDictionary(c => c.Key, c => c.ToList());
        return [.. FormationFinder.Group(pairs, OwnsPath).Where(IsFormation).Select(group => new SeenFormation(WithSides(group), units)).Where(f => f.HasWay)];

        WalkingGroup WithSides(WalkingGroup group) => group with
        {
            Followers = [.. group.Followers.Select(f => f with
            {
                Side = FormationFinder.SideOf(from together in walks from leader in together where leader.Id == @group.Leader
                    from follower in together where follower.Id == f.Unit select (leader.Walk, follower.Walk))
            })]
        };

        bool OwnsPath(uint guid) => HasPath(units[guid][0].DatabaseCreature!);

        bool IsFormation(WalkingGroup group) => !group.Followers.Any(f => OwnsPath(f.Unit)) && !AreStacked(group);
    }

    private static bool AreStacked(WalkingGroup group)
    {
        List<FormationOffset> places = [default, .. group.Followers.Select(f => f.Offset)];
        for (int i = 0; i < places.Count; ++i)
            for (int j = 0; j < i; ++j)
                if ((places[i] - places[j]).Yards < FormationFinder.LeastDistance)
                    return true;
        return false;
    }
}
