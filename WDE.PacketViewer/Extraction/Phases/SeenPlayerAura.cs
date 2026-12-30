using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Phases;

/// <summary>What the sniffs tell of an aura which the player has at some places, or between some quests.</summary>
public sealed class SeenPlayerAura(uint spell)
{
    /// <summary>The server updates the area auras together with the quest, and right before it tells the new area.</summary>
    private const int SameMomentMs = 1500;
    /// <summary>With each step of a quest the server takes all auras of the area and gives them again at once, that is no end.</summary>
    private const int RenewalMs = 100;

    private readonly SortedSet<int> areas = [];
    private bool hasAura, endedInZone, gotElsewhere;
    /// <summary>The player got it in this sniff before any quest did something.</summary>
    private bool cameWithoutQuest;
    /// <summary>The player of this sniff rewarded the quest which ends it.</summary>
    private bool endedByQuest;

    public uint Spell => spell;
    /// <summary>The first one, 0 = not known.</summary>
    public int Zone { get; private set; }
    /// <summary>The areas of the zone which have it, empty = the whole zone as far as it is known.</summary>
    public IReadOnlyCollection<int> Areas => endedInZone ? areas : [];
    /// <summary>The quests which give it and take it away, 0 = not seen.</summary>
    public uint Start { get; private set; }
    public uint End { get; private set; }
    /// <summary>True = the quest only has to be taken, false = it has to be rewarded.</summary>
    public bool StartActive { get; private set; }
    /// <summary>Without the ones which the player had from the start of the sniff.</summary>
    public int Applied { get; private set; }
    public int Removed { get; private set; }
    /// <summary>null = the player or nobody</summary>
    public string? Caster { get; private set; }
    /// <summary>Where the player was in the zone without it, 0 = never.</summary>
    public int MissedAtPacket { get; private set; }
    /// <summary>The player also got it in another zone, and no quest gave it: it is of the player, e.g. a talent, and not of the zone.</summary>
    public bool IsOfPlayer => gotElsewhere && Start == 0 && End == 0;
    /// <summary>The quests which were taken and not done each time when the player got it, null = the player never got it.</summary>
    private HashSet<uint>? inProgress;
    /// <summary>The quests whose last objective was done when it went.</summary>
    private readonly HashSet<uint> done = [];
    /// <summary>The player has it while this quest is taken and its objectives are not done, 0 = nothing tells that.</summary>
    public uint WhileInProgress => End == 0 && inProgress != null ? done.FirstOrDefault(inProgress.Contains) : 0;
    /// <summary>Quests whose objectives were done when it went, and nobody saw that they were taken before it came.</summary>
    public IReadOnlyCollection<uint> MaybeEndedBy => End == 0 && WhileInProgress == 0 ? done : [];
    /// <summary>These were in progress each time when it came: rather one of them is needed for it.</summary>
    public IReadOnlyCollection<uint> MaybeNeeded => Start == 0 && WhileInProgress == 0 && inProgress is { Count: <= MaxMaybeNeeded } ? inProgress : [];
    /// <summary>With more of them nothing tells which.</summary>
    private const int MaxMaybeNeeded = 3;
    private int appliedAtExit;
    /// <summary>The player got it mostly when leaving a vehicle: it takes the place of the aura of the ride.</summary>
    public bool ComesAfterRide => appliedAtExit > 0 && appliedAtExit * 2 >= Applied;
    private readonly Dictionary<uint, int> appliedAtEndOf = new();
    /// <summary>The player got it mostly in the moment in which this one was over: a step of a chain, 0 = it was not so.</summary>
    public uint ComesAfterAura => appliedAtEndOf.Where(a => a.Value * 2 >= Applied).OrderByDescending(a => a.Value).FirstOrDefault().Key;
    /// <summary>It went when the player left the area, and came back with them, though no quest did anything then: the area gives it.</summary>
    public bool ComesWithArea { get; private set; }
    public List<int> Packets { get; } = [];

