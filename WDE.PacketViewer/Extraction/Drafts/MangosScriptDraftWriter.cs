using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Combat as EventAI, scenes as a relay dbscript.</summary>
[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-WoTLK", "CMaNGOS-TBC", "CMaNGOS-Classic")]
public class MangosScriptDraftWriter : ISniffScriptDraftWriter
{
    private const int EventInCombat = 0, EventOutOfCombat = 1, EventHealth = 2, EventAggro = 4, EventDeath = 6, EventSpellHit = 8, EventRange = 9, EventSpawned = 11,
        EventFriendlyHealth = 14, EventFriendlyMissingBuff = 16;
    private const int FlagRepeatable = 1;
    /// <summary>The event waits until the cast succeeds.</summary>
    private const int FlagCombatAction = 1024;
    private const int MaxActions = 3;
    private const int ActionEmote = 5, ActionRandomEmote = 10, ActionCast = 11, ActionStartRelay = 53, ActionSetRangedMode = 57;
    private const int ActionText = 1, ActionFlee = 25;
    private const int MaxTextsOfEvent = 3;
    /// <summary>%s attempts to run away in fear!</summary>
    private const int TextFlee = 1150;
    private const int MaxRandomEmotes = 3;
    private const int TargetSelf = 0, TargetVictim = 1, TargetRandom = 4, TargetRandomNotTop = 5, TargetInvoker = 6, TargetOfEvent = 12, TargetNone = 15;
    private const int CastTriggered = 2, CastMainSpell = 256;
    /// <summary>A caster stands there and casts its main spell, it goes into melee without mana.</summary>
    private const int RangedModeCaster = 2, RangedModeDistance = 35;
    private const int FriendDistance = 40;
    /// <summary>How many spells one query asks for.</summary>
    private const int SpellsAtOnce = 50;
    private const int MaxRandomTexts = 4;
    private const int CommandTalk = 0, CommandEmote = 1, CommandMove = 3, CommandCast = 15, CommandSound = 16, CommandDespawn = 18, CommandSetRun = 25, CommandStartRelay = 45;
    private const int CommandSummon = 10, CommandMovement = 20, CommandFaction = 22, CommandStandState = 28, CommandNpcFlags = 29, CommandFace = 36;
    private const int NpcFlagsRemove = 0, NpcFlagsAdd = 1;
    /// <summary>What most of the scripts give a summon which nothing despawns.</summary>
    private const int SummonedFor = 300000;
    private const int SearchDistance = 50;

    /// <summary>The scripts of a creature have ids from its entry * 100</summary>
    private const int RelaysOfCreature = 100;
    private const string GetTool = "dbscript_get";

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
        if (!tools.Has(GetTool))
            return false;
        try
        {
            return JsonNode.Parse(await tools.Call(GetTool, new { type = "Relay", id = relay }))?["rows"] is JsonArray { Count: > 0 };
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

    private static object[] Params(params long[] values) => values.Select((value, index) => (object)new { index, value }).ToArray();

    public async Task<IReadOnlyList<SniffScriptDraft>> Combat(uint entry, IReadOnlyList<CombatSpell> spells, IReadOnlyList<CombatLine> lines, List<string> notes)
    {
        static int ToTarget(CombatTarget target) => target switch
        {
            CombatTarget.Self => TargetSelf,
            CombatTarget.Friend => TargetOfEvent,
            CombatTarget.RandomEnemy => TargetRandom,
            CombatTarget.RandomEnemyButVictim => TargetRandomNotTop,
            _ => TargetVictim
        };
        static object Cast(CombatSpell spell) => new { id = ActionCast, @params = Params(spell.Spell, ToTarget(spell.Target), spell.CastFlags | (spell.IsMainSpell ? CastMainSpell : 0)) };

        var events = new List<object>();
        var onAggro = spells.Where(s => s.Cast == CombatCast.Aggro).Select(Cast);
        if (spells.Any(s => s.IsMainSpell))
            onAggro = onAggro.Prepend(new { id = ActionSetRangedMode, @params = Params(RangedModeCaster, RangedModeDistance) });
        foreach (var actions in onAggro.Chunk(MaxActions))
            events.Add(new { id = EventAggro, actions });
        var texts = await SceneBroadcastTexts.Find(database, lines.Select(l => l.Line));
        void Speak(CombatCast when, int id)
        {
            foreach (var line in lines.Where(l => l.When == when))
            {
                var said = (line.Line.OtherTexts ?? new()).Prepend(line.Line.Text!).ToList();
                foreach (var unknown in said.Where(t => !texts.ContainsKey(t)))
                    notes.Add($"broadcast_text has no '{unknown}': add it and then the text to the script");
                var ids = said.Where(texts.ContainsKey).Select(t => (long)texts[t].Id).ToArray();
                if (ids.Length > MaxTextsOfEvent)
                    notes.Add($"The creature says {ids.Length} texts, the draft has the {MaxTextsOfEvent} most frequent ones: an action takes no more");
                if (ids.Length > 0)
                    events.Add(new { id, chance = line.Chance, actions = new[] { new { id = ActionText, @params = Params(ids.Take(MaxTextsOfEvent).ToArray()) } } });
            }
        }
        Speak(CombatCast.Aggro, EventAggro);
        foreach (var flee in lines.Where(l => l.When == CombatCast.LowHealth))
            events.Add(new { id = EventHealth, @params = Params(flee.HealthPct, 0, 0, 0), actions = new[] { new { id = ActionFlee, @params = Params() }, new { id = ActionText, @params = Params(TextFlee) } } });
        foreach (var spell in spells)
        {
            (int id, long[] parameters)? e = spell.Cast switch
            {
                CombatCast.Timed => (EventInCombat, new long[] { spell.FirstMin, spell.FirstMax, spell.RepeatMin, spell.RepeatMax }),
                CombatCast.LowHealth => (EventHealth, new long[] { spell.HealthPct, 0, spell.RepeatMin, spell.RepeatMax }),
                CombatCast.Range => (EventRange, new long[] { spell.RangeMin, spell.RangeMax, spell.RepeatMin, spell.RepeatMax }),
                CombatCast.HurtFriend => (EventFriendlyHealth, new long[] { 100 - spell.HealthPct, FriendDistance, spell.RepeatMin, spell.RepeatMax, 1 }),
                CombatCast.FriendWithoutBuff => (EventFriendlyMissingBuff, new long[] { spell.Spell, FriendDistance, spell.RepeatMin, spell.RepeatMax }),
                _ => null
            };
            if (e is var (id, parameters))
                events.Add(new { id, flags = FlagCombatAction | (spell.RepeatMax > 0 ? FlagRepeatable : 0), @params = Params(parameters), actions = new[] { Cast(spell) } });
        }
        // the dead cast only what is triggered, and have no victim
        foreach (var onDeath in spells.Where(s => s.Cast == CombatCast.Death)
                     .Select(s => (object)new { id = ActionCast, @params = Params(s.Spell, s.Target == CombatTarget.Self ? TargetSelf : TargetInvoker, CastTriggered) }).Chunk(MaxActions))
            events.Add(new { id = EventDeath, actions = onDeath });
        Speak(CombatCast.Death, EventDeath);
        return events.Count == 0 ? Array.Empty<SniffScriptDraft>()
            : new[] { new SniffScriptDraft { Tool = "eventai_update", Arguments = new { entryOrGuid = entry, script = new { events } } } };
    }

    public async Task<ILookup<uint, CombatPrecedent>> PrecedentsOf(IReadOnlyCollection<uint> spells)
    {
        var result = new List<CombatPrecedent>();
        foreach (var some in spells.Chunk(SpellsAtOnce))
        {
            var lines = await database.FindEventAiLinesBy(some.SelectMany(spell => new[]
            {
                (IDatabaseProvider.EventAiLinePropertyType.Action1, ActionCast, 1, (long)spell),
                (IDatabaseProvider.EventAiLinePropertyType.Action2, ActionCast, 1, (long)spell),
                (IDatabaseProvider.EventAiLinePropertyType.Action3, ActionCast, 1, (long)spell)
            }).ToList());
            foreach (var line in lines.Where(l => l.CreatureIdOrGuid > 0))
                for (int i = 0; i < MaxActions; ++i)
                    if (line.GetActionType(i) == ActionCast && some.Contains((uint)line.GetActionParameter(i, 0)) && ToPrecedent(line, i) is { } cast)
                        result.Add(new CombatPrecedent((uint)line.CreatureIdOrGuid, cast));
        }
        return result.ToLookup(p => p.Cast.Spell);
    }

    private static CombatSpell? ToPrecedent(IEventAiLine line, int action)
    {
        var cast = new CombatSpell
        {
            Spell = (uint)line.GetActionParameter(action, 0), CastFlags = line.GetActionParameter(action, 2) & ~CastMainSpell,
            IsMainSpell = (line.GetActionParameter(action, 2) & CastMainSpell) != 0, Target = line.GetActionParameter(action, 1) switch
            {
                TargetSelf or TargetNone => CombatTarget.Self,
                TargetRandom => CombatTarget.RandomEnemy,
                TargetRandomNotTop => CombatTarget.RandomEnemyButVictim,
                TargetOfEvent => CombatTarget.Friend,
                _ => CombatTarget.Victim
            }
        };
        var repeats = (line.EventFlags & FlagRepeatable) != 0;
        var (repeatMin, repeatMax) = repeats ? (line.EventParam3, line.EventParam4) : (0, 0);
        return (int)line.EventType switch
        {
            EventInCombat => cast with { Cast = CombatCast.Timed, FirstMin = line.EventParam1, FirstMax = line.EventParam2, RepeatMin = repeatMin, RepeatMax = repeatMax },
            EventHealth => cast with { Cast = CombatCast.LowHealth, HealthPct = line.EventParam1, RepeatMin = repeatMin, RepeatMax = repeatMax },
            EventAggro => cast with { Cast = CombatCast.Aggro },
            EventRange => cast with { Cast = CombatCast.Range, RangeMin = line.EventParam1, RangeMax = line.EventParam2, RepeatMin = repeatMin, RepeatMax = repeatMax },
            EventFriendlyHealth => cast with { Cast = CombatCast.HurtFriend, HealthPct = line.EventParam5 != 0 ? 100 - line.EventParam1 : 0, RepeatMin = repeatMin, RepeatMax = repeatMax },
            EventFriendlyMissingBuff => cast with { Cast = CombatCast.FriendWithoutBuff, RepeatMin = repeatMin, RepeatMax = repeatMax },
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
            relays.Add(new SniffScriptDraft
            {
                Tool = "dbscript_update", Arguments = new
                {
                    type = "Relay", id = relay, rows = new[]
                    {
                        new
                        {
                            kind = "Step", command = CommandCast, source = "OriginalSource", target = "Buddy",
                            buddy = new { mode = "NearestByEntry", entry = action.TargetEntry!.Value, searchValue = SearchDistance },
                            @params = new[] { new { name = "Spell", value = action.Spell } }
                        }
                    }
                }
            });
        }

        object ToAction(AmbientAction action) => relayOf.TryGetValue(action, out var relay)
            ? new { id = ActionStartRelay, @params = Params(relay, TargetSelf) }
            : action.Spell != 0
            ? new { id = ActionCast, @params = Params(action.Spell, TargetSelf, 0) }
            : action.Emotes.Count == 1
                ? new { id = ActionEmote, @params = Params(action.Emotes[0]) }
                : new { id = ActionRandomEmote, @params = Params(Enumerable.Range(0, MaxRandomEmotes).Select(i => (long)action.Emotes[i % action.Emotes.Count]).ToArray()) };

        var events = actions.Select(a => new
        {
            id = EventOutOfCombat, flags = FlagRepeatable, @params = Params(a.RepeatMin, a.RepeatMax, a.RepeatMin, a.RepeatMax), actions = new[] { ToAction(a) }
        }).ToList();
        relays.Add(new SniffScriptDraft { Tool = "eventai_update", Arguments = new { entryOrGuid = entry, script = new { events } } });
        return relays;
    }

    public async Task<IReadOnlyList<SniffScriptDraft>> Scene(uint mainEntry, IReadOnlyList<SceneStep> steps, SceneRepeat? repeat, SceneTrigger? trigger, List<string> notes)
    {
        var relay = await FindFreeRelay(mainEntry);
        var start = trigger != null ? await StartRelay(trigger, mainEntry, relay, notes) : new();
        notes.Add($"The source of the script is {mainEntry}, relay {relay} is free now (save or open it before the next scene of the creature is drafted). " + (start.Count > 0
            ? "The trigger starts the relay, check that it is the real one" : trigger == null && repeat != null ? "The timer of the creature starts the relay" : "Start the relay from the real trigger"));
        var texts = await SceneBroadcastTexts.Find(database, steps);
        var runs = new Dictionary<(uint, int), bool>();
        var rows = new List<object>();
        long time = -(trigger?.DelayMs ?? 0);
        foreach (var step in steps)
        {
            if (step.Time > time)
                rows.Add(new { kind = "Wait", milliseconds = step.Time - time });
            time = step.Time;

            // one buddy per step: the actor when it is not the source, else the target
            bool isBuddy = step.Entry != mainEntry || step.Number != 1;
            bool hasTarget = step.Kind is SceneStepKind.Cast or SceneStepKind.Turn && !step.TargetsSelf;
            var buddyEntry = isBuddy ? step.Entry : hasTarget ? step.TargetEntry : null;
            object? buddy = isBuddy && step.SpawnGuid is { } guid ? new { mode = "ByGuid", entry = step.Entry, searchValue = (long)guid }
                : buddyEntry is { } b ? new { mode = "NearestByEntry", entry = b, searchValue = SearchDistance } : null;
            var source = isBuddy ? "Buddy" : "OriginalSource";
            bool castsOnSelf = step.Kind == SceneStepKind.Cast && step.TargetsSelf;
            bool castsOnMain = hasTarget && isBuddy && step.TargetEntry == mainEntry;
            var target = castsOnSelf ? source : castsOnMain ? "OriginalSource" : buddy != null && !isBuddy ? "Buddy" : "OriginalTarget";
            void Step(int command, params (string name, double value)[] parameters) => StepOf(command, null, parameters);
            void StepOf(int command, string? variant, params (string name, double value)[] parameters) => rows.Add(new
            {
                kind = "Step", command, variant, source, target, buddy,
                @params = parameters.Select(p => new { p.name, p.value }).ToList()
            });

            switch (step.Kind)
            {
                case SceneStepKind.Talk:
                    var hasVoice = false;
                    if (!texts.TryGetValue(step.Text ?? "", out var text))
                    {
                        rows.Add(new { kind = "Comment", text = $"{step.Entry} says: {step.Text}" });
                        notes.Add($"broadcast_text has no '{step.Text}': add it and replace the comment by a Talk step");
                    }
                    else
                    {
                        var parameters = new List<(string, double)> { ("Text", text.Id) };
                        foreach (var other in step.OtherTexts ?? new())
                        {
                            if (parameters.Count < MaxRandomTexts && texts.TryGetValue(other, out var otherText))
                                parameters.Add(($"Random text {parameters.Count + 1}", otherText.Id));
                            else
                                notes.Add($"The random text '{other}' is left out: not in broadcast_text, or more than {MaxRandomTexts} texts");
                        }
                        Step(CommandTalk, parameters.ToArray());
                        hasVoice = text.SoundEntriesId != 0 || text.Sound1 != 0 || text.Sound2 != 0;
                        if (step.Id != 0 && text.EmoteId1 == 0)
                            Step(CommandEmote, ("Emote", step.Id));
                    }
                    if (step.Voice != 0 && !hasVoice)
                        Step(CommandSound, ("Sound", step.Voice));
                    break;
                case SceneStepKind.Emote:
                    Step(CommandEmote, ("Emote", step.Id));
                    break;
                case SceneStepKind.Sound:
                    Step(CommandSound, ("Sound", step.Id));
                    break;
                case SceneStepKind.Cast:
                    if (isBuddy && !step.TargetsPlayer && !castsOnSelf && !castsOnMain)
                        notes.Add($"{step.Entry} casts {step.Id} on {step.TargetEntry?.ToString() ?? "something unknown"}: the draft casts it on the target of the script, fix the target");
                    Step(CommandCast, ("Spell", step.Id));
                    break;
                case SceneStepKind.Move when step.Position is { } p:
                    if (!runs.TryGetValue((step.Entry, step.Number), out var running) || running != step.Runs)
                        Step(CommandSetRun, ("Run", step.Runs ? 1 : 0));
                    runs[(step.Entry, step.Number)] = step.Runs;
                    Step(CommandMove, step.Orientation is { } o
                        ? new[] { ("X", (double)p[0]), ("Y", p[1]), ("Z", p[2]), ("O", o) }
                        : new[] { ("X", (double)p[0]), ("Y", p[1]), ("Z", p[2]) });
                    break;
                case SceneStepKind.Jump when step.Position is { } p:
                    var jump = step.Jump ?? JumpSpeed.Default;
                    StepOf(CommandMovement, "Movement: Jump", ("X", p[0]), ("Y", p[1]), ("Z", p[2]), ("Speed", jump.Horizontal), ("Vertical speed", jump.Vertical));
                    break;
                // a script which the player did not start has no player
                case SceneStepKind.Turn when castsOnMain || !isBuddy && buddy != null || step.TargetsPlayer && trigger is { Kind: not SceneTriggerKind.Spawn }:
                    Step(CommandFace);
                    break;
                case SceneStepKind.Turn when step.Orientation is { } facing:
                    // a move to nowhere; the target means nothing to it
                    if (!isBuddy)
                        buddy = null;
                    if (target == "Buddy")
                        target = "OriginalTarget";
                    Step(CommandMove, ("O", facing));
                    break;
                case SceneStepKind.StandState:
                    Step(CommandStandState, ("Stand state", step.Id));
                    break;
                // the command knows which emotes are states, and 0 resets them
                case SceneStepKind.EmoteState:
                    Step(CommandEmote, ("Emote", step.Id));
                    break;
                case SceneStepKind.AddNpcFlags:
                case SceneStepKind.RemoveNpcFlags:
                    Step(CommandNpcFlags, ("NPC flags", step.Id), ("Mode", step.Kind == SceneStepKind.AddNpcFlags ? NpcFlagsAdd : NpcFlagsRemove));
                    break;
                case SceneStepKind.Faction:
                    Step(CommandFaction, ("Faction", step.Id));
                    break;
                case SceneStepKind.Summon when step.Position is { } p:
                    Step(CommandSummon, ("Creature", step.Id), ("Despawn delay", SummonedFor), ("X", p[0]), ("Y", p[1]), ("Z", p[2]), ("O", step.Orientation ?? 0));
                    break;
                case SceneStepKind.Despawn:
                    // the command despawns its target
                    rows.Add(new
                    {
                        kind = "Step", command = CommandDespawn, source = "OriginalSource", target = isBuddy ? "Buddy" : "OriginalSource", buddy,
                        @params = new[] { new { name = "Despawn delay", value = 0 } }
                    });
                    break;
            }
        }
        var result = new List<SniffScriptDraft> { new() { Tool = "dbscript_update", Arguments = new { type = "Relay", id = relay, rows } } };
        result.AddRange(start);
        if (trigger == null && repeat != null)
            result.Add(EventStartsRelay(mainEntry, relay, EventOutOfCombat, FlagRepeatable, repeat.Min, repeat.Max, repeat.Min, repeat.Max));
        return result;
    }

    private static SniffScriptDraft EventStartsRelay(uint entry, long relay, int eventId, int flags, params long[] parameters) => new()
    {
        Tool = "eventai_update", Arguments = new
        {
            entryOrGuid = entry, script = new
            {
                events = new[] { new { id = eventId, flags, @params = Params(parameters), actions = new[] { new { id = ActionStartRelay, @params = Params(relay, TargetSelf) } } } }
            }
        }
    };

    private async Task<List<SniffScriptDraft>> StartRelay(SceneTrigger trigger, uint mainEntry, long relay, List<string> notes)
    {
        notes.Add($"Right before the scene: {trigger.Description}");
        // the source of these scripts is what the player used or talked to
        SniffScriptDraft Script(string type, long id)
        {
            var isSource = trigger.Entry == mainEntry && !trigger.IsGameObject;
            return new SniffScriptDraft
            {
                Tool = "dbscript_update", Arguments = new
                {
                    type, id, rows = new[]
                    {
                        new
                        {
                            kind = "Step", command = CommandStartRelay, source = isSource ? "OriginalSource" : "Buddy", target = "OriginalTarget",
                            buddy = isSource ? null : new { mode = "NearestByEntry", entry = mainEntry, searchValue = SearchDistance },
                            @params = new[] { new { name = "Relay", value = relay } }
                        }
                    }
                }
            };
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
            Tool = "table_change", Arguments = new { table, operation = "Update", key, fields = new Dictionary<string, object> { [column] = value } }
        };

        switch (trigger.Kind)
        {
            case SceneTriggerKind.Spawn when trigger.Entry == mainEntry:
                return new() { EventStartsRelay(mainEntry, relay, EventSpawned, 0, 0, 0) };
            case SceneTriggerKind.UseItem when trigger.HitsMainActor:
                return new() { EventStartsRelay(mainEntry, relay, EventSpellHit, FlagRepeatable, trigger.Id, -1, 0, 0) };
            case SceneTriggerKind.QuestAccept:
                await HasScript("dbscripts_on_quest_start", trigger.Id);
                return new() { Script("QuestStart", trigger.Id), Update("quest_template", new long[] { trigger.Id }, "StartScript", trigger.Id) };
            case SceneTriggerKind.QuestReward:
                await HasScript("dbscripts_on_quest_end", trigger.Id);
                return new() { Script("QuestEnd", trigger.Id), Update("quest_template", new long[] { trigger.Id }, "CompleteScript", trigger.Id) };
            case SceneTriggerKind.UseGameObject when trigger.Entry is { } used:
                await HasScript("dbscripts_on_go_template_use", used);
                return new() { Script("GoTemplateUse", used) };
            case SceneTriggerKind.GossipSelect:
                var options = await executor.ExecuteSelectSql($"SELECT `action_script_id` FROM `gossip_menu_option` WHERE `menu_id` = {trigger.Id} AND `id` = {trigger.Option}");
                foreach (var row in options)
                    if (Convert.ToInt64(options.Value(row, 0)) is not 0 and var used)
                    {
                        notes.Add($"The gossip option runs the script {used} of dbscripts_on_gossip already: the draft would replace it, add the step to the one of dbscript_get");
                        return new() { Script("Gossip", used) };
                    }
                var id = await FindFree("dbscripts_on_gossip", trigger.Id);
                return new() { Script("Gossip", id), Update("gossip_menu_option", new long[] { trigger.Id, trigger.Option }, "action_script_id", id) };
            default:
                return new();
        }
    }
}
