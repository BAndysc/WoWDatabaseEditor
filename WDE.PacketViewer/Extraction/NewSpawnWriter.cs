using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services.IdGenerator;
using WDE.Common.Utils;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.GameEvents;
using WDE.PacketViewer.Extraction.Pools;
using WDE.PacketViewer.Extraction.Verification;
using WDE.QueryGenerators.Base;
using WDE.QueryGenerators.Models;
using WDE.SqlQueryGenerator;

namespace WDE.PacketViewer.Extraction;

/// <summary>The columns of a new spawn besides the place.</summary>
public readonly record struct SpawnRow(SiblingSpawns Siblings, float WanderDistance, int EquipmentId);

/// <summary>A spawn which the database lacks.</summary>
/// <param name="Item">what was seen</param>
/// <param name="Position">of its home</param>
/// <param name="Phases">which it can have, only a single one is written</param>
/// <param name="Row">the other columns</param>
/// <param name="Pool">which chooses if it is there. null = it always is</param>
/// <param name="Events">in which it is there</param>
/// <param name="AddonOf">makes the addon row for the guid. null = it needs none</param>
/// <param name="PathOf">makes the path for the spawn, and tells if that has an addon row. null = it has no path</param>
public readonly record struct NewSpawn(SniffedObject Item, Vector3 Position, List<uint> Phases, SpawnRow Row, SpawnPoolPlan? Pool, IReadOnlyList<short> Events,
    Func<uint, CreatureAddonUpdate>? AddonOf, Func<ICreature, bool, Task<IQuery?>>? PathOf)
{
    /// <summary>It is there in each of the phases. A spawn has only one, so it gets one for each. false = nobody knows which one is right.</summary>
    public bool IsInAllPhases { get; init; }
}

public readonly record struct MapPlace(int Map, ScenePosition At);

