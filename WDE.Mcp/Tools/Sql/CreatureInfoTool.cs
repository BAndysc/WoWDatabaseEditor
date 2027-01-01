using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;

namespace WDE.Mcp.Tools.Sql;

public sealed class CreatureInfoInput
{
    public const int MaxEntries = 10;
    [Description("Creature entries, at most 10")]
    public required List<uint> Entries { get; init; }
    [Description("Max rows of each table (default 30)")]
    public int Limit { get; init; } = 30;
}

public sealed class TableRowsDto
{
    public required string Table { get; init; }
    [Description("Omitted = all rows are here")]
    public int? Total { get; init; }
    [Description("column=value, without the columns which are 0 or empty")]
    public required List<string> Rows { get; init; }
}

public sealed class CreatureInfoDto
{
    public required uint Entry { get; init; }
    public string? Name { get; init; }
    [Description("The rows of the creature, its spawns, texts, scripts with the lists and relays they start, and conditions. A table which is not here has nothing for it")]
    public required List<TableRowsDto> Tables { get; init; }
    [Description("Only when the creature has no spawn: what of the database summons it, or that nothing does")]
    public string? NoSpawn { get; init; }
}

public sealed class CreatureInfoOutput
{
    public required List<CreatureInfoDto> Creatures { get; init; }
}

/// <summary>Everything about a creature in one call; reads the tables the connected core has.</summary>
[AutoRegister]
[SingleInstance]
public class CreatureInfoTool(IMySqlExecutor executor, ICachedDatabaseProvider databaseProvider) : McpTool<CreatureInfoInput, CreatureInfoOutput>
{
    public override string Name => "creature_info";
    public override string Description => "Everything the database has about creatures in one call: creature_template, spawns, addons, equipment, texts, quests, gossip, spells, movement, " +
                                         "scripts (SmartScripts with their timed lists; on CMaNGOS EventAI with the relays and movement scripts) and conditions. Columns which are 0 or empty are left out. " +
                                         "The first call before you write or change a script of a creature.";

    /// <summary>Tables with rows per creature. The cores name the same things differently: the ones which the database lacks are skipped.</summary>
    /// <param name="Name">of the table</param>
    /// <param name="Key">the column with the entry</param>
    private readonly record struct CreatureTable(string Name, string Key);

    private static readonly CreatureTable[] OfEntry =
    [
        new("creature_template", "entry"), new("creature_template_difficulty", "Entry"), new("creature_template_addon", "entry"), new("creature_template_model", "CreatureID"),
        new("creature_template_movement", "CreatureId"), new("creature_template_spell", "CreatureID"), new("creature_template_spells", "entry"), new("creature_template_gossip", "CreatureID"),
        new("creature_template_sparring", "Entry"), new("creature_sparring_template", "CreatureID"), new("creature_equip_template", "CreatureID"), new("creature_text", "CreatureID"),
        new("creature_queststarter", "id"), new("creature_questender", "id"), new("creature_questrelation", "id"), new("creature_involvedrelation", "id"), new("npc_spellclick_spells", "npc_entry"),
        new("vehicle_template_accessory", "entry"), new("creature_cooldowns", "Entry"), new("creature_linking_template", "entry"), new("creature_spawn_data_template", "Entry"), new("creature_ai_scripts", "creature_id")
    ];

    private static readonly CreatureTable[] OfSpawn = [new("creature_addon", "guid"), new("creature_spawn_data", "Guid"), new("creature_linking", "guid"), new("pool_creature", "guid")];

    private static readonly string[] SpawnEntryColumns = ["id", "id1", "id2", "id3"];

    /// <param name="Table">with rows which summon a creature</param>
    /// <param name="Key">the column with its entry</param>
    /// <param name="Condition">of the rows, empty = all</param>
    private readonly record struct Summoner(string Table, string Key, string Condition = "");

    private const string TemporarySpawn = " AND `command` = 10";

