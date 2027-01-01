using System;
using System.Collections.Generic;
using System.Numerics;
using WDE.Common.Utils;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Processing.Processors.ActionReaction;

/// <content>One search: it begins with a packet and grows.</content>
public sealed partial class RelatedSceneFinder
{
    private sealed class Search
    {
        private readonly RelatedSceneFinder finder;
        private readonly IReadOnlyList<SniffEvent> events;
        private readonly long start;
        public readonly HashSet<string> Actors = new();
        /// <summary>Who the actors fight: they are shown, but who else they fight and what they do later is not the scene.</summary>
        public readonly HashSet<string> Opponents = new();
        /// <summary>The actors who were only near: who is near them is not near the scene.</summary>
        private readonly HashSet<string> neighbours = new();
        public long From, To;
        /// <summary>The packet is an action of the player: what begins right after it is its scene.</summary>
        public bool IsAction;
        /// <summary>The packet tells only a moment (a phase, an aura of the player): what goes on around it.</summary>
        public bool IsMoment;
        public int? Trigger;
        // of the lines of the actors
        private long firstLine = long.MaxValue / 2, lastLine = long.MinValue / 2;
        // it reaches no further
        private long earliest, latest;
        private uint? usedSpell;

        public Search(RelatedSceneFinder finder, long start)
        {
            this.finder = finder;
            events = finder.events;
            this.start = From = To = start;
            earliest = start - MaxLength;
            latest = start + MaxLength;
        }

        public void Start(string actor) => Add(actor);

        public void Start(SniffEvent e)
        {
            // (who it hits in a fight is found as for every other packet of the scene)
            if (e.Guid != null && finder.eventsOf.TryGetValue(e.Guid, out var own) && finder.InFight(own, finder.IndexIn(own, e)))
                Add(e.Guid);
            else
                AddParticipants(e);
            if (IsTrigger(e) || e.Guid == finder.player && e.Type is SniffEventType.SpellCast or SniffEventType.SpellCastStart)
                IsAction = true;
            else if (e.Guid == null || e.Guid == finder.player)
                IsMoment = true;
            if (e.Guid == null || e.Guid == finder.player)
                usedSpell ??= e.Spell;
        }

        /// <summary>The scene lies between two of them.</summary>
        private void Limit()
        {
            foreach (var actor in Actors)
                if (finder.beginnings.TryGetValue(actor, out var times))
                    foreach (var time in times)
                        if (time <= start)
                            earliest = Math.Max(earliest, time);
                        else
                        {
                            latest = Math.Min(latest, time - 1);
                            break;
                        }
        }

        public void Grow()
        {
            // each round adds an actor or widens the range, both have a limit
            bool changed = true;
            while (changed)
            {
                changed = false;
                Limit();
                foreach (var actor in Actors)
                    changed |= Extend(actor);
                changed |= Link();
                changed |= FindHelpers();
                if (!changed)
                    changed = FindTrigger();
            }
            FindObedient();
            FindOpponents();
            FindUsedObjects();
            FindChangedObjects();
            FindDead();
            FindAnswering();
        }

        /// <summary>Who comes or goes at the very moment when an actor does something, and whose helper an actor is.</summary>
        private bool FindHelpers()
        {
            bool changed = false;
            for (int i = events.FirstAt(From - ActTimes.SameMomentMs); i < events.Count && events[i].TimeMs <= To + ActTimes.SameMomentMs; ++i)
            {
                var e = events[i];
                if (e.Guid == null || Actors.Contains(e.Guid) || !finder.CanAct(e.Guid))
                    continue;
                if (e.Type is SniffEventType.Spawn or SniffEventType.Despawn && finder.helpers.TryGetValue(e.Guid, out var life) && IsHelper(life, e.TimeMs) ||
                    e.Type != SniffEventType.Move && IsScripted(e.Type) && HasHelper(e, i) || e.Type == SniffEventType.Despawn && IsAtChange(e, SniffEventType.Spawn))
                    changed |= Add(e.Guid);
            }
            return changed;
        }

        /// <summary>One comes at the very moment and place where a summoned one goes: its script did both.</summary>
        /// <param name="change">who comes or goes, no actor yet</param>
        /// <param name="ofActor">the opposite, what an actor does</param>
        private bool IsAtChange(SniffEvent change, SniffEventType ofActor)
        {
            for (int i = events.FirstAt(change.TimeMs - ChangeMs); i < events.Count && events[i].TimeMs <= change.TimeMs + ChangeMs; ++i)
                if (events[i] is { Guid: { } actor } e && e.Type == ofActor && Actors.Contains(actor) &&
                    (ofActor == SniffEventType.Spawn ? finder.IsChange(change.Guid!, actor) : finder.IsChange(actor, change.Guid!)) && IsClose(actor, change.Guid!, change.TimeMs))
                    return true;
            return false;
        }

