using WDE.Common.Database;
using WDE.Common.Utils;
using WDE.MapSpawns.ViewModels;

namespace WDE.MapSpawns.Models;

/// <summary>A spawn of the 3D view and what the database has in its place now. Shown null: a new one, Fresh null: deleted.</summary>
public readonly record struct SpawnDifference(SpawnInstance? Shown, SpawnInstance? Fresh);

/// <summary>Compares the spawns which are shown with the ones in the database.</summary>
public static class SpawnDifferences
{
    public static List<SpawnDifference> Find(IReadOnlyList<SpawnInstance> shown, IReadOnlyList<SpawnInstance> fresh)
    {
        var differences = new List<SpawnDifference>();
        var left = new Dictionary<SpawnRef, SpawnInstance>(shown.Count);
        foreach (var spawn in shown)
            left[RefOf(spawn)] = spawn;
        foreach (var spawn in fresh)
        {
            if (!left.Remove(RefOf(spawn), out var old))
                differences.Add(new SpawnDifference(null, spawn));
            else if (!AreSame(old, spawn))
                differences.Add(new SpawnDifference(old, spawn));
        }
        foreach (var spawn in left.Values)
            differences.Add(new SpawnDifference(spawn, null));
        return differences;
    }

    public static SpawnRef RefOf(SpawnInstance spawn) => new(spawn is CreatureSpawnInstance, spawn.Guid);

    private static bool AreSame(SpawnInstance a, SpawnInstance b) => AreSame(a.Candidates, b.Candidates, static (x, y) => x == y) && (a, b) switch
    {
        (CreatureSpawnInstance x, CreatureSpawnInstance y) => AreSame(x.Data, y.Data)
            && AreSame(x.CreatureTemplate, y.CreatureTemplate)
            && AreSame(x.Addon, y.Addon)
            && AreSame(x.Equipment, y.Equipment)
            && AreSame(x.Riders, y.Riders)
            && AreSame(x.GameEvents, y.GameEvents, static (e, f) => e.ActualEventEntry == f.ActualEventEntry && e.Mode == f.Mode),
        (GameObjectSpawnInstance x, GameObjectSpawnInstance y) => AreSame(x.Data, y.Data) && x.State == y.State
            && AreSame(x.GameObjectTemplate, y.GameObjectTemplate)
            && AreSame(x.GameEvents, y.GameEvents, static (e, f) => e.ActualEventEntry == f.ActualEventEntry && e.Mode == f.Mode),
        _ => false
    };

    private static bool AreSame(ICreature a, ICreature b) =>
        a.Entry == b.Entry && a.Map == b.Map
        && a.X == b.X && a.Y == b.Y && a.Z == b.Z && a.O == b.O
        && a.PhaseMask == b.PhaseMask && a.PhaseGroup == b.PhaseGroup && AreSame(a.PhaseId, b.PhaseId)
        && a.EquipmentId == b.EquipmentId && a.Model == b.Model
        && a.MovementType == b.MovementType && a.WanderDistance == b.WanderDistance;

    private static bool AreSame(IGameObject a, IGameObject b) =>
        a.Entry == b.Entry && a.Map == b.Map
        && a.X == b.X && a.Y == b.Y && a.Z == b.Z && a.Orientation == b.Orientation
        && a.Rotation0 == b.Rotation0 && a.Rotation1 == b.Rotation1 && a.Rotation2 == b.Rotation2 && a.Rotation3 == b.Rotation3
        && a.PhaseMask == b.PhaseMask && a.PhaseGroup == b.PhaseGroup && AreSame(a.PhaseId, b.PhaseId);