    /// <summary>The same quest took it and gave it back, so it is not known what the aura depends on.</summary>
    /// <returns>0 = it was not so</returns>
    public uint ForgetRenewal()
    {
        if (Start == 0 || StartActive || Start != End)
            return 0;
        var quest = Start;
        Start = End = 0;
        return quest;
    }

    /// <summary>It was taken and given again at once: the player has it, but nothing changed.</summary>
    private void Renew(AreaChange place)
    {
        if (!hasAura)
            cameWithoutQuest |= Start == 0;
        hasAura = true;
        Visit(place);
    }

    private void Apply(SniffEvent applied, SniffEvent? step, AreaChange place, bool isFromStart, bool atExit, QuestProgress quests)
    {
        var going = quests.InProgressAt(applied.TimeMs);
        if (inProgress == null)
            inProgress = [.. going];
        else
            inProgress.IntersectWith(going);
        hasAura = true;
        if (!isFromStart)
            Applied++;
        if (!isFromStart && atExit)
            appliedAtExit++;
        Packets.Add(applied.Packet);
        Visit(place);
        // the quest is still rewarded, so it does not end it
        if (End != 0 && endedByQuest && place.Zone == Zone && step?.Quest != End)
            End = 0;
        endedByQuest = false;
        gotElsewhere |= place.Zone != 0 && place.Zone != Zone;
        ComesWithArea |= step == null && !isFromStart && endedInZone;
        if (step == null)
            cameWithoutQuest |= Start == 0;
        // it was there before the quest, so that is not what gives it
        else if (Start == 0 && !cameWithoutQuest)
            (Start, StartActive) = (step.Quest!.Value, step.Type == SniffEventType.QuestAccept);
        if (applied.Target != null && applied.Target != applied.Guid)
            Caster ??= applied.Target;
    }

    private void Remove(SniffEvent removed, SniffEvent? step, AreaChange from, AreaChange to, QuestProgress quests)
    {
        done.UnionWith(quests.DoneAt(removed.TimeMs));
        hasAura = false;
        Removed++;
        Packets.Add(removed.Packet);
        if (step is { Type: SniffEventType.QuestReward } && End == 0)
            (End, endedByQuest) = (step.Quest!.Value, true);
        // it went because the player left the area, and not the zone
        if (step == null && from.Zone == Zone && to.Zone == Zone && from.Area != to.Area)
            endedInZone = true;
    }

    /// <summary>The player was at these places before it came for the first time.</summary>
    private void CameAfter(IEnumerable<AreaChange> before)
    {
        if (Zone != 0 && MissedAtPacket == 0)
            MissedAtPacket = before.FirstOrDefault(p => p.Zone == Zone).Packet;
    }

    private void Visit(AreaChange place)
    {
        if (hasAura)
        {
            if (Zone == 0)
                Zone = place.Zone;
            if (place.Zone == Zone && place.Area != 0)
                areas.Add(place.Area);
        }
        else if (Zone != 0 && place.Zone == Zone && MissedAtPacket == 0)
            MissedAtPacket = place.Packet;
    }