        private bool IsHelper(Life life, long time)
        {
            foreach (var actor in Actors)
                if (IsClose(life.Guid, actor, time) && finder.IsHelperOf(life, actor))
                    return true;
            return false;
        }

        private bool HasHelper(SniffEvent e, int index)
        {
            foreach (var actor in Actors)
                if (finder.helpers.TryGetValue(actor, out var life) && life.ComesOrGoesAt(e.TimeMs) && finder.IsActAt(e.Guid!, index) && IsClose(actor, e.Guid!, e.TimeMs) &&
                    finder.IsHelperOf(life, e.Guid!))
                    return true;
            return false;
        }

        private bool IsClose(string one, string other, long time) =>
            finder.PlaceAt(one, time) is { } a && finder.PlaceAt(other, time) is { } b && Vector3.Distance(a, b) <= HelperDistance;

        /// <summary>After the actors and the range are known: they change neither, so what is found does not depend on
        /// the packet the search began with.</summary>
        private void FindOpponents()
        {
            for (int i = events.FirstAt(From); i < events.Count && events[i].TimeMs <= To && Actors.Count + Opponents.Count < MaxActors; ++i)
            {
                var e = events[i];
                if (e.Guid == null || e.Target == null && e.Targets == null || !IsScripted(e.Type) || !finder.eventsOf.TryGetValue(e.Guid, out var own))
                    continue;
                int k = IndexIn(own, i);
                if (Actors.Contains(e.Guid))
                {
                    if (finder.IsAct(own, k) && finder.InFight(own, k))
                        AddParticipants(e, true);
                }
                else if (finder.CanAct(e.Guid) && Involves(e) && finder.IsAct(own, k) && finder.InFight(own, k))
                    Add(e.Guid, true);
            }
        }

        /// <summary>Who does the same as others right after a line: shown, but what the crowd does later is not the scene.</summary>
        private void FindObedient()
        {
            long line = long.MinValue / 2;
            for (int i = events.FirstAt(From); i < events.Count && events[i].TimeMs <= Math.Max(To, line + OrderDelay); ++i)
            {
                var e = events[i];
                if (e.Guid == null)
                    continue;
                if (e.Type == SniffEventType.Chat && Actors.Contains(e.Guid))
                    line = e.TimeMs;
                else if (finder.unisons.Contains(i) && e.TimeMs - line <= OrderDelay && !Actors.Contains(e.Guid) && Near(finder.PlaceAt(e.Guid, e.TimeMs), e.TimeMs, TalkDistance) && Add(e.Guid, true))
                    To = Math.Max(To, e.TimeMs);
            }
        }

        /// <summary>Who always comes, goes or casts when an actor says or casts something, also in a fight.</summary>
        private void FindAnswering()
        {
            for (int i = events.FirstAt(From - ActTimes.SameMomentMs); i < events.Count && events[i].TimeMs <= To + ActTimes.SameMomentMs; ++i)
                if (events[i] is { Guid: { } guid, Entry: not null } e && !Actors.Contains(guid) && finder.CanAct(guid) && finder.IsAnswer(e) && IsWithAct(e))
                    Add(guid, true);
        }

        private bool IsWithAct(SniffEvent e)
        {
            for (int i = events.FirstAt(e.TimeMs - ActTimes.SameMomentMs); i < events.Count && events[i].TimeMs <= e.TimeMs + ActTimes.SameMomentMs; ++i)
                if (events[i] is { Guid: { } guid, Entry: not null } act && IsOrder(act.Type) && Actors.Contains(guid) && finder.timesOfAct.AreAlwaysTogether(ActOfEntry.Of(e), ActOfEntry.Of(act)))
                    return true;
            return false;
        }

        /// <summary>Whose death an actor comments.</summary>
        private void FindDead()
        {
            for (int i = events.FirstAt(From - ActTimes.SameMomentMs); i < events.Count && events[i].TimeMs <= To; ++i)
                if (events[i] is { Type: SniffEventType.Death, Guid: { } guid } e && !Actors.Contains(guid) && Near(finder.PlaceAt(guid, e.TimeMs), e.TimeMs, TalkDistance) && IsCommented(i))
                    Add(guid, true);
        }

