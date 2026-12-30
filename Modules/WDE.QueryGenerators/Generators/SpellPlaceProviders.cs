using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Generators;

internal abstract class SpellPlaceProvider(IMySqlExecutor executor) : ISpellPlaceProvider
{
    protected static readonly DatabaseTable Table = DatabaseTable.WorldTable("spell_target_position");

    /// <summary>The map, the place and the orientation of a spell.</summary>
    protected abstract string SelectOf(uint spell);

    public abstract IQuery Set(uint spell, IReadOnlyList<int> effects, SpellPlace place, string? comment);

    public async Task<IReadOnlyList<SpellPlace>> GetPlaces(uint spell)
    {
        var rows = await executor.ExecuteSelectSql(SelectOf(spell));
        return [.. rows.Select(row => new SpellPlace(Convert.ToInt32(rows.Value(row, 0)), new Vector3(Number(row, 1), Number(row, 2), Number(row, 3)), Number(row, 4)))];

        float Number(int row, int column) => rows.Value(row, column) is { } value and not DBNull ? Convert.ToSingle(value) : 0;
    }
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityCata", "TrinityWrath", "Azeroth")]
internal class TrinitySpellPlaceProvider(IMySqlExecutor executor) : SpellPlaceProvider(executor)
{
    protected override string SelectOf(uint spell) => $"SELECT `MapID`, `PositionX`, `PositionY`, `PositionZ`, `Orientation` FROM `spell_target_position` WHERE `ID` = {spell}";

    /// <summary>What a row says about the orientation, null = the one of the client</summary>
    protected virtual float? OrientationOf(SpellPlace place) => place.Orientation;

    public override IQuery Set(uint spell, IReadOnlyList<int> effects, SpellPlace place, string? comment)
    {
        var transaction = Queries.BeginTransaction(DataDatabaseType.World);
        transaction.Table(Table).Where(row => row.Column<uint>("ID") == spell).Delete();
        transaction.Table(Table).BulkInsert(effects.Select(effect => new
        {
            ID = spell, EffectIndex = effect, MapID = place.Map, PositionX = place.Position.X, PositionY = place.Position.Y, PositionZ = place.Position.Z,
            Orientation = OrientationOf(place), __comment = comment
        }));
        return transaction.Close();
    }
}

/// <summary>This core takes the orientation from the data of the client, when the row has none: nearly all rows are so.</summary>
[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityMaster")]
internal class MasterSpellPlaceProvider(IMySqlExecutor executor) : TrinitySpellPlaceProvider(executor)
{
    protected override float? OrientationOf(SpellPlace place) => null;
}

/// <summary>One place for all effects of a spell.</summary>
[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-WoTLK", "CMaNGOS-TBC", "CMaNGOS-Classic")]
internal class MangosSpellPlaceProvider(IMySqlExecutor executor) : SpellPlaceProvider(executor)
{
    protected override string SelectOf(uint spell) =>
        $"SELECT `target_map`, `target_position_x`, `target_position_y`, `target_position_z`, `target_orientation` FROM `spell_target_position` WHERE `id` = {spell}";

    public override IQuery Set(uint spell, IReadOnlyList<int> effects, SpellPlace place, string? comment)
    {
        var transaction = Queries.BeginTransaction(DataDatabaseType.World);
        transaction.Table(Table).Where(row => row.Column<uint>("id") == spell).Delete();
        transaction.Table(Table).Insert(new
        {
            id = spell, target_map = place.Map, target_position_x = place.Position.X, target_position_y = place.Position.Y, target_position_z = place.Position.Z,
            target_orientation = place.Orientation, __comment = comment
        });
        return transaction.Close();
    }
}
