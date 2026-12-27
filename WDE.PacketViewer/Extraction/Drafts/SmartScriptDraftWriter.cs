using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;

namespace WDE.PacketViewer.Extraction.Drafts;

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityWrath")]
public class SmartScriptDraftWriter : ISniffScriptDraftWriter
{
    private const int EventInCombat = 0, EventOutOfCombat = 1, EventHealth = 2, EventAggro = 4, EventDeath = 6, EventSpellHit = 8, EventRange = 9, EventFriendlyMissingBuff = 16, EventAcceptedQuest = 19, EventRewardQuest = 20, EventDataSet = 38,
        EventAreaTrigger = 46, EventJustSummoned = 54, EventGossipSelect = 62, EventGossipHello = 64, EventSpellClick = 73, EventFriendlyHealth = 74;
    private const int FlagNotRepeatable = 1;
    private const int ActionSetData = 45, ActionSetRun = 59;
    protected const int ActionTalk = 1, ActionSound = 4, ActionEmote = 5, ActionRandomEmote = 10, ActionCast = 11, ActionFlee = 25, ActionDespawn = 41, ActionMove = 69, ActionJump = 97;
    private const int ActionSetFaction = 2, ActionSummon = 12, ActionEmoteState = 17, ActionTurn = 66, ActionAddNpcFlags = 82, ActionRemoveNpcFlags = 83, ActionSetBytes1 = 90, ActionRemoveBytes1 = 91;
    private const int SummonTimedOrDead = 1, SummonedFor = 300000;
    // the editor's own actions: an inline timed action list and the pauses in it
    private const int ActionAfter = 9996, ActionBeginInline = 9997;
    protected const int TargetSelf = 1, TargetVictim = 2, TargetRandom = 5, TargetRandomNotTop = 6, TargetInvoker = 7, TargetPosition = 8, TargetCreatureGuid = 10, TargetClosestCreature = 19, TargetClosestPlayer = 21;
    private const int SearchDistance = 50;
    private const int MaxRandomEmotes = 6;
    private const int UpdateAlways = 2;
    private const int CastTriggered = 2, CastCombatMove = 0x40;
    protected const int FriendDistance = 40;
    /// <summary>How many spells one query asks for.</summary>
    private const int SpellsAtOnce = 50;

    private const string GetTool = "smart_script_get";
    /// <summary>The data id of the event which starts an actor.</summary>
    private const int StartData = 1;

    private readonly IDatabaseProvider database;
    private readonly IMcpToolCaller tools;

    public SmartScriptDraftWriter(IDatabaseProvider database, IMcpToolCaller tools)
    {
        this.database = database;
        this.tools = tools;
    }

    /// <summary>What the script of a creature uses already, so that a second scene gets its own signals and texts. The
    /// script which is open in the editor counts, saved or not.</summary>
    private async Task<(long lastSignal, long nextGroup)> UsedBy(uint entry)
    {
        if (!tools.Has(GetTool))
            return (0, 0);
        JsonArray? events;
        try
        {
            var json = JsonNode.Parse(await tools.Call(GetTool, new { entryOrGuid = entry, scriptType = nameof(SmartScriptType.Creature) }));
            events = (json?["script"]?["events"] ?? json?["events"]) as JsonArray;
        }
        catch (McpToolException) // it has no script
        {
            return (0, 0);
        }
        long signal = 0, group = 0;
        foreach (var e in events ?? new())
        {
            if ((int?)e!["id"] == EventDataSet && Parameter(e, 0) == StartData)
                signal = Math.Max(signal, Parameter(e, 1));
            foreach (var action in e["actions"] as JsonArray ?? new())
                if ((int?)action!["id"] == ActionTalk && (int?)action["source"]?["id"] is null or 0 or TargetSelf)
                    group = Math.Max(group, Parameter(action, 0) + 1);
        }
        return (signal, group);
    }

    // a number, or an object with the name and the value
    private static long Parameter(JsonNode line, int index) => line["params"] is JsonArray parameters && index < parameters.Count
        ? (parameters[index] is JsonObject named ? (long?)named["value"] : (long?)parameters[index]) ?? 0 : 0;

