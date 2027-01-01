using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>Reads what one event of a SmartScript does into the script of its creature.</summary>
internal sealed class SmartEventReader
{
    private const int Always = 100;

    private readonly ScriptedCreature creature;
    private readonly SmartEvent e;
    private readonly ScriptPlace place;
    private readonly ILookup<long, string> texts;
    private readonly ISmartScriptDialect dialect;
    private readonly Func<long, Task<IReadOnlyList<SmartEvent>>> readList;

    private readonly int chance;
    private readonly bool isInPhase, isOnce;
    /// <summary>A timer in and out of combat. Without a repeat time it comes only once.</summary>
    private readonly bool repeatsAlways;

    private bool isInList;
    private TimeRange listTime;

    // readList: the events of a timed list
    public SmartEventReader(ScriptedCreature creature, SmartEvent e, ScriptPlace place, ILookup<long, string> texts, ISmartScriptDialect dialect,
        Func<long, Task<IReadOnlyList<SmartEvent>>> readList)
    {
        (this.creature, this.e, this.place, this.texts, this.dialect, this.readList) = (creature, e, place, texts, dialect, readList);
        chance = e.Chance ?? Always;
        isInPhase = e.Phases is not (null or 0);
        isOnce = e.Flags?.HasFlag(SmartEventFlags.NotRepeatable) == true;
        repeatsAlways = e.Id == SmartEventType.Update && e.Params[3] > 0;
    }

    private bool IsAlways => !isInPhase && chance == Always;
    /// <summary>When it runs, and how likely, is told by the event alone.</summary>
    private bool IsPlain => !isInPhase && !isInList;
    private int AmbientChance => isInPhase ? 0 : chance;
    private TimeRange RepeatTime => new((int)e.Params[2], (int)e.Params[3]);
    /// <summary>The spells of a timer, or of an answer to a hit, are compared with their pauses.</summary>
    private bool IsListCompared => (e.Id is SmartEventType.UpdateOutOfCombat or SmartEventType.SpellHit || repeatsAlways) &&
                                   (e.Actions ?? []).All(a => a.Id is SmartActionType.BeginInlineActionList or SmartActionType.After or SmartActionType.Cast);

    public async Task Read()
    {
        if (e is { Id: SmartEventType.SpellHit, Params: [> 0 and var awaited, ..] })
            creature.AwaitedHits[place.Index] = (uint)awaited;
        foreach (var action in e.Actions ?? [])
            // (its source is the one who gets it)
            if (action.Id == SmartActionType.CallKilledMonster)
                AddOther(action);
            // what others do is not of this creature
            else if (action.Source is null or { Id: SmartTargetType.None or SmartTargetType.Self } || action.Id == SmartActionType.Talk && action.Source.SpeakerOf(0) == 0)
                await Read(action);
            else
            {
                creature.EventsWithMore.Add(place.Index);
                creature.Others.Add(new ScriptedOther(place, $"{NameOf(action)} of others"));
            }
        creature.AddStart(place, ScriptedStart.Of(e));
    }

    private async Task Read(SmartAction action)
    {
        switch (action.Id)
        {
            case SmartActionType.BeginInlineActionList:
                isInList = true;
                // it would be the last step of the list
                creature.EventsWithoutRoom.Add(place.Index);
                creature.EventsWithMore.Add(place.Index);
                if (!IsListCompared)
                    creature.Notes.Add($"Event {place.Index} has a timed list: compare it with sniff_verify_scene");
                break;
            // (a list is repeated with its event, all of it)
            case SmartActionType.Cast or SmartActionType.Emote or SmartActionType.RandomEmote when e.Id == SmartEventType.UpdateOutOfCombat || repeatsAlways:
                if (isOnce)
                    AddElsewhere(creature.StartedBy(place), action);
                else
                    AddAmbient(action);
                break;
            case SmartActionType.Cast or SmartActionType.SelfCast or SmartActionType.InvokerCast:
                AddCast(action);
                break;
            case SmartActionType.Emote or SmartActionType.RandomEmote when !isInList && e is { Id: SmartEventType.SpellHit, Params: [> 0 and var hit, ..] }:
                creature.EmotesOfHits.Add(new ScriptedEmoteAnswer(place, (uint)hit, [.. EmotesOf(action).Distinct()]));
                break;
            case SmartActionType.Talk:
                AddLine(action.Params[0]);
                break;
            case SmartActionType.FleeForAssist:
                creature.Flights.Add(new ScriptedFlight(place, e.Id == SmartEventType.Health ? (int)e.Params[1] : 0));
                break;
            case SmartActionType.CallTimedActionList:
                creature.EventsWithMore.Add(place.Index);
                creature.Notes.Add($"Event {place.Index} starts the timed list {action.Params[0]}: compare it with sniff_verify_scene");
                await AddList(action.Params[0]);
                break;
            case SmartActionType.CallRandomTimedActionList or SmartActionType.CallRandomRangeTimedActionList:
                creature.EventsWithMore.Add(place.Index);
                foreach (var list in action.RandomLists())
                    await AddList(list);
                creature.StartedBy(place).IsOfTimer = e.Id == SmartEventType.UpdateOutOfCombat && !isOnce;
                break;
            case SmartActionType.After or SmartActionType.Wait:
                listTime = listTime.Later(new TimeRange((int)action.Params[0], (int)action.Params[1]));
                break;
            default:
                AddOther(action);
                break;
        }
    }

