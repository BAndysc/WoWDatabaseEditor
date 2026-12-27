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
    private const int AnySchool = -1;
    /// <summary>The scripts of a creature have ids from its entry * 100</summary>
    private const int RelaysOfCreature = 100;
    /// <summary>So have its paths.</summary>
    private const int PathsOfCreature = 100;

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
        catch (McpNotFoundException) // there is no such script
        {
            return false;
        }
    }

    private Task<long> FindFree(string table, long free) => FindFree(table, "id", free);

    private async Task<long> FindFree(string table, string column, long free)
    {
        var rows = await executor.ExecuteSelectSql(
            $"SELECT DISTINCT `{column}` FROM `{table}` WHERE `{column}` BETWEEN {free} AND {free + RelaysOfCreature - 1} ORDER BY `{column}`");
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
        Cast(spell.Spell, ToTarget(spell.Target), spell.CastFlags | (int)((spell.IsMainSpell ? EventAiCastFlags.MainSpell : 0) |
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
            onAggro = onAggro.Prepend((DungeonModes.None, new EventAiAction(EventAiActionType.SetRangedMode, [RangedModeCaster, RangedModeDistance])));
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
                var times = CombatPlanner.TimesOf(timer);
                events.Add(new EventAiEvent { Id = EventAiEventType.TimerInCombat, Flags = EventAiEventFlags.Repeatable,
                    Params = [times.FirstMin, times.FirstMax, times.RepeatMin, times.RepeatMax], Actions = [speaks] });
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

    /// <summary>The core says a text in the way of its broadcast text, a script can't change that.</summary>
    private static void NoteOtherChatType(string? said, int? chatType, IBroadcastText text, List<string> notes)
    {
        if (((MangosChatType)text.ChatTypeId).InPackets is { } usual && chatType is { } heard && (CreatureTextType)heard != usual)
            notes.Add($"'{said}' is a {(CreatureTextType)heard} in the sniff, but the broadcast text {text.Id} is a {usual}: change its ChatTypeID");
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
            var relay = await FindFreeRelay(entry, lastRelay + 1);
            lastRelay = relay;
            relays.Add(DbScript(DbScriptTable.Relay, relay, [CastRow(spell.Spell, spell.TargetEntry)]));
            return StartRelayAction(relay);
        }
        foreach (var action in actions.Where(a => a.OrElse.Count == 0 && a is { Kind: AmbientKind.Spell, NeedsTarget: true, TargetEntry: not null }
            or { Kind: AmbientKind.Spell, Then.Count: > 0 } or { Answers: { IsAtOnce: false } }))
        {
            var relay = relayOf[action] = lastRelay = await FindFreeRelay(entry, lastRelay + 1);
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
            AmbientKind.Spell => relayOf.TryGetValue(action, out var relay) ? StartRelayAction(relay) : Cast(action.Spell, EventAiTarget.Self),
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

    private static DbScriptBuddy Nearest(uint entry, int yards = SceneStep.UsualSearch) => new(DbScriptBuddyMode.NearestByEntry, entry, yards);

    private static EventAiAction StartRelayAction(long relay, EventAiTarget target = EventAiTarget.Self) => new(EventAiActionType.StartRelayScript, [relay, (long)target]);

    public async Task<IReadOnlyList<SniffScriptDraft>> Scene(uint mainEntry, IReadOnlyList<SceneStep> steps, SceneRepeat? repeat, SceneTrigger? trigger, List<string> notes)
    {
        var relay = await FindFreeRelay(mainEntry);
        var start = trigger != null ? await StartRelay(trigger, mainEntry, relay, notes) : new();
        notes.Add($"The source of the script is {mainEntry}, relay {relay} is free now (save or open it before the next scene of the creature is drafted). " + (start.Count > 0
            ? "The trigger starts the relay, check that it is the real one" : trigger == null && repeat != null ? "The timer of the creature starts the relay"
                : "Start the relay from the real trigger"));
        var texts = await SceneBroadcastTexts.Find(database, steps);
        var runs = new Dictionary<(uint, int), bool>();
        var rows = new List<DbScriptRow>();
        var paths = new List<SniffScriptDraft>();
        // creatures can go the same way together
        var pathOf = new List<(SceneRoute Route, long Path)>();
        long time = -(trigger?.DelayMs ?? 0);
        // a script which the player did not start has no player
        var hasPlayer = trigger is { Kind: not SceneTriggerKind.Spawn } or { SummonedByPlayer: true };
        // who the relay belongs to: when it leaves, the rest of the scene is a relay of another actor
        var (leader, leaderNumber) = (mainEntry, 1);
        var written = new List<SniffScriptDraft>();
        var lastRelay = relay;
        // of all relays of the scene
        var newestRelay = relay;
        // the relay of an event has who made it happen as its source, and the creature as its target
        var isReversed = trigger?.IsPlayerTheSource(mainEntry) == true;
        SniffScriptDraft Relay(long id) => DbScript(DbScriptTable.Relay, id, isReversed && id == relay ? [.. rows.Select(row => row.Reversed())] : rows);
        for (int i = 0; i < steps.Count; ++i)
        {
            var step = steps[i];
            if (step.Time > time)
                rows.Add(DbScriptRow.Wait(step.Time - time));
            time = step.Time;

            // one buddy per step: the actor when it is not the source, else the target
            bool isBuddy = step.Entry != leader || step.Number != leaderNumber;
            bool hasTarget = step.Kind is SceneStepKind.Cast or SceneStepKind.Turn && !step.TargetsSelf;
            var buddyEntry = isBuddy ? step.Entry : hasTarget ? step.TargetEntry : null;
            var buddy = isBuddy ? BuddyOf(step) : buddyEntry is { } b ? Nearest(b, step.TargetSearchDistance) : null;
            var source = isBuddy ? DbScriptObject.Buddy : DbScriptObject.OriginalSource;
            bool castsOnSelf = step.Kind == SceneStepKind.Cast && step.TargetsSelf;
            bool castsOnMain = hasTarget && isBuddy && step.TargetEntry == leader;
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
                    if (texts.Of(step.Text ?? "") is not { } text)
                    {
                        rows.Add(DbScriptRow.Comment($"{step.Entry} says: {step.Text}"));
                        notes.Add($"broadcast_text has no '{step.Text}': add it and replace the comment by a Talk step");
                    }
                    else
                    {
                        var parameters = new List<(string, double)> { (DbScriptParameters.Text, text.Id) };
                        foreach (var other in step.OtherTexts)
                        {
                            if (parameters.Count < DbScriptParameters.MaxTexts && texts.Of(other) is { } otherText)
                                parameters.Add((DbScriptParameters.RandomText(parameters.Count + 1), otherText.Id));
                            else
                                notes.Add($"The random text '{other}' is left out: not in broadcast_text, or more than {DbScriptParameters.MaxTexts} texts");
                        }
                        Step(DbScriptCommand.Talk, parameters.ToArray());
                        NoteOtherChatType(step.Text, step.ChatType, text, notes);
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
                    if (isBuddy && !step.TargetsPlayer && !castsOnSelf && !castsOnMain && step.TargetEntry is { } third)
                    {
                        // a row has only one buddy: the caster gets a relay of its own, where the other one is the buddy
                        var ofCaster = newestRelay = await FindFreeRelay(mainEntry, newestRelay + 1);
                        written.Add(DbScript(DbScriptTable.Relay, ofCaster, [new DbScriptRow
                        {
                            Kind = DbScriptRowKind.Step, Command = DbScriptCommand.Cast, Source = DbScriptObject.OriginalSource, Target = DbScriptObject.Buddy,
                            Buddy = Nearest(third, step.TargetSearchDistance),
                            Params = [new DbScriptParameter(DbScriptParameters.Spell, step.Id)]
                        }]));
                        Step(DbScriptCommand.StartRelay, (DbScriptParameters.Relay, ofCaster));
                        break;
                    }
                    if (isBuddy && !step.TargetsPlayer && !castsOnSelf && !castsOnMain)
                        notes.Add($"{step.Entry} casts {step.Id} on something unknown: the draft casts it on the target of the script, fix the target");
                    Step(DbScriptCommand.Cast, (DbScriptParameters.Spell, step.Id));
                    break;
                case SceneStepKind.Move when step.Route is { } route:
                    var same = pathOf.FindIndex(p => p.Route.Points.SequenceEqual(route.Points));
                    var path = same != -1 ? pathOf[same].Path
                        : await FindFree(MangosWaypointRow.Table, nameof(MangosWaypointRow.PathId), Math.Max(pathOf.Count > 0 ? pathOf[^1].Path + 1 : 0, (long)step.Entry * PathsOfCreature));
                    if (same == -1)
                    {
                        pathOf.Add((route, path));
                        paths.Add(SniffScriptDraft.Insert(MangosWaypointRow.Table, route.Points
                            .Select((point, i) => new MangosWaypointRow { PathId = path, Point = i + 1, X = point.X, Y = point.Y, Z = point.Z }).ToList()));
                        notes.Add($"{step.Entry} goes on a path of {route.Points.Count} points (packet {step.Packet}), " +
                            $"up to {route.Deviation:0} yd away from the straight line: the draft adds it as the {MangosWaypointRow.Table} " +
                            $"{path}{step.FacingAfterPath}");
                    }
                    runs[(step.Entry, step.Number)] = step.Runs;
                    StepOf(DbScriptCommand.SetMovement, DbScriptParameters.SplineVariant, (DbScriptParameters.PathId, path), (DbScriptParameters.Flags, (int)DbScriptMovementFlags.WaypointPath),
                        (DbScriptParameters.ForcedMovement, (int)(step.Runs ? DbScriptForcedMovement.Run : DbScriptForcedMovement.Walk)),
                            (DbScriptParameters.Speed, route.IsSmooth ? Math.Round(route.Speed, 2) : 0));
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
                    StepOf(DbScriptCommand.SetMovement, DbScriptParameters.JumpVariant, (DbScriptParameters.X, p[0]), (DbScriptParameters.Y, p[1]),
                        (DbScriptParameters.Z, p[2]), (DbScriptParameters.Speed, jump.Horizontal), (DbScriptParameters.VerticalSpeed, jump.Vertical));
                    break;
                case SceneStepKind.Turn when castsOnMain || !isBuddy && buddy != null || step.TargetsPlayer && hasPlayer:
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
                case SceneStepKind.AnimKit or SceneStepKind.AnimKitState:
                    notes.Add(SceneNotes.NoAnimKit(step));
                    break;
                case SceneStepKind.AddNpcFlags:
                case SceneStepKind.RemoveNpcFlags:
                    Step(DbScriptCommand.NpcFlags, (DbScriptParameters.NpcFlags, step.Id),
                        (DbScriptParameters.Mode, (int)(step.Kind == SceneStepKind.AddNpcFlags ? DbScriptNpcFlagsMode.Add : DbScriptNpcFlagsMode.Remove)));
                    break;
                case SceneStepKind.Faction:
                    Step(DbScriptCommand.Faction, (DbScriptParameters.Faction, step.Id));
                    break;
                case SceneStepKind.KillCredit:
                    if (!hasPlayer)
                        notes.Add($"The credit {step.Id} needs the player as the target of the script: start the relay from what the player does");
                    Step(DbScriptCommand.KillCredit, (DbScriptParameters.Creature, step.Id));
                    break;
                case SceneStepKind.Summon when step.Position is { } p:
                    Step(DbScriptCommand.Summon, (DbScriptParameters.Creature, step.Id), (DbScriptParameters.DespawnDelay, SummonedFor),
                        (DbScriptParameters.X, p[0]), (DbScriptParameters.Y, p[1]), (DbScriptParameters.Z, p[2]), (DbScriptParameters.O, step.Orientation ?? 0));
                    break;
                case SceneStepKind.Despawn when !isBuddy && FindSuccessor(steps, i) is { } next:
                    var rest = newestRelay = await FindFreeRelay(mainEntry, newestRelay + 1);
                    var isThere = next.AppearedAt is not { } appears || appears <= step.Time;
                    if (isThere)
                        rows.Add(new DbScriptRow
                        {
                            Kind = DbScriptRowKind.Step, Command = DbScriptCommand.StartRelay, Source = DbScriptObject.Buddy, Target = DbScriptObject.OriginalTarget, Buddy = BuddyOf(next),
                            Params = [new DbScriptParameter(DbScriptParameters.Relay, rest)]
                        });
                    else
                        time = next.AppearedAt!.Value;
                    target = source;
                    Step(DbScriptCommand.Despawn, (DbScriptParameters.DespawnDelay, 0));
                    written.Add(Relay(lastRelay));
                    notes.Add($"{leader} leaves before the end and a script stops without its source: the rest is the relay {rest} of {next.Entry}, " + (isThere ? "check that it is there by then"
                        : $"which comes {(time - step.Time) / 1000f:0.#} s later. Nothing in the draft starts it: do it when the creature is spawned, or draft it as a scene of its own"));
                    (rows, lastRelay, leader, leaderNumber) = ([], rest, next.Entry, next.Number);
                    break;
                case SceneStepKind.Despawn:
                    // the command despawns its target
                    target = source;
                    source = DbScriptObject.OriginalSource;
                    Step(DbScriptCommand.Despawn, (DbScriptParameters.DespawnDelay, 0));
                    break;
            }
        }
        var result = new List<SniffScriptDraft>(paths);
        result.AddRange(written);
        result.Add(Relay(lastRelay));
        result.AddRange(start);
        if (trigger == null && repeat != null)
            result.Add(EventStartsRelay(mainEntry, relay, EventAiEventType.TimerOutOfCombat, EventAiEventFlags.Repeatable, [repeat.Min, repeat.Max, repeat.Min, repeat.Max]));
        return result;
    }

    private static DbScriptBuddy BuddyOf(SceneStep step) => step.SpawnGuid is { } guid ? new DbScriptBuddy(DbScriptBuddyMode.ByGuid, step.Entry, guid) : Nearest(step.Entry, step.SearchDistance);

    /// <summary>Who goes on with the scene after the step in which its actor leaves: rather one who acted already, then one who is there.</summary>
    /// <returns>null = nobody does anything after it</returns>
    private static SceneStep? FindSuccessor(IReadOnlyList<SceneStep> steps, int leaves)
    {
        SceneStep? any = null;
        for (int i = leaves + 1; i < steps.Count; ++i)
        {
            var step = steps[i];
            if (step.Entry == steps[leaves].Entry && step.Number == steps[leaves].Number)
                continue;
            if (any == null || any.AppearedAt > steps[leaves].Time && !(step.AppearedAt > steps[leaves].Time))
                any = step;
            for (int j = 0; j < leaves; ++j)
                if (steps[j].Entry == step.Entry && steps[j].Number == step.Number)
                    return step;
        }
        return any;
    }

    private static SniffScriptDraft EventStartsRelay(uint entry, long relay, EventAiEventType id, EventAiEventFlags flags, ScriptParameters parameters, EventAiTarget target = EventAiTarget.Self) =>
        EventAi(entry, [new EventAiEvent { Id = id, Flags = flags, Params = parameters, Actions = [StartRelayAction(relay, target)] }]);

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
                    // the player is the source of what happens to an object
                    Target = trigger.IsGameObject ? DbScriptObject.OriginalSource : DbScriptObject.OriginalTarget, Buddy = isSource ? null : Nearest(mainEntry),
                    Params = [new DbScriptParameter(DbScriptParameters.Relay, relay)]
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

        if (trigger.Kind is SceneTriggerKind.QuestAccept or SceneTriggerKind.QuestReward && await database.GetQuestTemplate(trigger.Id) == null)
        {
            notes.Add($"The quest {trigger.Id} is not in this database, the sniff can be of a newer client: nothing starts the relay {relay}, find the quest with the same name");
            return [];
        }

        switch (trigger.Kind)
        {
            case SceneTriggerKind.Spawn when trigger.Entry == mainEntry:
                return [EventStartsRelay(mainEntry, relay, EventAiEventType.Spawned, EventAiEventFlags.None, [0, 0], trigger.SummonedByPlayer ? EventAiTarget.Spawner : EventAiTarget.Self)];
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
