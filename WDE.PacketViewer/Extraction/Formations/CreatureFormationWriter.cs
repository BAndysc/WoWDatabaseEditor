using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Movement;
using WDE.QueryGenerators.Base;
using WDE.QueryGenerators.Models;
using WDE.SqlQueryGenerator;

namespace WDE.PacketViewer.Extraction.Formations;

/// <summary>creature_formations: each member has its distance and angle.</summary>
[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityWrath", "TrinityCata", "TrinityMaster", "Azeroth")]
public class CreatureFormationWriter(IEnumerable<ICreatureFormationConventions> conventions, IQueryGenerator<ICreatureFormation> formations,
    IQueryGenerator<CreatureMovementUpdate> movement, PatrolPathWriter paths) : IFormationWriter
{
    private const int DistanceDecimals = 1;
    private readonly ICreatureFormationConventions? conventions = conventions.FirstOrDefault();

    public string? NoteOf(NewFormation formation) => !formation.Followers.Any(f => f.Side != null) ? null
        : EndsOf(formation) != null ? "The followers stay on their side of the way: at both ends of the path they change to the other side of the leader (inversion points)"
        : "The followers stay on their side of the way: set the points where the leader turns back as the inversion points";

    private (List<TrackPoint> Points, PathEnds Ends)? EndsOf(NewFormation formation)
    {
        if (conventions == null || formation.Path is not { Shape: PatrolShape.BackAndForth } path || paths.MovementOf(path) != MovementType.Waypoint)
            return null;
        var points = paths.PointsOf(path, new Vector3(formation.Leader.X, formation.Leader.Y, formation.Leader.Z));
        // (the number of a point can be the one which means none)
        return PathEnds.Of(points) is { } ends && conventions.InversionPoint(paths.PointId(ends.First)) != conventions.NoPoint
            && conventions.InversionPoint(paths.PointId(ends.Second)) != conventions.NoPoint ? (points, ends) : null;
    }

    public async Task<IQuery?> Write(NewFormation formation, bool execute)
    {
        if (conventions == null)
            return null;
        var query = Queries.BeginTransaction(DataDatabaseType.World);
        query.Comment(formation.Name);
        var leader = formation.Leader;
        if (formation.Path is { } path && await paths.Write(leader, path, formation.LeaderName, false) is { } walk)
            query.Add(walk);
        // the others go where the leader goes
        foreach (var follower in formation.Followers)
            if (formation.Members[follower.Unit].MovementType != MovementType.Idle)
                query.Add(movement.TryUpdate(new CreatureMovementUpdate { Guid = follower.Unit, MovementType = MovementType.Idle }));

        var ends = EndsOf(formation);
        List<Row> rows = [new Row(leader.Guid, leader.Guid, 0, 0, conventions.WalksAndFightsTogether, conventions.NoPoint, conventions.NoPoint),
            .. formation.Followers.Select(f => RowOf(conventions, leader.Guid, f, ends))];
        query.Add(formations.TryDelete(rows[0]));
        query.Add(formations.TryBulkInsert(rows));
        return query.Close();
    }

    private Row RowOf(ICreatureFormationConventions rules, uint leader, Follower follower, (List<TrackPoint> Points, PathEnds Ends)? path)
    {
        var place = follower.Offset;
        int first = rules.NoPoint, second = rules.NoPoint;
        if (follower.Side is { } side && path is var (points, ends))
        {
            place = place with { Left = SideChanges.LeftAtStart(points, ends, side) };
            (first, second) = (rules.InversionPoint(paths.PointId(ends.First)), rules.InversionPoint(paths.PointId(ends.Second)));
        }
        return new Row(leader, follower.Unit, MathF.Round(place.Yards, DistanceDecimals), MathF.Round(rules.ToTable(place.Angle)), rules.WalksAndFightsTogether, first, second);
    }

    private sealed record Row(uint LeaderGuid, uint MemberGuid, float Dist, float Angle, uint GroupAi, int Point1, int Point2) : ICreatureFormation;
}
