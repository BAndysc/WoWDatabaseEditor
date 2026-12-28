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

    public string? NoteOf(NewFormation formation) => null;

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

        List<Row> rows = [RowOf(leader.Guid, leader.Guid, 0, 0), .. formation.Followers.Select(f => RowOf(leader.Guid, f.Unit, MathF.Round(f.Offset.Yards, DistanceDecimals), MathF.Round(conventions.ToTable(f.Offset.Angle))))];
        query.Add(formations.TryDelete(rows[0]));
        query.Add(formations.TryBulkInsert(rows));
        return query.Close();
    }

    private Row RowOf(uint leader, uint member, float distance, float angle) =>
        new(leader, member, distance, angle, conventions!.WalksAndFightsTogether, conventions.NoPoint, conventions.NoPoint);

    private sealed record Row(uint LeaderGuid, uint MemberGuid, float Dist, float Angle, uint GroupAi, int Point1, int Point2) : ICreatureFormation;
}