    /// <summary>Adds what one sniff tells. What an item of the player casts is not of a place.</summary>
    /// <param name="events">of the sniff</param>
    /// <param name="places">where the player was</param>
    /// <param name="player">the guid</param>
    /// <param name="isMeant">which spells are looked for</param>
    /// <param name="auras">by the spell, the new ones are added</param>
    public static void Read(IReadOnlyList<SniffEvent> events, IReadOnlyList<AreaChange> places, string player, Predicate<uint> isMeant, Dictionary<uint, SeenPlayerAura> auras)
    {
        foreach (var aura in auras.Values)
            aura.hasAura = aura.cameWithoutQuest = aura.endedByQuest = false;
        var progress = new QuestProgress(events, SameMomentMs);
        var questSteps = events.Where(e => e.Type is SniffEventType.QuestAccept or SniffEventType.QuestReward && e.Quest.HasValue).ToList();
        var ofItems = events.Where(e => e is { Type: SniffEventType.PlayerUseItem, Spell: not null }).Select(e => e.Spell!.Value).ToHashSet();
        var ofPlayer = events.Where(e => e.Guid == player && e is { Spell: not null, Type: SniffEventType.AuraApplied or SniffEventType.AuraRemoved }).ToList();
        var renewals = RenewalsOf(ofPlayer);
        var ends = EndsOfTimed(ofPlayer);
        var exits = events.Where(e => e.Guid == player && e.Type == SniffEventType.VehicleExit).Select(e => e.TimeMs).ToList();
        int next = 0, firstAuras = 0;
        AreaChange here = default;
        foreach (var e in ofPlayer)
        {
            var spell = e.Spell!.Value;
            if (firstAuras == 0)
                firstAuras = e.Packet;
            if (e.DurationMs.HasValue || ofItems.Contains(spell) || !isMeant(spell))
                continue;
            VisitUntil(e.TimeMs - SameMomentMs);
            // the next place is told right after the auras which it gives and takes
            var to = next < places.Count && places[next].TimeMs <= e.TimeMs + SameMomentMs ? places[next] : here;
            if (!auras.TryGetValue(spell, out var aura))
                aura = auras[spell] = new SeenPlayerAura(spell);
            if (renewals.Contains(e))
            {
                aura.Renew(here);
                continue;
            }
            var step = questSteps.Where(q => Math.Abs(q.TimeMs - e.TimeMs) <= SameMomentMs).MinBy(q => Math.Abs(q.TimeMs - e.TimeMs));
            if (e.Type == SniffEventType.AuraApplied && step == null && e.Packet != firstAuras)
                foreach (var before in ends[e.Packet])
                    aura.appliedAtEndOf[before] = aura.appliedAtEndOf.GetValueOrDefault(before) + 1;
            if (e.Type == SniffEventType.AuraApplied)
            {
                bool isFirst = aura.Packets.Count == 0;
                aura.Apply(e, step, to, e.Packet == firstAuras, exits.Exists(exit => Math.Abs(e.TimeMs - exit) <= SameMomentMs), progress);
                // (what the player has at the login was there before the first place)
                if (isFirst && e.TimeMs - ofPlayer[0].TimeMs > SameMomentMs)
                    aura.CameAfter(places.Take(next));
            }
            else
                aura.Remove(e, step, here, to, progress);
        }
        VisitUntil(long.MaxValue);

        // the auras which have come and gone by then are the ones which the place has
        void VisitUntil(long timeMs)
        {
            for (; next < places.Count && places[next].TimeMs <= timeMs; ++next)
            {
                here = places[next];
                foreach (var aura in auras.Values)
                    aura.Visit(here);
            }
        }
    }

    /// <summary>In milliseconds: with that difference the time of an aura was over.</summary>
    private const int EndsInTimeMs = 500;

    /// <returns>the auras whose time was over, by the packet of the end</returns>
    private static ILookup<int, uint> EndsOfTimed(IReadOnlyList<SniffEvent> auras)
    {
        var ends = new List<(int Packet, uint Spell)>();
        var untilMs = new Dictionary<uint, long>();
        foreach (var e in auras)
            if (e is { Type: SniffEventType.AuraApplied, DurationMs: > 0 and var duration })
                untilMs[e.Spell!.Value] = e.TimeMs + duration;
            else if (e.Type == SniffEventType.AuraRemoved && untilMs.Remove(e.Spell!.Value, out var until) && Math.Abs(e.TimeMs - until) <= EndsInTimeMs)
                ends.Add((e.Packet, e.Spell!.Value));
        return ends.ToLookup(e => e.Packet, e => e.Spell);
    }

    /// <summary>The auras which went and came back at once: both events.</summary>
    private static HashSet<SniffEvent> RenewalsOf(IReadOnlyList<SniffEvent> auras)
    {
        var renewals = new HashSet<SniffEvent>();
        var removed = new Dictionary<uint, SniffEvent>();
        foreach (var e in auras)
            if (e.Type == SniffEventType.AuraRemoved)
                removed[e.Spell!.Value] = e;
            else if (removed.Remove(e.Spell!.Value, out var before) && e.TimeMs - before.TimeMs <= RenewalMs)
            {
                renewals.Add(before);
                renewals.Add(e);
            }
        return renewals;
    }
}
