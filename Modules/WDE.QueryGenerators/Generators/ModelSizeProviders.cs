using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Generators;

internal abstract class ModelSizeProvider(string keyColumn, string radiusColumn, string reachColumn) : IModelSizeProvider
{
    private static readonly DatabaseTable Table = DatabaseTable.WorldTable("creature_model_info");

    public IQuery SetSize(uint model, float? boundingRadius, float combatReach, string? comment)
    {
        var query = Queries.Table(Table).Where(row => row.Column<uint>(keyColumn) == model).Set(reachColumn, combatReach);
        if (boundingRadius is { } radius)
            query = query.Set(radiusColumn, radius);
        return query.Update(comment);
    }
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityMaster", "TrinityCata", "TrinityWrath", "Azeroth")]
internal class TrinityModelSizeProvider() : ModelSizeProvider("DisplayID", "BoundingRadius", "CombatReach");

[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-WoTLK", "CMaNGOS-TBC", "CMaNGOS-Classic")]
internal class MangosModelSizeProvider() : ModelSizeProvider("modelid", "bounding_radius", "combat_reach");
