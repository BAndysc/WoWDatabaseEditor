using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>What the player does in the middle of a packet range, so that another script starts.</summary>
/// <param name="What">the player does</param>
/// <param name="Packet">of it</param>
/// <param name="Actors">who acts then</param>
public readonly record struct NextScene(string What, int Packet, IReadOnlyList<uint> Actors);

/// <summary>A packet range can have the start of the next scene: what happens then does not wait for the one before.</summary>
public static class SceneEnd
{
    /// <param name="steps">of the scene, without the ones of the next scene afterwards</param>
    /// <param name="events">of the sniff</param>
    /// <param name="actors">the guids, the main one first</param>
    /// <param name="trigger">what starts the scene, null = not known</param>
    /// <param name="toPacket">the last packet of the scene</param>
    /// <param name="questsOfOthers">no actor gives or takes them</param>
    /// <returns>null = it is one scene</returns>
    public static NextScene? RemoveNext(List<SceneStep> steps, IReadOnlyList<SniffEvent> events, IReadOnlyList<string> actors, SceneTrigger? trigger, int toPacket, IReadOnlySet<uint>? questsOfOthers = null)
    {
        if (steps.Count < 2)
            return null;
        var (guids, main, first, last) = (actors.ToHashSet(), actors[0], steps.MinBy(s => s.Packet)!, steps.Max(s => s.Packet));
        var start = 0L;
        foreach (var e in events)
        {
            if (e.Packet <= first.Packet)
            {
                start = e.TimeMs - first.Time;
                continue;
            }
            // (the spells of a fight are no starts)
            if (e.Packet >= last || e.Packet > toPacket || e.Type == SniffEventType.CombatEnter && e.Guid != null && guids.Contains(e.Guid))
                return null;
            if (e.Quest is { } quest && questsOfOthers?.Contains(quest) == true)
                continue;
            if (SceneNotes.DescribeOfPlayer(e, guids) is not { } what || !IsSameStart(e, trigger) && !IsOfOthers(e) || IsOnNewcomer(e))
                continue;
            var next = steps.Where(s => s.Packet > e.Packet).ToList();
            steps.RemoveAll(s => s.Packet > e.Packet);
            return new NextScene(what, e.Packet, next.Select(s => s.Entry).Distinct().ToList());
        }
        return null;

        // (nobody can choose a target which is not there yet: the server casts it for the player, e.g. to get on what was summoned)
        bool IsOnNewcomer(SniffEvent e)
        {
            if (e.Type != SniffEventType.SpellCast)
                return false;
            for (int i = events.FirstOfPacket(e.Packet); i < events.Count && events[i].TimeMs <= e.TimeMs + SceneBuilder.SameMomentMs; ++i)
                if (events[i] is { Type: SniffEventType.Spawn, Guid: { } spawned } && guids.Contains(spawned) && e.IsOn(spawned))
                    return true;
            return false;
        }

        // only actors which had no part in it before go on, and at once
        bool IsOfOthers(SniffEvent e)
        {
            var before = steps.Where(s => s.Packet <= e.Packet).ToList();
            var rest = steps.Where(s => s.Packet > e.Packet).ToList();
            if (rest.Min(s => s.Time) + start - e.TimeMs > SceneTrigger.MaxDelay)
                return false;
            var after = rest.Select(s => s.Entry).ToHashSet();
            return before.Exists(s => s.Actor == main) && !before.Exists(s => after.Contains(s.Entry) || s.TargetEntry is { } target && after.Contains(target)
                || s.Kind == SceneStepKind.Summon && after.Contains(s.Id));
        }
    }

    /// <summary>The player selects the same option once more.</summary>
    private static bool IsSameStart(SniffEvent e, SceneTrigger? trigger) => trigger is { Kind: SceneTriggerKind.GossipSelect } && e.TimeMs > trigger.TimeMs &&
        SceneTrigger.Of(e) is { Kind: SceneTriggerKind.GossipSelect } again && (again.Id, again.Option, again.Entry) == (trigger.Id, trigger.Option, trigger.Entry);
}