    // only what the 3D view and its panels show
    private static bool AreSame(ICreatureTemplate a, ICreatureTemplate b)
    {
        if (ReferenceEquals(a, b))
            return true;
        if (a.Entry != b.Entry || a.Name != b.Name || a.SubName != b.SubName || a.Scale != b.Scale
            || a.FactionTemplate != b.FactionTemplate || a.NpcFlags != b.NpcFlags || a.UnitFlags != b.UnitFlags || a.UnitFlags2 != b.UnitFlags2
            || a.GossipMenuId != b.GossipMenuId || a.EquipmentTemplateId != b.EquipmentTemplateId || a.VehicleId != b.VehicleId
            || a.MovementId != b.MovementId || a.InhabitType != b.InhabitType || a.AIName != b.AIName || a.ScriptName != b.ScriptName
            || a.SkinningLootId != b.SkinningLootId || a.PickpocketLootId != b.PickpocketLootId
            || a.LootCount != b.LootCount || a.ModelsCount != b.ModelsCount)
            return false;
        for (int i = 0; i < a.LootCount; ++i)
        {
            if (a.GetLootId(i) != b.GetLootId(i))
                return false;
        }
        for (int i = 0; i < a.ModelsCount; ++i)
        {
            if (a.GetModel(i) != b.GetModel(i) || a.GetModelScale(i) != b.GetModelScale(i) || a.GetModelProbability(i) != b.GetModelProbability(i))
                return false;
        }
        return true;
    }

    private static bool AreSame(IGameObjectTemplate a, IGameObjectTemplate b)
    {
        if (ReferenceEquals(a, b))
            return true;
        if (a.Entry != b.Entry || a.Name != b.Name || a.DisplayId != b.DisplayId || a.Size != b.Size || a.Type != b.Type
            || a.Flags != b.Flags || a.Faction != b.Faction || a.AIName != b.AIName || a.ScriptName != b.ScriptName || a.DataCount != b.DataCount)
            return false;
        for (int i = 0; i < a.DataCount; ++i)
        {
            if (a[i] != b[i])
                return false;
        }
        return true;
    }

    private static bool AreSame(IBaseCreatureAddon? a, IBaseCreatureAddon? b)
    {
        if (a == null || b == null)
            return a == b;
        return a.PathId == b.PathId && a.Mount == b.Mount && a.MountCreatureId == b.MountCreatureId
            && a.StandState == b.StandState && a.VisFlags == b.VisFlags && a.AnimTier == b.AnimTier
            && a.Sheath == b.Sheath && a.PvP == b.PvP && a.Emote == b.Emote && a.AiAnimKit == b.AiAnimKit
            && a.VisibilityDistanceType == b.VisibilityDistanceType && (a.Auras ?? "") == (b.Auras ?? "");
    }

    private static bool AreSame(IBaseEquipmentTemplate? a, IBaseEquipmentTemplate? b)
    {
        if (a == null || b == null)
            return a == b;
        return a.Item1 == b.Item1 && a.Item2 == b.Item2 && a.Item3 == b.Item3;
    }

    private static bool AreSame(IReadOnlyList<VehicleRider>? a, IReadOnlyList<VehicleRider>? b) =>
        AreSame(a, b, static (x, y) => x.Seat == y.Seat && AreSame(x.Template, y.Template) && AreSame(x.Addon, y.Addon)
            && AreSame(x.Equipment, y.Equipment) && AreSame(x.Riders, y.Riders));

    private static bool AreSame(SmallReadOnlyList<int>? a, SmallReadOnlyList<int>? b)
    {
        int count = a?.Count ?? 0;
        if (count != (b?.Count ?? 0))
            return false;
        for (int i = 0; i < count; ++i)
        {
            if (a!.Value[i] != b!.Value[i])
                return false;
        }
        return true;
    }

    /// <summary>null and an empty list are the same.</summary>
    private static bool AreSame<T>(IReadOnlyList<T>? a, IReadOnlyList<T>? b, Func<T, T, bool> areSame)
    {
        int count = a?.Count ?? 0;
        if (count != (b?.Count ?? 0))
            return false;
        for (int i = 0; i < count; ++i)
        {
            if (!areSame(a![i], b![i]))
                return false;
        }
        return true;
    }
}
