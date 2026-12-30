using System;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Generators.Gossips;

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityMaster", "TrinityCata", "TrinityWrath", "Azeroth")]
internal class TrinityGossipOptionConditionProvider(IMySqlExecutor executor) : IGossipOptionConditionProvider
{
    private static readonly DatabaseTable Table = DatabaseTable.WorldTable("conditions");
    /// <summary>CONDITION_SOURCE_TYPE_GOSSIP_MENU_OPTION and CONDITION_QUESTSTATE</summary>
    private const int GossipOptionSource = 15, QuestState = 47;

    public async Task<bool> HasConditions(uint menu, uint option) =>
        (await executor.ExecuteSelectSql($"SELECT 1 FROM `conditions` WHERE `SourceTypeOrReferenceId` = {GossipOptionSource} AND `SourceGroup` = {menu} AND `SourceEntry` = {option} LIMIT 1")).Rows > 0;

    public Task<GossipOptionCondition?> Add(uint menu, uint option, uint quest, QuestStates states, string? comment) => Task.FromResult<GossipOptionCondition?>(new(Queries.Table(Table).Insert(new
    {
        SourceTypeOrReferenceId = GossipOptionSource, SourceGroup = menu, SourceEntry = option, SourceId = 0, ElseGroup = 0, ConditionTypeOrReference = QuestState,
        ConditionTarget = 0, ConditionValue1 = quest, ConditionValue2 = (int)states, ConditionValue3 = 0, NegativeCondition = 0, Comment = comment
    })));
}

/// <summary>An option has the number of a condition, which others can have too.</summary>
[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-WoTLK", "CMaNGOS-TBC", "CMaNGOS-Classic")]
internal class MangosGossipOptionConditionProvider(IMySqlExecutor executor) : IGossipOptionConditionProvider
{
    private static readonly DatabaseTable Conditions = DatabaseTable.WorldTable("conditions"), Options = DatabaseTable.WorldTable("gossip_menu_option");

    /// <param name="Type">CONDITION_...</param>
    /// <param name="Value">the second value: of a taken quest 0 = any, 1 = not complete, 2 = complete</param>
    private readonly record struct QuestCondition(int Type, int Value = 0)
    {
        private const int QuestRewarded = 8, QuestTaken = 9, QuestNone = 22;

        public static QuestCondition? Of(QuestStates states) => states switch
        {
            QuestStates.Taken => new QuestCondition(QuestTaken),
            QuestStates.Incomplete => new QuestCondition(QuestTaken, 1),
            QuestStates.Complete => new QuestCondition(QuestTaken, 2),
            QuestStates.Rewarded => new QuestCondition(QuestRewarded),
            QuestStates.NotTaken => new QuestCondition(QuestNone),
            _ => null
        };
    }

    public async Task<bool> HasConditions(uint menu, uint option) =>
        (await executor.ExecuteSelectSql($"SELECT 1 FROM `gossip_menu_option` WHERE `menu_id` = {menu} AND `id` = {option} AND `condition_id` <> 0 LIMIT 1")).Rows > 0;

    public async Task<GossipOptionCondition?> Add(uint menu, uint option, uint quest, QuestStates states, string? comment)
    {
        if (QuestCondition.Of(states) is not { } condition)
            return null;
        var transaction = Queries.BeginTransaction(DataDatabaseType.World);
        var known = await executor.ExecuteSelectSql($"SELECT MIN(`condition_entry`) FROM `conditions` WHERE `type` = {condition.Type} AND `value1` = {quest} AND `value2` = {condition.Value} AND `value3` = 0 AND `value4` = 0 AND `flags` = 0");
        if (known.Rows > 0 && !known.IsNull(0, 0))
        {
            SetCondition(transaction, menu, option, Convert.ToUInt32(known.Value(0, 0)));
            return new GossipOptionCondition(transaction.Close());
        }
        var last = await executor.ExecuteSelectSql("SELECT COALESCE(MAX(`condition_entry`), 0) FROM `conditions`");
        var id = Convert.ToUInt32(last.Value(0, 0)) + 1;
        transaction.Table(Conditions).Insert(new { condition_entry = id, type = condition.Type, value1 = quest, value2 = condition.Value, comments = comment });
        SetCondition(transaction, menu, option, id);
        return new GossipOptionCondition(transaction.Close(), id);
    }

    private static void SetCondition(IMultiQuery query, uint menu, uint option, uint condition) => query.Table(Options)
        .Where(row => row.Column<uint>("menu_id") == menu && row.Column<uint>("id") == option).Set("condition_id", condition).Update();
}
