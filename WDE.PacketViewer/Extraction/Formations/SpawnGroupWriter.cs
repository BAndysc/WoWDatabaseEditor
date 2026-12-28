using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services.IdGenerator;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Movement;
using WDE.QueryGenerators.Base;
using WDE.QueryGenerators.Models;
using WDE.SqlQueryGenerator;

namespace WDE.PacketViewer.Extraction.Formations;

/// <summary>spawn_group with a formation (CMaNGOS): the group has one of the known shapes and gives a path to its leader.</summary>
[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-WoTLK", "CMaNGOS-TBC", "CMaNGOS-Classic")]
public class SpawnGroupWriter(IIdGeneratorService ids, IQueryGenerator<ISpawnGroupTemplate> groups, IQueryGenerator<ISpawnGroupSpawn> spawns,
    IQueryGenerator<ISpawnGroupFormation> formations, IQueryGenerator<CreatureMovementUpdate> movement, PatrolPathWriter paths) : IFormationWriter
{
    /// <summary>In queries which are only shown: far away from the ones in use.</summary>
    private const uint PreviewId = 2000000000;
    /// <summary>The ones which walk so close to their places look right.</summary>
    private const float CloseYards = 2;

    public string? NoteOf(NewFormation formation)
    {
        var layout = FormationLayout.Of(formation.Followers);
        return $"The closest shape is '{SpawnGroupFormationMath.ShapeName(layout.Shape)}' with a spread of {layout.Spread} yd" +
               (layout.WorstYards > CloseYards ? $": a follower would walk up to {layout.WorstYards:0.#} yd from where it was seen" : "");
    }

    public async Task<IQuery?> Write(NewFormation formation, bool execute)
    {
        var leader = formation.Leader;
        var layout = FormationLayout.Of(formation.Followers);
        // the group and its path have the same id
        var id = execute ? (uint)await ids.GetNext(new MangosSpawnGroupIdType { Map = leader.Map }) : PreviewId;

        var query = Queries.BeginTransaction(DataDatabaseType.World);
        query.Comment(formation.Name);
        var walks = formation.Path is { } path ? paths.MovementOf(path) : leader.MovementType;
        if (formation.Path is { } found)
            paths.WriteShared(query, id, found, new Vector3(leader.X, leader.Y, leader.Z), formation.Name);
        else if (!await paths.MoveToShared(query, id, leader, formation.Name))
            return null;

        // the formation moves all of them
        foreach (var member in formation.Members.Values.Where(m => m.MovementType != MovementType.Idle))
            query.Add(movement.TryUpdate(new CreatureMovementUpdate { Guid = member.Guid, MovementType = MovementType.Idle }));

        var group = new AbstractSpawnGroupTemplateAdvanced { Id = id, Name = formation.Name, Type = SpawnGroupTemplateType.Creature };
        query.Add(groups.TryDelete(group));
        query.Add(groups.TryInsert(group));
        var members = layout.Slots.Prepend(leader.Guid).Select((guid, slot) => new AbstractSpawnGroupSpawn { TemplateId = id, Guid = guid, SlotId = slot }).ToList();
        query.Add(spawns.TryDeleteAll(members[0]));
        query.Add(spawns.TryBulkInsert(members));
        var shape = new AbstractSpawnGroupFormation { Id = id, FormationType = layout.Shape, Spread = layout.Spread, PathId = (int)id, MovementType = walks, Comment = formation.Name };
        query.Add(formations.TryDelete(shape));
        query.Add(formations.TryInsert(shape));
        return query.Close();
    }
}
