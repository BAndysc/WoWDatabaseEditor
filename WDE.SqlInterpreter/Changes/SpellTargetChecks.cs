using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;

namespace WDE.SqlInterpreter.Changes;

/// <summary>
/// The creatures and objects which a spell may hit are one list for all who use the spell, e.g. for the same quest of both
/// factions. Who replaces the list for one of them can take the targets of the others away.
/// </summary>
public static class SpellTargetChecks
{
    /// <summary>Where a core has the targets of spells.</summary>
    /// <param name="Table">name of the table</param>
    /// <param name="Spell">column of the spell</param>
    /// <param name="Type">column which tells if the target is a creature or an object</param>
    /// <param name="Target">column of the entry of the target</param>
    /// <param name="Kind">column of what the row is for, null = the table has nothing else</param>
    /// <param name="KindOfSpells">its value</param>
    /// <param name="Asks">column of what a condition asks for, null = the table has nothing else than targets</param>
    private sealed record TargetTable(string Table, string Spell, string Type, string Target, string? Kind = null, long KindOfSpells = 0, string? Asks = null);

    private readonly record struct Target(long Spell, long Type, long Entry);

    private const int ConditionsOfSpellTargets = 13, IsObject = 31, IsObjectNew = 51;
    private const long Creature = 1, GameObject = 0;

    private static readonly TargetTable Mangos = new("spell_script_target", "entry", "type", "targetEntry");
    private static readonly TargetTable Trinity = new("conditions", "SourceEntry", "ConditionValue1", "ConditionValue2", "SourceTypeOrReferenceId", ConditionsOfSpellTargets, "ConditionTypeOrReference");

    private static readonly IReadOnlyDictionary<long, string> MangosTypes = new Dictionary<long, string> { [GameObject] = "gameobject", [Creature] = "creature" };
    /// <summary>The newest conditions have other numbers.</summary>
    private static readonly IReadOnlyDictionary<long, string> TrinityTypes = new Dictionary<long, string> { [3] = "creature", [5] = "creature or gameobject", [8] = "gameobject" };

    /// <param name="sql">with deleted targets</param>
    /// <param name="executor">of the database</param>
    public static async Task<IReadOnlyList<string>> ProblemsOfMangos(SqlChanges sql, IMySqlExecutor executor) => await ProblemsOf(Mangos, MangosTypes, sql, executor);

    /// <param name="sql">with deleted conditions</param>
    /// <param name="executor">of the database</param>
    public static async Task<IReadOnlyList<string>> ProblemsOfTrinity(SqlChanges sql, IMySqlExecutor executor) => await ProblemsOf(Trinity, TrinityTypes, sql, executor);

    private static async Task<IReadOnlyList<string>> ProblemsOf(TargetTable table, IReadOnlyDictionary<long, string> types, SqlChanges sql, IMySqlExecutor executor)
    {
        bool IsOfObject(long? asks) => table.Asks == null || asks is IsObject or IsObjectNew;
        bool IsOfSpell(SqlRow row) => (table.Kind == null || row.Number(table.Kind) == table.KindOfSpells) && IsOfObject(row.Number(table.Asks ?? ""));
        var added = sql.RowsOf(table.Table).Where(IsOfSpell).Select(row => new Target(row.Number(table.Spell), row.Number(table.Type), row.Number(table.Target))).ToHashSet();
        // (a spell which gets no target at all is no mistake of who replaces them)
        List<string> problems = [];
        foreach (var spell in added.Select(t => t.Spell).Where(s => s > 0).Distinct())
        {
            var ofKind = table.Kind == null ? "" : $" AND `{table.Kind}` = {table.KindOfSpells}";
            var found = await executor.ExecuteSelectSql($"SELECT * FROM `{table.Table}` WHERE `{table.Spell}` = {spell}{ofKind}");
            var lost = new SortedSet<(long Type, long Entry)>();
            for (int i = 0; i < found.Rows; ++i)
            {
                var row = new DatabaseRow(found, i);
                var target = new Target(spell, row.Number(table.Type) ?? 0, row.Number(table.Target) ?? 0);
                if (target.Entry > 0 && IsOfObject(row.Number(table.Asks ?? "")) && types.ContainsKey(target.Type) && !added.Contains(target) && sql.Deletes(table.Table, row.Number))
                    lost.Add((target.Type, target.Entry));
            }
            if (lost.Count > 0)
                problems.Add($"The spell {spell} can't hit {string.Join(", ", lost.Select(t => $"{types[t.Type]} {t.Entry}"))} any more: the SQL replaces its targets in {table.Table}. " +
                             "They are for all who use the spell: look for another quest, e.g. of the other faction, which needs the old target or a target of its own");
        }
        return problems;
    }

    private readonly struct DatabaseRow(IDatabaseSelectResult result, int row)
    {
        /// <returns>null = there is no such column, or it has no number</returns>
        public long? Number(string column)
        {
            for (int i = 0; i < result.Columns; ++i)
                if (result.ColumnName(i).Equals(column, System.StringComparison.OrdinalIgnoreCase))
                    return long.TryParse(result.Value(row, i)?.ToString(), out var number) ? number : null;
            return null;
        }
    }
}
