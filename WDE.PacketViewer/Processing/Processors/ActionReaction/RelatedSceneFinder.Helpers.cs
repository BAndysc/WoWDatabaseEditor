using System;
using System.Collections.Generic;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Processing.Processors.ActionReaction;

/// <content>Creatures and objects which come for a scene and go again.</content>
public sealed partial class RelatedSceneFinder
{
    private readonly Dictionary<string, Life> helpers = new();
    private readonly Dictionary<uint, List<Life>> helpersOfEntry = new();
    private readonly Dictionary<(uint helper, uint other), bool> companions = new();

    /// <summary>When an object came and when it went.</summary>
    private readonly record struct Life(string Guid, long From, long To)
    {
        public bool ComesOrGoesAt(long time) => Math.Abs(time - From) <= ActTimes.SameMomentMs || Math.Abs(time - To) <= ActTimes.SameMomentMs;
    }

    /// <summary>Creatures and objects which came and went again while the player watched, and the sniff doesn't tell who
    /// summoned them. What comes back to life stays, and what is killed disappears for another reason.</summary>
    private void FindHelpers()
    {
        foreach (var (guid, own) in eventsOf)
        {
            if (!CanAct(guid) || objects[guid] is not { Spawned: true, SummonedBy: null, SummonedByPlayer: false } info || events[own[0]].Type != SniffEventType.Spawn)
                continue;
            long from = events[own[0]].TimeMs;
            foreach (var index in own)
            {
                var e = events[index];
                if (e.TimeMs - from > MaxLife || e.Type is SniffEventType.Death or SniffEventType.CombatEnter)
                    break;
                if (e.Type != SniffEventType.Despawn)
                    continue;
                var life = new Life(guid, from, e.TimeMs);
                helpers[guid] = life;
                if (!helpersOfEntry.TryGetValue(info.Entry, out var all))
                    all = helpersOfEntry[info.Entry] = new List<Life>();
                all.Add(life);
                break;
            }
        }
    }

    /// <summary>The helper comes or goes just when the other one does something, and most of its kind do so.</summary>
    private bool IsHelperOf(Life helper, string other)
    {
        if (!objects.TryGetValue(other, out var info) || !objects.TryGetValue(helper.Guid, out var own) || !ActsWith(helper, other))
            return false;
        var key = (own.Entry, info.Entry);
        if (companions.TryGetValue(key, out var known))
            return known;
        int together = 0;
        var all = helpersOfEntry[own.Entry];
        foreach (var life in all)
            for (int i = events.FirstAt(life.From - ActTimes.SameMomentMs); i < events.Count && events[i].TimeMs <= life.To + ActTimes.SameMomentMs; ++i)
                if (events[i] is { Guid: { } guid } e && e.Entry == info.Entry && guid != life.Guid && life.ComesOrGoesAt(e.TimeMs) && IsActAt(guid, i))
                {
                    ++together;
                    break;
                }
        return companions[key] = together * 2 >= all.Count;
    }

    /// <summary>What was summoned goes, and a creature comes for it. (who comes back to life has nothing to do with what goes then)</summary>
    private bool IsChange(string goes, string comes) =>
        objects.TryGetValue(goes, out var old) && objects.TryGetValue(comes, out var next) && next is { Spawned: true, SummonedByPlayer: false, ObjectType: UniversalHighGuid.Creature or UniversalHighGuid.Vehicle } &&
        (helpers.ContainsKey(goes) || old.SummonedByPlayer) && old.Entry != next.Entry && (old.SummonedByPlayer || old.ObjectType == UniversalHighGuid.GameObject);

    private bool ActsWith(Life helper, string other)
    {
        if (!eventsOf.TryGetValue(other, out var own))
            return false;
        for (int k = FirstOf(own, helper.From - ActTimes.SameMomentMs); k < own.Count && events[own[k]].TimeMs <= helper.To + ActTimes.SameMomentMs; ++k)
            if (helper.ComesOrGoesAt(events[own[k]].TimeMs) && IsAct(own, k) && !InFight(own, k))
                return true;
        return false;
    }

    private bool ActsAt(string guid, long time)
    {
        if (!eventsOf.TryGetValue(guid, out var own))
            return false;
        for (int k = FirstOf(own, time - ActTimes.SameMomentMs); k < own.Count && events[own[k]].TimeMs <= time + ActTimes.SameMomentMs; ++k)
            if (events[own[k]].Type != SniffEventType.Move && IsAct(own, k) && !InFight(own, k))
                return true;
        return false;
    }

    private bool IsActAt(string guid, int index) => eventsOf.TryGetValue(guid, out var own) && IndexIn(own, index) is >= 0 and var k && IsAct(own, k) && !InFight(own, k);
}
