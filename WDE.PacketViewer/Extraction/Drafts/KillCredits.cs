using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>The credits for a quest which a script gives to the player: nobody died, nothing was used, and no spell gives them.</summary>
public static class KillCredits
{
    /// <summary>What gives a credit comes so shortly before it, or right after it.</summary>
    private const int CauseBeforeMs = 1500, CauseAfterMs = 300;

    /// <summary>The answer of a script comes at once.</summary>
    private const int SpellBeforeMs = 300;

    private const int MaxShownPackets = 5;

    /// <summary>Who gives a credit.</summary>
    /// <param name="Entry">null = not known</param>
    /// <param name="Guid">null = not known</param>
    /// <param name="IsActor">of the scene</param>
    /// <param name="IsHit">the spell of the player hit it right before the credit</param>
    private readonly record struct CreditGiver(uint? Entry, string? Guid, bool IsActor, bool IsHit)
    {
        /// <summary>It has just arrived where it goes to.</summary>
        public bool IsAtEndOfWay { get; init; }
        /// <summary>The spell hit it together with an actor of its entry: it does the same.</summary>
        public bool IsOfAnotherPlay { get; init; }
    }

    /// <summary>So long a way is the task of the player, e.g. to escort somebody.</summary>
    private const int LongWayMs = 5000;
    /// <summary>The server notices that somebody arrived with its next update.</summary>
    private const int AfterArrivalMs = 600;

    /// <summary>The death of the creature counts as one of another entry.</summary>
    public readonly record struct SharedKill(uint Entry, uint Credit);

    /// <summary>The creatures which die right before a credit, and whose template has it: they are often no actors.</summary>
    /// <param name="events">of the sniff</param>
    /// <param name="fromPacket">the first packet of the scene</param>
    /// <param name="toPacket">the last packet of the scene</param>
    /// <param name="database">of the templates</param>
    public static async Task<IReadOnlySet<SharedKill>> FindShared(IReadOnlyList<SniffEvent> events, int fromPacket, int toPacket, IDatabaseProvider database)
    {
        var found = new HashSet<SharedKill>();
        var dead = events.Where(e => e is { Type: SniffEventType.QuestKillCredit, Id: not null } && e.Packet >= fromPacket && e.Packet <= toPacket)
            .SelectMany(credit => events.Where(death => IsDeathBefore(death, credit)).Select(death => death.Entry!.Value)).ToHashSet();
        foreach (var entry in dead)
            if (await database.GetCreatureTemplate(entry) is { } template)
            {
                if (template.KillCredit1 != 0)
                    found.Add(new SharedKill(entry, template.KillCredit1));
                if (template.KillCredit2 != 0)
                    found.Add(new SharedKill(entry, template.KillCredit2));
            }
        return found;
    }

    private static bool IsDeathBefore(SniffEvent death, SniffEvent credit) => death is { Type: SniffEventType.Death, IsOfCreature: true, Entry: not null } && IsCause(death, credit);

