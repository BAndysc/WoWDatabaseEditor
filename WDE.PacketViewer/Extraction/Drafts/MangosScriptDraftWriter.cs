using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.CoreVersion;
using WDE.Common.Database;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Movement;
using static WDE.PacketViewer.Extraction.Drafts.MangosDrafts;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Combat as EventAI, scenes as a relay dbscript.</summary>
[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-WoTLK", "CMaNGOS-TBC", "CMaNGOS-Classic")]
public class MangosScriptDraftWriter : ISniffScriptDraftWriter
{
    /// <summary>%s attempts to run away in fear!</summary>
    private const int TextFlee = 1150;
    /// <summary>A caster stands there and casts its main spell, it goes into melee without mana.</summary>
    private const int RangedModeCaster = 2, MaxRangedDistance = 35;
    /// <summary>The creature stands so much nearer than its spell reaches: the enemy moves.</summary>
    private const int RangedDistanceSlack = 5;
    private const int FriendDistance = 40;
    /// <summary>How many spells one query asks for.</summary>
    private const int SpellsAtOnce = 50;

    private readonly IDatabaseProvider database;
    private readonly IMySqlExecutor executor;
    private readonly MangosFreeIds freeIds;
    private readonly MangosSpellLists spellLists;

    public MangosScriptDraftWriter(IDatabaseProvider database, IMySqlExecutor executor, IMcpToolCaller tools)
    {
        this.database = database;
        this.executor = executor;
        freeIds = new MangosFreeIds(executor, tools);
        spellLists = new MangosSpellLists(executor);
    }

    private async Task<MangosLines> LinesOf(IEnumerable<SceneStep> lines, MangosTemplateIds ids, List<string> notes) =>
        new(database, await SceneBroadcastTexts.Find(database, lines), freeIds, ids, notes);

    private static EventAiAction Cast(CombatSpell spell) =>
        CastSpell(spell.Spell, SpellListSpells.ToEventTarget(spell.Target), spell.CastFlags | (int)((spell.IsMainSpell ? EventAiCastFlags.MainSpell : 0) |
            (spell.NeedsNoAura ? EventAiCastFlags.AuraNotPresent : 0) | (spell.OnlyPlayers ? EventAiCastFlags.PlayerOnly : 0)));

    private static int RangedDistanceOf(CombatSpell main) => main.Reach > RangedDistanceSlack ? Math.Min(main.Reach - RangedDistanceSlack, MaxRangedDistance) : MaxRangedDistance;

    private static EventAiEventFlags FlagsOf(DungeonModes modes) => (EventAiEventFlags)modes.ToEventFlags();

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
            Id = id, Chance = spell.Chance == CombatSpell.Always ? null : spell.Chance,
            Flags = EventAiEventFlags.CombatAction | (spell.RepeatMax > 0 ? EventAiEventFlags.Repeatable : 0) | FlagsOf(spell.OnlyIn), Params = parameters,
            Actions = [Cast(spell)]
        } : null;
    }

    public bool CanWalkAhead => false;
    public bool TellsDeaths => false;
    public bool PlaysEmotesOfPartner => false;
    public bool TellsDeathsOfSummons => false;
    public bool HasEventInQuestFlags => false;

    public async Task<IReadOnlyList<SniffScriptDraft>> Combat(uint entry, IReadOnlyList<CombatSpell> spells, IReadOnlyList<CombatLine> lines, List<string> notes)
    {
        var events = new List<EventAiEvent>();
        var onAggro = spells.Where(s => s is { Cast: CombatCast.Aggro, Chance: CombatSpell.Always }).Select(s => (Modes: s.OnlyIn, Action: Cast(s)));
        if (spells.Where(s => s.IsMainSpell).ToList() is { Count: > 0 } mains)
            events.Add(new EventAiEvent { Id = EventAiEventType.Spawned, Actions = [new EventAiAction(EventAiActionType.SetRangedMode, [RangedModeCaster, mains.Min(RangedDistanceOf)])] });
        foreach (var ofModes in onAggro.GroupBy(a => a.Modes, a => a.Action))
            foreach (var actions in ofModes.Chunk(EventAiEvent.MaxActions))
                events.Add(new EventAiEvent { Id = EventAiEventType.Aggro, Flags = ofModes.Key == DungeonModes.None ? null : FlagsOf(ofModes.Key), Actions = actions });
        foreach (var sometimes in spells.Where(s => s is { Cast: CombatCast.Aggro, Chance: not CombatSpell.Always }))
            events.Add(new EventAiEvent { Id = EventAiEventType.Aggro, Chance = sometimes.Chance,
                Flags = sometimes.OnlyIn == DungeonModes.None ? null : FlagsOf(sometimes.OnlyIn), Actions = [Cast(sometimes)] });
        var texts = await LinesOf(lines.Select(l => l.Line).Concat(spells.SelectMany(s => s.Lines)), MangosTemplateIds.Fights, notes);
        async Task Speak(CombatCast when, EventAiEventType id)
        {
            foreach (var line in lines.Where(l => l.When == when))
                if (await texts.Say(line.Line, id == EventAiEventType.Aggro ? EventAiTarget.Invoker : EventAiTarget.Self) is { } action)
                {
                    events.Add(new EventAiEvent { Id = id, Chance = line.Chance, Actions = [action] });
                    if (line.After != null)
                        notes.Add("EventAI cannot wait: the draft says the line at once. A relay started by the event has the pause");
                }
        }
        foreach (var atSpawn in spells.Where(s => s.Cast == CombatCast.Spawn).Chunk(EventAiEvent.MaxActions))
            events.Add(new EventAiEvent { Id = EventAiEventType.Spawned, Actions = [.. atSpawn.Select(Cast)] });
        await Speak(CombatCast.Spawn, EventAiEventType.Spawned);
        await Speak(CombatCast.Aggro, EventAiEventType.Aggro);
        foreach (var flee in lines.Where(l => l.When == CombatCast.LowHealth))
            events.Add(new EventAiEvent
            {
                Id = EventAiEventType.Health, Params = [flee.HealthPct, 0, 0, 0], Actions = [new EventAiAction(EventAiActionType.Flee), new EventAiAction(EventAiActionType.Text, [TextFlee])]
            });
        foreach (var spell in spells)
        {
            var said = new List<EventAiAction>();
            foreach (var line in spell.Lines)
                if (said.Count < EventAiEvent.MaxActions - 1 && await texts.Say(line, EventAiTarget.Victim) is { } says)
                    said.Add(says);
            if (EventOf(spell) is { } cast)
                events.Add(said.Count > 0 ? cast with { Actions = [.. cast.Actions ?? [], .. said] } : cast);
            else if (spell.Cast == CombatCast.Aggro && said.Count > 0)
                events.Add(new EventAiEvent { Id = EventAiEventType.Aggro, Actions = said });
        }
        foreach (var chatter in lines)
            if (chatter is { When: CombatCast.Timed, Timer: { } timer } && await texts.Say(chatter.Line, EventAiTarget.Victim) is { } speaks)
            {
                var times = CombatTimes.TimesOf(timer);
                events.Add(new EventAiEvent { Id = EventAiEventType.TimerInCombat, Flags = EventAiEventFlags.Repeatable,
                    Params = [times.First.Min, times.First.Max, times.Repeat.Min, times.Repeat.Max], Actions = [speaks] });
            }
        // the dead cast only what is triggered, and have no victim
        // (an event for each: a script which has one of them already takes only the others)
        foreach (var onDeath in spells.Where(s => s.Cast == CombatCast.Death))
            events.Add(new EventAiEvent
            {
                Id = EventAiEventType.Death, Chance = onDeath.Chance == CombatSpell.Always ? null : onDeath.Chance,
                Actions = [CastSpell(onDeath.Spell, onDeath.Target == CombatTarget.Self ? EventAiTarget.Self : EventAiTarget.Invoker, (int)EventAiCastFlags.Triggered)]
            });
        await Speak(CombatCast.Death, EventAiEventType.Death);
        return events.Count == 0 ? [] : [.. texts.Templates, EventAi(entry, events)];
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
            result.AddRange(await spellLists.CastersOf(some));
        }
        return result.ToLookup(p => p.Cast.Spell);
    }

    private static CombatSpell? ToPrecedent(IEventAiLine line, int action) => ScriptedSpells.Read(new EventAiEvent
    {
        Id = (EventAiEventType)line.EventType, Flags = (EventAiEventFlags)line.EventFlags,
        Params = [line.EventParam1, line.EventParam2, line.EventParam3, line.EventParam4, line.EventParam5]
    }, new EventAiAction(EventAiActionType.Cast, [line.GetActionParameter(action, 0), line.GetActionParameter(action, 1), line.GetActionParameter(action, 2)]))
        is { } cast ? cast with { OnlyIn = DungeonModesExtensions.FromEventFlags((int)line.EventFlags) } : null;

    public async Task<IReadOnlyList<SniffScriptDraft>> Ambient(uint entry, IReadOnlyList<AmbientAction> actions, List<string> notes) =>
        await new MangosAmbientWriter(entry, freeIds, await LinesOf(actions.Select(a => a.Line).OfType<SceneStep>(), MangosTemplateIds.Ambient, notes), notes).Write(actions);

    public async Task<IReadOnlyList<SniffScriptDraft>> Scene(uint mainEntry, IReadOnlyList<SceneStep> steps, SceneRepeat? repeat, SceneTrigger? trigger, List<string> notes, IReadOnlyList<SniffScriptDraft>? before = null)
    {
        var ids = before == null ? freeIds : freeIds.Without(before);
        var relay = await ids.FindRelay(mainEntry);
        // (the event gives it to everybody who fought, the relay knows only one player)
        var credit = trigger?.Kind == SceneTriggerKind.LowHealth ? steps.FirstOrDefault(s => s.Kind == SceneStepKind.KillCredit && s.Entry == mainEntry && s.Time <= SceneBuilder.SameMomentMs) : null;
        if (credit != null)
            steps = [.. steps.Where(s => s != credit)];
        var start = trigger != null ? await new MangosSceneStart(mainEntry, trigger, relay, database, executor, ids, notes) { Credit = credit?.Id }.Write()
            : repeat == null ? []
            : [EventStartsRelay(mainEntry, relay, EventAiEventType.TimerOutOfCombat, EventAiEventFlags.Repeatable, [repeat.Min, repeat.Max, repeat.Min, repeat.Max])];
        if (start.Count == 0)
            notes.Add(DraftQuestion.Of($"what starts the scene? Nothing starts the relay {relay} in the draft: do it from the real trigger"));
        notes.Add($"The source of the script is {mainEntry}, relay {relay} is free now (save or open it before the next scene of the creature is drafted)" +
                  (start.Count == 0 ? "" : trigger != null ? ". The trigger starts the relay, check that it is the real one" : ". The timer of the creature starts the relay"));
        var lines = new MangosLines(database, await SceneBroadcastTexts.Find(database, steps), ids, MangosTemplateIds.Scenes, notes);
        var scene = await new MangosSceneWriter(mainEntry, trigger, lines, ids, notes).Write(SceneActivity.Keep(steps, canSummonActive: true), relay);
        return MangosDrafts.OneEventAiOfEach([.. lines.Templates, .. scene, .. start]);
    }

    public async Task<IReadOnlyList<SniffScriptDraft>> AtStops(uint entry, IReadOnlyList<PathWithStops> paths, List<string> notes)
    {
        var lines = await LinesOf(paths.SelectMany(p => p.Stops).SelectMany(s => s.Stop.Steps), MangosTemplateIds.Scenes, notes);
        var written = new List<(PathStop Stop, long Script)>();
        var drafts = new List<SniffScriptDraft>();
        var last = MangosFreeIds.FirstOf(entry);
        foreach (var path in paths)
            foreach (var stop in path.Stops.Where(s => s.Stop.Steps.Count > 0))
            {
                // the spawns of an entry often do the same thing at their stops
                var script = written.Find(w => w.Stop.IsSameAs(stop.Stop)).Script;
                if (script == 0)
                {
                    script = last = await freeIds.Find(DbScriptTable.CreatureMovement, last + 1);
                    written.Add((stop.Stop, script));
                    drafts.AddRange(await new MangosSceneWriter(entry, null, lines, freeIds, notes) { Table = DbScriptTable.CreatureMovement }.Write(stop.Stop.Steps, script));
                }
                drafts.AddRange(stop.Visits.Select(visit => StartAt(path.Path, visit.First, script)));
            }
        return [.. lines.Templates, .. drafts];
    }

    public SniffScriptDraft ChangePoint(SpawnPath path, uint point, PathPointChange change)
    {
        var (table, key) = RowOf(path, point);
        return SniffScriptDraft.ChangePoint(MangosMovementTables.ColumnsOf(table), key, change);
    }

    private static SniffScriptDraft StartAt(SpawnPath path, uint point, long script)
    {
        var (table, key) = RowOf(path, point);
        return SniffScriptDraft.Update(table, key, MangosMovementTables.ScriptId, script);
    }

    private static (string Table, long[] Key) RowOf(SpawnPath path, uint point) => path.Table switch
    {
        WaypointTables.MangosCreatureMovement => (MangosMovementTables.OfSpawn, [path.Id, point]),
        WaypointTables.MangosWaypointPath => (MangosMovementTables.OfFormation, [path.Id, point]),
        _ => (MangosMovementTables.OfEntry, [path.Id, MangosMovementTables.DefaultPath, point])
    };
}
