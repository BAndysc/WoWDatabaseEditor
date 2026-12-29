using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services.IdGenerator;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.PacketViewer.Extraction.Pools;

/// <summary>A new spawn, already with its guid.</summary>
public readonly record struct NewPoolMember(uint Guid, bool IsGameObject, string Name);

/// <summary>Puts new spawns into the pools.</summary>
[AutoRegister]
[SingleInstance]
public class SpawnPoolWriter(IIdGeneratorService ids, IQueryGenerator<IPoolTemplate> templates, IQueryGenerator<IPoolCreatureMember> creatures,
    IQueryGenerator<IPoolGameObjectMember> gameObjects, IQueryGenerator<IPoolNesting> nestings, IQueryGenerator<ISpawnGroupSpawn> groupSpawns)
{
    /// <summary>A new pool gets the given id in a query which is only shown (null = a free one).</summary>
    public async Task Write(IMultiQuery query, SpawnPoolPlan plan, NewPoolMember spawn, uint? previewPool)
    {
        switch (plan.Step)
        {
            case SpawnPoolStep.Join when plan.Pool.Kind == SpawnPoolKind.SpawnGroup:
                var ofGroup = new AbstractSpawnGroupSpawn
                {
                    TemplateId = plan.Pool.Id, Guid = spawn.Guid,
                    Type = spawn.IsGameObject ? SpawnGroupTemplateType.GameObject : SpawnGroupTemplateType.Creature
                };
                query.Add(groupSpawns.TryDelete(ofGroup));
                query.Add(groupSpawns.TryInsert(ofGroup));
                break;
            case SpawnPoolStep.Join:
                AddMember(query, plan.Pool.Id, spawn);
                break;
            case SpawnPoolStep.JoinWithOwnPlace:
                var place = new AbstractPoolTemplate { Entry = previewPool ?? (uint)await ids.GetNext(new PoolIdType()), MaxLimit = 1, Description = $"{plan.Pool.Name} - {spawn.Name}" };
                query.Add(templates.TryDelete(place));
                query.Add(templates.TryInsert(place));
                AddMember(query, place.Entry, spawn);
                var nesting = new AbstractPoolNesting { PoolId = place.Entry, MotherPool = plan.Pool.Id, Description = place.Description };
                query.Add(nestings.TryDelete(nesting));
                query.Add(nestings.TryInsert(nesting));
                break;
            case SpawnPoolStep.ShareSpot:
                var spot = new AbstractPoolTemplate { Entry = previewPool ?? (uint)await ids.GetNext(new PoolIdType()), MaxLimit = plan.Pool.Limit, Description = plan.Pool.Name };
                query.Add(templates.TryDelete(spot));
                query.Add(templates.TryInsert(spot));
                foreach (var other in plan.Pool.Spawns)
                    AddMember(query, spot.Entry, spawn with { Guid = other.Guid, Name = plan.Pool.Name });
                AddMember(query, spot.Entry, spawn);
                break;
        }
    }

    private void AddMember(IMultiQuery query, uint pool, NewPoolMember spawn)
    {
        if (spawn.IsGameObject)
        {
            var member = new AbstractPoolGameObjectMember { Guid = spawn.Guid, PoolEntry = pool, Description = spawn.Name };
            query.Add(gameObjects.TryDelete(member));
            query.Add(gameObjects.TryInsert(member));
        }
        else
        {
            var member = new AbstractPoolCreatureMember { Guid = spawn.Guid, PoolEntry = pool, Description = spawn.Name };
            query.Add(creatures.TryDelete(member));
            query.Add(creatures.TryInsert(member));
        }
    }
}
