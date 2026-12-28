using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Drafts.Models;
using static WDE.PacketViewer.Extraction.Drafts.MangosDrafts;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Drafts what starts the relay of a scene: the script of a quest, a gossip option or an object, or an event of the creature.</summary>
internal sealed class MangosSceneStart(uint mainEntry, SceneTrigger trigger, long relay, IDatabaseProvider database, IMySqlExecutor executor, MangosFreeIds freeIds, List<string> notes)
{
    private const int AnySchool = -1;
    private const string Quests = "quest_template", GossipOptions = "gossip_menu_option", GossipScript = "action_script_id";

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
            case SceneTriggerKind.Spawn when trigger.Entry == mainEntry:
                return [EventStartsRelay(mainEntry, relay, EventAiEventType.Spawned, EventAiEventFlags.None, [0, 0], trigger.SummonedByPlayer ? EventAiTarget.Spawner : EventAiTarget.Self)];
            case SceneTriggerKind.Death when trigger.Entry == mainEntry:
                return [EventStartsRelay(mainEntry, relay, EventAiEventType.Death, EventAiEventFlags.None, [0, 0], EventAiTarget.Invoker)];
            case SceneTriggerKind.LowHealth:
                notes.Add(SceneNotes.PreventsDeath);
                return [EventAi(mainEntry,
                [
                    new EventAiEvent { Id = EventAiEventType.Spawned, Actions = [new EventAiAction(EventAiActionType.PreventDeath, [1])] },
                    new EventAiEvent { Id = EventAiEventType.Health, Params = [trigger.HealthPct, 0], Actions = [StartRelayAction(relay, EventAiTarget.Victim)] }
                ])];
            case SceneTriggerKind.UseItem when trigger.HitsMainActor:
                return [EventStartsRelay(mainEntry, relay, EventAiEventType.SpellHit, EventAiEventFlags.Repeatable, [trigger.Id, AnySchool, 0, 0], EventAiTarget.Invoker)];
            case SceneTriggerKind.QuestAccept:
                await NoteExisting(DbScriptTable.QuestStart, trigger.Id);
                return [Script(DbScriptTable.QuestStart, trigger.Id), Update(Quests, [trigger.Id], "StartScript", trigger.Id)];
            case SceneTriggerKind.QuestReward:
                await NoteExisting(DbScriptTable.QuestEnd, trigger.Id);
                return [Script(DbScriptTable.QuestEnd, trigger.Id), Update(Quests, [trigger.Id], "CompleteScript", trigger.Id)];
            case SceneTriggerKind.UseGameObject when trigger.Entry is { } used:
                await NoteExisting(DbScriptTable.GoTemplateUse, used);
                return [Script(DbScriptTable.GoTemplateUse, used)];
            case SceneTriggerKind.GossipSelect:
                return await OfGossipOption();
            default:
                return [];
        }
    }

    private async Task<IReadOnlyList<SniffScriptDraft>> OfGossipOption()
    {
        var options = await executor.ExecuteSelectSql($"SELECT `{GossipScript}` FROM `{GossipOptions}` WHERE `menu_id` = {trigger.Id} AND `id` = {trigger.Option}");
        foreach (var row in options)
            if (Convert.ToInt64(options.Value(row, 0)) is not 0 and var used)
            {
                notes.Add($"The gossip option runs the script {used} of {DbScriptTable.Gossip.TableName()} already: the draft would replace it, add the step to the one of dbscript_get");
                return [Script(DbScriptTable.Gossip, used)];
            }
        var id = await freeIds.Find(DbScriptTable.Gossip, trigger.Id);
        return [Script(DbScriptTable.Gossip, id), Update(GossipOptions, [trigger.Id, trigger.Option], GossipScript, id)];
    }

    /// <summary>The source of these scripts is what the player used or talked to.</summary>
    private SniffScriptDraft Script(DbScriptTable table, long id)
    {
        var isSource = trigger.Entry == mainEntry && !trigger.IsGameObject;
        return DbScript(table, id,
        [
            new DbScriptRow
            {
                Kind = DbScriptRowKind.Step, Command = DbScriptCommand.StartRelay,
                Source = isSource ? DbScriptObject.OriginalSource : DbScriptObject.Buddy,
                // the player is the source of what happens to an object
                Target = trigger.IsGameObject ? DbScriptObject.OriginalSource : DbScriptObject.OriginalTarget,
                Buddy = isSource ? null : Nearest(mainEntry), Params = [new DbScriptParameter(DbScriptParameters.Relay, relay)]
            }
        ]);
    }

    private async Task NoteExisting(DbScriptTable table, long id)
    {
        if (await freeIds.Find(table, id) != id)
            notes.Add($"{table.TableName()} has a script {id} already: the draft would replace it, add the step to the one of dbscript_get");
    }

    private static SniffScriptDraft Update(string table, long[] key, string column, long value) => new()
    {
        Tool = ScriptTools.TableChange, Arguments = new TableUpdateDraft(table, key, new Dictionary<string, long> { [column] = value })
    };
}
