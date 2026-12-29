using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.QueryGenerators.Models;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Generators.Creature;

// creature_addon / creature_template_addon per core family:
// - Trinity: a column per value, the waypoint path column has a different name on each branch
// - AzerothCore: stand state, vis flags and anim tier packed in bytes1, sheath and pvp in bytes2
// - CMaNGOS: stand_state, sheath_state, pvp_flags (WotLK only), no anim tier, no vis flags, no path
internal abstract class BaseCreatureAddonQueryProvider : IUpdateQueryProvider<CreatureAddonUpdate>, ICreatureAddonSchemaInfoProvider
{
    public DatabaseTable TableName => DatabaseTable.WorldTable("creature_addon");

    public abstract CreatureAddonColumns Columns { get; }

    /// <summary>Sets the changed columns, or for a new row every column with a value.</summary>
    protected abstract IUpdateQuery Set(IUpdateQuery update, CreatureAddonUpdate diff, bool all);

    public IQuery Update(CreatureAddonUpdate diff)
    {
        var table = DatabaseTable.WorldTable(diff.IsTemplate ? "creature_template_addon" : "creature_addon");
        var multi = Queries.BeginTransaction(DataDatabaseType.World);
        if (!diff.RowExists)
        {
            if (diff.IsTemplate)
                multi.Table(table).InsertIgnore(new { entry = diff.Key });
            else
                multi.Table(table).InsertIgnore(new { guid = diff.Key });
        }

        var where = diff.IsTemplate
            ? multi.Table(table).Where(row => row.Column<uint>("entry") == diff.Key)
            : multi.Table(table).Where(row => row.Column<uint>("guid") == diff.Key);
        var update = Set(where.ToUpdateQuery(), diff, !diff.RowExists);
        if (!update.Empty)
            update.Update(diff.Comment);
        return multi.Close();
    }

    protected static IUpdateQuery SetNumber(IUpdateQuery update, string column, uint? changed, uint? current, bool all)
    {
        if (changed.HasValue)
            return update.Set(column, changed.Value);
        return all && current is > 0 ? update.Set(column, current.Value) : update;
    }

    protected static IUpdateQuery SetAuras(IUpdateQuery update, CreatureAddonUpdate diff, bool all)
    {
        if (diff.Auras != null)
            return update.Set("auras", diff.Auras);
        return all && !string.IsNullOrEmpty(diff.Current?.Auras) ? update.Set("auras", diff.Current.Auras) : update;
    }
}

internal abstract class BaseTrinityCreatureAddonQueryProvider : BaseCreatureAddonQueryProvider
{
    protected abstract string PathColumn { get; }
    /// <summary>Null = the core has no own column for it.</summary>
    protected virtual string? SplinePathColumn => null;
    protected virtual bool HasMountCreature => true;

    public override CreatureAddonColumns Columns => CreatureAddonColumns.AnimTier | CreatureAddonColumns.VisFlags | CreatureAddonColumns.PvP | CreatureAddonColumns.VisibilityDistance;

