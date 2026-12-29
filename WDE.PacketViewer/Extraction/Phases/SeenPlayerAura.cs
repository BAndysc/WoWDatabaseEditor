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

    private readonly SortedSet<int> areas = [];
    private bool hasAura, endedInZone, gotElsewhere;
    /// <summary>The player got it in this sniff before any quest did something.</summary>
    private bool cameWithoutQuest;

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
    /// <summary>Where the player came into the zone and did not get it, 0 = never.</summary>
    public int MissedAtPacket { get; private set; }
    /// <summary>The player also got it in another zone, and no quest gave it: it is of the player, e.g. a talent, and not of the zone.</summary>
    public bool IsOfPlayer => gotElsewhere && Start == 0 && End == 0;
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

    private void Apply(SniffEvent applied, SniffEvent? step, AreaChange place, bool isFromStart)
    {
        hasAura = true;
        if (!isFromStart)
            Applied++;
        Packets.Add(applied.Packet);
        Visit(place);
        gotElsewhere |= place.Zone != 0 && place.Zone != Zone;
        if (step == null)
            cameWithoutQuest |= Start == 0;
        // it was there before the quest, so that is not what gives it
        else if (Start == 0 && !cameWithoutQuest)
            (Start, StartActive) = (step.Quest!.Value, step.Type == SniffEventType.QuestAccept);
        if (applied.Target != null && applied.Target != applied.Guid)
            Caster ??= applied.Target;
    }

    private void Remove(SniffEvent removed, SniffEvent? step, AreaChange from, AreaChange to)
    {
        hasAura = false;
        Removed++;
        Packets.Add(removed.Packet);
        if (step is { Type: SniffEventType.QuestReward } && End == 0)
            End = step.Quest!.Value;
        // it went because the player left the area, and not the zone
        if (step == null && from.Zone == Zone && to.Zone == Zone && from.Area != to.Area)
            endedInZone = true;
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
            aura.hasAura = aura.cameWithoutQuest = false;
        var questSteps = events.Where(e => e.Type is SniffEventType.QuestAccept or SniffEventType.QuestReward && e.Quest.HasValue).ToList();
        var ofItems = events.Where(e => e is { Type: SniffEventType.PlayerUseItem, Spell: not null }).Select(e => e.Spell!.Value).ToHashSet();
        int next = 0, firstAuras = 0;
        AreaChange here = default;
        foreach (var e in events)
        {
            if (e.Guid != player || e.Spell is not { } spell || e.Type is not (SniffEventType.AuraApplied or SniffEventType.AuraRemoved))
                continue;
            if (firstAuras == 0)
                firstAuras = e.Packet;
            if (e.DurationMs.HasValue || ofItems.Contains(spell) || !isMeant(spell))
                continue;
            VisitUntil(e.TimeMs - SameMomentMs);
            // the next place is told right after the auras which it gives and takes
            var to = next < places.Count && places[next].TimeMs <= e.TimeMs + SameMomentMs ? places[next] : here;
            if (!auras.TryGetValue(spell, out var aura))
                aura = auras[spell] = new SeenPlayerAura(spell);
            var step = questSteps.Where(q => Math.Abs(q.TimeMs - e.TimeMs) <= SameMomentMs).MinBy(q => Math.Abs(q.TimeMs - e.TimeMs));
            if (e.Type == SniffEventType.AuraApplied)
                aura.Apply(e, step, to, e.Packet == firstAuras);
            else
                aura.Remove(e, step, here, to);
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
}