    private void AddAmbient(SmartAction action)
    {
        var isCast = action.Id == SmartActionType.Cast;
        creature.Ambient.Add(new ScriptedAmbient(place, new AmbientAction
        {
            Kind = isCast ? AmbientKind.Spell : AmbientKind.Emotes, Spell = isCast ? (uint)action.Params[0] : 0,
            Emotes = isCast ? [] : [.. EmotesOf(action).Distinct()],
            TargetEntry = action.Target is { Id: SmartTargetType.ClosestCreature or SmartTargetType.CreatureDistance or SmartTargetType.CreatureRange, Params: [> 0 and var target, ..] } ? (uint)target : null,
            RepeatMin = RepeatTime.Min, RepeatMax = RepeatTime.Max
        }, IsAlways)
        {
            Chance = AmbientChance, AtMs = isInList ? listTime.Middle : null, AlsoInFights = repeatsAlways,
            KnowsTarget = action.Target is null or { Id: SmartTargetType.None or SmartTargetType.Self or SmartTargetType.ClosestCreature or SmartTargetType.CreatureDistance or SmartTargetType.CreatureRange }
        });
    }

    private void AddCast(SmartAction action)
    {
        var spell = (uint)action.Params[0];
        var on = action.Id == SmartActionType.SelfCast ? SmartTargetType.Self : action.Target?.Id ?? SmartTargetType.None;
        var how = isInList || action.Id == SmartActionType.InvokerCast ? null : ScriptedSpells.Read(e.Id, e.Flags ?? SmartEventFlags.None, e.Params, action.Params, on, dialect);
        var inPlainEvent = !IsPlain || action.Id == SmartActionType.InvokerCast ? null : e.Id switch
        {
            SmartEventType.Death => new CombatSpell { Spell = spell, Cast = CombatCast.Death },
            SmartEventType.Respawn or SmartEventType.JustSummoned or SmartEventType.JustCreated => new CombatSpell { Spell = spell, Cast = CombatCast.Spawn },
            _ => how
        };
        creature.Casts.Add(new ScriptedCast(place, chance, spell, inPlainEvent,
            on is SmartTargetType.Self or SmartTargetType.Victim or SmartTargetType.Random or SmartTargetType.RandomNotTop or SmartTargetType.Invoker or SmartTargetType.ClosestFriend)
        {
            IsOnPlayers = on == SmartTargetType.ClosestPlayer,
            OnCreature = on is SmartTargetType.ClosestCreature or SmartTargetType.CreatureRange or SmartTargetType.CreatureDistance or SmartTargetType.CreatureGuid
                ? action.Target.CreatureOf(0) : null,
            Answers = e.Id == SmartEventType.SpellHit && e.Params[0] != 0 ? new SpellAnswer((uint)e.Params[0], listTime) : null,
            InPhase = isInPhase ? how : null
        });
    }