    protected override IUpdateQuery Set(IUpdateQuery update, CreatureAddonUpdate diff, bool all)
    {
        var current = diff.Current;
        update = SetNumber(update, PathColumn, diff.PathId, current?.PathId, all);
        if (SplinePathColumn != null)
            update = SetNumber(update, SplinePathColumn, diff.SplinePathId, current?.SplinePathId, all);
        update = SetNumber(update, "mount", diff.Mount, current?.Mount, all);
        if (HasMountCreature)
            update = SetNumber(update, "MountCreatureID", null, current?.MountCreatureId, all);
        update = SetNumber(update, "StandState", diff.StandState, current?.StandState, all);
        update = SetNumber(update, "AnimTier", diff.AnimTier, current?.AnimTier, all);
        update = SetNumber(update, "VisFlags", diff.VisFlags, current?.VisFlags, all);
        update = SetNumber(update, "SheathState", diff.Sheath, current?.Sheath, all);
        update = SetNumber(update, "PvPFlags", diff.PvP, current?.PvP, all);
        update = SetNumber(update, "emote", diff.Emote, current?.Emote, all);
        update = SetNumber(update, "visibilityDistanceType", diff.VisibilityDistanceType, current?.VisibilityDistanceType, all);
        return SetAuras(update, diff, all);
    }
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityWrath")]
internal class TrinityWrathCreatureAddonQueryProvider : BaseTrinityCreatureAddonQueryProvider
{
    protected override string PathColumn => "path_id";
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityCata")]
internal class TrinityCataCreatureAddonQueryProvider : BaseTrinityCreatureAddonQueryProvider
{
    protected override string PathColumn => "waypointPathId";
    protected override string SplinePathColumn => "cyclicSplinePathId";
    protected override bool HasMountCreature => false;
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityMaster")]
internal class TrinityMasterCreatureAddonQueryProvider : BaseTrinityCreatureAddonQueryProvider
{
    protected override string PathColumn => "PathId";
}

[AutoRegister]
[SingleInstance]
[RequiresCore("Azeroth")]
internal class AzerothCreatureAddonQueryProvider : BaseCreatureAddonQueryProvider
{
    public override CreatureAddonColumns Columns => CreatureAddonColumns.AnimTier | CreatureAddonColumns.VisFlags | CreatureAddonColumns.PvP | CreatureAddonColumns.VisibilityDistance;

    protected override IUpdateQuery Set(IUpdateQuery update, CreatureAddonUpdate diff, bool all)
    {
        var current = diff.Current;
        update = SetNumber(update, "path_id", diff.PathId, current?.PathId, all);
        update = SetNumber(update, "mount", diff.Mount, current?.Mount, all);

        uint bytes1 = Pack(diff.StandState ?? current?.StandState, 0, diff.VisFlags ?? current?.VisFlags, diff.AnimTier ?? current?.AnimTier);
        bool bytes1Changed = diff.StandState.HasValue || diff.VisFlags.HasValue || diff.AnimTier.HasValue;
        update = SetNumber(update, "bytes1", bytes1Changed ? bytes1 : null, bytes1, all);

        uint bytes2 = Pack(diff.Sheath ?? current?.Sheath, diff.PvP ?? current?.PvP, 0, 0);
        bool bytes2Changed = diff.Sheath.HasValue || diff.PvP.HasValue;
        update = SetNumber(update, "bytes2", bytes2Changed ? bytes2 : null, bytes2, all);

        update = SetNumber(update, "emote", diff.Emote, current?.Emote, all);
        update = SetNumber(update, "visibilityDistanceType", diff.VisibilityDistanceType, current?.VisibilityDistanceType, all);
        return SetAuras(update, diff, all);
    }

    private static uint Pack(byte? a, byte? b, byte? c, byte? d) =>
        (a ?? 0u) | ((b ?? 0u) << 8) | ((c ?? 0u) << 16) | ((d ?? 0u) << 24);
}

internal abstract class BaseMangosCreatureAddonQueryProvider : BaseCreatureAddonQueryProvider
{
    protected override IUpdateQuery Set(IUpdateQuery update, CreatureAddonUpdate diff, bool all)
    {
        var current = diff.Current;
        update = SetNumber(update, "mount", diff.Mount, current?.Mount, all);
        update = SetNumber(update, "stand_state", diff.StandState, current?.StandState, all);
        update = SetNumber(update, "sheath_state", diff.Sheath, current?.Sheath, all);
        if ((Columns & CreatureAddonColumns.PvP) != 0)
            update = SetNumber(update, "pvp_flags", diff.PvP, current?.PvP, all);
        update = SetNumber(update, "emote", diff.Emote, current?.Emote, all);
        return SetAuras(update, diff, all);
    }
}

[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-TBC", "CMaNGOS-Classic")]
internal class MangosCreatureAddonQueryProvider : BaseMangosCreatureAddonQueryProvider
{
    public override CreatureAddonColumns Columns => CreatureAddonColumns.None;
}

[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-WoTLK")]
internal class MangosWrathCreatureAddonQueryProvider : BaseMangosCreatureAddonQueryProvider
{
    public override CreatureAddonColumns Columns => CreatureAddonColumns.PvP;
}
