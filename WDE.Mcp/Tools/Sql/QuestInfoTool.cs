using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.CoreVersion;
using WDE.Common.Database;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;

namespace WDE.Mcp.Tools.Sql;

public sealed class QuestInfoInput
{
    [Description("Quest id")]
    public required uint Quest { get; init; }
}

public sealed class QuestNpcDto
{
    public required string Kind { get; init; }
    public required uint Entry { get; init; }
    public string? Name { get; init; }
}

/// <param name="Quest">the other one</param>
/// <param name="Title">of it</param>
/// <param name="Objective">the creature, or the object with a minus where the core has both in one column</param>
public readonly record struct SharedObjective(uint Quest, string? Title, long Objective);

public sealed class QuestInfoOutput
{
    public required uint Quest { get; init; }
    [Description("quest_template columns with a non-default value")]
    public required Dictionary<string, object?> Template { get; init; }
    public List<Dictionary<string, object?>>? Objectives { get; init; }
    public required List<QuestNpcDto> StartedBy { get; init; }
    public required List<QuestNpcDto> EndedBy { get; init; }
    [Description("The same quest for other classes or races, from the same giver: a script for this one has to work with all of them")]
    public IReadOnlyList<uint>? CopiesForOthers { get; init; }
    [Description("Other quests with the same creature or object as an objective, e.g. the one of the other faction: what you change for this quest must not break them")]
    public IReadOnlyList<SharedObjective>? SharedObjectives { get; init; }
    [Description("quest_details / quest_request_items / quest_offer_reward rows (non-default columns)")]
    public Dictionary<string, Dictionary<string, object?>>? Texts { get; init; }
    [Description("SmartScripts referencing the quest (events on accept/reward, quest actions)")]
    public List<string>? SmartScripts { get; init; }
    [Description("Conditions on the quest (rewarded / taken / complete / none / state...)")]
    public List<string>? Conditions { get; init; }
    [Description("The quest is only complete when something tells so (an event, an area trigger), and no script or area trigger of the database does that")]
    public string? NothingCompletesIt { get; init; }
    public string? Hint { get; init; }
}

/// <summary>Everything about one quest in one call; reads the tables the connected core has.</summary>
[AutoRegister]
[SingleInstance]
public class QuestInfoTool : McpTool<QuestInfoInput, QuestInfoOutput>
{
    private readonly IMySqlExecutor executor;
    private readonly ICachedDatabaseProvider databaseProvider;
    private readonly ICurrentCoreVersion currentCoreVersion;

    public QuestInfoTool(IMySqlExecutor executor, ICachedDatabaseProvider databaseProvider, ICurrentCoreVersion currentCoreVersion)
    {
        this.currentCoreVersion = currentCoreVersion;
        this.executor = executor;
        this.databaseProvider = databaseProvider;
    }

    public override string Name => "quest_info";
    public override string Description => "Everything about a quest in one call: quest_template (non-default columns), objectives, which creatures/gameobjects start and end it, whether nothing completes it, its details/request/offer texts, and the SmartScripts and conditions that reference it. For all other references (EventAI, dbscripts, spawns...) use find_anywhere.";

    /// <summary>The names of the columns in the different cores, without the number.</summary>
    private static readonly string[] RequiredCreatures = ["RequiredNpcOrGo", "ReqCreatureOrGOId"];
    private static readonly char[] Slots = ['1', '2', '3', '4'];