    /// <summary>Adds a step for each credit next to a step of the scene. The packet does not tell who gives it: it is the one
    /// which the player hit with a spell right before, the actor the credit is for, or the one who does something in this moment.</summary>
    /// <param name="steps">of the scene, in their order</param>
    /// <param name="sceneStart">the time of the first step in the sniff</param>
    /// <param name="actors">the guids</param>
    /// <param name="objects">all objects of the sniff by the guid</param>
    /// <param name="events">of the sniff</param>
    /// <param name="fromPacket">the first packet of the scene</param>
    /// <param name="toPacket">the last packet of the scene</param>
    /// <param name="spells">of the client</param>
    /// <param name="shared">the credits of the creatures which die then</param>
    /// <param name="ofSpells">which the database gives already</param>
    /// <param name="notes">each credit is explained</param>
    public static void Add(List<SceneStep> steps, long sceneStart, IReadOnlyCollection<string> actors, IReadOnlyDictionary<string, SniffObjectInfo> objects,
        IReadOnlyList<SniffEvent> events, int fromPacket, int toPacket, IDbcSpellService spells, IReadOnlySet<SharedKill> shared, SpellScriptCredits ofSpells, List<string> notes)
    {
        var found = new List<(SniffEvent Credit, CreditGiver Giver)>();
        var given = new List<(SniffEvent Credit, SpellScriptCredits.Found By)>();
        // (a spell which hits several of them gives one credit for each)
        var rewarded = new HashSet<(int Packet, string Guid)>();
        foreach (var e in events)
        {
            // (the credit can come before the first step of the actor which was hit)
            if (e.Type != SniffEventType.QuestKillCredit || e.Packet > toPacket || e.Packet < fromPacket && sceneStart - e.TimeMs is < 0 or > CauseBeforeMs
                || e.Id is not { } credit || !IsOfScript(e, credit, events, spells, shared))
                continue;
            if (ofSpells.Of(e, events) is { } by)
            {
                given.Add((e, by));
                continue;
            }
            var time = e.TimeMs - sceneStart;
            var hit = FindHitCreature(FindSpellOfPlayer(e, events), e, actors, objects, events, rewarded);
            if (hit.Entry != credit && FindThankful(e, events) is { } thankful && !actors.Contains(thankful))
            {
                found.Add((e, new CreditGiver(credit, thankful, false, false)));
                continue;
            }
            if (hit.IsOfAnotherPlay)
                continue;
            // (the credit for a talk to an actor comes before its first line)
            if (e.Packet < fromPacket && !hit.IsActor && sceneStart - e.TimeMs > SceneBuilder.SameMomentMs && !(steps.Exists(s => s.Entry == credit) && FindTalk(e, events, SniffEventType.GossipSelect) != null))
                continue;
            if (hit is { Entry: { } hitEntry, Guid: { } hitGuid })
            {
                found.Add((e, hit));
                if (hit.IsActor)
                    Insert(e, credit, time, hitEntry, hitGuid, steps.Find(s => s.Actor == hitGuid)?.AppearedAt);
                continue;
            }
            if (steps.Where(s => s.Actor != null && time - s.Time is >= -CauseAfterMs and <= CauseBeforeMs).OrderBy(s => IsGone(s.Actor!, time)).ThenByDescending(s => s.Entry == credit)
                .ThenBy(s => Math.Abs(time - s.Time)).FirstOrDefault() is not { } next)
            {
                // (an escort: nobody does anything, but somebody has just come to the end of its way)
                var came = steps.Where(s => s is { Actor: not null, MovesMs: >= LongWayMs } && time - (s.Time + s.MovesMs) is >= -SceneBuilder.SameMomentMs and <= AfterArrivalMs).MaxBy(s => s.Time + s.MovesMs);
                found.Add((e, came == null ? default : new CreditGiver(came.Entry, null, true, false) { IsAtEndOfWay = true }));
                if (came != null)
                    Insert(e, credit, time, came.Entry, came.Actor!, came.AppearedAt);
                continue;
            }
            // (the script of a creature ends with its despawn)
            if (IsGone(next.Actor!, time) && steps.LastOrDefault(s => s.Actor != null && !IsGone(s.Actor, time)) is { } there)
                next = there;
            found.Add((e, new CreditGiver(next.Entry, null, true, false)));
            Insert(e, credit, Math.Abs(time - next.Time) < SceneBuilder.SameMomentMs ? next.Time : time, next.Entry, next.Actor!, next.AppearedAt);
        }
        foreach (var same in given.GroupBy(g => (g.By.Script, g.Credit.Id, g.Credit.Quest)))
        {
            var packets = same.ToList().First(MaxShownPackets, g => g.Credit.Packet.ToString());
            notes.Add($"The player gets the credit {same.Key.Id} of the quest {same.Key.Quest} (packet {packets}) from the script of the spell {spells.Named(same.Key.Script.Spell)}, which the database has: " +
                $"{((long)same.Key.Script.DelayMs).Seconds()} after the hit there, {same.First().By.AfterMs.Seconds()} after it in the sniff. It is not in the draft, otherwise it would come twice");
        }
        foreach (var same in found.GroupBy(f => (f.Credit.Id, f.Credit.Quest, f.Giver.Entry, f.Giver.IsActor, f.Giver.IsHit, f.Giver.IsAtEndOfWay)))
        {
            var (first, count) = (same.First().Credit, same.Count());
            var packets = same.ToList().First(MaxShownPackets, f => f.Credit.Packet.ToString());
            notes.Add($"The player gets the credit {first.Id} of the quest {first.Quest} " +
                $"{(count == 1 ? $"at {first.TimeMs - sceneStart} ms (packet {packets})" : $"{count} times (packets {packets})")}, " +
                "no death and no spell gives it: " +
                      (same.Key switch
                      {
                          { Entry: { } speaker, IsActor: false, IsHit: false } =>
                              $"{speaker} itself speaks to the player right after it, which is no actor of this scene " +
                              $"({string.Join(", ", same.Select(f => f.Giver.Guid).Distinct().Take(MaxShownPackets))}): it is of what the player did for it, and not in the draft",
                          { Entry: { } other, IsActor: false } =>
                              $"the player hit {other} right before it, which is no actor of this scene " +
                              $"({string.Join(", ", same.Select(f => f.Giver.Guid).Distinct().Take(MaxShownPackets))}): it is of its script, and not in the draft",
                          { Entry: { } hit, IsHit: true } => $"the draft gives it with the script of {hit}, which the player hit right before it",
                          { Entry: { } walker, IsAtEndOfWay: true } => $"{walker} arrives at the end of its way right before it, the draft gives it there",
                          { Entry: { } giver } => $"the draft gives it with the script of {giver}",
                          _ when FindTalk(first, events) is { } talk => $"the player begins to talk to {talk.Entry} right before it (packet {talk.Packet}). A quest whose objective is to talk needs nothing more, " +
                                                                        $"for another one the event 'gossip hello' of {talk.Entry} has to give the credit. It is not in the draft",
                          _ => "no actor does something in this moment, find out what gives it"
                      }) +
                      (FindAreaTrigger(first, events) is { } area
                          ? $". The player enters areatrigger {area} in this moment: its script can give it to the right player without a timer" : "") +
                      (!same.Key.IsHit && FindSpellOfPlayer(first, events)?.Spell is { } spell
                          ? $". Right before it the player casts {spells.Named(spell)} (packet {first.Packet} is the credit): " +
                          "rather a script answers to this spell, check it" : ""));
        }

        bool IsGone(string actor, long time) => steps.Exists(s => s.Kind == SceneStepKind.Despawn && s.Actor == actor && s.Time < time - SceneBuilder.SameMomentMs);

        void Insert(SniffEvent e, uint credit, long time, uint entry, string actor, long? appearedAt)
        {
            var at = steps.FindIndex(s => s.Time > time || s.Time == time && s.Packet > e.Packet);
            steps.Insert(at == -1 ? steps.Count : at, new SceneStep { Kind = SceneStepKind.KillCredit, Entry = entry, Actor = actor, AppearedAt = appearedAt,
                Time = Math.Max(time, 0), Packet = e.Packet, Id = credit, TargetsPlayer = true });
        }
    }

