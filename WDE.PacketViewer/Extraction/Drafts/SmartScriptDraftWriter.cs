using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.Extraction.Drafts;

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityWrath", "TrinityMaster", "TrinityCata", "Azeroth")]
public class SmartScriptDraftWriter : ISniffScriptDraftWriter
{
    private const int SummonedFor = 300000;
    /// <summary>Of the flee action: it says that it runs away.</summary>
    private const int WithEmote = 1;
    private const int MaxRandomEmotes = 6;
    private const int FriendDistance = 40;
    /// <summary>How many spells one query asks for.</summary>
    private const int SpellsAtOnce = 50;

    /// <summary>The data id of the event which starts an actor.</summary>
    private const int StartData = 1;
    /// <summary>The draft of the fights can add texts of its own, both are joined later.</summary>
    private const int GroupsOfCombat = 3;
    /// <summary>The paths of a creature have ids from its entry * 100</summary>
    private const int PathsOfCreature = 100;

    private readonly IDatabaseProvider database;
    private readonly IMcpToolCaller tools;
    private readonly ISmartScriptDialect dialect;

    public SmartScriptDraftWriter(IDatabaseProvider database, IMcpToolCaller tools, ISmartScriptDialect dialect)
    {
        this.dialect = dialect;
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
        catch (McpNotFoundException) // it has no script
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

    private static SmartTarget Closest(uint entry, int yards = SceneStep.UsualSearch) => new(SmartTargetType.ClosestCreature, [entry, yards]);

    // actions like talk are done by the source and accept no target at all
    private static SmartAction Action(SmartActionType id, SmartTarget? target, ScriptParameters parameters) => new(id, parameters) { Source = Self, Target = target };

    /// <summary>The actions which only exist in the editor have no source and no target.</summary>
    private static SmartAction Meta(SmartActionType id, ScriptParameters parameters) => new(id, parameters);

    private static SniffScriptDraft Draft(uint entry, IEnumerable<SmartEvent> events, SmartScriptType type = SmartScriptType.Creature) =>
        new() { Tool = ScriptTools.SmartScriptUpdate, Arguments = new SmartScriptDraft(entry, type, new SmartScript(events.ToList())) };

    /// <summary>The texts of a creature: a line gets the group which has it already, or a new one.</summary>
    private sealed class Texts
    {
        private readonly uint entry;
        private readonly IReadOnlyList<ICreatureText> existing;
        private readonly SceneBroadcastTexts broadcastTexts;
        private readonly List<CreatureTextRow> added;
        private readonly Dictionary<string, long> newGroups = new();
        private readonly HashSet<string> addedTexts = new();
        private readonly Dictionary<long, long> nextIds = new();
        private long nextGroup;

        // the rows of the new texts go to added
        public Texts(uint entry, IReadOnlyList<ICreatureText> existing, long nextGroup, SceneBroadcastTexts broadcastTexts, List<CreatureTextRow> added, long leaveFree = 0)
        {
            this.entry = entry;
            this.existing = existing;
            this.broadcastTexts = broadcastTexts;
            this.added = added;
            this.nextGroup = Math.Max(existing.Count > 0 ? existing.Max(t => t.GroupId) + 1 : 0, nextGroup) + leaveFree;
        }

        // known = the text of the database, null = the group is new
        public long GroupOf(SceneStep line, out ICreatureText? known)
        {
            var variants = line.Lines.ToList();
            var found = known = existing.FirstOrDefault(t => variants.Any(v => IsSame(t, v.Text)));
            if (!newGroups.TryGetValue(variants[0].Text, out var group))
                group = newGroups[variants[0].Text] = found?.GroupId ?? nextGroup++;
            // the texts of a group are said at random
            if (!nextIds.TryGetValue(group, out var nextId))
                nextId = existing.Where(t => t.GroupId == group).Select(t => t.Id + 1L).DefaultIfEmpty(0).Max();
            foreach (var variant in variants)
                if (!existing.Any(t => t.GroupId == group && IsSame(t, variant.Text)) && addedTexts.Add(variant.Text))
                    added.Add(NewText(entry, group, nextId++, variant, broadcastTexts.Of(variant.Text)));
            nextIds[group] = nextId;
            return group;

            // (the text of the database can have a typo which the broadcast text does not have)
            bool IsSame(ICreatureText text, string line) => SceneText.Same(text.Text, line) || text.BroadcastTextId != 0 && broadcastTexts.Of(line)?.Id == text.BroadcastTextId;
        }
    }

    private static SniffScriptDraft InsertTexts(List<CreatureTextRow> texts, List<string> notes)
    {
        notes.Add("Add the new texts before the scripts, the scripts use their groups");
        return SniffScriptDraft.Insert(CreatureTextRow.Table, texts);
    }

    public async Task<IReadOnlyList<SniffScriptDraft>> Combat(uint entry, IReadOnlyList<CombatSpell> spells, IReadOnlyList<CombatLine> lines, List<string> notes)
    {
        var events = new List<SmartEvent>();
        var newTexts = new List<CreatureTextRow>();
        var spellLines = spells.SelectMany(s => s.Lines).ToList();
        Texts? texts = null;
        if (lines.Count > 0 || spellLines.Count > 0)
        {
            var spoken = lines.Where(l => l.Line.Text != null).ToList();
            texts = new Texts(entry, await database.GetCreatureTextsByEntryAsync(entry), (await UsedBy(entry)).nextGroup,
                await SceneBroadcastTexts.Find(database, spoken.Select(l => l.Line).Concat(spellLines)), newTexts);
            foreach (var line in spoken)
                events.Add(new SmartEvent
                {
                    Id = line.When switch { CombatCast.Death => SmartEventType.Death, CombatCast.Spawn => SmartEventType.Respawn,
                        CombatCast.Timed => SmartEventType.UpdateInCombat, _ => SmartEventType.Aggro },
                    Chance = line.Chance, Params = ParametersOf(line.Timer), Actions = [Action(SmartActionType.Talk, null, [texts.GroupOf(line.Line, out _)])]
                });
            foreach (var flee in lines.Where(l => l.When == CombatCast.LowHealth))
                events.Add(new SmartEvent
                {
                    Id = SmartEventType.Health, Flags = SmartEventFlags.NotRepeatable, Params = [0, flee.HealthPct, 0, 0], Actions = [Action(SmartActionType.FleeForAssist, null, [WithEmote])]
                });
        }
        IEnumerable<SmartAction> LinesOf(IEnumerable<CombatSpell> cast) => cast.SelectMany(s => s.Lines).Select(line => Action(SmartActionType.Talk, null, [texts!.GroupOf(line, out _)]));
        events.InsertRange(0, spells.Where(s => s.Cast == CombatCast.Aggro).GroupBy(s => (s.Chance, s.OnlyIn)).OrderByDescending(g => g.Key.Chance)
            .Select(onAggro => dialect.Only(new SmartEvent { Id = SmartEventType.Aggro, Chance = onAggro.Key.Chance == CombatSpell.Always ? null
                : onAggro.Key.Chance, Actions = [.. onAggro.Select(Cast), .. LinesOf(onAggro)] }, onAggro.Key.OnlyIn)).ToList());
        // the same event = cast together
        foreach (var together in spells.Where(s => s.Cast is not (CombatCast.Aggro or CombatCast.Death or CombatCast.Spawn))
                     .GroupBy(s => s with { Spell = s.Cast == CombatCast.FriendWithoutBuff ? s.Spell : 0, Target = default, CastFlags = 0, IsMainSpell = false,
                         NeedsNoAura = false, OnlyPlayers = false, Lines = [] }))
        {
            var spell = together.Key;
            var (id, parameters) = EventOf(spell);
            // no time to the next one means again at once
            events.Add(dialect.Only(new SmartEvent { Id = id, Chance = spell.Chance == CombatSpell.Always ? null : spell.Chance,
                Flags = spell.RepeatMax > 0 ? SmartEventFlags.None : SmartEventFlags.NotRepeatable, Params = parameters,
                Actions = [.. together.Select(Cast), .. LinesOf(together)] }, spell.OnlyIn));
        }
        if (spells.Where(s => s.Cast == CombatCast.Spawn).Select(Cast).ToList() is { Count: > 0 } atSpawn)
            events.Add(new SmartEvent { Id = SmartEventType.Respawn, Actions = atSpawn });
        // the dead cast only what is triggered, and have no victim
        foreach (var onDeath in spells.Where(s => s.Cast == CombatCast.Death).GroupBy(s => s.Chance))
            events.Add(new SmartEvent
            {
                Id = SmartEventType.Death, Chance = onDeath.Key == CombatSpell.Always ? null : onDeath.Key,
                Actions = [.. onDeath.Select(s => Action(SmartActionType.Cast, s.Target == CombatTarget.Self ? Self : new SmartTarget(SmartTargetType.Invoker),
                    [s.Spell, (long)SmartCastFlags.Triggered]))]
            });
        return newTexts.Count > 0 ? [InsertTexts(newTexts, notes), Draft(entry, events)] : [Draft(entry, events)];
    }

    private static ScriptParameters ParametersOf(LineTimer? timer)
    {
        if (timer == null)
            return default;
        var times = CombatPlanner.TimesOf(timer);
        return [times.FirstMin, times.FirstMax, times.RepeatMin, times.RepeatMax];
    }

    private (SmartEventType id, ScriptParameters parameters) EventOf(CombatSpell spell) => spell.Cast switch
    {
        CombatCast.LowHealth => (SmartEventType.Health, [0, spell.HealthPct, spell.RepeatMin, spell.RepeatMax]),
        CombatCast.Range => (SmartEventType.Range, dialect.Range(spell)),
        CombatCast.HurtFriend => (SmartEventType.FriendlyHealth, dialect.FriendlyHealth(spell)),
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
    }), [spell.Spell, spell.CastFlags | (int)((spell.IsMainSpell ? SmartCastFlags.CombatMove : 0) | (spell.NeedsNoAura ? SmartCastFlags.AuraNotPresent : 0))]);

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
        ScriptParameters e = [line.EventParam1, line.EventParam2, line.EventParam3, line.EventParam4, line.EventParam5, line.EventParam6];
        return ScriptedSpells.Read((SmartEventType)line.EventType, (SmartEventFlags)line.EventFlags, e, [line.ActionParam1, line.ActionParam2], (SmartTargetType)line.TargetType, dialect)
            is { } cast ? cast with { OnlyIn = line.Difficulties is { Count: > 0 } listed ? DungeonModesExtensions
                .FromDifficulties(listed.Select(id => (long)id)) : DungeonModesExtensions.FromEventFlags((int)line.EventFlags) } : null;
    }

    public async Task<IReadOnlyList<SniffScriptDraft>> Ambient(uint entry, IReadOnlyList<AmbientAction> actions, List<string> notes)
    {
        var newTexts = new List<CreatureTextRow>();
        var texts = actions.Any(a => a.Line != null)
            ? new Texts(entry, await database.GetCreatureTextsByEntryAsync(entry), (await UsedBy(entry)).nextGroup,
                await SceneBroadcastTexts.Find(database, actions.Select(a => a.Line).OfType<SceneStep>()), newTexts, GroupsOfCombat)
            : null;
        SmartAction ToAction(AmbientAction action) => action.Kind switch
        {
            AmbientKind.Spell => CastOn(action.Spell, action.TargetEntry),
            AmbientKind.Lines => Action(SmartActionType.Talk, null, [texts!.GroupOf(action.Line!, out _)]),
            _ => action.Emotes.Count == 1 ? Action(SmartActionType.Emote, null, [action.Emotes[0]])
                : Action(SmartActionType.RandomEmote, null, [.. action.Emotes.Take(MaxRandomEmotes)])
        };

        static SmartAction CastOn(uint spell, uint? target) => Action(SmartActionType.Cast, target is { } entry ? Closest(entry) : Self, [spell]);

        var lists = new List<SniffScriptDraft>();
        var actionOf = new Dictionary<AmbientAction, SmartAction>();
        foreach (var action in actions)
            actionOf[action] = action.OrElse.Count == 0 ? ToAction(action) : await OneOf([new AmbientSpell(action.Spell, action.TargetEntry, action.NeedsTarget), .. action.OrElse]);

        // a random action exists only for lists
        async Task<SmartAction> OneOf(IReadOnlyList<AmbientSpell> choice)
        {
            var ids = new List<long>();
            foreach (var one in choice.Take(MaxRandomLists))
            {
                var id = await FindFreeList(entry, lists.Count);
                ids.Add(id);
                lists.Add(Draft((uint)id, [new SmartEvent { Id = SmartEventType.UpdateInCombat, Params = [0, 0, 0, 0],
                    Actions = [CastOn(one.Spell, one.TargetEntry)] }], SmartScriptType.TimedActionList));
            }
            return Action(SmartActionType.CallRandomTimedActionList, null, [.. ids]);
        }

        IReadOnlyList<SmartAction> WithNext(AmbientAction action)
        {
            var list = new List<SmartAction> { Meta(SmartActionType.BeginInlineActionList, [(long)SmartActionListTimer.Always, 0]), actionOf[action] };
            var time = 0;
            foreach (var next in action.Then)
            {
                if (next.DelayMs > time)
                    list.Add(Meta(SmartActionType.After, [next.DelayMs - time, next.DelayMs - time]));
                time = next.DelayMs;
                list.Add(CastOn(next.Spell, next.TargetEntry));
            }
            return list;
        }

        SmartEvent AnswerOf(AmbientAction action, SpellAnswer answer) => new()
        {
            Id = SmartEventType.SpellHit, Params = [answer.Hit],
            Actions = answer.IsAtOnce ? [actionOf[action]]
                : [Meta(SmartActionType.BeginInlineActionList, [(long)SmartActionListTimer.Always, 0]), Meta(SmartActionType.After, [answer.After.Min, answer.After.Max]), actionOf[action]]
        };

        // the spell only tells the lists apart
        var script = Draft(entry, actions.Where(a => a.Answers == null)
            .GroupBy(a => (First: a.FirstMs, a.RepeatMin, a.RepeatMax, List: a.Then.Count > 0 ? a.Spell : 0)).Select(together => new SmartEvent
        {
            Id = SmartEventType.UpdateOutOfCombat, Params = [together.Key.First ?? together.Key.RepeatMin, together.Key.First ?? together.Key.RepeatMax,
                together.Key.RepeatMin, together.Key.RepeatMax],
            Actions = together.Key.List != 0 ? WithNext(together.Single()) : together.Select(action => actionOf[action]).ToList()
        }).Concat(from action in actions let answer = action.Answers where answer.HasValue select AnswerOf(action, answer.Value)));
        return newTexts.Count > 0 ? [InsertTexts(newTexts, notes), .. lists, script] : [.. lists, script];
    }

    /// <summary>So many lists have the action.</summary>
    private const int MaxRandomLists = 6;
    /// <summary>The numbers of the timed lists of a creature begin with its entry.</summary>
    private const int ListsOfEntry = 100;

    /// <param name="entry">of the creature</param>
    /// <param name="skip">so many free ones are taken by other drafts</param>
    private async Task<long> FindFreeList(uint entry, int skip)
    {
        var id = (long)entry * ListsOfEntry;
        while ((await database.GetScriptForAsync(0, (int)id, SmartScriptType.TimedActionList)).Count > 0 || skip-- > 0)
            id++;
        return id;
    }

    private static CreatureTextRow NewText(uint entry, long group, long id, SpokenLine line, IBroadcastText? broadcastText) => new()
    {
        Entry = entry, Group = group, Id = id, Text = line.Text, Type = line.ChatType ?? (int)CreatureTextType.Say, Language = line.Language ?? 0, Emote = line.Emote,
        Sound = line.Voice, BroadcastTextId = broadcastText?.Id ?? 0
    };

    /// <summary>Starts an actor: each of an entry has its own number.</summary>
    private static SmartAction SetData(uint entry, long signal, uint? spawnGuid = null, int yards = SceneStep.UsualSearch) =>
        new(SmartActionType.SetData, [StartData, signal]) { Source = spawnGuid is { } guid ? new SmartTarget(SmartTargetType.CreatureGuid, [guid, entry]) : Closest(entry, yards) };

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
        SceneTriggerKind.LowHealth => (SmartEventType.Health, [0, trigger.HealthPct]),
        _ => null
    };

    private const int MaxShownSpawns = 5;
    /// <summary>In points: it does not die.</summary>
    private const int LeastHealth = 1;

    private async Task NoteExistingScript(uint entry, SmartScriptType type, List<string> notes)
    {
        var lines = await database.GetScriptForAsync(entry, (int)entry, type);
        if (lines.Count > 0)
            notes.Add($"{type} {entry} has a script of {lines.Count} lines");
        if (type != SmartScriptType.Creature)
            return;
        var ofSpawns = (await database.GetSmartScriptEntriesByType(type)).Where(id => id < 0).ToHashSet();
        if (ofSpawns.Count == 0)
            return;
        var spawns = (await database.GetCreaturesByEntryAsync(entry)).Where(s => ofSpawns.Contains(-(int)s.Guid)).Select(s => s.Guid).ToList();
        if (spawns.Count > 0)
            notes.Add($"{spawns.Count} spawns of {entry} have a script of their own " +
                $"({string.Join(", ", spawns.Take(MaxShownSpawns).Select(guid => $"-{guid}"))}{(spawns.Count > MaxShownSpawns ? "..." : "")}): " +
                      "they don't run the one of the entry, so look at it (smart_script_get) and add the events there when the actor is one of them");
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
                return new SmartEvent { Id = id, Flags = trigger.Kind == SceneTriggerKind.LowHealth ? SmartEventFlags.NotRepeatable : null, Params = parameters, Actions = actions };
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
                : $". The draft can't start with it, it starts with 'data set {StartData} {signals + 1}': set it from the real trigger"));
            if (trigger.Kind == SceneTriggerKind.Spawn && hasEvent)
                notes.Add("'Just summoned' is only for summons: a creature with a row in the creature table needs 'on respawn' (11)");
        }
        else if (repeat == null)
            notes.Add($"The scene starts with 'data set {StartData} {signals + 1}': set it from the real trigger, or replace the event");
        var result = new List<SniffScriptDraft>();
        var newTexts = new List<CreatureTextRow>();
        var paths = new List<SniffScriptDraft>();
        var lastPaths = new Dictionary<uint, uint>();
        // creatures can go the same way together
        var pathOf = new List<(SceneRoute Route, bool Runs, uint Path)>();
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
                // the main actor starts the others, as soon as they are there
                var toStart = new Queue<SceneStep>(isMain ? others.Where(o => !summons.ContainsKey((o.Entry, o.Number))).OrderBy(o => o.AppearedAt ?? long.MinValue) : []);
                long time = summons.TryGetValue((entrySteps.Key, actor.Key), out var summoned) ? summoned : actor.First().AppearedAt ?? -(trigger?.DelayMs ?? 0);
                StartOthers(time);
                // the player who started the scene, not another one who stands closer
                var player = trigger switch
                {
                    { Kind: not (SceneTriggerKind.Spawn or SceneTriggerKind.LowHealth) } when isMain && MainEvent([]) != null => new SmartTarget(SmartTargetType.Invoker),
                    { Kind: SceneTriggerKind.Spawn, SummonedByPlayer: true } when isMain => new SmartTarget(SmartTargetType.OwnerOrSummoner),
                    _ => new SmartTarget(SmartTargetType.ClosestPlayer, [SceneStep.UsualSearch])
                };
                int point = 1;
                bool? runs = null;
                foreach (var step in actor)
                {
                    StartOthers(step.Time);
                    WaitUntil(step.Time);
                    switch (step.Kind)
                    {
                        case SceneStepKind.Talk:
                            var group = texts.GroupOf(step, out var known);
                            actions.Add(Action(SmartActionType.Talk, null, [group]));
                            // a new text gets the emote with it
                            if (step.Id != 0 && known is { Emote: 0 })
                                actions.Add(Action(SmartActionType.Emote, null, [step.Id]));
                            if (step.Voice != 0 && known is { Sound: not 0 and var other } && other != step.Voice)
                                notes.Add($"creature_text {entrySteps.Key} group {group} has the sound {other}, its voice in the sniff is {step.Voice} (packet {step.Packet})");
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
                                : step.TargetsSelf ? Self
                                : step.TargetEntry is { } target ? Closest(target, step.TargetSearchDistance) : new SmartTarget(SmartTargetType.Victim), [step.Id])); // (the pet of a player)
                            break;
                        case SceneStepKind.Move when step.Route is { } route:
                            var same = pathOf.FindIndex(p => p.Runs == step.Runs && p.Route.Points.SequenceEqual(route.Points));
                            var path = same != -1 ? pathOf[same].Path : lastPaths[step.Entry] = await FindFreePath(step.Entry, lastPaths.TryGetValue(step.Entry, out var lastPath) ? lastPath + 1 : 0);
                            actions.Add(dialect.StartPath(path, step.Runs) with { Source = Self });
                            runs = step.Runs;
                            if (same != -1)
                                break;
                            pathOf.Add((route, step.Runs, path));
                            paths.AddRange(dialect.DraftPath(path, route, step.Runs));
                            notes.Add($"{step.Entry} goes on a path of {route.Points.Count} points (packet {step.Packet}), " +
                                $"up to {route.Deviation:0} yd away from the straight line: the draft adds it as the path {path}{step.FacingAfterPath}");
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
                                ? Action(SmartActionType.MoveToPosition, SmartTarget.At(p[0], p[1], p[2], step.Orientation ?? 0), [point++])
                                : dialect.JumpTo(p, step.Jump ?? JumpSpeed.Default));
                            break;
                        case SceneStepKind.Turn:
                            if (step.TargetsPlayer || step is { TargetEntry: not null, TargetsSelf: false })
                                actions.Add(Action(SmartActionType.SetOrientation, step.TargetsPlayer ? player : Closest(step.TargetEntry!.Value, step.TargetSearchDistance), default));
                            else if (step.Orientation is { } facing)
                                actions.Add(Action(SmartActionType.SetOrientation, SmartTarget.At(0, 0, 0, facing), default));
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
                        case SceneStepKind.AnimKit when dialect.HasAnimKits:
                        case SceneStepKind.AnimKitState when dialect.HasAnimKits:
                            actions.Add(Action(SmartActionType.PlayAnimKit, null, [step.Id, (long)(step.Kind == SceneStepKind.AnimKit ? SmartAnimKitType.OneShot : SmartAnimKitType.Ai)]));
                            break;
                        case SceneStepKind.AnimKit or SceneStepKind.AnimKitState:
                            notes.Add(SceneNotes.NoAnimKit(step));
                            break;
                        case SceneStepKind.AddNpcFlags:
                        case SceneStepKind.RemoveNpcFlags:
                            actions.Add(Action(step.Kind == SceneStepKind.AddNpcFlags ? SmartActionType.AddNpcFlags : SmartActionType.RemoveNpcFlags, null, [step.Id]));
                            break;
                        case SceneStepKind.Faction:
                            actions.Add(Action(SmartActionType.SetFaction, null, [step.Id]));
                            break;
                        case SceneStepKind.KillCredit:
                            // the editor writes the one who gets it as the source
                            actions.Add(new SmartAction(SmartActionType.CallKilledMonster, [step.Id]) { Source = player });
                            break;
                        case SceneStepKind.Summon:
                            if (step.Position is not { } place)
                                break;
                            actions.Add(Action(SmartActionType.Summon, SmartTarget.At(place[0], place[1], place[2], step.Orientation ?? 0),
                                [step.Id, (long)SmartSummonType.TimedOrDeadDespawn, SummonedFor]));
                            if (others.FirstOrDefault(o => o.Entry == step.Id && o.Number == step.SummonedNumber) is { } appeared)
                                actions.Add(SetData(step.Id, signals + step.SummonedNumber, yards: appeared.SearchDistance));
                            break;
                        case SceneStepKind.Despawn:
                            actions.Add(Action(SmartActionType.Despawn, null, [0]));
                            break;
                    }
                }
                StartOthers(long.MaxValue);
                if (isMain && MainEvent(actions) is { } mainEvent)
                {
                    if (trigger!.Kind == SceneTriggerKind.LowHealth)
                    {
                        events.Add(new SmartEvent { Id = SmartEventType.Respawn, Actions = [Action(SmartActionType.SetInvincibilityHealth, null, [LeastHealth])] });
                        notes.Add(SceneNotes.PreventsDeath);
                    }
                    events.Add(mainEvent);
                }
                else
                    events.Add(trigger == null && repeat != null && isMain
                        ? new SmartEvent { Id = SmartEventType.UpdateOutOfCombat, Params = [repeat.Min, repeat.Max, repeat.Min, repeat.Max], Actions = actions }
                        : new SmartEvent { Id = SmartEventType.DataSet, Params = [StartData, signals + actor.Key], Actions = actions });
                continue;

                void WaitUntil(long moment)
                {
                    if (moment > time)
                        actions.Add(Meta(SmartActionType.After, [moment - time, moment - time]));
                    time = Math.Max(time, moment);
                }

                void StartOthers(long until)
                {
                    while (toStart.TryPeek(out var other) && (other.AppearedAt ?? long.MinValue) <= until)
                    {
                        toStart.Dequeue();
                        if (other.AppearedAt is { } appears)
                            WaitUntil(appears);
                        actions.Add(SetData(other.Entry, signals + other.Number, other.SpawnGuid, other.SearchDistance));
                    }
                }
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
        result.InsertRange(0, paths);
        return result;
    }

    private async Task<uint> FindFreePath(uint entry, uint from)
    {
        var path = Math.Max(from, entry * PathsOfCreature);
        while ((await dialect.PathOf(database, path)).Count > 0)
            path++;
        return path;
    }
}