        private bool IsCommented(int death)
        {
            for (int i = death + 1; i < events.Count && events[i].TimeMs <= events[death].TimeMs + ActTimes.SameMomentMs; ++i)
                if (events[i] is { Type: SniffEventType.Chat, Guid: { } guid } line && Actors.Contains(guid) && !finder.IsHabit(line, true))
                    return true;
            return false;
        }

        /// <summary>The player can use them before and after it too, so they don't widen it either.</summary>
        private void FindUsedObjects()
        {
            for (int i = events.FirstAt(From); i < events.Count && events[i].TimeMs <= To; ++i)
                if (events[i] is { Type: SniffEventType.PlayerUseGameobject, Guid: { } guid } e && !Actors.Contains(guid) && Near(finder.PlaceAt(guid, e.TimeMs), e.TimeMs, UsedObjectDistance))
                    Add(guid, true);
        }

        /// <summary>What changes right next to an actor, e.g. the cage from which it is set free, by a spell or by another player: it speaks only when it is out.</summary>
        private void FindChangedObjects()
        {
            for (int i = events.FirstAt(From - TriggerDelay); i < events.Count && events[i].TimeMs <= To; ++i)
                if (events[i] is { Type: SniffEventType.GameobjectState, Guid: { } guid } e && !Actors.Contains(guid) && Near(finder.PlaceAt(guid, e.TimeMs), e.TimeMs, ChangedObjectDistance))
                    Add(guid, true);
        }

        private bool AddParticipants(SniffEvent e, bool fight = false)
        {
            bool added = Add(e.Guid) | Add(e.Target, fight);
            if (e.Targets is { Count: <= MaxHits } targets)
                foreach (var target in targets)
                    added |= Add(target, fight);
            return added;
        }

        private bool Add(string? guid, bool fight = false)
        {
            if (guid == null || !finder.CanAct(guid))
                return false;
            if (Actors.Contains(guid))
                return !fight && neighbours.Remove(guid);
            return Actors.Count + Opponents.Count < MaxActors && (fight ? Opponents : Actors).Add(guid);
        }

        /// <summary>It says what an actor of its entry said some time ago or will say, e.g. everybody whom the player sets free
        /// thanks for it: each of them has a scene of its own.</summary>
        private bool IsOfOtherPlay(SniffEvent e)
        {
            if (e is not { Type: SniffEventType.Chat, Entry: { } entry } || !finder.speakers.TryGetValue((entry, ActOfEntry.IdOf(e)), out var said))
                return false;
            foreach (var index in said)
                if (events[index] is var other && other.Guid != e.Guid && Math.Abs(other.TimeMs - e.TimeMs) > OrderDelay && Actors.Contains(other.Guid!))
                    return true;
            return false;
        }

        private bool AddNeighbour(string guid) => Add(guid) && neighbours.Add(guid);

        private bool AnyActsAt(long time)
        {
            foreach (var actor in Actors)
                if (finder.ActsAt(actor, time))
                    return true;
            return false;
        }

        private bool Involves(SniffEvent e)
        {
            if (e.Target != null && Actors.Contains(e.Target))
                return true;
            if (e.Targets is { Count: <= MaxHits } targets)
                foreach (var target in targets)
                    if (Actors.Contains(target))
                        return true;
            return false;
        }

        /// <summary>Widens the range over what the actor does with pauses shorter than <see cref="MaxPause"/>.</summary>
        private bool Extend(string actor)
        {
            if (!finder.eventsOf.TryGetValue(actor, out var own))
                return false;
            long from = From, to = To, first = firstLine, last = lastLine;
            // a walk, a fight or the life of a summon which began long before can still go on
            for (int k = finder.FirstOf(own, From - MaxPauseOfTalk - MaxLength); k < own.Count; ++k)
            {
                var e = events[own[k]];
                if (e.TimeMs > Math.Max(To + MaxPause, lastLine + MaxPauseOfTalk))
                    break;
                if (e.TimeMs > latest)
                    break;
                if (!finder.IsAct(own, k))
                    continue;
                long end = finder.EndOf(own, k);
                if (end < earliest)
                    continue;
                // (not what is said again and again: such lines would join an hour of a town)
                bool line = e.Type == SniffEventType.Chat && !finder.IsHabit(e, true);
                if (end < From - MaxPause && !(line && e.TimeMs >= firstLine - MaxPauseOfTalk) ||
                    e.TimeMs > To + MaxPause && !(line && e.TimeMs <= lastLine + MaxPauseOfTalk))
                    continue;
                // (only ever wider, or the search would not end)
                From = Math.Min(From, Math.Max(e.TimeMs, earliest));
                To = Math.Max(To, Math.Min(end, latest));
                if (line)
                {
                    firstLine = Math.Min(firstLine, e.TimeMs);
                    lastLine = Math.Max(lastLine, e.TimeMs);
                }
            }
            return From != from || To != to || firstLine != first || lastLine != last;
        }