    /// <summary>Which the player enters right before the credit, null = none.</summary>
    private static uint? FindAreaTrigger(SniffEvent credit, IReadOnlyList<SniffEvent> events)
    {
        for (int i = events.FirstAt(credit.TimeMs - SpellBeforeMs); i < events.Count && events[i].TimeMs <= credit.TimeMs; ++i)
            if (events[i] is { Type: SniffEventType.PlayerEnterAreatrigger, Id: { } id })
                return id;
        return null;
    }

    /// <summary>The server answers when it gets the packet, but the sniff has the time of the client.</summary>
    private const int TalkBeforeMs = 1000;

    /// <summary>The player begins to talk to the creature of the credit right before it, or selects an option of it. null = no.</summary>
    private static SniffEvent? FindTalk(SniffEvent credit, IReadOnlyList<SniffEvent> events, SniffEventType type = SniffEventType.GossipHello)
    {
        SniffEvent? found = null;
        for (int i = events.FirstAt(credit.TimeMs - TalkBeforeMs); i < events.Count && events[i].TimeMs <= credit.TimeMs; ++i)
            if (events[i] is var talk && talk.Type == type && talk.Entry == credit.Id)
                found = talk;
        return found;
    }

    /// <summary>The creature of the credit speaks to the player at once: the credit is of what the player did for it, whatever else happens then.</summary>
    /// <returns>its guid, null = none does</returns>
    public static string? FindThankful(SniffEvent credit, IReadOnlyList<SniffEvent> events)
    {
        for (int i = events.FirstAt(credit.TimeMs); i < events.Count && events[i].TimeMs <= credit.TimeMs + CauseAfterMs; ++i)
            if (events[i] is { Type: SniffEventType.Chat, IsOfCreature: true, Guid: { } guid, Target: not null } line && line.Entry == credit.Id && line.Packet > credit.Packet)
                return guid;
        return null;
    }

    /// <summary>The last spell of a player before the credit, null = none.</summary>
    private static SniffEvent? FindSpellOfPlayer(SniffEvent credit, IReadOnlyList<SniffEvent> events)
    {
        SniffEvent? found = null;
        for (int i = events.FirstAt(credit.TimeMs - SpellBeforeMs); i < events.Count && events[i].TimeMs <= credit.TimeMs; ++i)
            // (what the player casts on itself then can be an answer of the same script)
            if (SceneTrigger.IsAimedByOwnPlayer(events[i]) && (found == null || !HitsOthers(found) || HitsOthers(events[i])))
                found = events[i];
        return found;

        static bool HitsOthers(SniffEvent spell) => spell.Target is { } target && target != spell.Guid || spell.Targets?.Exists(t => t != spell.Guid) == true;
    }