    private static object Target(int id, params long[] parameters) => new { id, @params = parameters };
    // actions like talk are done by the source and accept no target at all
    protected static object Action(int id, object? target, params long[] parameters) => target == null
        ? new { id, @params = parameters, source = Target(TargetSelf) }
        : new { id, @params = parameters, source = Target(TargetSelf), target };

    /// <summary>The actions which only exist in the editor have no source and no target.</summary>
    private static object Meta(int id, params long[] parameters) => new { id, @params = parameters };

    private static SniffScriptDraft Draft(uint entry, IEnumerable<object> events, string type = "Creature") => new()
    {
        Tool = "smart_script_update",
        Arguments = new { entryOrGuid = entry, scriptType = type, script = new { events = events.ToList() } }
    };

    /// <summary>The target jumps, to its own coordinates.</summary>
    protected virtual object JumpTo(float[] to, JumpSpeed speed) => new
    {
        id = ActionJump, @params = new[] { Yards(speed.Horizontal), Yards(speed.Vertical) }, source = new { id = TargetSelf, x = to[0], y = to[1], z = to[2] }
    };
    protected static long Yards(float value) => Math.Max(1, (long)MathF.Round(value));
    /// <summary>The parameters of the event for a hurt friend, the cores have their own.</summary>
    protected virtual long[] FriendlyHealth(CombatSpell spell) => new long[] { 0, spell.HealthPct, spell.RepeatMin, spell.RepeatMax, FriendDistance };
    protected virtual (long healthPct, long repeatMin, long repeatMax) ReadFriendlyHealth(ISmartScriptLine line) => (line.EventParam2, line.EventParam3, line.EventParam4);

    /// <summary>The texts of a creature: a line gets the group which has it already, or a new one.</summary>
    private sealed class Texts
    {
        private readonly uint entry;
        private readonly IReadOnlyList<ICreatureText> existing;
        private readonly Dictionary<string, IBroadcastText> broadcastTexts;
        private readonly List<object> added;
        private readonly Dictionary<string, long> newGroups = new();
        private readonly HashSet<string> addedTexts = new();
        private readonly Dictionary<long, long> nextIds = new();
        private long nextGroup;

        // the rows of the new texts go to added
        public Texts(uint entry, IReadOnlyList<ICreatureText> existing, long nextGroup, Dictionary<string, IBroadcastText> broadcastTexts, List<object> added)
        {
            this.entry = entry;
            this.existing = existing;
            this.broadcastTexts = broadcastTexts;
            this.added = added;
            this.nextGroup = Math.Max(existing.Count > 0 ? existing.Max(t => t.GroupId) + 1 : 0, nextGroup);
        }

        // known = the text of the database, null = the group is new
        public long GroupOf(SceneStep line, out ICreatureText? known)
        {
            var variants = (line.OtherTexts ?? new()).Prepend(line.Text ?? "").ToList();
            var found = known = existing.FirstOrDefault(t => variants.Any(v => SceneText.Same(t.Text, v)));
            if (!newGroups.TryGetValue(variants[0], out var group))
                group = newGroups[variants[0]] = found?.GroupId ?? nextGroup++;
            // the texts of a group are said at random
            if (!nextIds.TryGetValue(group, out var nextId))
                nextId = existing.Where(t => t.GroupId == group).Select(t => t.Id + 1L).DefaultIfEmpty(0).Max();
            foreach (var variant in variants)
                if (!existing.Any(t => t.GroupId == group && SceneText.Same(t.Text, variant)) && addedTexts.Add(variant))
                    added.Add(NewText(entry, group, nextId++, variant, line, broadcastTexts.GetValueOrDefault(variant)));
            nextIds[group] = nextId;
            return group;
        }
    }

    private static SniffScriptDraft InsertTexts(List<object> texts, List<string> notes)
    {
        notes.Add("Add the new texts before the scripts, the scripts use their groups");
        return new SniffScriptDraft { Tool = "table_change", Arguments = new { table = "creature_text", operation = "Insert", rows = texts } };
    }

