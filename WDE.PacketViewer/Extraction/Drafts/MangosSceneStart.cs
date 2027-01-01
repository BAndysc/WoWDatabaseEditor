using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Mcp.SniffEvents;
using static WDE.PacketViewer.Extraction.Drafts.MangosDrafts;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Drafts what starts the relay of a scene: the script of a quest, a gossip option or an object, or an event of the creature.</summary>
internal sealed class MangosSceneStart(uint mainEntry, SceneTrigger trigger, long relay, IDatabaseProvider database, IMySqlExecutor executor, MangosFreeIds freeIds, List<string> notes)
{
    private const int AnySchool = -1;
    private const string Quests = "quest_template", GossipOptions = "gossip_menu_option", GossipScript = "action_script_id", GossipMenu = "action_menu_id";
    /// <summary>The next menu of an option which closes the window.</summary>
    private const int ClosesWindow = -1;
    /// <summary>It only leaves the fight, and does not go home.</summary>
    private const int StopsInPlace = 1;

    /// <summary>What the event of who gives up gives to its enemies, null = nothing.</summary>
    public uint? Credit { get; init; }

    /// <returns>nothing when the sniff doesn't tell what to change</returns>
    public async Task<IReadOnlyList<SniffScriptDraft>> Write()
    {
        notes.Add($"Right before the scene: {trigger.Description}");
        if (trigger.Kind is SceneTriggerKind.QuestAccept or SceneTriggerKind.QuestReward && await database.GetQuestTemplate(trigger.Id) == null)
        {
            notes.Add($"The quest {trigger.Id} is not in this database, the sniff can be of a newer client: nothing starts the relay {relay}, find the quest with the same name");
            return [];
        }

        switch (trigger.Kind)
        {
            case SceneTriggerKind.Spawn when SummonOf(trigger) is { IsCastOfPlayer: true } called:
                return [.. await OfCause(called.Cause, null, [.. Pause(called.Step.Time), CastOfPlayer(called.Step.Id)]), StartWithSpawn()];
            case SceneTriggerKind.Spawn when SummonOf(trigger) is { } summon:
                notes.Add($"No spell summons {mainEntry}: a script has to do it. The draft lets {summon.Cause.Description} summon it, " +
                          "and that script starts the relay with the player as its target");
                return await OfCause(summon.Cause, summon.Event, [.. Pause(summon.Step.Time), SummonRow(summon.Step), StartRelay(summon.Cause, summon.Event != null, summon.Step.SearchDistance)]);
            case SceneTriggerKind.Spawn when trigger.Entry == mainEntry:
                return [StartWithSpawn()];
            case SceneTriggerKind.Death when trigger.Entry == mainEntry:
                return [EventStartsRelay(mainEntry, relay, EventAiEventType.Death, EventAiEventFlags.None, [0, 0], EventAiTarget.Invoker)];
            case SceneTriggerKind.LowHealth:
                notes.Add(SceneNotes.PreventsDeath);
                return [EventAi(mainEntry,
                [
                    new EventAiEvent { Id = EventAiEventType.Spawned, Actions = [new EventAiAction(EventAiActionType.PreventDeath, [1])] },
                    new EventAiEvent { Id = EventAiEventType.Health, Params = [trigger.HealthPct, 0], Actions =
                    [
                        .. Credit is { } credit ? new[] { new EventAiAction(EventAiActionType.KillCredit, [credit, (long)EventAiTarget.Victim]) } : [],
                        StartRelayAction(relay, EventAiTarget.Victim),
                        // (it knows its victim only until then)
                        new EventAiAction(EventAiActionType.Evade, [StopsInPlace])
                    ] }
                ])];
            case SceneTriggerKind.UseItem when trigger.HitsMainActor:
                return [EventStartsRelay(mainEntry, relay, EventAiEventType.SpellHit, EventAiEventFlags.Repeatable, [trigger.Id, AnySchool, 0, 0], EventAiTarget.Invoker)];
            case SceneTriggerKind.TextEmote when trigger.Entry == mainEntry:
                return [EventStartsRelay(mainEntry, relay, EventAiEventType.ReceiveEmote, EventAiEventFlags.Repeatable, [trigger.Id, 0], EventAiTarget.Invoker)];
            default:
                return await OfCause(trigger, null, [StartRelay(trigger, false, trigger.SearchDistance)]);
        }
    }

    /// <summary>The script of what the player did.</summary>
    /// <param name="cause">of the scene, or of the summon of its main actor</param>
    /// <param name="sent">the event of a spell, null = the cause is no spell</param>
    /// <param name="rows">of the script</param>
    private async Task<IReadOnlyList<SniffScriptDraft>> OfCause(SceneTrigger cause, uint? sent, IReadOnlyList<DbScriptRow> rows)
    {
        switch (cause.Kind)
        {
            case SceneTriggerKind.QuestAccept:
                await NoteExisting(DbScriptTable.QuestStart, cause.Id);
                return [DbScript(DbScriptTable.QuestStart, cause.Id, rows), .. await OfQuest(cause, "StartScript")];
            case SceneTriggerKind.QuestReward:
                await NoteExisting(DbScriptTable.QuestEnd, cause.Id);
                return [DbScript(DbScriptTable.QuestEnd, cause.Id, rows), .. await OfQuest(cause, "CompleteScript")];
            case SceneTriggerKind.UseGameObject when cause.Entry is { } used:
                await NoteExisting(DbScriptTable.GoTemplateUse, used);
                return [DbScript(DbScriptTable.GoTemplateUse, used, rows)];
            case SceneTriggerKind.UseItem when sent is { } id:
                await NoteExisting(DbScriptTable.Event, id);
                return [DbScript(DbScriptTable.Event, id, rows)];
            case SceneTriggerKind.GossipSelect:
                return await OfGossipOption(cause, rows);
            default:
                return [];
        }
    }

