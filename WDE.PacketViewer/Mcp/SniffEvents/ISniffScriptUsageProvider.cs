using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Verification;
using WDE.Common.Utils;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <summary>A dbscript, or the EventAI script of a creature when there is no table.</summary>
public readonly record struct SniffScriptUse(DbScriptTable? Table, long Id)
{
    /// <summary>e.g. "dbscripts_on_relay 123"</summary>
    public override string ToString() => $"{Table?.TableName() ?? "EventAI"} {Id}";
}

/// <summary>A dbscript which makes a creature cast a spell.</summary>
/// <param name="Spell">the spell, or one of several random ones</param>
/// <param name="Script">which casts it</param>
/// <param name="Caster">the entry, null = whoever the script is started for</param>
public readonly record struct ScriptedCastUse(uint Spell, SniffScriptUse Script, uint? Caster);

public sealed class SniffTextUsage
{
    public required string Text { get; init; }
    /// <summary>broadcast_text has the text.</summary>
    public required uint BroadcastTextId { get; init; }
    /// <summary>The scripts which say it.</summary>
    public required List<SniffScriptUse> Scripts { get; init; }
}

/// <summary>The texts which the database has, with the scripts which say them.</summary>
public sealed class TextUsages : IReadOnlyCollection<SniffTextUsage>
{
    private readonly Dictionary<string, SniffTextUsage> usages = new();

    public int Count => usages.Count;
    public IEnumerator<SniffTextUsage> GetEnumerator() => usages.Values.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <returns>null = the database does not have the text</returns>
    public SniffTextUsage? Of(string text) => usages.GetValueOrDefault(text);

    /// <summary>The same text can have several ids, the first one stays.</summary>
    public void Add(string text, uint broadcastText) => usages.TryAdd(text, new SniffTextUsage { Text = text, BroadcastTextId = broadcastText, Scripts = [] });
}

/// <summary>The scripts which make creatures act, by the entry.</summary>
public sealed class CreatureScriptUses
{
    public static readonly CreatureScriptUses None = new();

    private readonly Dictionary<uint, List<SniffScriptUse>> scripts = new();

    public IReadOnlyList<SniffScriptUse> Of(uint entry) => scripts.GetValueOrDefault(entry) ?? (IReadOnlyList<SniffScriptUse>)[];

    /// <param name="entry">of the creature</param>
    /// <param name="script">which makes it act</param>
    /// <param name="max">more scripts than that are not kept</param>
    public void Add(uint entry, SniffScriptUse script, int max)
    {
        if (!scripts.TryGetValue(entry, out var ofEntry))
            scripts[entry] = ofEntry = [];
        if (ofEntry.Count < max)
            ofEntry.Add(script);
    }
}

/// <summary>For cores where a creature can act without a script of its own (AIName, ScriptName) and which have no creature_text:
/// scripts of waypoints, quests, spells, events...</summary>
[NonUniqueProvider]
public interface ISniffScriptUsageProvider
{
    Task<TextUsages> FindTexts(IReadOnlyCollection<string> texts);

    /// <summary>The scripts which make creatures cast spells. EventAI is not looked into.</summary>
    /// <param name="entries">of the creatures</param>
    /// <param name="spells">which they were seen casting</param>
    Task<IReadOnlyList<ScriptedCastUse>> FindCasts(IReadOnlyCollection<uint> entries, IReadOnlyCollection<uint> spells);

    /// <summary>The scripts which make creatures of the entries act.</summary>
    Task<CreatureScriptUses> FindScripts(IReadOnlyCollection<uint> entries);

    /// <returns>a script which gives the player this credit for a quest, null = none does</returns>
    Task<SniffScriptUse?> FindCredit(uint credit);

    /// <summary>The scripts which summon creatures of the entries.</summary>
    Task<CreatureScriptUses> FindSummons(IReadOnlyCollection<uint> entries);

    /// <summary>What the script of the creature lets it hold as soon as it spawns.</summary>
    Task<IReadOnlySet<EquipmentItems>> FindEquipmentAtSpawn(uint entry);

