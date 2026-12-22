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

    public IQuery Update(CreatureMovementUpdate diff) =>
        Queries.Table(TableName)
            .Where(row => row.Column<uint>("guid") == diff.Guid)
            .Set("MovementType", (int)diff.MovementType)
            .Set(WanderDistanceColumn, diff.WanderDistance)
            .Update(diff.Comment);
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
