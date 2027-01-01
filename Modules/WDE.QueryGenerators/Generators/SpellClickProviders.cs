using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Generators;

/// <summary>This core gives the npc flag itself to every creature with a spell.</summary>
[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-WoTLK")]
internal class MangosSpellClickProvider : ISpellClickProvider
{
    private static readonly DatabaseTable Table = DatabaseTable.WorldTable("npc_spellclick_spells");

    protected readonly IMySqlExecutor executor;

    public MangosSpellClickProvider(IMySqlExecutor executor)
    {
        this.executor = executor;
    }

    public async Task<IReadOnlyList<(uint Spell, NpcSpellClickFlags Flags)>> GetSpells(uint entry)
    {
        var rows = await executor.ExecuteSelectSql($"SELECT `spell_id`, `cast_flags` FROM `npc_spellclick_spells` WHERE `npc_entry` = {entry}");
        return rows.Select(row => (Convert.ToUInt32(rows.Value(row, 0)), (NpcSpellClickFlags)Convert.ToInt32(rows.Value(row, 1)))).ToList();
    }

    public virtual IQuery Add(uint entry, IReadOnlyList<ClickedSpell> spells, string? comment)
    {
        var transaction = Queries.BeginTransaction(DataDatabaseType.World);
        foreach (var (spell, flags, quests, _) in spells)
        {
            Delete(transaction, entry, spell);
            // (the client may click it from the start of the quest to its end)
            foreach (var quest in quests)
                transaction.Table(Table).Insert(new { npc_entry = entry, spell_id = spell, quest_start = quest, quest_start_active = 1, quest_end = quest, cast_flags = (uint)flags, __comment = comment });
            if (quests.Count == 0)
                InsertRow(transaction, entry, spell, flags, comment);
        }
        return transaction.Close();
    }

    public virtual IQuery? LetClick(uint entry, string? comment) => null;

    public virtual async Task<IQuery?> Limit(uint entry, uint quest, QuestStates states, string? comment)
    {
        var rows = await executor.ExecuteSelectSql($"SELECT COUNT(*), COALESCE(SUM(`quest_start` <> 0 OR `condition_id` <> 0), 0) FROM `npc_spellclick_spells` WHERE `npc_entry` = {entry}");
        return Convert.ToInt64(rows.Value(0, 0)) == 0 || Convert.ToInt64(rows.Value(0, 1)) > 0 ? null
            : Queries.Table(Table).Where(row => row.Column<uint>("npc_entry") == entry).Set("quest_start", quest).Set("quest_start_active", 1).Set("quest_end", quest).Update(comment);
    }

    protected static void Delete(IMultiQuery query, uint entry, uint spell) =>
        query.Table(Table).Where(row => row.Column<uint>("npc_entry") == entry && row.Column<uint>("spell_id") == spell).Delete();

    protected static void InsertRow(IMultiQuery query, uint entry, uint spell, NpcSpellClickFlags flags, string? comment) =>
        query.Table(Table).Insert(new { npc_entry = entry, spell_id = spell, cast_flags = (uint)flags, __comment = comment });
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityMaster", "TrinityCata", "TrinityWrath", "Azeroth")]
internal class TrinitySpellClickProvider : MangosSpellClickProvider
{
    private static readonly DatabaseTable Conditions = DatabaseTable.WorldTable("conditions");
    /// <summary>CONDITION_SOURCE_TYPE_SPELL_CLICK_EVENT, CONDITION_QUESTTAKEN (not complete) and CONDITION_QUESTSTATE</summary>
    private const int SpellClickSource = 18, QuestTaken = 9, QuestState = 47;

    public TrinitySpellClickProvider(IMySqlExecutor executor) : base(executor) { }

    public override IQuery Add(uint entry, IReadOnlyList<ClickedSpell> spells, string? comment)
    {
        var transaction = Queries.BeginTransaction(DataDatabaseType.World);
        foreach (var (spell, flags, _, _) in spells)
        {
            Delete(transaction, entry, spell);
            InsertRow(transaction, entry, spell, flags, comment);
        }
        AddFlag(transaction, entry, comment);
        foreach (var (spell, _, quests, states) in spells)
            if (quests.Count > 0)
                AddConditions(transaction, entry, spell, quests, states, comment);
        return transaction.Close();
    }

    public override IQuery LetClick(uint entry, string? comment)
    {
        var transaction = Queries.BeginTransaction(DataDatabaseType.World);
        AddFlag(transaction, entry, comment);
        return transaction.Close();
    }

    public override async Task<IQuery?> Limit(uint entry, uint quest, QuestStates states, string? comment)
    {
        var known = await GetSpells(entry);
        if (known.Count == 0 || (await executor.ExecuteSelectSql($"SELECT 1 FROM `conditions` WHERE `SourceTypeOrReferenceId` = {SpellClickSource} AND `SourceGroup` = {entry} LIMIT 1")).Rows > 0)
            return null;
        var transaction = Queries.BeginTransaction(DataDatabaseType.World);
        foreach (var spell in known.Select(k => k.Spell).Distinct())
            AddConditions(transaction, entry, spell, [quest], states, comment);
        return transaction.Close();
    }

    private static void AddFlag(IMultiQuery query, uint entry, string? comment) =>
        query.Table(DatabaseTable.WorldTable("creature_template"))
            .Where(row => row.Column<uint>("entry") == entry)
            .ToUpdateQuery()
            .SetOr("npcflag", (uint)GameDefines.NpcFlags.SpellClick)
            .Update(comment);

    /// <summary>One of the quests is enough: each is an own group.</summary>
    private static void AddConditions(IMultiQuery query, uint entry, uint spell, IReadOnlyList<uint> quests, QuestStates states, string? comment)
    {
        query.Table(Conditions)
            .Where(row => row.Column<int>("SourceTypeOrReferenceId") == SpellClickSource && row.Column<uint>("SourceGroup") == entry && row.Column<uint>("SourceEntry") == spell)
            .Delete();
        var isIncomplete = states == QuestStates.Incomplete;
        query.Table(Conditions).BulkInsert(quests.Select((quest, group) => new
        {
            SourceTypeOrReferenceId = SpellClickSource, SourceGroup = entry, SourceEntry = spell, SourceId = 0, ElseGroup = group, ConditionTypeOrReference = isIncomplete ? QuestTaken : QuestState,
            ConditionTarget = 0, ConditionValue1 = quest, ConditionValue2 = isIncomplete ? 0 : (int)states, ConditionValue3 = 0, NegativeCondition = 0, Comment = $"{comment} - Required quest active for spellclick"
        }));
    }
}
