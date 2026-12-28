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
    private const int MaxTextsOfEvent = 3;
    /// <summary>%s attempts to run away in fear!</summary>
    private const int TextFlee = 1150;
    private const int MaxRandomEmotes = 3;
    /// <summary>A caster stands there and casts its main spell, it goes into melee without mana.</summary>
    private const int RangedModeCaster = 2, RangedModeDistance = 35;
    private const int FriendDistance = 40;
    /// <summary>How many spells one query asks for.</summary>
    private const int SpellsAtOnce = 50;
    private const int AnySchool = -1;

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

    private static EventAiAction Cast(uint spell, EventAiTarget target, int flags = 0) => new(EventAiActionType.Cast, [spell, (long)target, flags]);

    private static EventAiAction Cast(CombatSpell spell) =>
        Cast(spell.Spell, SpellListSpells.ToEventTarget(spell.Target), spell.CastFlags | (int)((spell.IsMainSpell ? EventAiCastFlags.MainSpell : 0) |
            (spell.NeedsNoAura ? EventAiCastFlags.AuraNotPresent : 0) | (spell.OnlyPlayers ? EventAiCastFlags.PlayerOnly : 0)));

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

    public async Task<IReadOnlyList<SniffScriptDraft>> Combat(uint entry, IReadOnlyList<CombatSpell> spells, IReadOnlyList<CombatLine> lines, List<string> notes)
    {
        var events = new List<EventAiEvent>();
        var onAggro = spells.Where(s => s is { Cast: CombatCast.Aggro, Chance: CombatSpell.Always }).Select(s => (Modes: s.OnlyIn, Action: Cast(s)));
        if (spells.Any(s => s.IsMainSpell))
            events.Add(new EventAiEvent { Id = EventAiEventType.Spawned, Actions = [new EventAiAction(EventAiActionType.SetRangedMode, [RangedModeCaster, RangedModeDistance])] });
        foreach (var ofModes in onAggro.GroupBy(a => a.Modes, a => a.Action))
            foreach (var actions in ofModes.Chunk(EventAiEvent.MaxActions))
                events.Add(new EventAiEvent { Id = EventAiEventType.Aggro, Flags = ofModes.Key == DungeonModes.None ? null : FlagsOf(ofModes.Key), Actions = actions });
        foreach (var sometimes in spells.Where(s => s is { Cast: CombatCast.Aggro, Chance: not CombatSpell.Always }))
            events.Add(new EventAiEvent { Id = EventAiEventType.Aggro, Chance = sometimes.Chance,
                Flags = sometimes.OnlyIn == DungeonModes.None ? null : FlagsOf(sometimes.OnlyIn), Actions = [Cast(sometimes)] });
        var texts = await SceneBroadcastTexts.Find(database, lines.Select(l => l.Line).Concat(spells.SelectMany(s => s.Lines)));
        void Speak(CombatCast when, EventAiEventType id)
        {
            foreach (var line in lines.Where(l => l.When == when))
                if (Say(line.Line, texts, notes) is { } action)
                    events.Add(new EventAiEvent { Id = id, Chance = line.Chance, Actions = [action] });
        }
        foreach (var atSpawn in spells.Where(s => s.Cast == CombatCast.Spawn).Chunk(EventAiEvent.MaxActions))
            events.Add(new EventAiEvent { Id = EventAiEventType.Spawned, Actions = [.. atSpawn.Select(Cast)] });
        Speak(CombatCast.Spawn, EventAiEventType.Spawned);
        Speak(CombatCast.Aggro, EventAiEventType.Aggro);
        foreach (var flee in lines.Where(l => l.When == CombatCast.LowHealth))
            events.Add(new EventAiEvent
            {
                Id = EventAiEventType.Health, Params = [flee.HealthPct, 0, 0, 0], Actions = [new EventAiAction(EventAiActionType.Flee), new EventAiAction(EventAiActionType.Text, [TextFlee])]
            });
        foreach (var spell in spells)
        {
            var said = spell.Lines.Select(line => Say(line, texts, notes)).OfType<EventAiAction>().Take(EventAiEvent.MaxActions - 1).ToList();
            if (EventOf(spell) is { } cast)
                events.Add(said.Count > 0 ? cast with { Actions = [.. cast.Actions ?? [], .. said] } : cast);
            else if (spell.Cast == CombatCast.Aggro && said.Count > 0)
                events.Add(new EventAiEvent { Id = EventAiEventType.Aggro, Actions = said });
        }
        foreach (var chatter in lines)
            if (chatter is { When: CombatCast.Timed, Timer: { } timer } && Say(chatter.Line, texts, notes) is { } speaks)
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
                Actions = [Cast(onDeath.Spell, onDeath.Target == CombatTarget.Self ? EventAiTarget.Self : EventAiTarget.Invoker, (int)EventAiCastFlags.Triggered)]
            });
        Speak(CombatCast.Death, EventAiEventType.Death);
        return events.Count == 0 ? [] : [EventAi(entry, events)];
    }

    /// <returns>null = the database knows none of the texts</returns>
    private static EventAiAction? Say(SceneStep line, SceneBroadcastTexts texts, List<string> notes)
    {
        var said = line.Texts.ToList();
        foreach (var unknown in said.Where(t => texts.Of(t) == null))
            notes.Add($"broadcast_text has no '{unknown}': add it and then the text to the script");
        foreach (var known in said)
            if (texts.Of(known) is { } text)
                NoteOtherChatType(known, line.ChatType, text, notes);
        long[] ids = [.. said.Select(texts.Of).OfType<IBroadcastText>().Select(t => (long)t.Id)];
        if (ids.Length > MaxTextsOfEvent)
            notes.Add($"The creature says {ids.Length} texts, the draft has the {MaxTextsOfEvent} most frequent ones: an action takes no more");
        return ids.Length > 0 ? new EventAiAction(EventAiActionType.Text, [.. ids.Take(MaxTextsOfEvent)]) : null;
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

    // EventAI finds no creature by its entry: the spell finds its target (spell_script_target), or a relay does
    private const long NoRelay = -1;

    public async Task<IReadOnlyList<SniffScriptDraft>> Ambient(uint entry, IReadOnlyList<AmbientAction> actions, List<string> notes)
    {
        var relays = new List<SniffScriptDraft>();
        var relayOf = new Dictionary<AmbientAction, long>();
        long lastRelay = NoRelay;
        static DbScriptRow CastRow(uint spell, uint? target) => new()
        {
            Kind = DbScriptRowKind.Step, Command = DbScriptCommand.Cast, Source = DbScriptObject.OriginalSource, Target = target.HasValue ? DbScriptObject.Buddy : DbScriptObject.OriginalSource,
            Buddy = target is { } buddy ? Nearest(buddy) : null, Params = [new DbScriptParameter(DbScriptParameters.Spell, spell)]
        };
        async Task<EventAiAction> CastOn(AmbientSpell spell)
        {
            if (spell is not { NeedsTarget: true, TargetEntry: not null })
                return Cast(spell.Spell, EventAiTarget.Self);
            var relay = await freeIds.FindRelay(entry, lastRelay + 1);
            lastRelay = relay;
            relays.Add(DbScript(DbScriptTable.Relay, relay, [CastRow(spell.Spell, spell.TargetEntry)]));
            return StartRelayAction(relay);
        }
        foreach (var action in actions.Where(a => a.OrElse.Count == 0 && a is { Kind: AmbientKind.Spell, NeedsTarget: true, TargetEntry: not null }
            or { Kind: AmbientKind.Spell, Then.Count: > 0 } or { Answers: { IsAtOnce: false } }))
        {
            var relay = relayOf[action] = lastRelay = await freeIds.FindRelay(entry, lastRelay + 1);
            var rows = new List<DbScriptRow> { CastRow(action.Spell, action.NeedsTarget ? action.TargetEntry : null) };
            // the pauses of these scripts are not random
            if (action.Answers is { IsAtOnce: false, After: var after })
                rows.Insert(0, DbScriptRow.Wait((after.Min + after.Max) / 2));
            var time = 0;
            foreach (var next in action.Then)
            {
                if (next.DelayMs > time)
                    rows.Add(DbScriptRow.Wait(next.DelayMs - time));
                time = next.DelayMs;
                rows.Add(CastRow(next.Spell, next.NeedsTarget ? next.TargetEntry : null));
            }
            relays.Add(DbScript(DbScriptTable.Relay, relay, rows));
        }

        var texts = await SceneBroadcastTexts.Find(database, actions.Select(a => a.Line).OfType<SceneStep>());
        EventAiAction? ToAction(AmbientAction action) => action.Kind switch
        {
            AmbientKind.Spell => relayOf.TryGetValue(action, out var relay) ? StartRelayAction(relay) : Cast(action.Spell, action.Answers is { IsOnCaster: true } ? EventAiTarget.Invoker : EventAiTarget.Self),
            AmbientKind.Lines => Say(action.Line!, texts, notes),
            _ => action.Emotes.Count == 1 ? new EventAiAction(EventAiActionType.Emote, [action.Emotes[0]])
                : new EventAiAction(EventAiActionType.RandomEmote, [.. Enumerable.Range(0, MaxRandomEmotes).Select(i => (long)action.Emotes[i % action.Emotes.Count])])
        };

        var events = new List<EventAiEvent>();
        foreach (var action in actions)
        {
            var does = new List<EventAiAction>();
            if (action.OrElse.Count == 0)
            {
                if (ToAction(action) is { } only)
                    does.Add(only);
            }
            else
                foreach (var one in action.OrElse.Prepend(new AmbientSpell(action.Spell, action.TargetEntry, action.NeedsTarget)).Take(EventAiEvent.MaxActions))
                    does.Add(await CastOn(one));
            if (does.Count > 0 && action.Answers is { Hit: var hit })
                events.Add(new EventAiEvent { Id = EventAiEventType.SpellHit, Flags = EventAiEventFlags.Repeatable, Params = [hit, AnySchool, 0, 0], Actions = does });
            else if (does.Count > 0)
                events.Add(new EventAiEvent
                {
                    Id = EventAiEventType.TimerOutOfCombat, Flags = EventAiEventFlags.Repeatable | (does.Count > 1 ? EventAiEventFlags.RandomAction : 0),
                    Params = [action.FirstMs ?? action.RepeatMin, action.FirstMs ?? action.RepeatMax, action.RepeatMin, action.RepeatMax], Actions = does
                });
        }
        if (events.Count > 0)
            relays.Add(EventAi(entry, events));
        return relays;
    }

    public async Task<IReadOnlyList<SniffScriptDraft>> Scene(uint mainEntry, IReadOnlyList<SceneStep> steps, SceneRepeat? repeat, SceneTrigger? trigger, List<string> notes)
    {
        var relay = await freeIds.FindRelay(mainEntry);
        var start = trigger != null ? await new MangosSceneStart(mainEntry, trigger, relay, database, executor, freeIds, notes).Write()
            : repeat == null ? []
            : [EventStartsRelay(mainEntry, relay, EventAiEventType.TimerOutOfCombat, EventAiEventFlags.Repeatable, [repeat.Min, repeat.Max, repeat.Min, repeat.Max])];
        notes.Add($"The source of the script is {mainEntry}, relay {relay} is free now (save or open it before the next scene of the creature is drafted). " +
                  (start.Count == 0 ? "Start the relay from the real trigger"
                      : trigger != null ? "The trigger starts the relay, check that it is the real one" : "The timer of the creature starts the relay"));
        var texts = await SceneBroadcastTexts.Find(database, steps);
        var scene = await new MangosSceneWriter(mainEntry, trigger, texts, freeIds, notes).Write(SceneActivity.Keep(steps, canSummonActive: true), relay);
        return [.. scene, .. start];
    }

    public async Task<IReadOnlyList<SniffScriptDraft>> AtStops(uint entry, IReadOnlyList<PathWithStops> paths, List<string> notes)
    {
        var texts = await SceneBroadcastTexts.Find(database, paths.SelectMany(p => p.Stops).SelectMany(s => s.Stop.Steps));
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
                    drafts.AddRange(await new MangosSceneWriter(entry, null, texts, freeIds, notes) { Table = DbScriptTable.CreatureMovement }.Write(stop.Stop.Steps, script));
                }
                drafts.AddRange(stop.Points.Select(point => StartAt(path.Path, point, script)));
            }
        return drafts;
    }

    public SniffScriptDraft FaceAt(SpawnPath path, uint point, float orientation)
    {
        var (table, key) = RowOf(path, point);
        return SniffScriptDraft.Face(table, key, MangosMovementTables.Orientation, orientation);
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