    public async Task<IReadOnlyList<SniffScriptDraft>> Combat(uint entry, IReadOnlyList<CombatSpell> spells, IReadOnlyList<CombatLine> lines, List<string> notes)
    {
        static int ToTarget(CombatTarget target) => target switch
        {
            CombatTarget.Self => TargetSelf,
            CombatTarget.Friend => TargetInvoker,
            CombatTarget.RandomEnemy => TargetRandom,
            CombatTarget.RandomEnemyButVictim => TargetRandomNotTop,
            _ => TargetVictim
        };
        static object Cast(CombatSpell spell) => Action(ActionCast, Target(ToTarget(spell.Target)), spell.Spell, spell.CastFlags | (spell.IsMainSpell ? CastCombatMove : 0));

        var events = new List<object>();
        var onAggro = spells.Where(s => s.Cast == CombatCast.Aggro).Select(Cast).ToList();
        if (onAggro.Count > 0)
            events.Add(new { id = EventAggro, actions = onAggro });
        var newTexts = new List<object>();
        if (lines.Count > 0)
        {
            var spoken = lines.Where(l => l.Line.Text != null).ToList();
            var texts = new Texts(entry, await database.GetCreatureTextsByEntryAsync(entry), (await UsedBy(entry)).nextGroup, await SceneBroadcastTexts.Find(database, spoken.Select(l => l.Line)), newTexts);
            foreach (var line in spoken)
                events.Add(new { id = line.When == CombatCast.Death ? EventDeath : EventAggro, chance = line.Chance, actions = new[] { Action(ActionTalk, null, texts.GroupOf(line.Line, out _)) } });
            foreach (var flee in lines.Where(l => l.When == CombatCast.LowHealth))
                events.Add(new { id = EventHealth, flags = FlagNotRepeatable, @params = new long[] { 0, flee.HealthPct, 0, 0 }, actions = new[] { Action(ActionFlee, null, 1) } });
        }
        // the same event = cast together
        foreach (var together in spells.Where(s => s.Cast is not (CombatCast.Aggro or CombatCast.Death))
                     .GroupBy(s => s with { Spell = s.Cast == CombatCast.FriendWithoutBuff ? s.Spell : 0, Target = default, CastFlags = 0, IsMainSpell = false }))
        {
            var spell = together.Key;
            (int id, long[] parameters) = spell.Cast switch
            {
                CombatCast.LowHealth => (EventHealth, new long[] { 0, spell.HealthPct, spell.RepeatMin, spell.RepeatMax }),
                CombatCast.Range => (EventRange, new long[] { spell.RangeMin, spell.RangeMax, spell.RepeatMin, spell.RepeatMax }),
                CombatCast.HurtFriend => (EventFriendlyHealth, FriendlyHealth(spell)),
                CombatCast.FriendWithoutBuff => (EventFriendlyMissingBuff, new long[] { spell.Spell, FriendDistance, spell.RepeatMin, spell.RepeatMax }),
                _ => (EventInCombat, new long[] { spell.FirstMin, spell.FirstMax, spell.RepeatMin, spell.RepeatMax })
            };
            // no time to the next one means again at once
            events.Add(new { id, flags = spell.RepeatMax > 0 ? 0 : FlagNotRepeatable, @params = parameters, actions = together.Select(Cast).ToArray() });
        }
        // the dead cast only what is triggered, and have no victim
        var onDeath = spells.Where(s => s.Cast == CombatCast.Death)
            .Select(s => Action(ActionCast, Target(s.Target == CombatTarget.Self ? TargetSelf : TargetInvoker), s.Spell, CastTriggered)).ToList();
        if (onDeath.Count > 0)
            events.Add(new { id = EventDeath, actions = onDeath });
        return newTexts.Count > 0 ? new[] { InsertTexts(newTexts, notes), Draft(entry, events) } : new[] { Draft(entry, events) };
    }

    public async Task<ILookup<uint, CombatPrecedent>> PrecedentsOf(IReadOnlyCollection<uint> spells)
    {
        var result = new List<CombatPrecedent>();
        foreach (var some in spells.Chunk(SpellsAtOnce))
            foreach (var line in await database.FindSmartScriptLinesBy(some.Select(spell => (IDatabaseProvider.SmartLinePropertyType.Action, ActionCast, 1, (long)spell)).ToList()))
                if (line.ScriptSourceType == (int)SmartScriptType.Creature && line.EntryOrGuid > 0 && ToPrecedent(line) is { } cast)
                    result.Add(new CombatPrecedent((uint)line.EntryOrGuid, cast));
        return result.ToLookup(p => p.Cast.Spell);
    }

