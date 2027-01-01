using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>EventAI and the spell lists.</summary>
[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-WoTLK", "CMaNGOS-TBC", "CMaNGOS-Classic")]
public class EventAiScriptReader : ISniffScriptReader
{
    /// <summary>In the spell lists it is only the attack itself.</summary>
    private const uint SpellAttack = 2;

    private readonly IDatabaseProvider database;
    private readonly IMySqlExecutor executor;
    private readonly IMcpToolCaller tools;
    private readonly MangosSpellLists lists;

    public EventAiScriptReader(IDatabaseProvider database, IMySqlExecutor executor, IMcpToolCaller tools)
    {
        this.database = database;
        this.executor = executor;
        lists = new MangosSpellLists(executor);
        this.tools = tools;
    }

    public async Task<ScriptedCreature> ReadCreature(long entryOrGuid, uint entry, ScriptDrafts drafts)
    {
        var draft = drafts.Of<EventAiDraft>(ScriptTools.EventAiUpdate).FirstOrDefault(d => d.EntryOrGuid == entryOrGuid);
        var current = draft == null ? await tools.TryReadExisting<EventAiContent>(drafts, ScriptTools.EventAiGet, new EventAiReference(entryOrGuid)) : null;
        var events = draft?.Script.Events ?? current?.Script.Events ?? [];
        var creature = new ScriptedCreature
        {
            Events = events.Count,
            Origin = draft != null ? ScriptOrigin.Draft : events.Count == 0 ? ScriptOrigin.None : current!.FromOpenDocument ? ScriptOrigin.OpenDocument : ScriptOrigin.Database
        };
        for (int i = 0; i < events.Count; ++i)
        {
            // (one of the actions is done at random)
            if (events[i].Actions?.Count >= EventAiEvent.MaxActions || events[i].Flags?.HasFlag(EventAiEventFlags.RandomAction) == true)
                creature.EventsWithoutRoom.Add(i);
            await Read(creature, new PlacedEvent(events[i], new ScriptPlace(ScriptPart.Event, i)), drafts);
        }
        var dead = DeadEventsOf(events).ToList();
        if (dead.Exists(d => d.Reason == DeadEventReason.NoPhases) && await IsPhaseSetElsewhere(entryOrGuid, entry))
            dead = [.. DeadEventsOf(events, true)];
        foreach (var (index, reason) in dead)
            creature.EventsWhichNeverRun[index] = reason;
        foreach (var (index, e) in events.Index().Where(e => IsOfDifficulty(e.Item)))
        {
            creature.LimitedEvents.Add(index);
            creature.EventModes[index] = ModesOf(e);
        }
        await ReadSpellList(creature, entry, drafts);
        return creature;
    }

    internal const string OnlyInDifficulties = "runs only in some difficulties, check on your own that they are right. Outside of dungeons only the first one counts";

    /// <summary>What is for the first difficulty runs outside of dungeons, too.</summary>
    private static DungeonModes ModesOf(EventAiEvent e) => DungeonModesExtensions.FromEventFlags((int)(e.Flags ?? 0)) is var modes
        && modes.HasFlag(DungeonModes.Normal) ? modes | DungeonModes.Outside : modes;

    internal static bool IsOfDifficulty(EventAiEvent e) => ((e.Flags ?? 0) & EventAiEventFlags.Difficulties) != 0;

    private static readonly EventAiActionType[] PhaseActions = [EventAiActionType.SetPhase, EventAiActionType.ChangePhase, EventAiActionType.RandomPhase, EventAiActionType.RandomPhaseOfRange];

    /// <summary>The script of the entry and the one of a spawn run together: one of them can set the phase for the other.</summary>
    private async Task<bool> IsPhaseSetElsewhere(long entryOrGuid, uint entry)
    {
        var types = string.Join(", ", PhaseActions.Select(a => (int)a));
        var others = entryOrGuid < 0 ? $"`creature_id` = {entry}" : $"`creature_id` < 0 AND -`creature_id` IN (SELECT `guid` FROM `creature` WHERE `id` = {entry})";
        var rows = await executor.ExecuteSelectSql($"SELECT `id` FROM `creature_ai_scripts` WHERE {others} AND (`action1_type` IN ({types}) OR `action2_type` IN ({types}) OR `action3_type` IN ({types})) LIMIT 1");
        return rows.Rows > 0;
    }

    /// <summary>A creature begins in the phase 0.</summary>
    /// <param name="events">of the script</param>
    /// <param name="isPhaseSetElsewhere">by another script of the creature</param>
    public static IEnumerable<DeadEvent> DeadEventsOf(IReadOnlyList<EventAiEvent> events, bool isPhaseSetElsewhere = false)
    {
        const int allPhases = -1, firstPhase = 1;
        var hasPhases = isPhaseSetElsewhere || events.SelectMany(e => e.Actions ?? [])
            .Any(a => Array.IndexOf(PhaseActions, a.Id) >= 0);
        var hasRangedMode = events.SelectMany(e => e.Actions ?? []).Any(a => a.Id == EventAiActionType.SetRangedMode);
        for (int i = 0; i < events.Count; ++i)
            if (events[i].Flags?.HasFlag(EventAiEventFlags.DebugOnly) == true)
                yield return new DeadEvent(i, DeadEventReason.DebugOnly);
            else if (events[i].Id == EventAiEventType.Health && events[i].Params[0] < events[i].Params[1])
                yield return new DeadEvent(i, DeadEventReason.EmptyRange);
            else if (!hasRangedMode && events[i].Flags?.HasFlag(EventAiEventFlags.RangedModeOnly) == true)
                yield return new DeadEvent(i, DeadEventReason.RangedMode);
            else if (unchecked((int)(events[i].PhaseMask ?? 0)) is var never && (never == allPhases || !hasPhases && (never & firstPhase) != 0))
                yield return new DeadEvent(i, hasPhases ? DeadEventReason.Phase : DeadEventReason.NoPhases);
    }

    /// <summary>An event with its place, and what makes that its actions do not come each time.</summary>
    private readonly record struct PlacedEvent(EventAiEvent Event, ScriptPlace Place)
    {
        public int Chance => Event.Chance ?? EventAiEvent.Always;
        public bool IsInPhase => Event.PhaseMask is not (null or 0);
        /// <summary>One of its actions is chosen.</summary>
        public bool IsRandom => Event.Flags?.HasFlag(EventAiEventFlags.RandomAction) == true;
        public bool IsRepeated => Event.Flags?.HasFlag(EventAiEventFlags.Repeatable) == true;
        /// <summary>Nothing but the event itself decides if the actions come, maybe by its chance.</summary>
        public bool IsPlain => !IsInPhase && !IsRandom;
        public TimeRange Repeat => new((int)Event.Params[2], (int)Event.Params[3]);

        public ScriptedAmbient Ambient(AmbientAction action) => new(Place, action, IsPlain && Chance == EventAiEvent.Always) { Chance = IsPlain ? Chance : 0 };
    }

    private async Task Read(ScriptedCreature creature, PlacedEvent placed, ScriptDrafts drafts)
    {
        var (e, place) = placed;
        if (e is { Id: EventAiEventType.SpellHit, Params: [> 0 and var awaited, ..] })
            creature.AwaitedHits[place.Index] = (uint)awaited;
        if (e.Id is EventAiEventType.TimerOutOfCombat or EventAiEventType.Timer && placed is { IsRepeated: true, IsInPhase: false } && EmotesOfAny(e) is { } emotes)
        {
            creature.Ambient.Add(new ScriptedAmbient(place, new AmbientAction { Kind = AmbientKind.Emotes, Emotes = emotes, RepeatMin = placed.Repeat.Min, RepeatMax = placed.Repeat.Max },
                placed.Chance == EventAiEvent.Always) { Chance = placed.Chance, AlsoInFights = e.Id == EventAiEventType.Timer });
            return;
        }
        foreach (var action in e.Actions ?? [])
        {
            switch (action.Id)
            {
                case EventAiActionType.Cast or EventAiActionType.Emote or EventAiActionType.RandomEmote when e.Id is EventAiEventType.TimerOutOfCombat or EventAiEventType.Timer:
                    if (placed.IsRepeated)
                        creature.Ambient.Add(placed.Ambient(TimedAction(action, placed.Repeat)) with
                            { AlsoInFights = e.Id == EventAiEventType.Timer, KnowsTarget = (EventAiTarget)action.Params[1] == EventAiTarget.Self });
                    else if (action.Id == EventAiActionType.Cast)
                        creature.StartedBy(place).Casts.Add((uint)action.Params[0]);
                    else
                        creature.StartedBy(place).Emotes.UnionWith(EmotesOf(action));
                    break;
                case EventAiActionType.Cast:
                    creature.Casts.Add(new ScriptedCast(place, placed.Chance, (uint)action.Params[0], placed.IsPlain ? HowIsCast(e, action) : null) { Answers = AnswerOf(e, 0),
                        InPhase = placed is { IsInPhase: true, IsRandom: false } ? ScriptedSpells.Read(e, action) : null });
                    break;
                case EventAiActionType.Emote or EventAiActionType.RandomEmote when e is { Id: EventAiEventType.SpellHit, Params: [> 0 and var hit, ..] }:
                    creature.EmotesOfHits.Add(new ScriptedEmoteAnswer(place, (uint)hit, EmotesOf(action)));
                    break;
                case EventAiActionType.Text or EventAiActionType.TextOfTemplate:
                    AddLine(creature, placed, await TextsOf(creature, place, action, drafts));
                    break;
                case EventAiActionType.Flee:
                    creature.Flights.Add(new ScriptedFlight(place, e.Id == EventAiEventType.Health ? (int)e.Params[0] : 0));
                    break;
                case EventAiActionType.StartRelayScript:
                    await AddRelay(creature, placed, action, drafts);
                    break;
                case EventAiActionType.None:
                    break;
                default:
                    AddOther(creature, placed, action);
                    break;
            }
        }
        creature.AddStart(place, ScriptedStart.Of(e));
    }

    private static AmbientAction TimedAction(EventAiAction action, TimeRange repeat) => action.Id == EventAiActionType.Cast
        ? new AmbientAction { Kind = AmbientKind.Spell, Spell = (uint)action.Params[0], Emotes = [], RepeatMin = repeat.Min, RepeatMax = repeat.Max }
        : new AmbientAction { Kind = AmbientKind.Emotes, Emotes = EmotesOf(action), RepeatMin = repeat.Min, RepeatMax = repeat.Max };

    /// <returns>all emotes of an event which does one of its actions, null = it does something else as well, or all of them</returns>
    internal static IReadOnlyList<uint>? EmotesOfAny(EventAiEvent e) => e.Flags?.HasFlag(EventAiEventFlags.RandomAction) == true && e.Actions is { Count: > 1 } actions
        && actions.All(a => a.Id is EventAiActionType.Emote or EventAiActionType.RandomEmote) ? [.. actions.SelectMany(EmotesOf).Distinct()] : null;

    private static IReadOnlyList<uint> EmotesOf(EventAiAction action) => [.. action.Params.Where(p => p != 0).Select(p => (uint)p).Distinct()];

    private static CombatSpell? HowIsCast(EventAiEvent e, EventAiAction cast) => e.Id switch
    {
        EventAiEventType.Death => new CombatSpell { Spell = (uint)cast.Params[0], Cast = CombatCast.Death },
        EventAiEventType.Spawned => new CombatSpell { Spell = (uint)cast.Params[0], Cast = CombatCast.Spawn },
        _ => ScriptedSpells.Read(e, cast)
    };

    private async Task<IReadOnlyList<string>> TextsOf(ScriptedCreature creature, ScriptPlace place, EventAiAction action, ScriptDrafts drafts)
    {
        var texts = new List<string>();
        var ids = await executor.TextIdsOf(drafts, action);
        if (ids.Count == 0)
            creature.Notes.Add($"Event {place.Index} has a text action without a text: the row can be broken");
        foreach (var id in ids)
        {
            var said = await database.TextsOf(id);
            texts.AddRange(said);
            if (said.Count == 0)
                creature.Notes.Add($"Event {place.Index} says the text {id}, which is not in broadcast_text");
        }
        return texts;
    }

    private static void AddLine(ScriptedCreature creature, PlacedEvent placed, IReadOnlyList<string> texts)
    {
        var (e, place) = placed;
        if (texts.Count == 0)
            return;
        if (e.Id == EventAiEventType.TimerOutOfCombat && placed.IsRepeated)
            creature.Ambient.Add(placed.Ambient(ScriptedAmbient.Saying(texts, placed.Repeat.Min, placed.Repeat.Max)));
        else if (!texts.Contains(CombatTalk.FleeText))
            creature.Lines.Add(new ScriptedLine(place, placed.Chance, placed.IsPlain ? e.Id switch
            {
                EventAiEventType.Aggro => CombatCast.Aggro,
                EventAiEventType.Death => CombatCast.Death,
                EventAiEventType.Spawned => CombatCast.Spawn,
                _ when ScriptedStart.Of(e) is { IsAtSpawn: true } => CombatCast.Spawn,
                _ => null
            } : null, texts)
            {
                Health = e.Id == EventAiEventType.Health && placed.IsPlain ? new HealthRange((int)e.Params[1], (int)e.Params[0]) : null,
                RepeatInFights = e.Id == EventAiEventType.TimerInCombat && placed is { IsPlain: true, IsRepeated: true, Repeat.Max: > 0 } ? placed.Repeat : null,
                Hit = AnswerOf(e, 0)?.Hit
            });
    }

    private async Task AddRelay(ScriptedCreature creature, PlacedEvent placed, EventAiAction start, ScriptDrafts drafts)
    {
        var (e, place) = placed;
        var relay = start.Params[0];
        var isTimed = e.Id == EventAiEventType.TimerOutOfCombat && placed.IsRepeated && (EventAiTarget)start.Params[1] == EventAiTarget.Self;
        if (relay > 0 && (isTimed || AnswerOf(e, 0) != null) && ReadTimedCasts(await RowsOf(relay, drafts), e) is { Count: > 0 } casts)
        {
            foreach (var cast in casts)
                if (isTimed)
                    creature.Ambient.Add(placed.Ambient(cast.Action) with { KnowsTarget = true, AtMs = cast.AtMs });
                else
                    creature.Casts.Add(new ScriptedCast(place, placed.Chance, cast.Action.Spell, null) { Answers = AnswerOf(e, cast.AtMs) });
            return;
        }
        creature.EventsWithMore.Add(place.Index);
        creature.Notes.Add($"Event {place.Index} starts the relay {relay}: compare it with sniff_verify_scene");
        await ReadRelay(creature.StartedBy(place), relay, drafts, []);
    }

    private static void AddOther(ScriptedCreature creature, PlacedEvent placed, EventAiAction action)
    {
        var (e, place) = placed;
        if (action.Id == EventAiActionType.KillCredit)
            creature.Credits.Add(new ScriptedCredit(place, (uint)action.Params[0]));
        // a credit alone can be replaced by the spell which gives it
        if (action.Id != EventAiActionType.KillCredit || e.Actions!.Count(a => a.Id != EventAiActionType.None) > 1)
            creature.EventsWithMore.Add(place.Index);
        creature.Dies |= action.Id == EventAiActionType.Die;
        if (action.Id == EventAiActionType.UpdateTemplate)
            creature.Becomes.Add((uint)action.Params[0]);
        if (action.Id == EventAiActionType.Despawn && placed.IsPlain && placed.Chance == EventAiEvent.Always && creature.AwaitedHits.TryGetValue(place.Index, out var hit))
            creature.EndsOfHits.Add(new ScriptedHitEnd(place, hit, (int)action.Params[0]));
        int? comesAfter = !placed.IsPlain || placed.Chance != EventAiEvent.Always ? null : e.Id switch
        {
            EventAiEventType.Aggro => 0,
            EventAiEventType.TimerInCombat => (int)e.Params[1],
            _ => null
        };
        creature.Others.Add(new ScriptedOther(place, NameOf(action), action.Id switch
        {
            EventAiActionType.Die or EventAiActionType.Evade => comesAfter,
            EventAiActionType.Despawn => comesAfter + (int)action.Params[0],
            _ => null
        }));
    }

    /// <returns>null = the event is not the one of a hit</returns>
    private static SpellAnswer? AnswerOf(EventAiEvent e, int delayMs) => e.Id == EventAiEventType.SpellHit && e.Params[0] != 0
        ? new SpellAnswer((uint)e.Params[0], new TimeRange(delayMs, delayMs)) : null;

    /// <summary>A draft tells only the number, the editor knows the names.</summary>
    private static string NameOf(EventAiAction action) => Enum.IsDefined(action.Id) ? $"{action.Id} ({(int)action.Id})" : action.Name is { } name ? $"{name} ({(int)action.Id})" : $"{(int)action.Id}";

    private async Task<IReadOnlyList<DbScriptRow>> RowsOf(long relay, ScriptDrafts drafts) =>
        drafts.Of<DbScriptDraft>(ScriptTools.DbScriptUpdate).FirstOrDefault(d => d.Type == DbScriptTable.Relay && d.Id == relay)?.Rows
        ?? (await tools.TryReadExisting<DbScriptContent>(drafts, ScriptTools.DbScriptGet, new DbScriptReference(DbScriptTable.Relay, relay)))?.Rows ?? [];

    /// <param name="Action">what the relay does</param>
    /// <param name="AtMs">from its start</param>
    private readonly record struct RelayedAction(AmbientAction Action, int AtMs);

    /// <summary>The casts of a relay which a timer starts: each of them comes as often as the timer.</summary>
    /// <returns>empty = the relay does more than to cast spells on itself or on another creature</returns>
    private static IReadOnlyList<RelayedAction> ReadTimedCasts(IReadOnlyList<DbScriptRow> rows, EventAiEvent timer)
    {
        var casts = new List<RelayedAction>();
        long time = 0;
        foreach (var row in rows)
            if (row.Kind == DbScriptRowKind.Step && row is { Command: DbScriptCommand.Cast, Source: null or DbScriptObject.OriginalSource, InIf: not true }
                && row[DbScriptParameters.RandomSpell(1)] == 0 &&
                (row.Target == DbScriptObject.OriginalSource || row is { Target: DbScriptObject.Buddy, Buddy: { Mode: DbScriptBuddyMode.NearestByEntry, IsGameObject: not true } }))
                casts.Add(new RelayedAction(new AmbientAction
                {
                    Kind = AmbientKind.Spell, Spell = (uint)row[DbScriptParameters.Spell], TargetEntry = row.Target == DbScriptObject.Buddy ? (uint)row.Buddy!.Entry : null,
                    RepeatMin = (int)timer.Params[2], RepeatMax = (int)timer.Params[3]
                }, (int)time));
            else if (row.Kind == DbScriptRowKind.Wait)
                time += row.Milliseconds ?? 0;
            else if (row.Kind != DbScriptRowKind.Comment)
                return [];
        return casts;
    }

    /// <summary>A negative relay is a random template of relays.</summary>
    private async Task ReadRelay(StartedScript started, long relay, ScriptDrafts drafts, HashSet<long> read)
    {
        if (relay < 0)
        {
            foreach (var target in await executor.TargetsOf(drafts, RandomTemplate.Relay, -relay))
                await ReadRelay(started, target, drafts, read);
            return;
        }
        // a relay can start itself again
        if (relay == 0 || !read.Add(relay))
            return;
        foreach (var row in await RowsOf(relay, drafts))
            switch (row.Command)
            {
                case DbScriptCommand.Cast or DbScriptCommand.CastWithValues:
                    started.Casts.UnionWith(OneOf(row, DbScriptParameters.Spell, DbScriptParameters.RandomSpell));
                    break;
                case DbScriptCommand.Emote:
                    started.Emotes.UnionWith(OneOf(row, DbScriptParameters.Emote, DbScriptParameters.RandomEmote));
                    break;
                case DbScriptCommand.Talk:
                    var ids = row[DbScriptParameters.RandomTemplate] is not 0 and var template ? await executor.TargetsOf(drafts, RandomTemplate.Text, (long)template) : DbScriptSceneReader.TextIdsOf(row);
                    foreach (var id in ids)
                        started.Lines.AddRange(await database.TextsOf(id));
                    break;
                case DbScriptCommand.StartRelay:
                    await ReadRelay(started, row[DbScriptParameters.RandomTemplate] is not 0 and var relays ? -(long)relays : (long)row[DbScriptParameters.Relay], drafts, read);
                    break;
            }
    }

    private static IEnumerable<uint> OneOf(DbScriptRow row, string first, Func<int, string> others) =>
        Enumerable.Range(1, DbScriptParameters.MaxRandom).Select(others).Prepend(first).Select(name => (uint)row[name]).Where(id => id != 0);

    private async Task ReadSpellList(ScriptedCreature creature, uint entry, ScriptDrafts drafts)
    {
        if (await lists.Find(entry, drafts) is not { } list)
            return;
        foreach (var row in list.Rows.Where(row => row.SpellId != SpellAttack))
            creature.Casts.Add(new ScriptedCast(new ScriptPlace(ScriptPart.SpellList, row.Position), row.Availability, row.SpellId, SpellListSpells.Read(row), SpellListSpells.IsKnown(row.TargetId))
                { IsOnPlayers = row.TargetId.IsRandomPlayer() });
    }
}
