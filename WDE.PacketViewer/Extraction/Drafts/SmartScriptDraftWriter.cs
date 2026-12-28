using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Movement;
using static WDE.PacketViewer.Extraction.Drafts.SmartDrafts;

namespace WDE.PacketViewer.Extraction.Drafts;

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityWrath", "TrinityMaster", "TrinityCata", "Azeroth")]
public class SmartScriptDraftWriter : ISniffScriptDraftWriter
{
    /// <summary>Of the flee action: it says that it runs away.</summary>
    private const int WithEmote = 1;
    private const int MaxRandomEmotes = 6;
    private const int FriendDistance = 40;
    /// <summary>How many spells one query asks for.</summary>
    private const int SpellsAtOnce = 50;
    /// <summary>The draft of the fights can add texts of its own, both are joined later.</summary>
    private const int GroupsOfCombat = 3;

    private readonly IDatabaseProvider database;
    private readonly SmartScriptsInUse inUse;
    private readonly ISmartScriptDialect dialect;

    public SmartScriptDraftWriter(IDatabaseProvider database, IMcpToolCaller tools, ISmartScriptDialect dialect)
    {
        this.dialect = dialect;
        this.database = database;
        inUse = new SmartScriptsInUse(database, tools);
    }

    public async Task<IReadOnlyList<SniffScriptDraft>> Combat(uint entry, IReadOnlyList<CombatSpell> spells, IReadOnlyList<CombatLine> lines, List<string> notes)
    {
        var events = new List<SmartEvent>();
        var newTexts = new List<CreatureTextRow>();
        var spellLines = spells.SelectMany(s => s.Later is { } later ? [.. s.Lines, later.Line] : s.Lines).ToList();
        SmartCreatureTexts? texts = null;
        if (lines.Count > 0 || spellLines.Count > 0)
        {
            var spoken = lines.Where(l => l.Line.Text != null).ToList();
            texts = new SmartCreatureTexts(entry, await database.GetCreatureTextsByEntryAsync(entry), (await inUse.Of(entry)).NextGroup,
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
        IReadOnlyList<SmartAction> ActionsOf(IReadOnlyList<CombatSpell> cast) => cast.FirstOrDefault(s => s.Later != null)?.Later is { } later
            ? [Meta(SmartActionType.BeginInlineActionList, [(long)SmartActionListTimer.Always, 0]), .. cast.Select(Cast), .. LinesOf(cast),
                Meta(SmartActionType.After, [later.After.Min, later.After.Max]), Action(SmartActionType.Talk, null, [texts!.GroupOf(later.Line, out _)])]
            : [.. cast.Select(Cast), .. LinesOf(cast)];
        events.InsertRange(0, spells.Where(s => s.Cast == CombatCast.Aggro).GroupBy(s => (s.Chance, s.OnlyIn)).OrderByDescending(g => g.Key.Chance)
            .Select(onAggro => dialect.Only(new SmartEvent { Id = SmartEventType.Aggro, Chance = onAggro.Key.Chance == CombatSpell.Always ? null
                : onAggro.Key.Chance, Actions = ActionsOf([.. onAggro]) }, onAggro.Key.OnlyIn)).ToList());
        // the same event = cast together
        foreach (var together in spells.Where(s => s.Cast is not (CombatCast.Aggro or CombatCast.Death or CombatCast.Spawn))
                     .GroupBy(s => s with { Spell = s.Cast == CombatCast.FriendWithoutBuff ? s.Spell : 0, Target = default, CastFlags = 0, IsMainSpell = false,
                         NeedsNoAura = false, OnlyPlayers = false, Lines = [], Later = null }))
        {
            var spell = together.Key;
            var (id, parameters) = EventOf(spell);
            // no time to the next one means again at once
            events.Add(dialect.Only(new SmartEvent { Id = id, Chance = spell.Chance == CombatSpell.Always ? null : spell.Chance,
                Flags = spell.RepeatMax > 0 ? SmartEventFlags.None : SmartEventFlags.NotRepeatable, Params = parameters,
                Actions = ActionsOf([.. together]) }, spell.OnlyIn));
        }
        if (spells.Where(s => s.Cast == CombatCast.Spawn).Select(Cast).ToList() is { Count: > 0 } atSpawn)
            events.Add(new SmartEvent { Id = SmartEventType.Respawn, Actions = atSpawn });
        // the dead cast only what is triggered, and have no victim
        foreach (var onDeath in spells.Where(s => s.Cast == CombatCast.Death).GroupBy(s => s.Chance))
            events.Add(new SmartEvent
            {
                Id = SmartEventType.Death, Chance = onDeath.Key == CombatSpell.Always ? null : onDeath.Key,
                Actions = [.. onDeath.Select(s => Action(SmartActionType.Cast, s.OnCreature is { } creature ? Closest(creature)
                        : s.Target == CombatTarget.Self ? Self : new SmartTarget(SmartTargetType.Invoker),
                    [s.Spell, (long)SmartCastFlags.Triggered]))]
            });
        return newTexts.Count > 0 ? [SmartCreatureTexts.Insert(newTexts, notes), Draft(entry, events)] : [Draft(entry, events)];
    }

    private static ScriptParameters ParametersOf(LineTimer? timer)
    {
        if (timer == null)
            return default;
        var times = CombatTimes.TimesOf(timer);
        return [times.First.Min, times.First.Max, times.Repeat.Min, times.Repeat.Max];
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
            ? new SmartCreatureTexts(entry, await database.GetCreatureTextsByEntryAsync(entry), (await inUse.Of(entry)).NextGroup,
                await SceneBroadcastTexts.Find(database, actions.Select(a => a.Line).OfType<SceneStep>()), newTexts, GroupsOfCombat)
            : null;
        SmartAction ToAction(AmbientAction action) => action.Kind switch
        {
            AmbientKind.Spell when action.Answers is { IsOnCaster: true } => Action(SmartActionType.Cast, Invoker, [action.Spell]),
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
        return newTexts.Count > 0 ? [SmartCreatureTexts.Insert(newTexts, notes), .. lists, script] : [.. lists, script];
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


    public async Task<IReadOnlyList<SniffScriptDraft>> AtStops(uint entry, IReadOnlyList<PathWithStops> paths, List<string> notes)
    {
        var known = new List<PathPointEvent>(await PathPointEventsOf((int)entry));
        foreach (var path in paths)
            known.AddRange(await PathPointEventsOf(-(int)path.Spawn));
        var newTexts = new List<CreatureTextRow>();
        var texts = new SmartCreatureTexts(entry, await database.GetCreatureTextsByEntryAsync(entry), (await inUse.Of(entry)).NextGroup,
            await SceneBroadcastTexts.Find(database, paths.SelectMany(p => p.Stops).SelectMany(s => s.Stop.Steps)), newTexts);
        var scene = new SmartSceneContext(dialect, new SmartScenePaths(database, dialect, notes), [], 0, notes);
        var events = new List<SmartEvent>();
        foreach (var path in paths)
            foreach (var stop in path.Stops)
                foreach (var point in stop.Stop.Steps.Count > 0 ? stop.Points : [])
                    if (!known.Exists(e => e.IsAt(point, path.Path.Id)))
                        events.Add(new SmartEvent
                        {
                            Id = dialect.PathPointReached, Params = [point, path.Path.Id],
                            Actions = await new SmartActorWriter(scene, texts, ClosestPlayer, 0, new Queue<SceneStep>()).Write(stop.Stop.Steps)
                        });
        return events.Count == 0 ? [] : newTexts.Count > 0 ? [SmartCreatureTexts.Insert(newTexts, notes), Draft(entry, events)] : [Draft(entry, events)];
    }

    public SniffScriptDraft FaceAt(SpawnPath path, uint point, float orientation) => dialect.FaceAt(path.Id, point, orientation);

    /// <summary>The parameters of an event for a point of a path, 0 = any.</summary>
    private readonly record struct PathPointEvent(long Point, long Path)
    {
        public bool IsAt(uint point, uint path) => (Point == 0 || Point == point) && (Path == 0 || Path == path);
    }

    private async Task<IEnumerable<PathPointEvent>> PathPointEventsOf(int entryOrGuid) =>
        from line in await database.GetScriptForAsync((uint)System.Math.Max(entryOrGuid, 0), entryOrGuid, SmartScriptType.Creature)
        where line.EventType == (int)dialect.PathPointReached
        select new PathPointEvent(line.EventParam1, line.EventParam2);

    private static readonly SmartTarget ClosestPlayer = new(SmartTargetType.ClosestPlayer, [SceneStep.UsualSearch]);

    public Task<IReadOnlyList<SniffScriptDraft>> Scene(uint mainEntry, IReadOnlyList<SceneStep> steps, SceneRepeat? repeat, SceneTrigger? trigger, List<string> notes) =>
        new SmartSceneWriter(mainEntry, dialect.KeepsWalkersActive ? SceneActivity.Keep(steps, canSummonActive: false) : steps, trigger, repeat, database, inUse, dialect, notes).Write();
}
