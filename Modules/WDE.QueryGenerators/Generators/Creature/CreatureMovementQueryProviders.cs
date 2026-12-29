using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.QueryGenerators.Models;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Generators.Creature;

internal abstract class BaseCreatureMovementQueryProvider : IUpdateQueryProvider<CreatureMovementUpdate>
{
    protected abstract string WanderDistanceColumn { get; }

    public DatabaseTable TableName => DatabaseTable.WorldTable("creature");

    public IQuery Update(CreatureMovementUpdate diff)
    {
        var update = Queries.Table(TableName)
            .Where(row => row.Column<uint>("guid") == diff.Guid)
            .Set("MovementType", (int)diff.MovementType)
            .Set(WanderDistanceColumn, diff.WanderDistance);
        if (diff.Position is { } position)
            update = update.Set("position_x", position.X).Set("position_y", position.Y).Set("position_z", position.Z);
        if (diff.Orientation is { } orientation)
            update = update.Set("orientation", orientation);
        return update.Update(diff.Comment);
    }
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityMaster", "TrinityCata", "TrinityWrath", "Azeroth")]
internal class TrinityCreatureMovementQueryProvider : BaseCreatureMovementQueryProvider
{
    protected override string WanderDistanceColumn => "wander_distance";
}

[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-WoTLK", "CMaNGOS-TBC", "CMaNGOS-Classic")]
internal class MangosCreatureMovementTypeQueryProvider : BaseCreatureMovementQueryProvider
{
    protected override string WanderDistanceColumn => "spawndist";
}