    /// <summary>The quest starts the script, and so do its copies for other classes and races.</summary>
    /// <param name="cause">the quest is the id of the script</param>
    /// <param name="column">which starts it</param>
    private async Task<IEnumerable<SniffScriptDraft>> OfQuest(SceneTrigger cause, string column)
    {
        var copies = await database.CopiesOf(cause.Id, cause.Kind == SceneTriggerKind.QuestReward, cause.Entry);
        if (copies.Count > 0)
            notes.Add($"The quest {cause.Id} exists for other classes or races, too ({string.Join(", ", copies)}): they get the same script, though the sniff only has {cause.Id}");
        return copies.Prepend(cause.Id).Select(quest => SniffScriptDraft.Update(Quests, [quest], column, cause.Id));
    }

    private async Task<IReadOnlyList<SniffScriptDraft>> OfGossipOption(SceneTrigger option, IReadOnlyList<DbScriptRow> rows)
    {
        var options = await executor.ExecuteSelectSql($"SELECT `{GossipScript}`, `{GossipMenu}` FROM `{GossipOptions}` WHERE `menu_id` = {option.Id} AND `id` = {option.Option}");
        var closes = option.ClosesGossip;
        foreach (var row in options)
        {
            closes &= Convert.ToInt64(options.Value(row, 1)) == 0;
            if (Convert.ToInt64(options.Value(row, 0)) is not 0 and var used)
            {
                notes.Add($"The gossip option runs the script {used} of {DbScriptTable.Gossip.TableName()} already: the draft would replace it, add the step to the one of dbscript_get");
                return closes ? [DbScript(DbScriptTable.Gossip, used, rows), Change(new() { [GossipMenu] = ClosesWindow })] : [DbScript(DbScriptTable.Gossip, used, rows)];
            }
        }
        var id = await freeIds.Find(DbScriptTable.Gossip, option.Id);
        var changes = new Dictionary<string, long> { [GossipScript] = id };
        if (closes)
            changes[GossipMenu] = ClosesWindow;
        return [DbScript(DbScriptTable.Gossip, id, rows), Change(changes)];

        SniffScriptDraft Change(Dictionary<string, long> values) => SniffScriptDraft.Update(GossipOptions, [option.Id, option.Option], values);
    }

    /// <summary>The source of these scripts is what the player used or talked to.</summary>
    /// <param name="cause">of the script</param>
    /// <param name="isByPlayer">the player is the source, e.g. of the event of a spell</param>
    /// <param name="yards">to the main actor</param>
    private DbScriptRow StartRelay(SceneTrigger cause, bool isByPlayer, int yards = SceneStep.UsualSearch)
    {
        // (the one which it summons is another creature, even with the same entry)
        var isSource = cause == trigger && cause.Entry == mainEntry && !cause.IsGameObject;
        return new DbScriptRow
        {
            Kind = DbScriptRowKind.Step, Command = DbScriptCommand.StartRelay,
            Source = isSource ? DbScriptObject.OriginalSource : DbScriptObject.Buddy,
            // the player is the source of what happens to an object, but a quest has its giver as the source
            Target = isByPlayer || cause is { IsGameObject: true, Kind: not (SceneTriggerKind.QuestAccept or SceneTriggerKind.QuestReward) } ? DbScriptObject.OriginalSource : DbScriptObject.OriginalTarget,
            Buddy = isSource ? null : Nearest(mainEntry, yards), Params = [new DbScriptParameter(DbScriptParameters.Relay, relay)]
        };
    }

    private static IEnumerable<DbScriptRow> Pause(long milliseconds) => milliseconds >= SceneBuilder.SameMomentMs ? [DbScriptRow.Wait(milliseconds)] : [];

    private SniffScriptDraft StartWithSpawn() =>
        EventStartsRelay(mainEntry, relay, EventAiEventType.Spawned, EventAiEventFlags.None, [0, 0], trigger!.SummonedByPlayer ? EventAiTarget.Spawner : EventAiTarget.Self);

    /// <summary>The player is the target of the script of a gossip option.</summary>
    private static DbScriptRow CastOfPlayer(uint spell) => new()
    {
        Kind = DbScriptRowKind.Step, Command = DbScriptCommand.Cast, Source = DbScriptObject.OriginalTarget, Target = DbScriptObject.OriginalTarget, Params = [new(DbScriptParameters.Spell, spell)]
    };

    private static DbScriptRow SummonRow(SceneStep summon) => new()
    {
        Kind = DbScriptRowKind.Step, Command = DbScriptCommand.Summon, Source = DbScriptObject.OriginalSource, Target = DbScriptObject.OriginalTarget,
        Params = SummonParameters(summon)
    };

    private async Task NoteExisting(DbScriptTable table, long id)
    {
        if (await freeIds.Find(table, id) != id)
            notes.Add($"{table.TableName()} has a script {id} already: the draft would replace it, add the step to the one of dbscript_get");
    }
}