    private static readonly Summoner[] Summoners =
    [
        new(SmartScripts, "action_param1", " AND `action_type` = 12"), new("creature_summon_groups", "entry"), new("vehicle_template_accessory", "accessory_entry"), new("vehicle_accessory", "accessory_entry"),
        .. from script in (string[])["creature_death", "creature_movement", "event", "go_template_use", "go_use", "gossip", "quest_end", "quest_start", "relay", "spell"]
           select new Summoner($"dbscripts_on_{script}", "datalong", TemporarySpawn),
        .. from action in Enumerable.Range(1, ActionsOfEvent) select new Summoner(EventAi, $"action{action}_param1", $" AND `action{action}_type` IN (12, 32)")
    ];

    private const string SpawnChoices = "creature_spawn_entry";
    private const string Spawns = "creature", SmartScripts = "smart_scripts", Conditions = "conditions", EventAi = "creature_ai_scripts";
    private const string MovementOfEntry = "creature_movement_template", MovementOfSpawn = "creature_movement", MovementScripts = "dbscripts_on_creature_movement";
    private const string Relays = "dbscripts_on_relay", RandomTemplates = "dbscript_random_templates", SpellListOfCreature = "creature_spell_list";

    /// <summary>The numbers of the timed lists of a creature begin with its entry.</summary>
    private const int ListsOfEntry = 100;

    /// <summary>A script of a creature, and a timed action list.</summary>
    private const int CreatureSource = 0, ListSource = 9;
    private const int CallTimedList = 80, CallRandomList = 87, CallRandomRange = 88;
    private const int StartRelay = 53;
    private const int ActionsOfEvent = 3;

    private const int ConditionSpellClick = 18, ConditionSmartEvent = 22, ConditionVehicleSpell = 21;

