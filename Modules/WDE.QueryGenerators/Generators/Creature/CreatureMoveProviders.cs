using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Generators.Creature;

/// <param name="executor">of the world database</param>
internal abstract class BaseCreatureMoveProvider(IMySqlExecutor executor) : ICreatureMoveProvider
{
    /// <summary>Selects the entry, whether it flies, and whether it is rooted.</summary>
    /// <param name="entries">separated by commas</param>
    protected abstract string SelectOf(string entries);

    public abstract IQuery Add(CreatureMoveState state, string comment);

    public async Task<IReadOnlyList<CreatureMoveState>> GetStates(IReadOnlyCollection<uint> entries)
    {
        if (entries.Count == 0)
            return [];
        var rows = await executor.ExecuteSelectSql(SelectOf(string.Join(", ", entries)));
        return [.. rows.Select(row => new CreatureMoveState(Convert.ToUInt32(rows.Value(row, 0)), IsTrue(rows.Value(row, 1)), IsTrue(rows.Value(row, 2))))];
    }

    private static bool IsTrue(object? value) => value is not (null or DBNull) && Convert.ToInt64(value) != 0;
}

/// <summary>A row only for the creatures which move in another way than the rest.</summary>
[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityWrath", "Azeroth")]
internal class MovementRowMoveProvider(IMySqlExecutor executor) : BaseCreatureMoveProvider(executor)
{
    protected override string SelectOf(string entries) =>
        $"SELECT t.`entry`, m.`Flight`, m.`Rooted` FROM `creature_template` t LEFT JOIN `creature_template_movement` m ON m.`CreatureId` = t.`entry` WHERE t.`entry` IN ({entries})";

    public override IQuery Add(CreatureMoveState state, string comment)
    {
        if (state is { Flies: false, IsRooted: false })
            return Queries.Empty(DataDatabaseType.World);
        var table = DatabaseTable.WorldTable("creature_template_movement");
        var transaction = Queries.BeginTransaction(DataDatabaseType.World);
        transaction.Table(table).InsertIgnore(new { CreatureId = state.Entry });
        var update = transaction.Table(table).Where(row => row.Column<uint>("CreatureId") == state.Entry).ToUpdateQuery();
        if (state.Flies)
            update = update.Set("Flight", 1);
        if (state.IsRooted)
            update = update.Set("Rooted", 1);
        update.Update(comment);
        return transaction.Close();
    }
}

/// <summary>Flags of the server, with the same numbers in all cores.</summary>
/// <param name="executor">of the world database</param>
/// <param name="table">which has the flags</param>
/// <param name="entryColumn">of the creature</param>
/// <param name="flagsColumn">the first ones</param>
internal abstract class StaticFlagsMoveProvider(IMySqlExecutor executor, string table, string entryColumn, string flagsColumn) : BaseCreatureMoveProvider(executor)
{
    protected const uint Sessile = 0x00000100, Floating = 0x20000000;

    protected override string SelectOf(string entries) =>
        $"SELECT `{entryColumn}`, MAX(`{flagsColumn}` & {Floating}), MAX(`{flagsColumn}` & {Sessile}) FROM `{table}` WHERE `{entryColumn}` IN ({entries}) GROUP BY `{entryColumn}`";

    public override IQuery Add(CreatureMoveState state, string comment)
    {
        var flags = (state.Flies ? Floating : 0) | (state.IsRooted ? Sessile : 0);
        return flags == 0
            ? Queries.Empty(DataDatabaseType.World)
            : Queries.Table(DatabaseTable.WorldTable(table)).Where(row => row.Column<uint>(entryColumn) == state.Entry).SetOr(flagsColumn, flags).Update(comment);
    }
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityMaster")]
internal class DifficultyMoveProvider(IMySqlExecutor executor) : StaticFlagsMoveProvider(executor, "creature_template_difficulty", "Entry", "StaticFlags1");

/// <summary>Its table of movement can let them fly, too.</summary>
[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityCata")]
internal class CataclysmMoveProvider(IMySqlExecutor executor) : StaticFlagsMoveProvider(executor, "creature_template", "entry", "StaticFlags")
{
    protected override string SelectOf(string entries) =>
        $"SELECT t.`entry`, (t.`StaticFlags` & {Floating}) + COALESCE(m.`GravityInitiallyDisabled`, 0), t.`StaticFlags` & {Sessile} " +
        $"FROM `creature_template` t LEFT JOIN `creature_template_movement` m ON m.`CreatureId` = t.`entry` WHERE t.`entry` IN ({entries})";
}

/// <summary>Where it can live decides whether it flies.</summary>
[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-WoTLK", "CMaNGOS-TBC", "CMaNGOS-Classic")]
internal class MangosMoveProvider(IMySqlExecutor executor) : BaseCreatureMoveProvider(executor)
{
    private const uint Sessile = 0x00000100;

    protected override string SelectOf(string entries) =>
        $"SELECT `Entry`, `InhabitType` & {(uint)GameDefines.InhabitType.Air}, `StaticFlags1` & {Sessile} FROM `creature_template` WHERE `Entry` IN ({entries})";

    public override IQuery Add(CreatureMoveState state, string comment)
    {
        if (state is { Flies: false, IsRooted: false })
            return Queries.Empty(DataDatabaseType.World);
        var update = Queries.Table(DatabaseTable.WorldTable("creature_template")).Where(row => row.Column<uint>("Entry") == state.Entry).ToUpdateQuery();
        if (state.Flies)
            update = update.SetOr("InhabitType", (uint)GameDefines.InhabitType.Air);
        if (state.IsRooted)
            update = update.SetOr("StaticFlags1", Sessile);
        return update.Update(comment);
    }
}