    /// <summary>An actor which was hit is the one who answers. When the spell hits several ones, each of them gives a credit.</summary>
    private static CreditGiver FindHitCreature(SniffEvent? spell, SniffEvent credit, IReadOnlyCollection<string> actors, IReadOnlyDictionary<string, SniffObjectInfo> objects,
        IReadOnlyList<SniffEvent> events, HashSet<(int Packet, string Guid)> rewarded)
    {
        if (spell == null)
            return default;
        var hit = (spell.Targets ?? []).Prepend(spell.Target).OfType<string>().Distinct().Where(guid => guid != spell.Guid && objects.GetValueOrDefault(guid) is { IsCreature: true, Entry: > 0 }).ToList();
        if (hit.Count == 0)
            return default;
        var open = hit.Where(guid => !rewarded.Contains((spell.Packet, guid))).ToList();
        var giver = open.Count == 0 ? hit.Find(actors.Contains) ?? hit[0]
            : hit.Count == 1 ? hit[0] : open.OrderBy(guid => NextDeed(events, guid, credit)).ThenBy(guid => actors.Contains(guid) ? 0 : 1).First();
        rewarded.Add((spell.Packet, giver));
        var (entry, isActor) = (objects[giver].Entry, actors.Contains(giver));
        return new CreditGiver(entry, giver, isActor, true) { IsOfAnotherPlay = !isActor && hit.Exists(guid => actors.Contains(guid) && objects[guid].Entry == entry) };
    }

    /// <returns>the packet of what it does right after the credit, the last one = nothing</returns>
    private static int NextDeed(IReadOnlyList<SniffEvent> events, string guid, SniffEvent credit)
    {
        for (int i = events.FirstAt(credit.TimeMs); i < events.Count && events[i].TimeMs <= credit.TimeMs + CauseAfterMs; ++i)
            if (events[i].Guid == guid && events[i].Packet > credit.Packet && SceneBuilder.IsStep(events[i]))
                return events[i].Packet;
        return int.MaxValue;
    }

    private static bool IsOfScript(SniffEvent e, uint credit, IReadOnlyList<SniffEvent> events, IDbcSpellService spells, IReadOnlySet<SharedKill> shared)
    {
        // an object which was used
        if (e.Guid != null && !e.IsOfCreature)
            return false;
        return SpellOf(e, credit, events, spells) == null &&
            // (not every packet tells who died)
            !CausesOf(e, events).Any(cause => cause.Type == SniffEventType.Death && (e.Guid != null ? cause.Guid == e.Guid : IsDeathBefore(cause, e) && (cause.Entry == credit || shared.Contains(new SharedKill(cause.Entry!.Value, credit)))));
    }

    private static bool IsCause(SniffEvent cause, SniffEvent credit) => cause.TimeMs - credit.TimeMs is >= -CauseBeforeMs and <= CauseAfterMs;

    /// <summary>What happens so close to the credit that it can be the reason.</summary>
    private static IEnumerable<SniffEvent> CausesOf(SniffEvent credit, IReadOnlyList<SniffEvent> events)
    {
        for (int i = events.FirstAt(credit.TimeMs - CauseBeforeMs); i < events.Count && events[i].TimeMs <= credit.TimeMs + CauseAfterMs; ++i)
            yield return events[i];
    }

    /// <summary>A spell gives it.</summary>
    /// <param name="credit">the event</param>
    /// <param name="events">of the sniff</param>
    /// <param name="spells">of the client</param>
    public static bool IsOfSpell(SniffEvent credit, IReadOnlyList<SniffEvent> events, IDbcSpellService spells) => credit.Id is { } id && SpellOf(credit, id, events, spells) != null;

    /// <returns>the spell which gives the credit, null = none</returns>
    private static uint? SpellOf(SniffEvent e, uint credit, IReadOnlyList<SniffEvent> events, IDbcSpellService spells) =>
        CausesOf(e, events).FirstOrDefault(cause => cause.Type is SniffEventType.SpellCast or SniffEventType.SpellCastStart && cause.Spell is { } spell && spells.GivesCredit(spell, credit))?.Spell;

    /// <summary>All credits in the range, whoever gives them.</summary>
    /// <param name="events">of the sniff</param>
    /// <param name="sceneStart">the time of the first step in the sniff</param>
    /// <param name="fromPacket">the first packet of the scene</param>
    /// <param name="toPacket">the last packet of the scene</param>
    /// <param name="spells">of the client</param>
    /// <param name="ofSpells">which the database gives already</param>
    public static IReadOnlyList<SeenCredit> Find(IReadOnlyList<SniffEvent> events, long sceneStart, int fromPacket, int toPacket, IDbcSpellService spells, SpellScriptCredits ofSpells) =>
        [.. events.Where(e => e.Type == SniffEventType.QuestKillCredit && e.Packet >= fromPacket && e.Packet <= toPacket && e.Id != null)
            .Select(e => new SeenCredit(e.Id!.Value, e.TimeMs - sceneStart, e.Packet, SpellOf(e, e.Id.Value, events, spells) ?? ofSpells.Of(e, events)?.Script.Spell))];
}