    /// <summary>Whether the creature runs or walks from its spawn on, because its script says so. Null = the script does not say it.</summary>
    Task<bool?> RunsFromSpawn(uint entry, uint guid);
}

[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-WoTLK", "CMaNGOS-TBC", "CMaNGOS-Classic")]
public class MangosSniffScriptUsageProvider : ISniffScriptUsageProvider
{
    private const int MaxScripts = 5;
    /// <summary>An option opens a menu, which has options again.</summary>
    private const int GossipDepth = 3;
    /// <summary>In a row of EventAI.</summary>
    private const int EventAiActions = 3;
    /// <summary>What buddy_entry is by data_flags, when it is no creature.</summary>
    [Flags]
    private enum BuddyFlags
    {
        AsTarget = 0x1,
        ReverseDirection = 0x2,
        SpawnGroup = 0x100,
        GameObject = 0x400,
        StringId = 0x800
    }

    private const int BuddyIsNoCreature = (int)(BuddyFlags.SpawnGroup | BuddyFlags.GameObject | BuddyFlags.StringId);
    private static readonly DbScriptTable[] ScriptTables = Enum.GetValues<DbScriptTable>();

    private readonly IMySqlExecutor executor;

    public MangosSniffScriptUsageProvider(IMySqlExecutor executor)
    {
        this.executor = executor;
    }

    public async Task<CreatureScriptUses> FindScripts(IReadOnlyCollection<uint> entries)
    {
        var result = new CreatureScriptUses();
        if (entries.Count == 0)
            return result;
        var list = string.Join(", ", entries);
        var rows = await executor.ExecuteSelectSql(ScriptsStartedBy(list) + " UNION " +
            string.Join(" UNION ", ScriptTables.Select(table =>
                $"SELECT {(int)table}, `buddy_entry`, `id` FROM `{table.TableName()}` WHERE `buddy_entry` IN ({list}) AND (`data_flags` & {BuddyIsNoCreature}) = 0")));
        foreach (var row in rows)
            result.Add(Convert.ToUInt32(rows.Value(row, 1)), ScriptAt(rows, row, 2), MaxScripts);
        return result;
    }

    public async Task<SniffScriptUse?> FindCredit(uint credit) => (await FindEntries([credit], DbScriptCommand.KillCredit, [EventAiActionType.KillCredit])).Of(credit) is [var script, ..] ? script : null;

    public Task<CreatureScriptUses> FindSummons(IReadOnlyCollection<uint> entries) => FindEntries(entries, DbScriptCommand.Summon, [EventAiActionType.Summon, EventAiActionType.SummonAtPlace]);

    /// <summary>The scripts which do something with creatures of the entries: the first parameter of the command and of the actions is the entry.</summary>
    private async Task<CreatureScriptUses> FindEntries(IReadOnlyCollection<uint> entries, DbScriptCommand command, IReadOnlyList<EventAiActionType> actions)
    {
        var result = new CreatureScriptUses();
        if (entries.Count == 0)
            return result;
        var list = string.Join(", ", entries);
        var types = string.Join(", ", actions.Select(action => (int)action));
        var rows = await executor.ExecuteSelectSql(string.Join(" UNION ", ScriptTables.Select(table =>
                $"SELECT {(int)table}, `datalong`, `id` FROM `{table.TableName()}` WHERE `command` = {(int)command} AND `datalong` IN ({list})")
            .Concat(Enumerable.Range(1, EventAiActions).Select(i =>
                $"SELECT {NoTable}, `action{i}_param1`, `creature_id` FROM `creature_ai_scripts` WHERE `action{i}_type` IN ({types}) AND `action{i}_param1` IN ({list})"))));
        foreach (var row in rows)
            result.Add(Convert.ToUInt32(rows.Value(row, 1)), Convert.ToInt32(rows.Value(row, 0)) == NoTable ? new SniffScriptUse(null, Convert.ToInt64(rows.Value(row, 2))) : ScriptAt(rows, row, 2), MaxScripts);
        return result;
    }

    /// <summary>In the first column: it is an EventAI script.</summary>
    private const int NoTable = -1;

    /// <summary>The number of the table is in the first column.</summary>
    private static SniffScriptUse ScriptAt(IDatabaseSelectResult rows, int row, int id) => new((DbScriptTable)Convert.ToInt32(rows.Value(row, 0)), Convert.ToInt64(rows.Value(row, id)));

    /// <summary>The spell and the random ones of a cast command.</summary>
    private const int SpellsOfCast = 5;

    public async Task<IReadOnlyList<ScriptedCastUse>> FindCasts(IReadOnlyCollection<uint> entries, IReadOnlyCollection<uint> spells)
    {
        if (entries.Count == 0 || spells.Count == 0)
            return [];
        var list = string.Join(", ", spells);
        var rows = await executor.ExecuteSelectSql(string.Join(" UNION ALL ", ScriptTables.Select(table =>
            $"SELECT {(int)table}, `id`, `buddy_entry`, `data_flags`, `datalong`, `dataint`, `dataint2`, `dataint3`, `dataint4` FROM `{table.TableName()}` WHERE `command` = {(int)DbScriptCommand.Cast} AND " +
            $"(`datalong` IN ({list}) OR `dataint` IN ({list}) OR `dataint2` IN ({list}) OR `dataint3` IN ({list}) OR `dataint4` IN ({list}))")));
        if (rows.Rows == 0)
            return [];
        var starters = await StartersOf(entries);
        var wanted = spells.ToHashSet();
        var result = new List<ScriptedCastUse>();
        foreach (var row in rows)
        {
            var script = ScriptAt(rows, row, 1);
            var buddy = Convert.ToUInt32(rows.Value(row, 2));
            var flags = (BuddyFlags)Convert.ToInt32(rows.Value(row, 3));
            // (as the target it casts nothing, unless the two are swapped)
            var isBuddy = buddy != 0 && flags.HasFlag(BuddyFlags.AsTarget) == flags.HasFlag(BuddyFlags.ReverseDirection);
            if (isBuddy && ((int)flags & BuddyIsNoCreature) != 0)
                continue;
            IEnumerable<uint?> casters = isBuddy ? [buddy] : script.Table == DbScriptTable.Spell ? [null] : starters[script].Select(entry => (uint?)entry);
            foreach (var caster in casters)
                for (int i = 0; i < SpellsOfCast; ++i)
                    if (Convert.ToInt64(rows.Value(row, 4 + i)) is > 0 and var spell && wanted.Contains((uint)spell))
                        result.Add(new ScriptedCastUse((uint)spell, script, caster));
        }
        return result;
    }

    /// <summary>The creatures for which scripts are started, by the script.</summary>
    private async Task<ILookup<SniffScriptUse, uint>> StartersOf(IReadOnlyCollection<uint> entries)
    {
        var rows = await executor.ExecuteSelectSql(ScriptsStartedBy(string.Join(", ", entries)));
        return rows.Select(row => (Script: ScriptAt(rows, row, 2), Entry: Convert.ToUInt32(rows.Value(row, 1))))
            .Concat(entries.Select(entry => (new SniffScriptUse(DbScriptTable.CreatureDeath, entry), entry))).Distinct().ToLookup(s => s.Item1, s => s.Item2);
    }

    /// <summary>Selects the table, the creature and the script.</summary>
    private static string ScriptsStartedBy(string list) =>
            $"SELECT {(int)DbScriptTable.CreatureMovement}, `Entry`, `ScriptId` FROM `creature_movement_template` WHERE `ScriptId` <> 0 AND `Entry` IN ({list}) UNION " +
            $"SELECT {(int)DbScriptTable.CreatureMovement}, `c`.`id`, `m`.`ScriptId` FROM `creature` AS `c` JOIN `creature_movement` AS `m` ON `m`.`Id` = `c`.`guid` " +
            $"WHERE `m`.`ScriptId` <> 0 AND `c`.`id` IN ({list}) UNION " +
            // the creature which gives or ends the quest is the source of the script
            $"SELECT {(int)DbScriptTable.QuestStart}, `r`.`id`, `q`.`StartScript` FROM `creature_questrelation` AS `r` JOIN `quest_template` AS `q` ON `q`.`entry` = `r`.`quest` " +
            $"WHERE `q`.`StartScript` <> 0 AND `r`.`id` IN ({list}) UNION " +
            $"SELECT {(int)DbScriptTable.QuestEnd}, `r`.`id`, `q`.`CompleteScript` FROM `creature_involvedrelation` AS `r` JOIN `quest_template` AS `q` ON `q`.`entry` = `r`.`quest` " +
            $"WHERE `q`.`CompleteScript` <> 0 AND `r`.`id` IN ({list}) UNION " +
            string.Join(" UNION ", Enumerable.Range(1, GossipDepth).Select(depth => GossipScripts(list, depth)));

    /// <summary>The creature is the source of the scripts of its gossip options.</summary>
    private static string GossipScripts(string entries, int depth)
    {
        var menus = string.Concat(Enumerable.Range(2, depth - 1).Select(i => $"JOIN `gossip_menu_option` AS `o{i}` ON `o{i}`.`menu_id` = `o{i - 1}`.`action_menu_id` "));
        return $"SELECT {(int)DbScriptTable.Gossip}, `c`.`Entry`, `o{depth}`.`action_script_id` FROM `creature_template` AS `c` JOIN `gossip_menu_option` AS `o1` ON `o1`.`menu_id` = `c`.`GossipMenuId` {menus}" +
               $"WHERE `c`.`GossipMenuId` <> 0 AND `o{depth}`.`action_script_id` <> 0 AND `c`.`Entry` IN ({entries})";
    }

    public async Task<IReadOnlySet<EquipmentItems>> FindEquipmentAtSpawn(uint entry)
    {
        var started = await executor.ExecuteSelectSql(string.Join(" UNION ", Enumerable.Range(1, EventAiActions).Select(i =>
            $"SELECT `action{i}_param1` FROM `creature_ai_scripts` WHERE `creature_id` = {entry} AND `event_type` = {(int)EventAiEventType.Spawned} AND `action{i}_type` = {(int)EventAiActionType.StartRelayScript}")));
        var relays = new HashSet<long>();
        foreach (var row in started)
            relays.UnionWith(await executor.RelaysOf(ScriptDrafts.None, new EventAiAction(EventAiActionType.StartRelayScript, [Convert.ToInt64(started.Value(row, 0))])));
        if (relays.Count == 0)
            return new HashSet<EquipmentItems>();
        var rows = await executor.ExecuteSelectSql($"SELECT `dataint`, `dataint2`, `dataint3` FROM `{DbScriptTable.Relay.TableName()}` " +
            $"WHERE `command` = {(int)DbScriptCommand.Equip} AND `datalong` = 0 AND `buddy_entry` = 0 AND `id` IN ({string.Join(", ", relays)})");
        return rows.Select(row => new EquipmentItems(ItemAt(row, 0), ItemAt(row, 1), ItemAt(row, 2))).ToHashSet();

        uint ItemAt(int row, int column) => (uint)Math.Max(0, Convert.ToInt64(rows.Value(row, column)));
    }

    /// <summary>What the action for the gait sets. The other values are for fights.</summary>
    private enum GaitSetting
    {
        Run,
        Walk
    }

    public async Task<bool?> RunsFromSpawn(uint entry, uint guid)
    {
        var rows = await executor.ExecuteSelectSql(string.Join(" UNION ", Enumerable.Range(1, EventAiActions).Select(i =>
            $"SELECT `action{i}_param1` FROM `creature_ai_scripts` WHERE `creature_id` IN ({entry}, -{guid}) AND `event_type` = {(int)EventAiEventType.Spawned} " +
            $"AND `action{i}_type` = {(int)EventAiActionType.SetWalk} AND `action{i}_param1` IN ({(int)GaitSetting.Run}, {(int)GaitSetting.Walk})")));
        return rows.Rows == 0 ? null : (GaitSetting)Convert.ToInt32(rows.Value(0, 0)) == GaitSetting.Run;
    }

    public Task<TextUsages> FindTexts(IReadOnlyCollection<string> texts) => new MangosTextFinder(executor, ScriptTables, MaxScripts).Find(texts);
}
