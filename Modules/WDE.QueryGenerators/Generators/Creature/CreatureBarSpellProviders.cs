using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Generators.Creature;

/// <summary>A row for each button.</summary>
/// <param name="executor">of the world database</param>
[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityWrath", "TrinityMaster", "Azeroth")]
internal class SpellRowBarSpellProvider(IMySqlExecutor executor) : ICreatureBarSpellProvider
{
    public int Slots => 8;

    public async Task<IReadOnlyList<CreatureBarSpell>> GetSpells(IReadOnlyCollection<uint> entries)
    {
        if (entries.Count == 0)
            return [];
        var rows = await executor.ExecuteSelectSql($"SELECT `CreatureID`, `Index`, `Spell` FROM `creature_template_spell` WHERE `Spell` > 0 AND `CreatureID` IN ({string.Join(", ", entries)})");
        return [.. rows.Select(row => new CreatureBarSpell(Convert.ToUInt32(rows.Value(row, 0)), Convert.ToInt32(rows.Value(row, 1)), Convert.ToUInt32(rows.Value(row, 2))))];
    }

    public IQuery Add(IReadOnlyList<CreatureBarSpell> spells, string comment)
    {
        if (spells.Count == 0)
            return Queries.Empty(DataDatabaseType.World);
        return Queries.Table(DatabaseTable.WorldTable("creature_template_spell"))
            .BulkInsert(spells.Select(spell => new { CreatureID = spell.Entry, Index = spell.Slot, spell.Spell, __comment = comment }));
    }
}

/// <summary>A column for each button.</summary>
/// <param name="executor">of the world database</param>
/// <param name="table">which has the columns</param>
/// <param name="slots">how many there are</param>
internal abstract class SpellColumnBarSpellProvider(IMySqlExecutor executor, string table, int slots) : ICreatureBarSpellProvider
{
    protected const string EntryColumn = "entry";
    protected DatabaseTable Table { get; } = DatabaseTable.WorldTable(table);

    public int Slots => slots;

    /// <summary>Of the row with the bar.</summary>
    protected virtual string Condition => "";

    private static string ColumnOf(int slot) => $"spell{slot + 1}";

    public async Task<IReadOnlyList<CreatureBarSpell>> GetSpells(IReadOnlyCollection<uint> entries)
    {
        if (entries.Count == 0)
            return [];
        var columns = string.Join(", ", Enumerable.Range(0, slots).Select(slot => $"`{ColumnOf(slot)}`"));
        var rows = await executor.ExecuteSelectSql($"SELECT `{EntryColumn}`, {columns} FROM `{table}` WHERE `{EntryColumn}` IN ({string.Join(", ", entries)}){Condition}");
        return [.. rows.SelectMany(row => Enumerable.Range(0, slots).Select(slot => new CreatureBarSpell(Convert.ToUInt32(rows.Value(row, 0)), slot, Convert.ToUInt32(rows.Value(row, slot + 1))))).Where(spell => spell.Spell > 0)];
    }

    public abstract IQuery Add(IReadOnlyList<CreatureBarSpell> spells, string comment);

    protected static IUpdateQuery SetAll(IUpdateQuery update, IReadOnlyList<CreatureBarSpell> spells) => spells.Aggregate(update, (query, spell) => query.Set(ColumnOf(spell.Slot), spell.Spell));
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityCata")]
internal class CataclysmBarSpellProvider(IMySqlExecutor executor) : SpellColumnBarSpellProvider(executor, "creature_template", 8)
{
    public override IQuery Add(IReadOnlyList<CreatureBarSpell> spells, string comment)
    {
        if (spells.Count == 0)
            return Queries.Empty(DataDatabaseType.World);
        var entry = spells[0].Entry;
        return SetAll(Queries.Table(Table).Where(row => row.Column<uint>(EntryColumn) == entry).ToUpdateQuery(), spells).Update(comment);
    }
}

/// <summary>Sets of spells, the first one is on the bar.</summary>
[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-WoTLK", "CMaNGOS-TBC", "CMaNGOS-Classic")]
internal class MangosBarSpellProvider(IMySqlExecutor executor) : SpellColumnBarSpellProvider(executor, "creature_template_spells", 10)
{
    private const string SetColumn = "setId";

    protected override string Condition => $" AND `{SetColumn}` = 0";

    public override IQuery Add(IReadOnlyList<CreatureBarSpell> spells, string comment)
    {
        if (spells.Count == 0)
            return Queries.Empty(DataDatabaseType.World);
        var entry = spells[0].Entry;
        var transaction = Queries.BeginTransaction(DataDatabaseType.World);
        transaction.Table(Table).InsertIgnore(new { entry, setId = 0, spell1 = 0 });
        SetAll(transaction.Table(Table).Where(row => row.Column<uint>(EntryColumn) == entry && row.Column<uint>(SetColumn) == 0).ToUpdateQuery(), spells).Update(comment);
        return transaction.Close();
    }
}
