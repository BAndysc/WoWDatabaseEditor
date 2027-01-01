using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>The spell list of a creature.</summary>
/// <param name="Id">of the list</param>
/// <param name="Rows">in the order of their positions</param>
internal sealed record MangosSpellList(long Id, IReadOnlyList<CreatureSpellListRow> Rows);

/// <summary>Reads the spell lists of creatures.</summary>
internal sealed class MangosSpellLists(IMySqlExecutor executor)
{
    public const string CreatureTemplate = "creature_template", SpellList = "SpellList";
    /// <summary>The lists of a creature have ids from its entry * 100, the first one is made of the spells for players who control it.</summary>
    private const int IdsOfCreature = 100, FirstId = 1;
    /// <summary>In the spell lists it is only the attack itself.</summary>
    public const uint SpellAttack = 2;
    private const string Columns = "l.`Id`, l.`Position`, l.`SpellId`, l.`Flags`, l.`CombatCondition`, l.`TargetId`, l.`ScriptId`, l.`Availability`, l.`Probability`, " +
        "l.`InitialMin`, l.`InitialMax`, l.`RepeatMin`, l.`RepeatMax`";
    private const int ColumnsCount = 13;

    /// <param name="entry">of the creature</param>
    /// <param name="drafts">they come before what is in the database</param>
    /// <returns>null = it has none</returns>
    public async Task<MangosSpellList?> Find(uint entry, ScriptDrafts drafts)
    {
        var id = drafts.UpdatesOf(CreatureTemplate).Where(u => u.Key is [var key] && key == entry && u.Fields.ContainsKey(SpellList)).Select(u => (long?)u.Fields[SpellList]).LastOrDefault()
                 ?? (drafts.AreAlone ? 0 : await IdOf(entry));
        if (id == 0)
            return null;
        var rows = new SortedDictionary<int, CreatureSpellListRow>();
        if (!drafts.AreAlone)
            foreach (var row in Read(await executor.ExecuteSelectSql($"SELECT {Columns} FROM `{CreatureSpellListRow.Table}` l WHERE l.`Id` = {id}")))
                rows[row.Position] = row;
        foreach (var added in drafts.RowsOf<CreatureSpellListRow>(CreatureSpellListRow.Table).Where(r => r.Id == id))
            rows[added.Position] = added;
        foreach (var update in drafts.UpdatesOf(CreatureSpellListRow.Table))
            if (update.Key is [var list, var position] && list == id && rows.TryGetValue((int)position, out var before))
                rows[(int)position] = before.With(update.Fields);
        return new MangosSpellList(id, [.. rows.Values]);
    }

    private async Task<long> IdOf(uint entry)
    {
        var rows = await executor.ExecuteSelectSql($"SELECT `{SpellList}` FROM `{CreatureTemplate}` WHERE `Entry` = {entry}");
        foreach (var row in rows)
            return Convert.ToInt64(rows.Value(row, 0));
        return 0;
    }

    public async Task<long> FreeId(uint entry)
    {
        var free = (long)entry * IdsOfCreature + FirstId;
        var rows = await executor.ExecuteSelectSql(
            $"SELECT `Id` FROM `{CreatureSpellListEntryRow.Table}` WHERE `Id` BETWEEN {free} AND {free + IdsOfCreature - FirstId - 1} ORDER BY `Id`");
        foreach (var row in rows)
            if (Convert.ToInt64(rows.Value(row, 0)) == free)
                free++;
        return free;
    }

    /// <summary>Who casts one of the spells from its list, and how.</summary>
    public async Task<IReadOnlyList<CombatPrecedent>> CastersOf(IEnumerable<uint> spells)
    {
        var rows = await executor.ExecuteSelectSql($"SELECT {Columns}, t.`Entry` FROM `{CreatureSpellListRow.Table}` l JOIN `{CreatureTemplate}` t ON t.`{SpellList}` = l.`Id` WHERE l.`SpellId` IN ({string.Join(", ", spells)})");
        var result = new List<CombatPrecedent>();
        foreach (var row in rows)
            if (SpellListSpells.Read(Read(rows, row)) is { } cast)
                result.Add(new CombatPrecedent(Convert.ToUInt32(rows.Value(row, ColumnsCount)), cast));
        return result;
    }

    /// <summary>The lists which were made for the creature, but no template has them. Many have the times of a lot of sniffs.</summary>
    public async Task<IReadOnlyList<MangosSpellList>> UnusedOf(uint entry)
    {
        var first = (long)entry * IdsOfCreature + FirstId;
        var ofCreature = $"BETWEEN {first} AND {first + IdsOfCreature - FirstId - 1}";
        var rows = await executor.ExecuteSelectSql($"SELECT {Columns} FROM `{CreatureSpellListRow.Table}` l WHERE l.`Id` {ofCreature} AND l.`SpellId` <> {SpellAttack} " +
            $"AND l.`Id` NOT IN (SELECT `{SpellList}` FROM `{CreatureTemplate}` WHERE `{SpellList}` {ofCreature}) ORDER BY l.`Id`, l.`Position`");
        return [.. Read(rows).GroupBy(row => row.Id).Select(list => new MangosSpellList(list.Key, [.. list]))];
    }

    /// <summary>How many creatures cast from the list.</summary>
    public async Task<int> UsersOf(long list)
    {
        var rows = await executor.ExecuteSelectSql($"SELECT COUNT(*) FROM `{CreatureTemplate}` WHERE `{SpellList}` = {list}");
        foreach (var row in rows)
            return Convert.ToInt32(rows.Value(row, 0));
        return 0;
    }

    /// <summary>The chance for what a caster does instead of melee, null = there is no such list.</summary>
    public async Task<int?> RangedChanceOf(long list)
    {
        var rows = await executor.ExecuteSelectSql($"SELECT `{nameof(CreatureSpellListEntryRow.ChanceRangedAttack)}` FROM `{CreatureSpellListEntryRow.Table}` WHERE `Id` = {list}");
        foreach (var row in rows)
            return Convert.ToInt32(rows.Value(row, 0));
        return null;
    }

    private static IEnumerable<CreatureSpellListRow> Read(IDatabaseSelectResult rows)
    {
        foreach (var row in rows)
            yield return Read(rows, row);
    }

    private static CreatureSpellListRow Read(IDatabaseSelectResult rows, int row)
    {
        return new CreatureSpellListRow
        {
            Id = Column(0), Position = (int)Column(1), SpellId = (uint)Column(2), Flags = (SpellListFlags)Column(3), CombatCondition = (int)Column(4), TargetId = (SpellListTarget)Column(5),
            ScriptId = Column(6), Availability = (int)Column(7), Probability = (int)Column(8), InitialMin = (int)Column(9), InitialMax = (int)Column(10), RepeatMin = (int)Column(11), RepeatMax = (int)Column(12)
        };

        long Column(int column) => Convert.ToInt64(rows.Value(row, column));
    }
}