        /// <summary>Who the actors act on, who acts on them, and who appears or speaks next to them.</summary>
        private bool Link()
        {
            bool changed = false;
            // who joins in after a pause is still of the scene, as what the actors do then is
            for (int i = events.FirstAt(Math.Max(earliest, From - MaxPause)); i < events.Count && events[i].TimeMs <= Math.Min(latest, To + MaxPause); ++i)
            {
                var e = events[i];
                if (e.Guid == null || !IsScripted(e.Type))
                    continue;
                if (e.Guid == finder.player)
                {
                    // the item or the spell which the player used, on whom
                    if (usedSpell != null && e.Spell == usedSpell && e.Type == SniffEventType.SpellCast && e.TimeMs >= start && e.TimeMs <= start + TriggerDelay)
                        changed |= AddParticipants(e);
                    continue;
                }
                if (!finder.eventsOf.TryGetValue(e.Guid, out var own))
                    continue;
                int k = IndexIn(own, i);
                if (Actors.Contains(e.Guid))
                {
                    if (finder.IsAct(own, k) && !finder.InFight(own, k))
                        changed |= AddParticipants(e);
                }
                else if (!finder.CanAct(e.Guid))
                    continue;
                else if (Involves(e))
                    changed |= finder.IsAct(own, k) && !finder.InFight(own, k) && Add(e.Guid);
                else if (e.Type == SniffEventType.Spawn)
                    changed |= (Summoned(e, own, k) || IsAtChange(e, SniffEventType.Despawn)) && Add(e.Guid);
                // (what the player summoned follows it and speaks next to any scene)
                else if (IsHeardOrSeen(e.Type))
                    changed |= finder.objects[e.Guid] is not { SummonedByPlayer: true } && !finder.InFight(own, k) && !finder.IsHabit(e, true) &&
                               !IsOfOtherPlay(e) && (!finder.IsOfCrowd(e) || e.Type != SniffEventType.Chat && AnyActsAt(e.TimeMs)) &&
                               Near(finder.PlaceAt(e.Guid, e.TimeMs), e.TimeMs, TalkDistance) && AddNeighbour(e.Guid);
            }
            // who summoned an actor
            foreach (var actor in Actors)
                if (finder.objects.TryGetValue(actor, out var info) && info.SummonedBy is { } summoner && Add(summoner))
                    return true;
            return changed;
        }

        private bool Summoned(SniffEvent spawn, List<int> own, int k)
        {
            var info = finder.objects.GetValueOrDefault(spawn.Guid!);
            if (info?.SummonedBy is { } summoner && Actors.Contains(summoner))
                return true;
            // the rest belongs to what the player did right before: its guardians and what comes back to life appear anywhere
            if (!(IsAction && spawn.TimeMs >= start && spawn.TimeMs <= start + TriggerDelay || Triggered(own[k])))
                return false;
            if (info != null && IsSummon(info))
                return finder.IsOfOwnPlayer(info) || info is { SummonedBy: null, CreatedBySpell: { } spell } && CastBefore(spell, own[k]);
            // and it does something then; who comes from far away tells the player so
            if (spawn.Position is not { } p)
                return false;
            var isNear = Near(new Vector3(p[0], p[1], p[2]), spawn.TimeMs, SpawnDistance);
            for (int next = k + 1; next < own.Count && events[own[next]].TimeMs <= spawn.TimeMs + (isNear ? MaxPause : TriggerDelay); ++next)
                if (isNear ? finder.IsAct(own, next) : events[own[next]] is { Type: SniffEventType.Chat, Target: { } target } && target == finder.player)
                    return true;
            return false;
        }

        /// <summary>The player or an actor cast it right before the event.</summary>
        private bool CastBefore(uint spell, int index)
        {
            for (int i = index - 1; i >= 0 && events[i].TimeMs >= events[index].TimeMs - TriggerDelay; --i)
                if (events[i] is { Type: SniffEventType.SpellCast or SniffEventType.SpellCastStart, Guid: { } caster } && events[i].Spell == spell && (caster == finder.player || Actors.Contains(caster)))
                    return true;
            return false;
        }

        /// <summary>The player did something with an actor right before the event.</summary>
        private bool Triggered(int index)
        {
            for (int i = index - 1; i >= 0 && events[i].TimeMs >= events[index].TimeMs - TriggerDelay; --i)
                if (IsTrigger(events[i]) && (events[i].Packet == Trigger || events[i].Guid is { } guid && Actors.Contains(guid)))
                    return true;
            return false;
        }