    private CombatSpell? ToPrecedent(ISmartScriptLine line)
    {
        var cast = new CombatSpell
        {
            Spell = (uint)line.ActionParam1, CastFlags = (int)line.ActionParam2 & ~CastCombatMove,
            IsMainSpell = (line.ActionParam2 & CastCombatMove) != 0, Target = line.TargetType switch
            {
                TargetSelf => CombatTarget.Self,
                TargetRandom => CombatTarget.RandomEnemy,
                TargetRandomNotTop => CombatTarget.RandomEnemyButVictim,
                _ => CombatTarget.Victim
            }
        };
        (int, int) Repeat(long min, long max) => (line.EventFlags & FlagNotRepeatable) != 0 ? (0, 0) : ((int)min, (int)max);
        var (repeatMin, repeatMax) = Repeat(line.EventParam3, line.EventParam4);
        switch (line.EventType)
        {
            case EventInCombat:
                return cast with { Cast = CombatCast.Timed, FirstMin = (int)line.EventParam1, FirstMax = (int)line.EventParam2, RepeatMin = repeatMin, RepeatMax = repeatMax };
            case EventHealth:
                return cast with { Cast = CombatCast.LowHealth, HealthPct = (int)line.EventParam2, RepeatMin = repeatMin, RepeatMax = repeatMax };
            case EventAggro:
                return cast with { Cast = CombatCast.Aggro };
            case EventRange:
                return cast with { Cast = CombatCast.Range, RangeMin = (int)line.EventParam1, RangeMax = (int)line.EventParam2, RepeatMin = repeatMin, RepeatMax = repeatMax };
            case EventFriendlyMissingBuff:
                return cast with { Cast = CombatCast.FriendWithoutBuff, RepeatMin = repeatMin, RepeatMax = repeatMax };
            case EventFriendlyHealth:
                var (healthPct, min, max) = ReadFriendlyHealth(line);
                (repeatMin, repeatMax) = Repeat(min, max);
                return cast with { Cast = CombatCast.HurtFriend, HealthPct = (int)healthPct, RepeatMin = repeatMin, RepeatMax = repeatMax };
            default:
                return null;
        }
    }

    public Task<IReadOnlyList<SniffScriptDraft>> Ambient(uint entry, IReadOnlyList<AmbientAction> actions)
    {
        object ToAction(AmbientAction action) => action.Spell != 0
            ? Action(ActionCast, action.TargetEntry is { } target ? Target(TargetClosestCreature, target, SearchDistance) : Target(TargetSelf), action.Spell)
            : action.Emotes.Count == 1
                ? Action(ActionEmote, null, action.Emotes[0])
                : Action(ActionRandomEmote, null, action.Emotes.Take(MaxRandomEmotes).Select(e => (long)e).ToArray());

        return Task.FromResult<IReadOnlyList<SniffScriptDraft>>(new[] { Draft(entry, actions.GroupBy(a => (a.RepeatMin, a.RepeatMax)).Select(together => new
        {
            id = EventOutOfCombat, @params = new long[] { together.Key.RepeatMin, together.Key.RepeatMax, together.Key.RepeatMin, together.Key.RepeatMax },
            actions = together.Select(ToAction).ToArray()
        })) });
    }

    private static object NewText(uint entry, long group, long id, string text, SceneStep step, IBroadcastText? broadcastText) => new
    {
        CreatureID = entry, GroupID = group, ID = id, Text = text, Type = step.ChatType ?? (int)CreatureTextType.Say, Language = step.Language ?? 0, Probability = 100, Emote = step.Id,
        Sound = text == step.Text ? step.Voice : 0, BroadcastTextId = broadcastText?.Id ?? 0
    };

    /// <summary>Starts an actor: each of an entry has its own number.</summary>
    private static object SetData(uint entry, long signal, uint? spawnGuid = null) => new
    {
        id = ActionSetData, @params = new long[] { StartData, signal },
        source = spawnGuid is { } guid ? Target(TargetCreatureGuid, guid, entry) : Target(TargetClosestCreature, entry, SearchDistance)
    };