/// <summary>Writes new spawns with all what belongs to them.</summary>
[AutoRegister]
[SingleInstance]
public class NewSpawnWriter(IIdGeneratorService ids, IQueryGenerator<CreatureSpawnModelEssentials> creatures, IQueryGenerator<GameObjectSpawnModelEssentials> gameObjects,
    IQueryGenerator<CreatureAddonUpdate> addons, SpawnPoolWriter poolWriter, SpawnEventWriter eventWriter)
{
    /// <summary>The preview does not take ids of the user's range, and must not touch a real spawn when it is executed. (Ten times as much is the id of a path)</summary>
    private const uint PreviewGuid = 400_000_000;
    private const uint PreviewPool = 16000000;
    /// <summary>Of an object which nobody opened.</summary>
    private const uint ClosedState = 1;
    /// <summary>More than there are suggestions.</summary>
    private const uint PreviewsOfPhase = 1_000_000;

    /// <param name="spawn">what is added</param>
    /// <param name="previewIndex">of a query which is only shown, null = it is executed</param>
    public async Task<IQuery?> Write(NewSpawn spawn, uint? previewIndex)
    {
        if (!spawn.IsInAllPhases)
            return await WriteOne(spawn, previewIndex);
        var query = Queries.BeginTransaction(DataDatabaseType.World);
        for (int i = 0; i < spawn.Phases.Count; ++i)
            query.Add(await WriteOne(spawn with { Phases = [spawn.Phases[i]] }, previewIndex + PreviewsOfPhase * (uint)i));
        return query.Close();
    }

    /// <summary>Spawns of something which no player sees: only its place is known.</summary>
    /// <param name="target">a creature or an object</param>
    /// <param name="places">one spawn for each</param>
    /// <param name="name">for the comments</param>
    /// <param name="previewIndex">of a query which is only shown, null = it is executed</param>
    public async Task<IQuery?> WriteUnseen(SpellTargetEntry target, IReadOnlyList<MapPlace> places, string name, uint? previewIndex)
    {
        var query = Queries.BeginTransaction(DataDatabaseType.World);
        for (int i = 0; i < places.Count; ++i)
        {
            var (map, at) = places[i];
            if (target.Kind == SpellTargetKind.GameObject)
            {
                var guid = PreviewGuid + previewIndex + PreviewsOfPhase * (uint)i ?? (uint)await ids.GetNext(new GameObjectGuidIdType { Entry = target.Entry });
                var gameObject = new GameObjectSpawnModelEssentials
                {
                    Guid = guid, Entry = target.Entry, Map = map, SpawnMask = SiblingSpawns.FirstDifficulty, PhaseMask = SiblingSpawns.NormalPhaseMask, X = at.X, Y = at.Y, Z = at.Z,
                    Rotation3 = 1, State = ClosedState, AnimProgress = 100, __comment = name
                };
                query.Add(gameObjects.TryDelete(gameObject));
                query.Add(gameObjects.TryInsert(gameObject));
            }
            else
            {
                var guid = PreviewGuid + previewIndex + PreviewsOfPhase * (uint)i ?? (uint)await ids.GetNext(new CreatureGuidIdType { Entry = target.Entry });
                var creature = new CreatureSpawnModelEssentials { Guid = guid, Entry = target.Entry, Map = map, SpawnMask = SiblingSpawns.FirstDifficulty, PhaseMask = SiblingSpawns.NormalPhaseMask, X = at.X, Y = at.Y, Z = at.Z, __comment = name };
                query.Add(creatures.TryDelete(creature));
                query.Add(creatures.TryInsert(creature));
            }
        }
        return query.Close();
    }

    private async Task<IQuery?> WriteOne(NewSpawn spawn, uint? previewIndex)
    {
        var (item, position, phases, row, pool, events, addonOf, pathOf) = spawn;
        var guid = PreviewGuid + previewIndex ?? (uint)await ids.GetNext(item.IsGameObject ? new GameObjectGuidIdType { Entry = item.Entry } : new CreatureGuidIdType { Entry = item.Entry });
        var phaseId = phases.Count == 1 ? new SmallReadOnlyList<uint>(phases[0]) : default;

        var query = Queries.BeginTransaction(DataDatabaseType.World);
        if (item.IsGameObject)
        {
            var rotation = item.First.Rotation;
            var orientation = item.Facing;
            var gameObject = new GameObjectSpawnModelEssentials
            {
                Guid = guid, Entry = item.Entry, Map = item.Map, SpawnMask = row.Siblings.SpawnMask ?? SiblingSpawns.FirstDifficulty, Difficulties = row.Siblings.Difficulties, PhaseMask = row.Siblings.PhaseMask ?? SiblingSpawns.NormalPhaseMask, PhaseId = phaseId,
                X = position.X, Y = position.Y, Z = position.Z, O = orientation, Respawn = row.Siblings.Respawn,
                Rotation0 = rotation?[0] ?? 0, Rotation1 = rotation?[1] ?? 0,
                Rotation2 = rotation?[2] ?? MathF.Sin(orientation / 2), Rotation3 = rotation?[3] ?? MathF.Cos(orientation / 2),
                State = item.First.GameObjectState ?? ClosedState, AnimProgress = 100, __comment = item.Name
            };
            query.Add(gameObjects.TryDelete(gameObject));
            query.Add(gameObjects.TryInsert(gameObject));
        }
        else
        {
            var creature = new CreatureSpawnModelEssentials
            {
                Guid = guid, Entry = item.Entry, Map = item.Map, SpawnMask = row.Siblings.SpawnMask ?? SiblingSpawns.FirstDifficulty, Difficulties = row.Siblings.Difficulties, PhaseMask = row.Siblings.PhaseMask ?? SiblingSpawns.NormalPhaseMask, PhaseId = phaseId,
                X = position.X, Y = position.Y, Z = position.Z, O = item.Facing,
                Respawn = row.Siblings.Respawn, EquipmentId = row.EquipmentId, WanderDistance = row.WanderDistance,
                MovementType = row.WanderDistance > 0 ? MovementType.Random : MovementType.Idle, __comment = item.Name
            };
            query.Add(creatures.TryDelete(creature));
            query.Add(creatures.TryInsert(creature));
        }
        if (addonOf != null)
            query.Add(addons.TryUpdate(addonOf(guid)));
        if (pathOf != null)
            query.Add(await pathOf(new NewCreature(guid, item, position), addonOf != null));
        if (pool is { } plan)
            await poolWriter.Write(query, plan, new NewPoolMember(guid, item.IsGameObject, item.Name ?? item.Entry.ToString()), PreviewPool + previewIndex);
        eventWriter.Write(query, events, guid, item.IsGameObject);
        return query.Close();
    }
}