        private bool Near(Vector3? place, long time, float distance)
        {
            if (place is not { } at)
                return false;
            foreach (var actor in Actors)
                if (!neighbours.Contains(actor) && finder.PlaceAt(actor, time) is { } other && Vector3.Distance(at, other) <= distance)
                    return true;
            return (IsAction || IsMoment) && finder.PlayerAt(start) is { } playerAt && Vector3.Distance(at, playerAt) <= distance;
        }

        /// <summary>The last thing the player did right before the scene, with whom.</summary>
        private bool FindTrigger()
        {
            int first = events.FirstAt(From);
            for (int i = first - 1; i >= 0 && events[i].TimeMs >= From - TriggerDelay; --i)
            {
                var e = events[i];
                if (!IsTrigger(e) || e.TimeMs < earliest)
                    continue;
                // (one with an actor is a part of the scene already) somebody else far away, e.g. a vendor: only when it
                // made the player summon an actor
                if (e.Guid != null && finder.PlaceAt(e.Guid, e.TimeMs) is { } place && !Near(place, e.TimeMs, TalkDistance) && AnyPlace(e.TimeMs) &&
                    !SummonedAfter(e.TimeMs))
                    return false;
                Trigger = e.Packet;
                From = e.TimeMs;
                Add(e.Guid);
                return true;
            }
            return false;
        }

        private bool SummonedAfter(long time)
        {
            foreach (var actor in Actors)
                if (finder.objects.TryGetValue(actor, out var info) && finder.IsOfOwnPlayer(info) && IsSummon(info) &&
                    finder.eventsOf.TryGetValue(actor, out var own) && events[own[0]] is { Type: SniffEventType.Spawn } spawn &&
                    spawn.TimeMs >= time && spawn.TimeMs <= time + TriggerDelay)
                    return true;
            return false;
        }

        private bool AnyPlace(long time)
        {
            foreach (var actor in Actors)
                if (finder.PlaceAt(actor, time) != null)
                    return true;
            return false;
        }

        public HashSet<string> AllActors()
        {
            Actors.UnionWith(Opponents);
            return Actors;
        }

        public List<int> PacketsOfPlayer(int first, int last, int packet)
        {
            var packets = new List<int> { packet };
            // the spells of the scene, their auras on the player belong to it too; and those of the items the player used
            HashSet<uint> spells = new(), used = new();
            long lastUse = long.MinValue / 2;
            for (int i = first; i <= last; ++i)
            {
                var e = events[i];
                if (e.Type == SniffEventType.PlayerUseGameobject && e.Guid != null && Actors.Contains(e.Guid))
                    lastUse = e.TimeMs;
                if (e.Spell is not { } spell)
                    continue;
                if (e.Type == SniffEventType.PlayerUseItem || e.Type == SniffEventType.SpellCast && e.Guid == finder.player && e.TimeMs - lastUse <= UseDelay)
                    used.Add(spell);
                else if (e.Guid != null && e.Type == SniffEventType.SpellCast && (Actors.Contains(e.Guid) || e.Guid == finder.player && Involves(e)))
                    spells.Add(spell);
            }
            for (int i = first; i <= last; ++i)
            {
                var e = events[i];
                if (e.Packet == packet || e.Guid != null && e.Guid != finder.player)
                    continue;
                bool belongs = e.Type switch
                {
                    SniffEventType.AuraApplied or SniffEventType.AuraRemoved => e.Spell is { } spell && (spells.Contains(spell) || used.Contains(spell)) || e.Target != null && Actors.Contains(e.Target),
                    SniffEventType.SpellCast or SniffEventType.SpellCastStart or SniffEventType.SpellCastFailed => e.Spell is { } spell && used.Contains(spell) || Involves(e),
                    SniffEventType.PlayerLeaveAreatrigger => false,
                    SniffEventType.PlayerEnterAreatrigger => e.Packet == Trigger,
                    // the rest of what the player does is its own fight
                    _ => e.Guid == null || e.Type is SniffEventType.VehicleEnter or SniffEventType.VehicleExit or SniffEventType.Move or SniffEventType.Jump or SniffEventType.Death or SniffEventType.DisplayChanged or SniffEventType.FactionChanged ||
                         e.Type.IsQuest()
                };
                if (belongs && packets[^1] != e.Packet)
                    packets.Add(e.Packet);
            }
            return packets;
        }
    }
}