    private static bool IsZero(object? value)
    {
        if (value is null or string or DateTime or byte[])
            return false;
        try
        {
            return value is IConvertible && Convert.ToDouble(value) == 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private async Task<bool> WaitsForEvent(uint quest, string templateKey, IReadOnlySet<string> tables)
    {
        var flags = currentCoreVersion.Current.DatabaseFeatures.QuestEventFlags;
        return tables.Contains(flags.Table) && await Any($"`{flags.Table}` WHERE `{templateKey}` = {quest} AND (`{flags.Column}` & {flags.Mask}) <> 0");
    }

    /// <summary>The actions have the same numbers in smart scripts and EventAI: the event for one player, for its group.</summary>
    private async Task<bool> IsCompletedBySomething(uint quest, IReadOnlySet<string> tables)
    {
        const string eventHappens = "15, 26";
        const int completeQuest = 152;
        const int questExplored = 7;
        const int eventAiActions = 3;
        if (tables.Contains("areatrigger_involvedrelation") && await Any($"`areatrigger_involvedrelation` WHERE `quest` = {quest}"))
            return true;
        if (tables.Contains("smart_scripts") && await Any($"`smart_scripts` WHERE `action_type` IN ({eventHappens}, {completeQuest}) AND `action_param1` = {quest}"))
            return true;
        if (tables.Contains("creature_ai_scripts") &&
            await Any($"`creature_ai_scripts` WHERE {string.Join(" OR ", Enumerable.Range(1, eventAiActions).Select(i => $"(`action{i}_type` IN ({eventHappens}) AND `action{i}_param1` = {quest})"))}"))
            return true;
        foreach (var table in tables.Where(t => t.StartsWith("dbscripts_on_", StringComparison.OrdinalIgnoreCase) || t.ToLowerInvariant() is "event_scripts" or "spell_scripts" or "waypoint_scripts"))
            if ((await executor.GetTableColumns(table)).Any(c => c.ColumnName.Equals("datalong", StringComparison.OrdinalIgnoreCase)) &&
                await Any($"`{table}` WHERE `command` = {questExplored} AND `datalong` = {quest}"))
                return true;
        return false;
    }

    private async Task<bool> Any(string fromWhere) => (await executor.ExecuteSelectSql($"SELECT 1 FROM {fromWhere} LIMIT 1")).Any();

    protected override async Task<QuestInfoOutput> Execute(QuestInfoInput input, CancellationToken token)
    {
        if (!executor.IsConnected)
            throw new McpToolException("World database is not connected");
        var tables = (await executor.GetTables()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var q = input.Quest;

        async Task<string?> KeyColumn(string table, params string[] candidates)
        {
            if (!tables.Contains(table))
                return null;
            var columns = await executor.GetTableColumns(table);
            return candidates.FirstOrDefault(c => columns.Any(col => string.Equals(col.ColumnName, c, StringComparison.OrdinalIgnoreCase)));
        }

        async Task<List<Dictionary<string, object?>>> Rows(string table, string keyColumn)
        {
            var result = await executor.ExecuteSelectSql($"SELECT * FROM `{table}` WHERE `{keyColumn}` = {q}");
            var rows = new List<Dictionary<string, object?>>();
            foreach (var row in result)
            {
                var dict = new Dictionary<string, object?>();
                for (int c = 0; c < result.Columns; ++c)
                {
                    if (result.IsNull(row, c))
                        continue;
                    var value = result.Value(row, c);
                    if (value is string s && s.Length == 0)
                        continue;
                    if (IsZero(value))
                        continue;
                    dict[result.ColumnName(c)] = value;
                }
                rows.Add(dict);
            }
            return rows;
        }

        var templateKey = await KeyColumn("quest_template", "ID", "entry", "Id");
        if (templateKey == null)
            throw new McpToolException("No quest_template table in this database");
        var template = (await Rows("quest_template", templateKey)).FirstOrDefault()
                       ?? throw new McpToolException($"Quest {q} is not in quest_template");

        List<Dictionary<string, object?>>? objectives = null;
        if (await KeyColumn("quest_objectives", "QuestID") is { } objectiveKey)
            objectives = await Rows("quest_objectives", objectiveKey);

        async Task<List<QuestNpcDto>> Relations(params (string table, string kind)[] candidates)
        {
            var result = new List<QuestNpcDto>();
            foreach (var (table, kind) in candidates)
            {
                if (!tables.Contains(table))
                    continue;
                var rows = await executor.ExecuteSelectSql($"SELECT `id` FROM `{table}` WHERE `quest` = {q}");
                foreach (var row in rows)
                {
                    var entry = Convert.ToUInt32(rows.Value(row, 0));
                    result.Add(new QuestNpcDto
                    {
                        Kind = kind, Entry = entry,
                        Name = kind == "creature" ? databaseProvider.GetCachedCreatureTemplate(entry)?.Name : databaseProvider.GetCachedGameObjectTemplate(entry)?.Name
                    });
                }
            }
            return result;
        }

        var startedBy = await Relations(("creature_queststarter", "creature"), ("gameobject_queststarter", "gameobject"),
            ("creature_questrelation", "creature"), ("gameobject_questrelation", "gameobject"));
        var endedBy = await Relations(("creature_questender", "creature"), ("gameobject_questender", "gameobject"),
            ("creature_involvedrelation", "creature"), ("gameobject_involvedrelation", "gameobject"));

        var texts = new Dictionary<string, Dictionary<string, object?>>();
        foreach (var table in new[] { "quest_details", "quest_request_items", "quest_offer_reward" })
        {
            if (await KeyColumn(table, "ID", "entry") is { } key && (await Rows(table, key)).FirstOrDefault() is { Count: > 1 } row)
                texts[table] = row;
        }

        List<string>? smart = null;
        if (tables.Contains("smart_scripts"))
        {
            // events: 19 accepted quest, 20 rewarded quest, 47/48 quest accepted/objective completed...; actions:
            // 6 fail quest, 7 offer quest, 15 area explored or event happens, 26 group event happens, 152 complete quest
            var result = await executor.ExecuteSelectSql(
                $"SELECT `entryorguid`, `source_type`, `id`, `comment` FROM `smart_scripts` WHERE " +
                $"(`event_type` IN (19, 20, 47, 48, 49, 50) AND `event_param1` = {q}) OR (`action_type` IN (6, 7, 15, 26, 152) AND `action_param1` = {q}) LIMIT 100");
            smart = result.Select(row => $"{result.Value(row, 0)}/{result.Value(row, 1)} #{result.Value(row, 2)}: {result.Value(row, 3)}").ToList();
        }

        List<string>? conditions = null;
        if (tables.Contains("conditions") && await KeyColumn("conditions", "ConditionTypeOrReference") != null)
        {
            // 8 rewarded, 9 taken, 14 none, 28 complete, 43 daily done, 47 quest state
            var result = await executor.ExecuteSelectSql(
                "SELECT `SourceTypeOrReferenceId`, `SourceGroup`, `SourceEntry`, `SourceId`, `ConditionTypeOrReference`, `NegativeCondition`, `Comment` FROM `conditions` " +
                $"WHERE `ConditionTypeOrReference` IN (8, 9, 14, 28, 43, 47) AND `ConditionValue1` = {q} LIMIT 100");
            conditions = result.Select(row =>
                $"source {result.Value(row, 0)}/{result.Value(row, 1)}/{result.Value(row, 2)}/{result.Value(row, 3)}: type {result.Value(row, 4)}" +
                (Convert.ToInt64(result.Value(row, 5)) != 0 ? " (negated)" : "") + $" - {result.Value(row, 6)}").ToList();
        }

        async Task<IReadOnlyList<SharedObjective>> ReadSharedObjectives()
        {
            const int maxShared = 20;
            const int creature = 0, gameObject = 2;
            var titles = await KeyColumn("quest_template", "LogTitle", "Title");
            List<string> queries = [];
            if (tables.Contains("quest_objectives"))
                queries.Add($"SELECT other.`QuestID`, t.`{titles}`, other.`ObjectID` FROM `quest_objectives` own JOIN `quest_objectives` other ON other.`Type` = own.`Type` AND other.`ObjectID` = own.`ObjectID` " +
                            $"JOIN `quest_template` t ON t.`{templateKey}` = other.`QuestID` WHERE own.`QuestID` = {q} AND other.`QuestID` <> {q} AND own.`Type` IN ({creature}, {gameObject}) AND own.`ObjectID` <> 0");
            else
                foreach (var (column, value) in template.Where(c => RequiredCreatures.Contains(c.Key.TrimEnd(Slots), StringComparer.OrdinalIgnoreCase) && c.Value is IConvertible and not string))
                {
                    var prefix = column.TrimEnd(Slots);
                    queries.Add($"SELECT `{templateKey}`, `{titles}`, {value} FROM `quest_template` WHERE {value} IN ({string.Join(", ", Slots.Select(i => $"`{prefix}{i}`"))}) AND `{templateKey}` <> {q}");
                }
            var shared = new HashSet<SharedObjective>();
            foreach (var query in queries)
            {
                var result = await executor.ExecuteSelectSql($"{query} LIMIT {maxShared}");
                foreach (var row in result)
                    shared.Add(new SharedObjective(Convert.ToUInt32(result.Value(row, 0)), result.Value(row, 1) as string, Convert.ToInt64(result.Value(row, 2))));
            }
            return [.. shared];
        }

        return new QuestInfoOutput
        {
            Quest = q,
            Template = template,
            Objectives = objectives is { Count: > 0 } ? objectives : null,
            StartedBy = startedBy,
            EndedBy = endedBy,
            CopiesForOthers = await databaseProvider.CopiesOf(q) is { Count: > 0 } copies ? copies : null,
            SharedObjectives = await ReadSharedObjectives() is { Count: > 0 } shared ? shared : null,
            Texts = texts.Count > 0 ? texts : null,
            SmartScripts = smart is { Count: > 0 } ? smart : null,
            Conditions = conditions is { Count: > 0 } ? conditions : null,
            NothingCompletesIt = await WaitsForEvent(q, templateKey, tables) && !await IsCompletedBySomething(q, tables)
                ? "The quest waits for an event, and no script or area trigger of the database completes it: players can't finish it, unless a spell (effect 16) or a script in the source of the core does it. " +
                  "A script of this quest has to complete it at the end of its scene"
                : null,
            Hint = startedBy.Count == 0 ? "Nobody starts this quest in the database (a quest started by an item, a script or another quest's RewardNextQuest?)" : null
        };
    }
}