    protected override async Task<CreatureInfoOutput> Execute(CreatureInfoInput input, CancellationToken token)
    {
        if (!executor.IsConnected)
            throw new McpToolException("World database is not connected");
        if (input.Entries.Count is 0 or > CreatureInfoInput.MaxEntries)
            throw new McpToolException($"Give 1 to {CreatureInfoInput.MaxEntries} entries");
        var tables = (await executor.GetTables()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var limit = Math.Max(1, input.Limit);
        var creatures = new List<CreatureInfoDto>();
        foreach (var entry in input.Entries.Distinct())
        {
            token.ThrowIfCancellationRequested();
            var reader = new Reader(executor, tables, limit);
            await Read(reader, entry);
            creatures.Add(new CreatureInfoDto { Entry = entry, Name = databaseProvider.GetCachedCreatureTemplate(entry)?.Name, Tables = reader.Found, NoSpawn = await NoSpawnOf(reader, entry) });
        }
        return new CreatureInfoOutput { Creatures = creatures };
    }

    /// <returns>null = it has spawns</returns>
    private static async Task<string?> NoSpawnOf(Reader reader, uint entry)
    {
        if (reader.Found.Exists(t => t.Table == Spawns))
            return null;
        List<string> summoners = [];
        foreach (var (table, key, condition) in Summoners)
            if (await reader.Has(table, key) && (await reader.Numbers($"SELECT COUNT(*) FROM `{table}` WHERE `{key}` = {entry}{condition}"))[0][0] is > 0 and var rows)
                summoners.Add($"{table} ({rows})");
        return summoners.Count > 0
            ? $"No spawn, it is summoned by: {string.Join(", ", summoners)}"
            : "No spawn, and no script of the database summons it: unless a spell or a script in the source of the core does it, players never see it. What you write for it needs a spawn or a summon, too";
    }

    /// <summary>The rows of the table creature with this entry: some versions have several columns, CMaNGOS has a table for spawns with a choice.</summary>
    private static async Task<string> SpawnsOf(Reader reader, uint entry)
    {
        List<string> ways = [];
        foreach (var column in SpawnEntryColumns)
            if (await reader.Has(Spawns, column))
                ways.Add($"`{column}` = {entry}");
        if (reader.HasTable(SpawnChoices))
            ways.Add($"`guid` IN (SELECT `guid` FROM `{SpawnChoices}` WHERE `entry` = {entry})");
        return $"({string.Join(" OR ", ways)})";
    }

    private static async Task Read(Reader reader, uint entry)
    {
        foreach (var (table, key) in OfEntry)
            // (the equipment of CMaNGOS has its own id)
            if (await reader.Has(table, key))
                await reader.Add(table, $"`{key}` = {entry}");
        var spawns = await SpawnsOf(reader, entry);
        var ofSpawns = $"IN (SELECT `guid` FROM `{Spawns}` WHERE {spawns})";
        await reader.Add(Spawns, spawns);
        foreach (var (table, key) in OfSpawn)
            if (await reader.Has(table, key))
                await reader.Add(table, $"`{key}` {ofSpawns}");
        if (reader.HasTable(SmartScripts))
            await ReadSmartScripts(reader, entry, spawns);
        if (reader.HasTable(EventAi))
            await ReadMangosScripts(reader, entry, ofSpawns);
    }

    private static async Task ReadSmartScripts(Reader reader, uint entry, string spawns)
    {
        var own = $"`source_type` = {CreatureSource} AND (`entryorguid` = {entry} OR `entryorguid` IN (SELECT -CAST(`guid` AS SIGNED) FROM `{Spawns}` WHERE {spawns}))";
        var lists = new SortedSet<long>();
        foreach (var call in await reader.Numbers($"SELECT `action_type`, `action_param1`, `action_param2`, `action_param3`, `action_param4`, `action_param5`, `action_param6` FROM `{SmartScripts}` " +
                                                  $"WHERE {own} AND `action_type` IN ({CallTimedList}, {CallRandomList}, {CallRandomRange})"))
            lists.UnionWith(call[0] switch
            {
                CallTimedList => [call[1]],
                CallRandomRange when call[2] >= call[1] && call[2] - call[1] < ListsOfEntry => Enumerable.Range(0, (int)(call[2] - call[1]) + 1).Select(i => call[1] + i),
                _ => call.Skip(1).Where(list => list != 0)
            });
        await reader.Add(SmartScripts, own, "`entryorguid` DESC, `id`");
        var ofEntry = (long)entry * ListsOfEntry;
        var called = lists.Count == 0 ? "" : $" OR `entryorguid` IN ({string.Join(", ", lists)})";
        await reader.Add(SmartScripts, $"`source_type` = {ListSource} AND (`entryorguid` BETWEEN {ofEntry} AND {ofEntry + ListsOfEntry - 1}{called})", "`entryorguid`, `id`");
        if (await reader.Has(Conditions, "SourceTypeOrReferenceId"))
            await reader.Add(Conditions, $"(`SourceTypeOrReferenceId` = {ConditionSmartEvent} AND `SourceEntry` = {entry} AND `SourceId` = {CreatureSource}) OR " +
                                         $"(`SourceTypeOrReferenceId` IN ({ConditionSpellClick}, {ConditionVehicleSpell}) AND `SourceGroup` = {entry})");
    }

    private static async Task ReadMangosScripts(Reader reader, uint entry, string ofSpawns)
    {
        await reader.Add(SpellListOfCreature, $"`Id` IN (SELECT `SpellList` FROM `creature_template` WHERE `Entry` = {entry})");
        // (a path has hundreds of points: the ones with something to do tell enough)
        const string doesSomething = "(`ScriptId` <> 0 OR `WaitTime` <> 0 OR `Point` = 1)";
        await reader.Add(MovementOfEntry, $"`Entry` = {entry} AND {doesSomething}");
        await reader.Add(MovementOfSpawn, $"`Id` {ofSpawns} AND {doesSomething}");
        var ofMovement = (await reader.Numbers($"SELECT DISTINCT `ScriptId` FROM `{MovementOfEntry}` WHERE `Entry` = {entry} AND `ScriptId` <> 0 " +
                                               $"UNION SELECT DISTINCT `ScriptId` FROM `{MovementOfSpawn}` WHERE `Id` {ofSpawns} AND `ScriptId` <> 0")).Select(row => row[0]).ToList();
        if (ofMovement.Count > 0)
            await reader.Add(MovementScripts, $"`id` IN ({string.Join(", ", ofMovement)})", "`id`, `delay`");

        var relays = new SortedSet<long>();
        for (int i = 1; i <= ActionsOfEvent; ++i)
            relays.UnionWith((await reader.Numbers($"SELECT `action{i}_param1` FROM `{EventAi}` WHERE `creature_id` = {entry} AND `action{i}_type` = {StartRelay}")).Select(row => row[0]));
        // (a negative one is a random choice)
        var choices = relays.Where(relay => relay < 0).Select(relay => -relay).ToList();
        if (choices.Count > 0)
        {
            var ofChoices = $"`id` IN ({string.Join(", ", choices)})";
            await reader.Add(RandomTemplates, ofChoices);
            relays.UnionWith((await reader.Numbers($"SELECT `target_id` FROM `{RandomTemplates}` WHERE {ofChoices} AND `target_id` > 0")).Select(row => row[0]));
        }
        relays.RemoveWhere(relay => relay <= 0);
        if (relays.Count > 0)
            await reader.Add(Relays, $"`id` IN ({string.Join(", ", relays)})", "`id`, `delay`");
    }

    /// <summary>Collects the rows of the tables which exist.</summary>
    private sealed class Reader(IMySqlExecutor executor, HashSet<string> tables, int limit)
    {
        /// <summary>Of the dump, not of the creature.</summary>
        private const string Build = "VerifiedBuild";
        private const string Precision = "0.####";

        public List<TableRowsDto> Found { get; } = [];

        public bool HasTable(string table) => tables.Contains(table);

        public async Task<bool> Has(string table, string column) =>
            tables.Contains(table) && (await executor.GetTableColumns(table)).Any(c => c.ColumnName.Equals(column, StringComparison.OrdinalIgnoreCase));

        public async Task Add(string table, string where, string? order = null)
        {
            if (!HasTable(table))
                return;
            var result = await executor.ExecuteSelectSql($"SELECT * FROM `{table}` WHERE {where}{(order == null ? "" : $" ORDER BY {order}")} LIMIT {limit}");
            if (result.Rows == 0)
                return;
            var total = result.Rows < limit ? result.Rows : (int)(await Numbers($"SELECT COUNT(*) FROM `{table}` WHERE {where}"))[0][0];
            Found.Add(new TableRowsDto { Table = table, Total = total > result.Rows ? total : null, Rows = [.. result.Select(row => Describe(result, row))] });
        }

        public async Task<List<long[]>> Numbers(string query)
        {
            var result = await executor.ExecuteSelectSql(query);
            return [.. result.Select(row => Enumerable.Range(0, result.Columns).Select(c => result.IsNull(row, c) ? 0 : Convert.ToInt64(result.Value(row, c))).ToArray())];
        }

        private static string Describe(IDatabaseSelectResult result, int row) => string.Join(' ',
            from column in Enumerable.Range(0, result.Columns)
            where !result.IsNull(row, column) && !result.ColumnName(column).Equals(Build, StringComparison.OrdinalIgnoreCase)
            let text = TextOf(result.Value(row, column))
            where text != null
            select $"{result.ColumnName(column)}={text}");

        /// <returns>null = the value of a column which nobody set</returns>
        private static string? TextOf(object? value) => value switch
        {
            null or "" => null,
            string text => $"\"{text}\"",
            float or double or decimal => Convert.ToDouble(value).ToString(Precision, CultureInfo.InvariantCulture) is var number && number == "0" ? null : number,
            IFormattable other => other.ToString(null, CultureInfo.InvariantCulture) is var text && text == "0" ? null : text,
            _ => value.ToString()
        };
    }
}