    /// <summary>The event of the trigger, when a creature or a gameobject has one for it.</summary>
    private static (int id, long[] parameters)? EventOf(SceneTrigger trigger) => trigger.Kind switch
    {
        SceneTriggerKind.Spawn => (EventJustSummoned, new long[0]),
        SceneTriggerKind.QuestAccept => (EventAcceptedQuest, new long[] { trigger.Id }),
        SceneTriggerKind.QuestReward => (EventRewardQuest, new long[] { trigger.Id }),
        SceneTriggerKind.GossipSelect => (EventGossipSelect, new long[] { trigger.Id, trigger.Option }),
        SceneTriggerKind.UseGameObject => (EventGossipHello, new long[] { 0 }),
        SceneTriggerKind.SpellClick => (EventSpellClick, new long[0]),
        SceneTriggerKind.UseItem when trigger.HitsMainActor => (EventSpellHit, new long[] { trigger.Id }),
        SceneTriggerKind.AreaTrigger => (EventAreaTrigger, new long[] { 0 }),
        _ => null
    };

    private async Task NoteExistingScript(uint entry, SmartScriptType type, List<string> notes)
    {
        var lines = await database.GetScriptForAsync(entry, (int)entry, type);
        if (lines.Count > 0)
            notes.Add($"{type} {entry} has a script of {lines.Count} lines: the draft would replace it, add the events to the ones of smart_script_get");
    }

