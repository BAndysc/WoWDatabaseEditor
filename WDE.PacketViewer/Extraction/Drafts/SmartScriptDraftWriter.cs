using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.Extraction.Drafts;

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityWrath")]
public class SmartScriptDraftWriter : ISniffScriptDraftWriter
{
    private const int SummonedFor = 300000;
    private const int SearchDistance = 50;
    /// <summary>Of the flee action: it says that it runs away.</summary>
    private const int WithEmote = 1;
    private const int MaxRandomEmotes = 6;
    protected const int FriendDistance = 40;
    /// <summary>How many spells one query asks for.</summary>
    private const int SpellsAtOnce = 50;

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
        if (!tools.Has(ScriptTools.SmartScriptGet))
            return (0, 0);
        SmartScript script;
        try
        {
            script = DraftJson.Read<SmartScript>(await tools.Call(ScriptTools.SmartScriptGet, new SmartScriptReference(entry, SmartScriptType.Creature)));
        }
        catch (McpToolException) // it has no script
        {
            return (0, 0);
        }
        long signal = 0, group = 0;
        foreach (var e in script.Events)
        {
            if (e.Id == SmartEventType.DataSet && e.Params[0] == StartData)
                signal = Math.Max(signal, e.Params[1]);
            foreach (var action in e.Actions ?? [])
                if (action is { Id: SmartActionType.Talk, Source: null or { Id: SmartTargetType.None or SmartTargetType.Self } })
                    group = Math.Max(group, action.Params[0] + 1);
        }
        return (signal, group);
    }

    private static readonly SmartTarget Self = new(SmartTargetType.Self);

    private static SmartTarget Closest(uint entry) => new(SmartTargetType.ClosestCreature, [entry, SearchDistance]);

    protected static SmartTarget Position(float x, float y, float z, float o) => new(SmartTargetType.Position) { X = x, Y = y, Z = z, O = o };

    // actions like talk are done by the source and accept no target at all
    protected static SmartAction Action(SmartActionType id, SmartTarget? target, ScriptParameters parameters) => new(id, parameters) { Source = Self, Target = target };

    /// <summary>The actions which only exist in the editor have no source and no target.</summary>
    private static SmartAction Meta(SmartActionType id, ScriptParameters parameters) => new(id, parameters);

    private static SniffScriptDraft Draft(uint entry, IEnumerable<SmartEvent> events, SmartScriptType type = SmartScriptType.Creature) =>
        new() { Tool = ScriptTools.SmartScriptUpdate, Arguments = new SmartScriptDraft(entry, type, new SmartScript(events.ToList())) };

    /// <summary>The target jumps, to its own coordinates.</summary>
    protected virtual SmartAction JumpTo(float[] to, JumpSpeed speed) =>
        new(SmartActionType.Jump, [Yards(speed.Horizontal), Yards(speed.Vertical)]) { Source = Self with { X = to[0], Y = to[1], Z = to[2] } };

    protected static long Yards(float value) => Math.Max(1, (long)MathF.Round(value));
    /// <summary>The parameters of the event for a hurt friend, the cores have their own.</summary>
    protected virtual ScriptParameters FriendlyHealth(CombatSpell spell) => [0, spell.HealthPct, spell.RepeatMin, spell.RepeatMax, FriendDistance];
    protected virtual (long healthPct, long repeatMin, long repeatMax) ReadFriendlyHealth(ScriptParameters e) => (e[1], e[2], e[3]);

    /// <summary>The texts of a creature: a line gets the group which has it already, or a new one.</summary>
    private sealed class Texts
    {
        private readonly uint entry;
        private readonly IReadOnlyList<ICreatureText> existing;
        private readonly Dictionary<string, IBroadcastText> broadcastTexts;
        private readonly List<CreatureTextRow> added;
        private readonly Dictionary<string, long> newGroups = new();
        private readonly HashSet<string> addedTexts = new();
        private readonly Dictionary<long, long> nextIds = new();
        private long nextGroup;

        // the rows of the new texts go to added
        public Texts(uint entry, IReadOnlyList<ICreatureText> existing, long nextGroup, Dictionary<string, IBroadcastText> broadcastTexts, List<CreatureTextRow> added)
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

    private static SniffScriptDraft InsertTexts(List<CreatureTextRow> texts, List<string> notes)
    {
        notes.Add("Add the new texts before the scripts, the scripts use their groups");
        return new SniffScriptDraft { Tool = ScriptTools.TableChange, Arguments = new CreatureTextsDraft(texts) };
    }

    public async Task<IReadOnlyList<SniffScriptDraft>> Combat(uint entry, IReadOnlyList<CombatSpell> spells, IReadOnlyList<CombatLine> lines, List<string> notes)
    {
        var events = new List<SmartEvent>();
        var onAggro = spells.Where(s => s.Cast == CombatCast.Aggro).Select(Cast).ToList();
        if (onAggro.Count > 0)
            events.Add(new SmartEvent { Id = SmartEventType.Aggro, Actions = onAggro });
        var newTexts = new List<CreatureTextRow>();
        if (lines.Count > 0)
        {
            var spoken = lines.Where(l => l.Line.Text != null).ToList();
            var texts = new Texts(entry, await database.GetCreatureTextsByEntryAsync(entry), (await UsedBy(entry)).nextGroup, await SceneBroadcastTexts.Find(database, spoken.Select(l => l.Line)), newTexts);
            foreach (var line in spoken)
                events.Add(new SmartEvent
                {
                    Id = line.When == CombatCast.Death ? SmartEventType.Death : SmartEventType.Aggro, Chance = line.Chance,
                    Actions = [Action(SmartActionType.Talk, null, [texts.GroupOf(line.Line, out _)])]
                });
            foreach (var flee in lines.Where(l => l.When == CombatCast.LowHealth))
                events.Add(new SmartEvent
                {
                    Id = SmartEventType.Health, Flags = SmartEventFlags.NotRepeatable, Params = [0, flee.HealthPct, 0, 0], Actions = [Action(SmartActionType.FleeForAssist, null, [WithEmote])]
                });
        }
        // the same event = cast together
        foreach (var together in spells.Where(s => s.Cast is not (CombatCast.Aggro or CombatCast.Death))
                     .GroupBy(s => s with { Spell = s.Cast == CombatCast.FriendWithoutBuff ? s.Spell : 0, Target = default, CastFlags = 0, IsMainSpell = false }))
        {
            var spell = together.Key;
            var (id, parameters) = EventOf(spell);
            // no time to the next one means again at once
            events.Add(new SmartEvent { Id = id, Flags = spell.RepeatMax > 0 ? SmartEventFlags.None : SmartEventFlags.NotRepeatable, Params = parameters, Actions = together.Select(Cast).ToList() });
        }
        // the dead cast only what is triggered, and have no victim
        var onDeath = spells.Where(s => s.Cast == CombatCast.Death)
            .Select(s => Action(SmartActionType.Cast, s.Target == CombatTarget.Self ? Self : new SmartTarget(SmartTargetType.Invoker), [s.Spell, (long)SmartCastFlags.Triggered])).ToList();
        if (onDeath.Count > 0)
            events.Add(new SmartEvent { Id = SmartEventType.Death, Actions = onDeath });
        return newTexts.Count > 0 ? [InsertTexts(newTexts, notes), Draft(entry, events)] : [Draft(entry, events)];
    }

    private (SmartEventType id, ScriptParameters parameters) EventOf(CombatSpell spell) => spell.Cast switch
    {
        CombatCast.LowHealth => (SmartEventType.Health, [0, spell.HealthPct, spell.RepeatMin, spell.RepeatMax]),
        CombatCast.Range => (SmartEventType.Range, [spell.RangeMin, spell.RangeMax, spell.RepeatMin, spell.RepeatMax]),
        CombatCast.HurtFriend => (SmartEventType.FriendlyHealth, FriendlyHealth(spell)),
        CombatCast.FriendWithoutBuff => (SmartEventType.FriendlyMissingBuff, [spell.Spell, FriendDistance, spell.RepeatMin, spell.RepeatMax]),
        _ => (SmartEventType.UpdateInCombat, [spell.FirstMin, spell.FirstMax, spell.RepeatMin, spell.RepeatMax])
    };

    private static SmartAction Cast(CombatSpell spell) => Action(SmartActionType.Cast, new SmartTarget(spell.Target switch
    {
        CombatTarget.Self => SmartTargetType.Self,
        CombatTarget.Friend => SmartTargetType.Invoker,
        CombatTarget.RandomEnemy => SmartTargetType.Random,
        CombatTarget.RandomEnemyButVictim => SmartTargetType.RandomNotTop,
        _ => SmartTargetType.Victim
    }), [spell.Spell, spell.CastFlags | (spell.IsMainSpell ? (int)SmartCastFlags.CombatMove : 0)]);

    public async Task<ILookup<uint, CombatPrecedent>> PrecedentsOf(IReadOnlyCollection<uint> spells)
    {
        var result = new List<CombatPrecedent>();
        foreach (var some in spells.Chunk(SpellsAtOnce))
            foreach (var line in await database.FindSmartScriptLinesBy(some.Select(spell => (IDatabaseProvider.SmartLinePropertyType.Action, (int)SmartActionType.Cast, 1, (long)spell)).ToList()))
                if (line.ScriptSourceType == (int)SmartScriptType.Creature && line.EntryOrGuid > 0 && ToPrecedent(line) is { } cast)
                    result.Add(new CombatPrecedent((uint)line.EntryOrGuid, cast));
        return result.ToLookup(p => p.Cast.Spell);
    }

    private CombatSpell? ToPrecedent(ISmartScriptLine line)
    {
        ScriptParameters e = [line.EventParam1, line.EventParam2, line.EventParam3, line.EventParam4, line.EventParam5];
        return ToCombatSpell((SmartEventType)line.EventType, (SmartEventFlags)line.EventFlags, e, [line.ActionParam1, line.ActionParam2], (SmartTargetType)line.TargetType);
    }

    /// <returns>null = no cast of a fight</returns>
    private CombatSpell? ToCombatSpell(SmartEventType id, SmartEventFlags flags, ScriptParameters e, ScriptParameters action, SmartTargetType target)
    {
        var cast = new CombatSpell
        {
            Spell = (uint)action[0], CastFlags = (int)action[1] & ~(int)SmartCastFlags.CombatMove, IsMainSpell = ((SmartCastFlags)action[1] & SmartCastFlags.CombatMove) != 0,
            Target = target switch
            {
                SmartTargetType.Self => CombatTarget.Self,
                SmartTargetType.Random => CombatTarget.RandomEnemy,
                SmartTargetType.RandomNotTop => CombatTarget.RandomEnemyButVictim,
                _ => CombatTarget.Victim
            }
        };
        (int, int) Repeat(long min, long max) => (flags & SmartEventFlags.NotRepeatable) != 0 ? (0, 0) : ((int)min, (int)max);
        var (repeatMin, repeatMax) = Repeat(e[2], e[3]);
        switch (id)
        {
            case SmartEventType.UpdateInCombat:
                return cast with { Cast = CombatCast.Timed, FirstMin = (int)e[0], FirstMax = (int)e[1], RepeatMin = repeatMin, RepeatMax = repeatMax };
            case SmartEventType.Health:
                return cast with { Cast = CombatCast.LowHealth, HealthPct = (int)e[1], RepeatMin = repeatMin, RepeatMax = repeatMax };
            case SmartEventType.Aggro:
                return cast with { Cast = CombatCast.Aggro };
            case SmartEventType.Range:
                return cast with { Cast = CombatCast.Range, RangeMin = (int)e[0], RangeMax = (int)e[1], RepeatMin = repeatMin, RepeatMax = repeatMax };
            case SmartEventType.FriendlyMissingBuff:
                return cast with { Cast = CombatCast.FriendWithoutBuff, RepeatMin = repeatMin, RepeatMax = repeatMax };
            case SmartEventType.FriendlyHealth:
                var (healthPct, min, max) = ReadFriendlyHealth(e);
                (repeatMin, repeatMax) = Repeat(min, max);
                return cast with { Cast = CombatCast.HurtFriend, HealthPct = (int)healthPct, RepeatMin = repeatMin, RepeatMax = repeatMax };
            default:
                return null;
        }
    }

    public Task<IReadOnlyList<SniffScriptDraft>> Ambient(uint entry, IReadOnlyList<AmbientAction> actions)
    {
        static SmartAction ToAction(AmbientAction action) => action.Spell != 0
            ? Action(SmartActionType.Cast, action.TargetEntry is { } target ? Closest(target) : Self, [action.Spell])
            : action.Emotes.Count == 1
                ? Action(SmartActionType.Emote, null, [action.Emotes[0]])
                : Action(SmartActionType.RandomEmote, null, [.. action.Emotes.Take(MaxRandomEmotes)]);

        return Task.FromResult<IReadOnlyList<SniffScriptDraft>>([Draft(entry, actions.GroupBy(a => (a.RepeatMin, a.RepeatMax)).Select(together => new SmartEvent
        {
            Id = SmartEventType.UpdateOutOfCombat, Params = [together.Key.RepeatMin, together.Key.RepeatMax, together.Key.RepeatMin, together.Key.RepeatMax],
            Actions = together.Select(ToAction).ToList()
        }))]);
    }

    private static CreatureTextRow NewText(uint entry, long group, long id, string text, SceneStep step, IBroadcastText? broadcastText) => new()
    {
        Entry = entry, Group = group, Id = id, Text = text, Type = step.ChatType ?? (int)CreatureTextType.Say, Language = step.Language ?? 0, Emote = step.Id,
        Sound = text == step.Text ? step.Voice : 0, BroadcastTextId = broadcastText?.Id ?? 0
    };

    /// <summary>Starts an actor: each of an entry has its own number.</summary>
    private static SmartAction SetData(uint entry, long signal, uint? spawnGuid = null) =>
        new(SmartActionType.SetData, [StartData, signal]) { Source = spawnGuid is { } guid ? new SmartTarget(SmartTargetType.CreatureGuid, [guid, entry]) : Closest(entry) };

    /// <summary>The event of the trigger, when a creature or a gameobject has one for it.</summary>
    private static (SmartEventType id, ScriptParameters parameters)? EventOf(SceneTrigger trigger) => trigger.Kind switch
    {
        SceneTriggerKind.Spawn => (SmartEventType.JustSummoned, default),
        SceneTriggerKind.QuestAccept => (SmartEventType.AcceptedQuest, [trigger.Id]),
        SceneTriggerKind.QuestReward => (SmartEventType.RewardQuest, [trigger.Id]),
        SceneTriggerKind.GossipSelect => (SmartEventType.GossipSelect, [trigger.Id, trigger.Option]),
        SceneTriggerKind.UseGameObject => (SmartEventType.GossipHello, [0]),
        SceneTriggerKind.SpellClick => (SmartEventType.SpellClick, default),
        SceneTriggerKind.UseItem when trigger.HitsMainActor => (SmartEventType.SpellHit, [trigger.Id]),
        SceneTriggerKind.AreaTrigger => (SmartEventType.AreaTrigger, [0]),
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
        SmartEvent? MainEvent(List<SmartAction> actions)
        {
            if (trigger != null && EventOf(trigger) is var (id, parameters) && (trigger.Kind == SceneTriggerKind.UseItem || trigger.Entry == mainEntry && !trigger.IsGameObject))
                return new SmartEvent { Id = id, Params = parameters, Actions = actions };
            return null;
        }

        // something else than the main actor gets the event, it starts the main actor
        SmartEvent? startsMain = null;
        if (trigger != null && MainEvent([]) == null && (trigger.Entry != null || trigger.Kind == SceneTriggerKind.AreaTrigger) &&
            trigger.Kind != SceneTriggerKind.UseItem && EventOf(trigger) is var (startId, startParameters))
            startsMain = new SmartEvent { Id = startId, Params = startParameters, Actions = [SetData(mainEntry, signals + 1)] };
        var startsInScene = startsMain != null && trigger!.Entry != null && !trigger.IsGameObject && others.Any(o => o.Entry == trigger.Entry);

        if (trigger != null)
        {
            var hasEvent = startsMain != null || MainEvent([]) != null;
            notes.Add($"Right before the scene: {trigger.Description}" + (hasEvent ? ". The draft starts with it, check that it is the real trigger"
                : ". The draft can't start with it, it starts with 'data set {StartData} {signals + 1}': set it from the real trigger"));
            if (trigger.Kind == SceneTriggerKind.Spawn && hasEvent)
                notes.Add("'Just summoned' is only for summons: a creature with a row in the creature table needs 'on respawn' (11)");
        }
        else if (repeat == null)
            notes.Add($"The scene starts with 'data set {StartData} {signals + 1}': set it from the real trigger, or replace the event");
        var result = new List<SniffScriptDraft>();
        var newTexts = new List<CreatureTextRow>();
        var broadcastTexts = await SceneBroadcastTexts.Find(database, steps);
        foreach (var entrySteps in steps.GroupBy(s => s.Entry).OrderBy(g => g.Key != mainEntry))
        {
            var texts = new Texts(entrySteps.Key, await database.GetCreatureTextsByEntryAsync(entrySteps.Key), used[entrySteps.Key].nextGroup, broadcastTexts, newTexts);
            var events = new List<SmartEvent>();
            if (startsInScene && trigger!.Entry == entrySteps.Key)
                events.Add(startsMain!);
            // the actors of one entry have one script, each has its own event
            foreach (var actor in entrySteps.GroupBy(s => s.Number).OrderBy(g => g.Key))
            {
                bool isMain = entrySteps.Key == mainEntry && actor.Key == 1;
                var actions = new List<SmartAction> { Meta(SmartActionType.BeginInlineActionList, [(long)SmartActionListTimer.Always, 0]) };
                // the main actor starts the others
                if (isMain)
                    foreach (var other in others.Where(o => !summons.ContainsKey((o.Entry, o.Number))))
                        actions.Add(SetData(other.Entry, signals + other.Number, other.SpawnGuid));
                long time = summons.TryGetValue((entrySteps.Key, actor.Key), out var summoned) ? summoned : -(trigger?.DelayMs ?? 0);
                // the player who started the scene, not another one who stands closer
                var player = isMain && trigger is { Kind: not SceneTriggerKind.Spawn } && MainEvent([]) != null
                    ? new SmartTarget(SmartTargetType.Invoker) : new SmartTarget(SmartTargetType.ClosestPlayer, [SearchDistance]);
                int point = 1;
                bool? runs = null;
                foreach (var step in actor)
                {
                    if (step.Time > time)
                        actions.Add(Meta(SmartActionType.After, [step.Time - time, step.Time - time]));
                    time = step.Time;
                    switch (step.Kind)
                    {
                        case SceneStepKind.Talk:
                            var group = texts.GroupOf(step, out var known);
                            actions.Add(Action(SmartActionType.Talk, null, [group]));
                            // a new text gets the emote with it
                            if (step.Id != 0 && known is { Emote: 0 })
                                actions.Add(Action(SmartActionType.Emote, null, [step.Id]));
                            if (step.Voice != 0 && known is { Sound: 0 })
                            {
                                // the broadcast text can have it: the core would play it twice
                                if (known.BroadcastTextId == 0)
                                    actions.Add(Action(SmartActionType.Sound, null, [step.Voice]));
                                else
                                    notes.Add($"creature_text {entrySteps.Key} group {group} has no sound, its voice is {step.Voice}");
                            }
                            break;
                        case SceneStepKind.Emote:
                            actions.Add(Action(SmartActionType.Emote, null, [step.Id]));
                            break;
                        case SceneStepKind.Sound:
                            actions.Add(Action(SmartActionType.Sound, null, [step.Id]));
                            break;
                        case SceneStepKind.Cast:
                            actions.Add(Action(SmartActionType.Cast, step.TargetsPlayer ? player
                                : step.TargetEntry is { } target && !step.TargetsSelf ? Closest(target) : Self, [step.Id]));
                            break;
                        case SceneStepKind.Move:
                        case SceneStepKind.Jump:
                            if (step.Position is not { } p)
                                break;
                            if (step.Kind == SceneStepKind.Move && runs != step.Runs)
                                actions.Add(Action(SmartActionType.SetRun, null, [step.Runs ? 1 : 0]));
                            if (step.Kind == SceneStepKind.Move)
                                runs = step.Runs;
                            actions.Add(step.Kind == SceneStepKind.Move
                                ? Action(SmartActionType.MoveToPosition, Position(p[0], p[1], p[2], step.Orientation ?? 0), [point++])
                                : JumpTo(p, step.Jump ?? JumpSpeed.Default));
                            break;
                        case SceneStepKind.Turn:
                            if (step.TargetsPlayer || step is { TargetEntry: not null, TargetsSelf: false })
                                actions.Add(Action(SmartActionType.SetOrientation, step.TargetsPlayer ? player : Closest(step.TargetEntry!.Value), default));
                            else if (step.Orientation is { } facing)
                                actions.Add(Action(SmartActionType.SetOrientation, Position(0, 0, 0, facing), default));
                            break;
                        case SceneStepKind.StandState:
                            // some cores add and remove the bits of the state
                            if (step.Previous != 0)
                                actions.Add(Action(SmartActionType.RemoveUnitBytes1, null, [step.Previous, 0]));
                            if (step.Id != 0)
                                actions.Add(Action(SmartActionType.SetUnitBytes1, null, [step.Id, 0]));
                            break;
                        case SceneStepKind.EmoteState:
                            actions.Add(Action(SmartActionType.SetEmoteState, null, [step.Id]));
                            break;
                        case SceneStepKind.AddNpcFlags:
                        case SceneStepKind.RemoveNpcFlags:
                            actions.Add(Action(step.Kind == SceneStepKind.AddNpcFlags ? SmartActionType.AddNpcFlags : SmartActionType.RemoveNpcFlags, null, [step.Id]));
                            break;
                        case SceneStepKind.Faction:
                            actions.Add(Action(SmartActionType.SetFaction, null, [step.Id]));
                            break;
                        case SceneStepKind.Summon:
                            if (step.Position is not { } place)
                                break;
                            actions.Add(Action(SmartActionType.Summon, Position(place[0], place[1], place[2], step.Orientation ?? 0), [step.Id, (long)SmartSummonType.TimedOrDeadDespawn, SummonedFor]));
                            if (others.Any(o => o.Entry == step.Id && o.Number == step.SummonedNumber))
                                actions.Add(SetData(step.Id, signals + step.SummonedNumber));
                            break;
                        case SceneStepKind.Despawn:
                            actions.Add(Action(SmartActionType.Despawn, null, [0]));
                            break;
                    }
                }
                if (isMain && MainEvent(actions) is { } mainEvent)
                    events.Add(mainEvent);
                else
                    events.Add(trigger == null && repeat != null && isMain
                        ? new SmartEvent { Id = SmartEventType.UpdateOutOfCombat, Params = [repeat.Min, repeat.Max, repeat.Min, repeat.Max], Actions = actions }
                        : new SmartEvent { Id = SmartEventType.DataSet, Params = [StartData, signals + actor.Key], Actions = actions });
            }
            result.Add(Draft(entrySteps.Key, events));
            await NoteExistingScript(entrySteps.Key, SmartScriptType.Creature, notes);
        }
        if (startsMain != null && !startsInScene)
        {
            var (type, entry) = trigger!.Kind == SceneTriggerKind.AreaTrigger ? (SmartScriptType.AreaTrigger, trigger.Id)
                : (trigger.IsGameObject ? SmartScriptType.GameObject : SmartScriptType.Creature, trigger.Entry!.Value);
            result.Add(Draft(entry, [startsMain], type));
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

    protected override SmartAction JumpTo(float[] to, JumpSpeed speed) =>
        Action(SmartActionType.Jump, Position(to[0], to[1], to[2], 0), [Yards(speed.Horizontal), Yards(speed.Height), Yards(speed.Height)]);
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityCata")]
public class CataSmartScriptDraftWriter : SmartScriptDraftWriter
{
    public CataSmartScriptDraftWriter(IDatabaseProvider database, IMcpToolCaller tools) : base(database, tools)
    {
    }

    protected override ScriptParameters FriendlyHealth(CombatSpell spell) => [0, spell.HealthPct, FriendDistance, spell.RepeatMin, spell.RepeatMax];
    protected override (long healthPct, long repeatMin, long repeatMax) ReadFriendlyHealth(ScriptParameters e) => (e[1], e[3], e[4]);
}

[AutoRegister]
[SingleInstance]
[RequiresCore("Azeroth")]
public class AzerothSmartScriptDraftWriter : SmartScriptDraftWriter
{
    public AzerothSmartScriptDraftWriter(IDatabaseProvider database, IMcpToolCaller tools) : base(database, tools)
    {
    }

    protected override ScriptParameters FriendlyHealth(CombatSpell spell) => [0, 0, spell.RepeatMin, spell.RepeatMax, spell.HealthPct, FriendDistance];
    protected override (long healthPct, long repeatMin, long repeatMax) ReadFriendlyHealth(ScriptParameters e) => (e[4], e[2], e[3]);
}