    private void AddLine(long group)
    {
        var lines = texts[group].ToList();
        if (lines.Count == 0)
        {
            creature.Notes.Add($"Event {place.Index} says the group {group}, which is not in creature_text");
            if (e.Actions is { Count: 1 })
                creature.EventsWhichNeverRun[place.Index] = DeadEventReason.NoText;
        }
        else if (e.Id == SmartEventType.UpdateOutOfCombat && !isInList && !isOnce)
            creature.Ambient.Add(new ScriptedAmbient(place, ScriptedAmbient.Saying(lines, RepeatTime.Min, RepeatTime.Max), IsAlways) { Chance = AmbientChance });
        else
            creature.Lines.Add(new ScriptedLine(place, chance, MomentOfLine(), lines)
            {
                Health = e.Id == SmartEventType.Health && IsPlain ? new HealthRange((int)e.Params[0], (int)e.Params[1]) : null,
                RepeatInFights = e.Id == SmartEventType.UpdateInCombat && IsPlain && RepeatTime.Max > 0 && !isOnce ? RepeatTime : null,
                Hit = e is { Id: SmartEventType.SpellHit, Params: [> 0 and var hit, ..] } ? (uint)hit : null
            });
    }

    private CombatCast? MomentOfLine() => e.Id switch
    {
        _ when isInPhase => null,
        // (some creatures wait before they say it)
        SmartEventType.Respawn or SmartEventType.JustSummoned or SmartEventType.JustCreated => CombatCast.Spawn,
        _ when isInList => null,
        SmartEventType.Aggro => CombatCast.Aggro,
        SmartEventType.Death => CombatCast.Death,
        _ when ScriptedStart.Of(e) is { IsAtSpawn: true } => CombatCast.Spawn,
        _ => null
    };

    private void AddOther(SmartAction action)
    {
        if (action.Id == SmartActionType.CallKilledMonster)
            creature.Credits.Add(new ScriptedCredit(place, (uint)action.Params[0]));
        // a credit alone can be replaced by the spell which gives it
        if (action.Id != SmartActionType.CallKilledMonster || e.Actions!.Count > 1)
            creature.EventsWithMore.Add(place.Index);
        creature.Dies |= action.Id == SmartActionType.Die;
        if (action.Id == SmartActionType.UpdateTemplate)
            creature.Becomes.Add((uint)action.Params[0]);
        if (action.Id == SmartActionType.Despawn && IsAlways && creature.AwaitedHits.TryGetValue(place.Index, out var hit))
            creature.EndsOfHits.Add(new ScriptedHitEnd(place, hit, listTime.Max + (int)action.Params[0]));
        int? comesAfter = chance != Always || !IsPlain ? null : e.Id switch
        {
            SmartEventType.Aggro => 0,
            SmartEventType.UpdateInCombat => (int)e.Params[1],
            _ => null
        };
        creature.Others.Add(new ScriptedOther(place, NameOf(action), action.Id switch
        {
            SmartActionType.Die or SmartActionType.Evade => comesAfter,
            SmartActionType.Despawn => comesAfter + (int)action.Params[0],
            _ => null
        }));
    }

    // ---- what is started, but not compared with the fights -----------------------------------------

    private async Task AddList(long list)
    {
        var started = creature.StartedBy(place);
        foreach (var action in (await readList(list)).SelectMany(listed => listed.Actions ?? []))
            AddElsewhere(started, action);
    }

    private void AddElsewhere(StartedScript started, SmartAction action)
    {
        switch (action.Id)
        {
            case SmartActionType.Cast or SmartActionType.SelfCast or SmartActionType.InvokerCast:
                started.Casts.Add((uint)action.Params[0]);
                break;
            case SmartActionType.Talk when action.Source.SpeakerOf(0) == 0:
                started.Lines.AddRange(texts[action.Params[0]]);
                break;
            case SmartActionType.Emote or SmartActionType.RandomEmote when action.Source is null or { Id: SmartTargetType.None or SmartTargetType.Self }:
                started.Emotes.UnionWith(EmotesOf(action));
                break;
            case SmartActionType.Die when action.Source.SpeakerOf(0) == 0:
                creature.Dies = true;
                break;
            case SmartActionType.UpdateTemplate when action.Source.SpeakerOf(0) == 0:
                creature.Becomes.Add((uint)action.Params[0]);
                break;
        }
    }

    private static IEnumerable<uint> EmotesOf(SmartAction action) => action.Params.Where(p => p != 0).Select(p => (uint)p);

    /// <summary>A draft tells only the number, the editor knows the names.</summary>
    private static string NameOf(SmartAction action) => Enum.IsDefined(action.Id) ? $"{action.Id} ({(int)action.Id})" : action.Name is { } name ? $"{name} ({(int)action.Id})" : $"{(int)action.Id}";
}
