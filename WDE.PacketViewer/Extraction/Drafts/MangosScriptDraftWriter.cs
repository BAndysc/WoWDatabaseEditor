using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Combat as EventAI, scenes as a relay dbscript.</summary>
[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-WoTLK", "CMaNGOS-TBC", "CMaNGOS-Classic")]
public class MangosScriptDraftWriter : ISniffScriptDraftWriter
{
    private const int MaxTextsOfEvent = 3;
    /// <summary>%s attempts to run away in fear!</summary>
    private const int TextFlee = 1150;
    private const int MaxRandomEmotes = 3;
    /// <summary>A caster stands there and casts its main spell, it goes into melee without mana.</summary>
    private const int RangedModeCaster = 2, RangedModeDistance = 35;
    private const int FriendDistance = 40;
    /// <summary>How many spells one query asks for.</summary>
    private const int SpellsAtOnce = 50;
    /// <summary>What most of the scripts give a summon which nothing despawns.</summary>
    private const int SummonedFor = 300000;
    private const int SearchDistance = 50;
    private const int AnySchool = -1;
    /// <summary>The scripts of a creature have ids from its entry * 100</summary>
    private const int RelaysOfCreature = 100;

    private readonly IDatabaseProvider database;
    private readonly IMySqlExecutor executor;
    private readonly IMcpToolCaller tools;

    public MangosScriptDraftWriter(IDatabaseProvider database, IMySqlExecutor executor, IMcpToolCaller tools)
    {
        this.tools = tools;
        this.database = database;
        this.executor = executor;
    }

    private async Task<long> FindFreeRelay(uint entry, long from = 0)
    {
        var relay = Math.Max(from, (long)entry * RelaysOfCreature);
        while (true)
        {
            relay = await FindFree("dbscripts_on_relay", relay);
            // the scene drafted before can be open in the editor, not saved yet
            if (!await IsOpenRelay(relay))
                return relay;
            relay++;
        }
    }

    private async Task<bool> IsOpenRelay(long relay)
    {
        if (!tools.Has(ScriptTools.DbScriptGet))
            return false;
        try
        {
            return DraftJson.Read<DbScriptContent>(await tools.Call(ScriptTools.DbScriptGet, new DbScriptReference(DbScriptTable.Relay, relay))).Rows is { Count: > 0 };
        }
        catch (McpToolException) // there is no such script
        {
            return false;
        }
    }

    private async Task<long> FindFree(string table, long free)
    {
        var rows = await executor.ExecuteSelectSql(
            $"SELECT DISTINCT `id` FROM `{table}` WHERE `id` BETWEEN {free} AND {free + RelaysOfCreature - 1} ORDER BY `id`");
        foreach (var row in rows)
            if (Convert.ToInt64(rows.Value(row, 0)) == free)
                free++;
        return free;
    }

    private static SniffScriptDraft EventAi(uint entry, IReadOnlyList<EventAiEvent> events) =>
        new() { Tool = ScriptTools.EventAiUpdate, Arguments = new EventAiDraft(entry, new EventAiScript(events)) };

    private static SniffScriptDraft DbScript(DbScriptTable table, long id, IReadOnlyList<DbScriptRow> rows) =>
        new() { Tool = ScriptTools.DbScriptUpdate, Arguments = new DbScriptDraft(table, id, rows) };

    private static EventAiTarget ToTarget(CombatTarget target) => target switch
    {
        CombatTarget.Self => EventAiTarget.Self,
        CombatTarget.Friend => EventAiTarget.EventTarget,
        CombatTarget.RandomEnemy => EventAiTarget.Random,
        CombatTarget.RandomEnemyButVictim => EventAiTarget.RandomNotTop,
        _ => EventAiTarget.Victim
    };

    private static EventAiAction Cast(uint spell, EventAiTarget target, int flags = 0) => new(EventAiActionType.Cast, [spell, (long)target, flags]);

    private static EventAiAction Cast(CombatSpell spell) =>
        Cast(spell.Spell, ToTarget(spell.Target), spell.CastFlags | (spell.IsMainSpell ? (int)EventAiCastFlags.MainSpell : 0));

    /// <returns>null = the spell is cast by an event with other ones</returns>
    private static EventAiEvent? EventOf(CombatSpell spell)
    {
        (EventAiEventType id, ScriptParameters parameters)? e = spell.Cast switch
        {
            CombatCast.Timed => (EventAiEventType.TimerInCombat, [spell.FirstMin, spell.FirstMax, spell.RepeatMin, spell.RepeatMax]),
            CombatCast.LowHealth => (EventAiEventType.Health, [spell.HealthPct, 0, spell.RepeatMin, spell.RepeatMax]),
            CombatCast.Range => (EventAiEventType.Range, [spell.RangeMin, spell.RangeMax, spell.RepeatMin, spell.RepeatMax]),
            CombatCast.HurtFriend => (EventAiEventType.FriendlyHealth, [100 - spell.HealthPct, FriendDistance, spell.RepeatMin, spell.RepeatMax, 1]),
            CombatCast.FriendWithoutBuff => (EventAiEventType.FriendlyMissingBuff, [spell.Spell, FriendDistance, spell.RepeatMin, spell.RepeatMax]),
            _ => null
        };
        return e is var (id, parameters) ? new EventAiEvent
        {
            Id = id, Flags = EventAiEventFlags.CombatAction | (spell.RepeatMax > 0 ? EventAiEventFlags.Repeatable : 0), Params = parameters, Actions = [Cast(spell)]
        } : null;
    }

    public async Task<IReadOnlyList<SniffScriptDraft>> Combat(uint entry, IReadOnlyList<CombatSpell> spells, IReadOnlyList<CombatLine> lines, List<string> notes)
    {
        var events = new List<EventAiEvent>();
        var onAggro = spells.Where(s => s.Cast == CombatCast.Aggro).Select(Cast);
        if (spells.Any(s => s.IsMainSpell))
            onAggro = onAggro.Prepend(new EventAiAction(EventAiActionType.SetRangedMode, [RangedModeCaster, RangedModeDistance]));
        foreach (var actions in onAggro.Chunk(EventAiEvent.MaxActions))
            events.Add(new EventAiEvent { Id = EventAiEventType.Aggro, Actions = actions });
        var texts = await SceneBroadcastTexts.Find(database, lines.Select(l => l.Line));
        void Speak(CombatCast when, EventAiEventType id)
        {
            foreach (var line in lines.Where(l => l.When == when))
            {
                var said = (line.Line.OtherTexts ?? []).Prepend(line.Line.Text!).ToList();
                foreach (var unknown in said.Where(t => !texts.ContainsKey(t)))
                    notes.Add($"broadcast_text has no '{unknown}': add it and then the text to the script");
                long[] ids = [.. said.Where(texts.ContainsKey).Select(t => (long)texts[t].Id)];
                if (ids.Length > MaxTextsOfEvent)
                    notes.Add($"The creature says {ids.Length} texts, the draft has the {MaxTextsOfEvent} most frequent ones: an action takes no more");
                if (ids.Length > 0)
                    events.Add(new EventAiEvent { Id = id, Chance = line.Chance, Actions = [new EventAiAction(EventAiActionType.Text, [.. ids.Take(MaxTextsOfEvent)])] });
            }
        }
        Speak(CombatCast.Aggro, EventAiEventType.Aggro);
        foreach (var flee in lines.Where(l => l.When == CombatCast.LowHealth))
            events.Add(new EventAiEvent
            {
                Id = EventAiEventType.Health, Params = [flee.HealthPct, 0, 0, 0], Actions = [new EventAiAction(EventAiActionType.Flee), new EventAiAction(EventAiActionType.Text, [TextFlee])]
            });
        events.AddRange(spells.Select(EventOf).OfType<EventAiEvent>());
        // the dead cast only what is triggered, and have no victim
        foreach (var onDeath in spells.Where(s => s.Cast == CombatCast.Death)
                     .Select(s => Cast(s.Spell, s.Target == CombatTarget.Self ? EventAiTarget.Self : EventAiTarget.Invoker, (int)EventAiCastFlags.Triggered)).Chunk(EventAiEvent.MaxActions))
            events.Add(new EventAiEvent { Id = EventAiEventType.Death, Actions = onDeath });
        Speak(CombatCast.Death, EventAiEventType.Death);
        return events.Count == 0 ? [] : [EventAi(entry, events)];
    }

    public async Task<ILookup<uint, CombatPrecedent>> PrecedentsOf(IReadOnlyCollection<uint> spells)
    {
        var result = new List<CombatPrecedent>();
        foreach (var some in spells.Chunk(SpellsAtOnce))
        {
            var lines = await database.FindEventAiLinesBy(some.SelectMany(spell => new[]
            {
                (IDatabaseProvider.EventAiLinePropertyType.Action1, (int)EventAiActionType.Cast, 1, (long)spell),
                (IDatabaseProvider.EventAiLinePropertyType.Action2, (int)EventAiActionType.Cast, 1, (long)spell),
                (IDatabaseProvider.EventAiLinePropertyType.Action3, (int)EventAiActionType.Cast, 1, (long)spell)
            }).ToList());
            foreach (var line in lines.Where(l => l.CreatureIdOrGuid > 0))
                for (int i = 0; i < EventAiEvent.MaxActions; ++i)
                    if (line.GetActionType(i) == (int)EventAiActionType.Cast && some.Contains((uint)line.GetActionParameter(i, 0)) && ToPrecedent(line, i) is { } cast)
                        result.Add(new CombatPrecedent((uint)line.CreatureIdOrGuid, cast));
        }
        return result.ToLookup(p => p.Cast.Spell);
    }

    private static CombatSpell? ToPrecedent(IEventAiLine line, int action)
    {
        var cast = new CombatSpell
        {
            Spell = (uint)line.GetActionParameter(action, 0), CastFlags = line.GetActionParameter(action, 2) & ~(int)EventAiCastFlags.MainSpell,
            IsMainSpell = ((EventAiCastFlags)line.GetActionParameter(action, 2) & EventAiCastFlags.MainSpell) != 0, Target = (EventAiTarget)line.GetActionParameter(action, 1) switch
            {
                EventAiTarget.Self or EventAiTarget.None => CombatTarget.Self,
                EventAiTarget.Random => CombatTarget.RandomEnemy,
                EventAiTarget.RandomNotTop => CombatTarget.RandomEnemyButVictim,
                EventAiTarget.EventTarget => CombatTarget.Friend,
                _ => CombatTarget.Victim
            }
        };
        var repeats = ((EventAiEventFlags)line.EventFlags & EventAiEventFlags.Repeatable) != 0;
        var (repeatMin, repeatMax) = repeats ? (line.EventParam3, line.EventParam4) : (0, 0);
        return (EventAiEventType)line.EventType switch
        {
            EventAiEventType.TimerInCombat => cast with { Cast = CombatCast.Timed, FirstMin = line.EventParam1, FirstMax = line.EventParam2, RepeatMin = repeatMin, RepeatMax = repeatMax },
            EventAiEventType.Health => cast with { Cast = CombatCast.LowHealth, HealthPct = line.EventParam1, RepeatMin = repeatMin, RepeatMax = repeatMax },
            EventAiEventType.Aggro => cast with { Cast = CombatCast.Aggro },
            EventAiEventType.Range => cast with { Cast = CombatCast.Range, RangeMin = line.EventParam1, RangeMax = line.EventParam2, RepeatMin = repeatMin, RepeatMax = repeatMax },
            EventAiEventType.FriendlyHealth => cast with { Cast = CombatCast.HurtFriend, HealthPct = line.EventParam5 != 0 ? 100 - line.EventParam1 : 0, RepeatMin = repeatMin, RepeatMax = repeatMax },
            EventAiEventType.FriendlyMissingBuff => cast with { Cast = CombatCast.FriendWithoutBuff, RepeatMin = repeatMin, RepeatMax = repeatMax },
            _ => null
        };
    }

    // EventAI finds no creature by its entry: the spell finds its target (spell_script_target), or a relay does
    public async Task<IReadOnlyList<SniffScriptDraft>> Ambient(uint entry, IReadOnlyList<AmbientAction> actions)
    {
        var relays = new List<SniffScriptDraft>();
        var relayOf = new Dictionary<AmbientAction, long>();
        foreach (var action in actions.Where(a => a is { Spell: not 0, NeedsTarget: true, TargetEntry: not null }))
        {
            var relay = relayOf[action] = await FindFreeRelay(entry, relayOf.Count > 0 ? relayOf.Values.Max() + 1 : 0);
            relays.Add(DbScript(DbScriptTable.Relay, relay,
            [
                new DbScriptRow
                {
                    Kind = DbScriptRowKind.Step, Command = DbScriptCommand.Cast, Source = DbScriptObject.OriginalSource, Target = DbScriptObject.Buddy,
                    Buddy = Nearest(action.TargetEntry!.Value), Params = [new DbScriptParameter(DbScriptParameters.Spell, action.Spell)]
                }
            ]));
        }

        EventAiAction ToAction(AmbientAction action) => relayOf.TryGetValue(action, out var relay) ? StartRelayAction(relay)
            : action.Spell != 0 ? Cast(action.Spell, EventAiTarget.Self)
            : action.Emotes.Count == 1 ? new EventAiAction(EventAiActionType.Emote, [action.Emotes[0]])
            : new EventAiAction(EventAiActionType.RandomEmote, [.. Enumerable.Range(0, MaxRandomEmotes).Select(i => (long)action.Emotes[i % action.Emotes.Count])]);

        relays.Add(EventAi(entry, actions.Select(a => new EventAiEvent
        {
            Id = EventAiEventType.TimerOutOfCombat, Flags = EventAiEventFlags.Repeatable, Params = [a.RepeatMin, a.RepeatMax, a.RepeatMin, a.RepeatMax], Actions = [ToAction(a)]
        }).ToList()));
        return relays;
    }

    private static DbScriptBuddy Nearest(uint entry) => new(DbScriptBuddyMode.NearestByEntry, entry, SearchDistance);

    private static EventAiAction StartRelayAction(long relay) => new(EventAiActionType.StartRelayScript, [relay, (long)EventAiTarget.Self]);

    public async Task<IReadOnlyList<SniffScriptDraft>> Scene(uint mainEntry, IReadOnlyList<SceneStep> steps, SceneRepeat? repeat, SceneTrigger? trigger, List<string> notes)
    {
        var relay = await FindFreeRelay(mainEntry);
        var start = trigger != null ? await StartRelay(trigger, mainEntry, relay, notes) : new();
        notes.Add($"The source of the script is {mainEntry}, relay {relay} is free now (save or open it before the next scene of the creature is drafted). " + (start.Count > 0
            ? "The trigger starts the relay, check that it is the real one" : trigger == null && repeat != null ? "The timer of the creature starts the relay" : "Start the relay from the real trigger"));
        var texts = await SceneBroadcastTexts.Find(database, steps);
        var runs = new Dictionary<(uint, int), bool>();
        var rows = new List<DbScriptRow>();
        long time = -(trigger?.DelayMs ?? 0);
        foreach (var step in steps)
        {
            if (step.Time > time)
                rows.Add(DbScriptRow.Wait(step.Time - time));
            time = step.Time;

            // one buddy per step: the actor when it is not the source, else the target
            bool isBuddy = step.Entry != mainEntry || step.Number != 1;
            bool hasTarget = step.Kind is SceneStepKind.Cast or SceneStepKind.Turn && !step.TargetsSelf;
            var buddyEntry = isBuddy ? step.Entry : hasTarget ? step.TargetEntry : null;
            var buddy = isBuddy && step.SpawnGuid is { } guid ? new DbScriptBuddy(DbScriptBuddyMode.ByGuid, step.Entry, guid)
                : buddyEntry is { } b ? Nearest(b) : null;
            var source = isBuddy ? DbScriptObject.Buddy : DbScriptObject.OriginalSource;
            bool castsOnSelf = step.Kind == SceneStepKind.Cast && step.TargetsSelf;
            bool castsOnMain = hasTarget && isBuddy && step.TargetEntry == mainEntry;
            var target = castsOnSelf ? source : castsOnMain ? DbScriptObject.OriginalSource : buddy != null && !isBuddy ? DbScriptObject.Buddy : DbScriptObject.OriginalTarget;
            void Step(DbScriptCommand command, params (string name, double value)[] parameters) => StepOf(command, null, parameters);
            void StepOf(DbScriptCommand command, string? variant, params (string name, double value)[] parameters) => rows.Add(new DbScriptRow
            {
                Kind = DbScriptRowKind.Step, Command = command, Variant = variant, Source = source, Target = target, Buddy = buddy,
                Params = [.. parameters.Select(p => new DbScriptParameter(p.name, p.value))]
            });

            switch (step.Kind)
            {
                case SceneStepKind.Talk:
                    var hasVoice = false;
                    if (!texts.TryGetValue(step.Text ?? "", out var text))
                    {
                        rows.Add(DbScriptRow.Comment($"{step.Entry} says: {step.Text}"));
                        notes.Add($"broadcast_text has no '{step.Text}': add it and replace the comment by a Talk step");
                    }
                    else
                    {
                        var parameters = new List<(string, double)> { (DbScriptParameters.Text, text.Id) };
                        foreach (var other in step.OtherTexts ?? new())
                        {
                            if (parameters.Count < DbScriptParameters.MaxTexts && texts.TryGetValue(other, out var otherText))
                                parameters.Add((DbScriptParameters.RandomText(parameters.Count + 1), otherText.Id));
                            else
                                notes.Add($"The random text '{other}' is left out: not in broadcast_text, or more than {DbScriptParameters.MaxTexts} texts");
                        }
                        Step(DbScriptCommand.Talk, parameters.ToArray());
                        hasVoice = text.SoundEntriesId != 0 || text.Sound1 != 0 || text.Sound2 != 0;
                        if (step.Id != 0 && text.EmoteId1 == 0)
                            Step(DbScriptCommand.Emote, (DbScriptParameters.Emote, step.Id));
                    }
                    if (step.Voice != 0 && !hasVoice)
                        Step(DbScriptCommand.Sound, (DbScriptParameters.Sound, step.Voice));
                    break;
                case SceneStepKind.Emote:
                    Step(DbScriptCommand.Emote, (DbScriptParameters.Emote, step.Id));
                    break;
                case SceneStepKind.Sound:
                    Step(DbScriptCommand.Sound, (DbScriptParameters.Sound, step.Id));
                    break;
                case SceneStepKind.Cast:
                    if (isBuddy && !step.TargetsPlayer && !castsOnSelf && !castsOnMain)
                        notes.Add($"{step.Entry} casts {step.Id} on {step.TargetEntry?.ToString() ?? "something unknown"}: the draft casts it on the target of the script, fix the target");
                    Step(DbScriptCommand.Cast, (DbScriptParameters.Spell, step.Id));
                    break;
                case SceneStepKind.Move when step.Position is { } p:
                    if (!runs.TryGetValue((step.Entry, step.Number), out var running) || running != step.Runs)
                        Step(DbScriptCommand.SetRun, (DbScriptParameters.Run, step.Runs ? 1 : 0));
                    runs[(step.Entry, step.Number)] = step.Runs;
                    Step(DbScriptCommand.Move, step.Orientation is { } o
                        ? new[] { (DbScriptParameters.X, (double)p[0]), (DbScriptParameters.Y, p[1]), (DbScriptParameters.Z, p[2]), (DbScriptParameters.O, o) }
                        : new[] { (DbScriptParameters.X, (double)p[0]), (DbScriptParameters.Y, p[1]), (DbScriptParameters.Z, p[2]) });
                    break;
                case SceneStepKind.Jump when step.Position is { } p:
                    var jump = step.Jump ?? JumpSpeed.Default;
                    StepOf(DbScriptCommand.SetMovement, DbScriptParameters.JumpVariant, (DbScriptParameters.X, p[0]), (DbScriptParameters.Y, p[1]), (DbScriptParameters.Z, p[2]), (DbScriptParameters.Speed, jump.Horizontal), (DbScriptParameters.VerticalSpeed, jump.Vertical));
                    break;
                // a script which the player did not start has no player
                case SceneStepKind.Turn when castsOnMain || !isBuddy && buddy != null || step.TargetsPlayer && trigger is { Kind: not SceneTriggerKind.Spawn }:
                    Step(DbScriptCommand.Face);
                    break;
                case SceneStepKind.Turn when step.Orientation is { } facing:
                    // a move to nowhere; the target means nothing to it
                    if (!isBuddy)
                        buddy = null;
                    if (target == DbScriptObject.Buddy)
                        target = DbScriptObject.OriginalTarget;
                    Step(DbScriptCommand.Move, (DbScriptParameters.O, facing));
                    break;
                case SceneStepKind.StandState:
                    Step(DbScriptCommand.StandState, (DbScriptParameters.StandState, step.Id));
                    break;
                // the command knows which emotes are states, and 0 resets them
                case SceneStepKind.EmoteState:
                    Step(DbScriptCommand.Emote, (DbScriptParameters.Emote, step.Id));
                    break;
                case SceneStepKind.AddNpcFlags:
                case SceneStepKind.RemoveNpcFlags:
                    Step(DbScriptCommand.NpcFlags, (DbScriptParameters.NpcFlags, step.Id), (DbScriptParameters.Mode, (int)(step.Kind == SceneStepKind.AddNpcFlags ? DbScriptNpcFlagsMode.Add : DbScriptNpcFlagsMode.Remove)));
                    break;
                case SceneStepKind.Faction:
                    Step(DbScriptCommand.Faction, (DbScriptParameters.Faction, step.Id));
                    break;
                case SceneStepKind.Summon when step.Position is { } p:
                    Step(DbScriptCommand.Summon, (DbScriptParameters.Creature, step.Id), (DbScriptParameters.DespawnDelay, SummonedFor), (DbScriptParameters.X, p[0]), (DbScriptParameters.Y, p[1]), (DbScriptParameters.Z, p[2]), (DbScriptParameters.O, step.Orientation ?? 0));
                    break;
                case SceneStepKind.Despawn:
                    // the command despawns its target
                    target = source;
                    source = DbScriptObject.OriginalSource;
                    Step(DbScriptCommand.Despawn, (DbScriptParameters.DespawnDelay, 0));
                    break;
            }
        }
        var result = new List<SniffScriptDraft> { DbScript(DbScriptTable.Relay, relay, rows) };
        result.AddRange(start);
        if (trigger == null && repeat != null)
            result.Add(EventStartsRelay(mainEntry, relay, EventAiEventType.TimerOutOfCombat, EventAiEventFlags.Repeatable, [repeat.Min, repeat.Max, repeat.Min, repeat.Max]));
        return result;
    }

    private static SniffScriptDraft EventStartsRelay(uint entry, long relay, EventAiEventType id, EventAiEventFlags flags, ScriptParameters parameters) =>
        EventAi(entry, [new EventAiEvent { Id = id, Flags = flags, Params = parameters, Actions = [StartRelayAction(relay)] }]);

    private async Task<List<SniffScriptDraft>> StartRelay(SceneTrigger trigger, uint mainEntry, long relay, List<string> notes)
    {
        notes.Add($"Right before the scene: {trigger.Description}");
        // the source of these scripts is what the player used or talked to
        SniffScriptDraft Script(DbScriptTable table, long id)
        {
            var isSource = trigger.Entry == mainEntry && !trigger.IsGameObject;
            return DbScript(table, id,
            [
                new DbScriptRow
                {
                    Kind = DbScriptRowKind.Step, Command = DbScriptCommand.StartRelay, Source = isSource ? DbScriptObject.OriginalSource : DbScriptObject.Buddy,
                    Target = DbScriptObject.OriginalTarget, Buddy = isSource ? null : Nearest(mainEntry), Params = [new DbScriptParameter(DbScriptParameters.Relay, relay)]
                }
            ]);
        }

        async Task<bool> HasScript(string table, long id)
        {
            if (await FindFree(table, id) == id)
                return false;
            notes.Add($"{table} has a script {id} already: the draft would replace it, add the step to the one of dbscript_get");
            return true;
        }

        static SniffScriptDraft Update(string table, long[] key, string column, long value) => new()
        {
            Tool = ScriptTools.TableChange, Arguments = new TableUpdateDraft(table, key, new Dictionary<string, long> { [column] = value })
        };

        switch (trigger.Kind)
        {
            case SceneTriggerKind.Spawn when trigger.Entry == mainEntry:
                return [EventStartsRelay(mainEntry, relay, EventAiEventType.Spawned, EventAiEventFlags.None, [0, 0])];
            case SceneTriggerKind.UseItem when trigger.HitsMainActor:
                return [EventStartsRelay(mainEntry, relay, EventAiEventType.SpellHit, EventAiEventFlags.Repeatable, [trigger.Id, AnySchool, 0, 0])];
            case SceneTriggerKind.QuestAccept:
                await HasScript("dbscripts_on_quest_start", trigger.Id);
                return [Script(DbScriptTable.QuestStart, trigger.Id), Update("quest_template", [trigger.Id], "StartScript", trigger.Id)];
            case SceneTriggerKind.QuestReward:
                await HasScript("dbscripts_on_quest_end", trigger.Id);
                return [Script(DbScriptTable.QuestEnd, trigger.Id), Update("quest_template", [trigger.Id], "CompleteScript", trigger.Id)];
            case SceneTriggerKind.UseGameObject when trigger.Entry is { } used:
                await HasScript("dbscripts_on_go_template_use", used);
                return [Script(DbScriptTable.GoTemplateUse, used)];
            case SceneTriggerKind.GossipSelect:
                var options = await executor.ExecuteSelectSql($"SELECT `action_script_id` FROM `gossip_menu_option` WHERE `menu_id` = {trigger.Id} AND `id` = {trigger.Option}");
                foreach (var row in options)
                    if (Convert.ToInt64(options.Value(row, 0)) is not 0 and var used)
                    {
                        notes.Add($"The gossip option runs the script {used} of dbscripts_on_gossip already: the draft would replace it, add the step to the one of dbscript_get");
                        return [Script(DbScriptTable.Gossip, used)];
                    }
                var id = await FindFree("dbscripts_on_gossip", trigger.Id);
                return [Script(DbScriptTable.Gossip, id), Update("gossip_menu_option", [trigger.Id, trigger.Option], "action_script_id", id)];
            default:
                return [];
        }
    }
}
