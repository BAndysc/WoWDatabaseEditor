using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Generators;

/// <summary>Where the spell of a quest is.</summary>
internal abstract class QuestSpellProvider(IMySqlExecutor executor, string table, string keyColumn, string spellColumn, params string[] rewardColumns) : IQuestSpellProvider
{
    protected readonly DatabaseTable Table = DatabaseTable.WorldTable(table);

    public async Task<uint> GetAcceptSpell(uint quest)
    {
        var rows = await executor.ExecuteSelectSql($"SELECT `{spellColumn}` FROM `{table}` WHERE `{keyColumn}` = {quest}");
        return rows.Select(row => Convert.ToUInt32(rows.Value(row, 0))).FirstOrDefault();
    }

    /// <summary>The columns of the reward are in the main table.</summary>
    private const string QuestTable = "quest_template";
    protected virtual string QuestKey => "ID";

    public async Task<IReadOnlyCollection<uint>> GetRewardSpells(uint quest)
    {
        var rows = await executor.ExecuteSelectSql($"SELECT {string.Join(", ", rewardColumns.Select(c => $"`{c}`"))} FROM `{QuestTable}` WHERE `{QuestKey}` = {quest}");
        return [.. rows.SelectMany(row => Enumerable.Range(0, rewardColumns.Length).Select(i => Convert.ToInt64(rows.Value(row, i)))).Where(spell => spell > 0).Select(spell => (uint)spell)];
    }

    /// <summary>Counts the steps of scripts which cast the spell when the quest is accepted.</summary>
    protected abstract string ScriptsQuery(uint quest, uint spell);

    public async Task<bool> IsCastByScript(uint quest, uint spell)
    {
        var rows = await executor.ExecuteSelectSql(ScriptsQuery(quest, spell));
        return rows.Any(row => Convert.ToInt64(rows.Value(row, 0)) > 0);
    }

    /// <summary>With the item which the quest gives, null = the items are only in the client data.</summary>
    protected virtual string? StartItemColumn => null;
    /// <summary>The core casts it when the item comes into the bags.</summary>
    private const int TriggerObtained = 5;
    private const int SpellsOfItem = 5;

    public async Task<bool?> IsCastByStartItem(uint quest, uint spell)
    {
        if (StartItemColumn is not { } item)
            return null;
        var isCast = string.Join(" OR ", Enumerable.Range(1, SpellsOfItem).Select(i => $"`spellid_{i}` = {spell} AND `spelltrigger_{i}` = {TriggerObtained}"));
        var rows = await executor.ExecuteSelectSql($"SELECT COUNT(*) FROM `{QuestTable}` JOIN `item_template` ON `item_template`.`entry` = `{QuestTable}`.`{item}` WHERE `{QuestTable}`.`{QuestKey}` = {quest} AND ({isCast})");
        return rows.Any(row => Convert.ToInt64(rows.Value(row, 0)) > 0);
    }

    public virtual IQuery SetAcceptSpell(uint quest, uint spell, string? comment)
    {
        var transaction = Queries.BeginTransaction(DataDatabaseType.World);
        transaction.Table(Table).Where(row => row.Column<uint>(keyColumn) == quest).Set(spellColumn, spell).Update(comment);
        return transaction.Close();
    }
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityWrath", "Azeroth")]
internal class TrinityQuestSpellProvider(IMySqlExecutor executor) : TrinityQuestSpellProviderBase(executor, "RewardSpell", "RewardDisplaySpell")
{
    protected override string StartItemColumn => "StartItem";
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityCata")]
internal class TrinityCataQuestSpellProvider(IMySqlExecutor executor) : TrinityQuestSpellProviderBase(executor, "RewardSpell", "RewardDisplaySpell");

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityMaster")]
internal class TrinityMasterQuestSpellProvider(IMySqlExecutor executor) : TrinityQuestSpellProviderBase(executor, "RewardSpell", "RewardDisplaySpell1", "RewardDisplaySpell2", "RewardDisplaySpell3");

/// <summary>Only some quests have a row in the table of the addon.</summary>
internal abstract class TrinityQuestSpellProviderBase(IMySqlExecutor executor, params string[] rewardColumns) : QuestSpellProvider(executor, "quest_template_addon", "ID", "SourceSpellID", rewardColumns)
{
    private const int EventQuestAccepted = 19;
    private const int ActionCast = 11, ActionInvokerCast = 85, ActionInvokerCastOfNewerCores = 134, ActionCallTimedList = 80;
    private const int SourceTimedList = 9;

    protected override string ScriptsQuery(uint quest, uint spell)
    {
        var casts = $"`action_type` IN ({ActionCast}, {ActionInvokerCast}, {ActionInvokerCastOfNewerCores}) AND `action_param1` = {spell}";
        var atAccept = $"`event_type` = {EventQuestAccepted} AND `event_param1` IN (0, {quest})";
        return $"SELECT COUNT(*) FROM `smart_scripts` WHERE {atAccept} AND {casts} UNION ALL " +
               $"SELECT COUNT(*) FROM `smart_scripts` JOIN (SELECT `action_param1` AS `list` FROM `smart_scripts` WHERE {atAccept} AND `action_type` = {ActionCallTimedList}) AS `called` ON `entryorguid` = `called`.`list` " +
               $"WHERE `source_type` = {SourceTimedList} AND {casts}";
    }

    public override IQuery SetAcceptSpell(uint quest, uint spell, string? comment)
    {
        var transaction = Queries.BeginTransaction(DataDatabaseType.World);
        transaction.Table(Table).InsertIgnore(new { ID = quest });
        transaction.Add(base.SetAcceptSpell(quest, spell, comment));
        return transaction.Close();
    }
}

[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-WoTLK", "CMaNGOS-TBC", "CMaNGOS-Classic")]
internal class MangosQuestSpellProvider(IMySqlExecutor executor) : QuestSpellProvider(executor, "quest_template", "entry", "SrcSpell", "RewSpellCast", "RewSpell")
{
    protected override string QuestKey => "entry";
    protected override string StartItemColumn => "SrcItemId";
    private const int CommandCastSpell = 15;

    protected override string ScriptsQuery(uint quest, uint spell) =>
        $"SELECT COUNT(*) FROM `dbscripts_on_quest_start` JOIN `quest_template` ON `quest_template`.`StartScript` = `dbscripts_on_quest_start`.`id` " +
        $"WHERE `quest_template`.`entry` = {quest} AND `command` = {CommandCastSpell} AND `datalong` = {spell}";
}