    // a script per actor: they all start at the same moment, so the pauses count from the start of the scene
    public async Task<IReadOnlyList<SniffScriptDraft>> Scene(uint mainEntry, IReadOnlyList<SceneStep> steps, SceneRepeat? repeat, SceneTrigger? trigger, List<string> notes)
    {
        // the actors of another scene of these creatures must not start with this one
        var used = new Dictionary<uint, (long lastSignal, long nextGroup)>();
        foreach (var entry in steps.Select(s => s.Entry).Append(mainEntry).Distinct())
            used[entry] = await UsedBy(entry);
        var signals = used.Values.Max(u => u.lastSignal);

        // a summon starts when it is there, the others with the main actor
        var summons = new Dictionary<(uint, int), long>();
        foreach (var step in steps)
            if (step.Kind == SceneStepKind.Summon && step.SummonedNumber != 0)
                summons.TryAdd((step.Id, step.SummonedNumber), step.Time);

        var others = steps.Where(s => s.Entry != mainEntry || s.Number != 1).DistinctBy(s => (s.Entry, s.Number)).OrderBy(s => s.Number).ToList();
        object[]? MainEvent(List<object> actions)
        {
            if (trigger != null && EventOf(trigger) is var (id, parameters) && (trigger.Kind == SceneTriggerKind.UseItem || trigger.Entry == mainEntry && !trigger.IsGameObject))
                return new object[] { new { id, @params = parameters, actions } };
            return null;
        }

        // something else than the main actor gets the event, it starts the main actor
        object? startsMain = null;
        if (trigger != null && MainEvent(new()) == null && (trigger.Entry != null || trigger.Kind == SceneTriggerKind.AreaTrigger) &&
            trigger.Kind != SceneTriggerKind.UseItem && EventOf(trigger) is var (startId, startParameters))
            startsMain = new { id = startId, @params = startParameters, actions = new[] { SetData(mainEntry, signals + 1) } };
        var startsInScene = startsMain != null && trigger!.Entry != null && !trigger.IsGameObject && others.Any(o => o.Entry == trigger.Entry);

        if (trigger != null)
        {
            var hasEvent = startsMain != null || MainEvent(new()) != null;
            notes.Add($"Right before the scene: {trigger.Description}" + (hasEvent ? ". The draft starts with it, check that it is the real trigger"
                : ". The draft can't start with it, it starts with 'data set {StartData} {signals + 1}': set it from the real trigger"));
            if (trigger.Kind == SceneTriggerKind.Spawn && hasEvent)
                notes.Add("'Just summoned' is only for summons: a creature with a row in the creature table needs 'on respawn' (11)");
        }
        else if (repeat == null)
            notes.Add($"The scene starts with 'data set {StartData} {signals + 1}': set it from the real trigger, or replace the event");
        var result = new List<SniffScriptDraft>();
        var newTexts = new List<object>();
        var broadcastTexts = await SceneBroadcastTexts.Find(database, steps);
        foreach (var entrySteps in steps.GroupBy(s => s.Entry).OrderBy(g => g.Key != mainEntry))
        {
            var texts = new Texts(entrySteps.Key, await database.GetCreatureTextsByEntryAsync(entrySteps.Key), used[entrySteps.Key].nextGroup, broadcastTexts, newTexts);
            var events = new List<object>();
            if (startsInScene && trigger!.Entry == entrySteps.Key)
                events.Add(startsMain!);
            // the actors of one entry have one script, each has its own event
            foreach (var actor in entrySteps.GroupBy(s => s.Number).OrderBy(g => g.Key))
            {
                bool isMain = entrySteps.Key == mainEntry && actor.Key == 1;
                var actions = new List<object> { Meta(ActionBeginInline, UpdateAlways, 0) };
                // the main actor starts the others
                if (isMain)
                    foreach (var other in others.Where(o => !summons.ContainsKey((o.Entry, o.Number))))
                        actions.Add(SetData(other.Entry, signals + other.Number, other.SpawnGuid));
                long time = summons.TryGetValue((entrySteps.Key, actor.Key), out var summoned) ? summoned : -(trigger?.DelayMs ?? 0);
                // the player who started the scene, not another one who stands closer
                var player = isMain && trigger is { Kind: not SceneTriggerKind.Spawn } && MainEvent(new()) != null
                    ? Target(TargetInvoker) : Target(TargetClosestPlayer, SearchDistance);
                int point = 1;
                bool? runs = null;
                foreach (var step in actor)
                {
                    if (step.Time > time)
                        actions.Add(Meta(ActionAfter, step.Time - time, step.Time - time));
                    time = step.Time;
                    switch (step.Kind)
                    {
                        case SceneStepKind.Talk:
                            var group = texts.GroupOf(step, out var known);
                            actions.Add(Action(ActionTalk, null, group));
                            // a new text gets the emote with it
                            if (step.Id != 0 && known is { Emote: 0 })
                                actions.Add(Action(ActionEmote, null, step.Id));
                            if (step.Voice != 0 && known is { Sound: 0 })
                            {
                                // the broadcast text can have it: the core would play it twice
                                if (known.BroadcastTextId == 0)
                                    actions.Add(Action(ActionSound, null, step.Voice));
                                else
                                    notes.Add($"creature_text {entrySteps.Key} group {group} has no sound, its voice is {step.Voice}");
                            }
                            break;
                        case SceneStepKind.Emote:
                            actions.Add(Action(ActionEmote, null, step.Id));
                            break;
                        case SceneStepKind.Sound:
                            actions.Add(Action(ActionSound, null, step.Id));
                            break;
                        case SceneStepKind.Cast:
                            actions.Add(Action(ActionCast, step.TargetsPlayer ? player
                                : step.TargetEntry is { } target && !step.TargetsSelf ? Target(TargetClosestCreature, target, SearchDistance)
                                : Target(TargetSelf), step.Id));
                            break;
                        case SceneStepKind.Move:
                        case SceneStepKind.Jump:
                            if (step.Position is not { } p)
                                break;
                            if (step.Kind == SceneStepKind.Move && runs != step.Runs)
                                actions.Add(Action(ActionSetRun, null, step.Runs ? 1 : 0));
                            if (step.Kind == SceneStepKind.Move)
                                runs = step.Runs;
                            var position = new { id = TargetPosition, x = p[0], y = p[1], z = p[2], o = step.Orientation ?? 0 };
                            actions.Add(step.Kind == SceneStepKind.Move ? Action(ActionMove, position, point++) : JumpTo(p, step.Jump ?? JumpSpeed.Default));
                            break;
                        case SceneStepKind.Turn:
                            if (step.TargetsPlayer || step is { TargetEntry: not null, TargetsSelf: false })
                                actions.Add(Action(ActionTurn, step.TargetsPlayer ? player : Target(TargetClosestCreature, step.TargetEntry!.Value, SearchDistance)));
                            else if (step.Orientation is { } facing)
                                actions.Add(Action(ActionTurn, new { id = TargetPosition, x = 0, y = 0, z = 0, o = facing }));
                            break;
                        case SceneStepKind.StandState:
                            // some cores add and remove the bits of the state
                            if (step.Previous != 0)
                                actions.Add(Action(ActionRemoveBytes1, null, step.Previous, 0));
                            if (step.Id != 0)
                                actions.Add(Action(ActionSetBytes1, null, step.Id, 0));
                            break;
                        case SceneStepKind.EmoteState:
                            actions.Add(Action(ActionEmoteState, null, step.Id));
                            break;
                        case SceneStepKind.AddNpcFlags:
                        case SceneStepKind.RemoveNpcFlags:
                            actions.Add(Action(step.Kind == SceneStepKind.AddNpcFlags ? ActionAddNpcFlags : ActionRemoveNpcFlags, null, step.Id));
                            break;
                        case SceneStepKind.Faction:
                            actions.Add(Action(ActionSetFaction, null, step.Id));
                            break;
                        case SceneStepKind.Summon:
                            if (step.Position is not { } place)
                                break;
                            actions.Add(Action(ActionSummon, new { id = TargetPosition, x = place[0], y = place[1], z = place[2], o = step.Orientation ?? 0 }, step.Id, SummonTimedOrDead, SummonedFor));
                            if (others.Any(o => o.Entry == step.Id && o.Number == step.SummonedNumber))
                                actions.Add(SetData(step.Id, signals + step.SummonedNumber));
                            break;
                        case SceneStepKind.Despawn:
                            actions.Add(Action(ActionDespawn, null, 0));
                            break;
                    }
                }
                if (isMain && MainEvent(actions) is { } mainEvent)
                    events.AddRange(mainEvent);
                else
                    events.Add(trigger == null && repeat != null && isMain
                        ? new { id = EventOutOfCombat, @params = new long[] { repeat.Min, repeat.Max, repeat.Min, repeat.Max }, actions }
                        : new { id = EventDataSet, @params = new long[] { StartData, signals + actor.Key }, actions });
            }
            result.Add(Draft(entrySteps.Key, events));
            await NoteExistingScript(entrySteps.Key, SmartScriptType.Creature, notes);
        }
        if (startsMain != null && !startsInScene)
        {
            var (type, entry) = trigger!.Kind == SceneTriggerKind.AreaTrigger ? (SmartScriptType.AreaTrigger, trigger.Id)
                : (trigger.IsGameObject ? SmartScriptType.GameObject : SmartScriptType.Creature, trigger.Entry!.Value);
            result.Add(Draft(entry, new[] { startsMain }, type.ToString()));
            await NoteExistingScript(entry, type, notes);
        }
        if (newTexts.Count > 0)
            result.Insert(0, InsertTexts(newTexts, notes));
        return result;
    }
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityMaster")]
public class MasterSmartScriptDraftWriter : SmartScriptDraftWriter
{
    public MasterSmartScriptDraftWriter(IDatabaseProvider database, IMcpToolCaller tools) : base(database, tools)
    {
    }

    protected override object JumpTo(float[] to, JumpSpeed speed) =>
        Action(ActionJump, new { id = TargetPosition, x = to[0], y = to[1], z = to[2], o = 0 }, Yards(speed.Horizontal), Yards(speed.Height), Yards(speed.Height));
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityCata")]
public class CataSmartScriptDraftWriter : SmartScriptDraftWriter
{
    public CataSmartScriptDraftWriter(IDatabaseProvider database, IMcpToolCaller tools) : base(database, tools)
    {
    }

    protected override long[] FriendlyHealth(CombatSpell spell) => new long[] { 0, spell.HealthPct, FriendDistance, spell.RepeatMin, spell.RepeatMax };
    protected override (long healthPct, long repeatMin, long repeatMax) ReadFriendlyHealth(ISmartScriptLine line) => (line.EventParam2, line.EventParam4, line.EventParam5);
}

[AutoRegister]
[SingleInstance]
[RequiresCore("Azeroth")]
public class AzerothSmartScriptDraftWriter : SmartScriptDraftWriter
{
    public AzerothSmartScriptDraftWriter(IDatabaseProvider database, IMcpToolCaller tools) : base(database, tools)
    {
    }

    protected override long[] FriendlyHealth(CombatSpell spell) => new long[] { 0, 0, spell.RepeatMin, spell.RepeatMax, spell.HealthPct, FriendDistance };
    protected override (long healthPct, long repeatMin, long repeatMax) ReadFriendlyHealth(ISmartScriptLine line) => (line.EventParam5, line.EventParam3, line.EventParam4);
}
