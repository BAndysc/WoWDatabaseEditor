using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Processing.Processors.ActionReaction;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Creatures which belong to a scene and come during it, e.g. invisible helpers: a script has to summon them.</summary>
public static class SceneSummons
{
    /// <summary>Who is summoned for the first line can be there a moment before it.</summary>
    private const int BeforeLineMs = 1500;
    /// <summary>So many other ones of the entry come without the speaker: they come anyway, e.g. for a battle nearby.</summary>
    private const int ManyWithoutIt = 5;

    /// <param name="related">of the sniff</param>
    /// <param name="events">of the sniff</param>
    /// <param name="objects">all of the sniff by the guid</param>
    /// <param name="actors">the guids of the known ones. (others of their entries come on their own)</param>
    /// <param name="first">what the scene begins with</param>
    /// <param name="endMs">of the scene, in the time of the sniff</param>
    /// <returns>their spawns in the order of time, without the ones which a spell or the player summons</returns>
    public static List<SniffEvent> Find(RelatedSceneFinder related, IReadOnlyList<SniffEvent> events, IReadOnlyDictionary<string, SniffObjectInfo> objects,
        IReadOnlySet<string> actors, SniffEvent first, long endMs)
    {
        if (related.Find(first.Packet, first.TimeMs, first.Guid, out _) is not { } scene)
            return [];
        var known = actors.Select(a => objects.GetValueOrDefault(a)?.Entry).ToHashSet();
        var members = scene.Actors.Where(a => objects.TryGetValue(a, out var member) && !known.Contains(member.Entry) &&
            member is { ObjectType: UniversalHighGuid.Creature or UniversalHighGuid.Vehicle, Spawned: true, SummonedByPlayer: false, CreatedBySpell: null or 0, IsPassenger: false }).ToHashSet();
        var spawns = new List<SniffEvent>();
        for (int i = events.FirstAt(first.TimeMs - BeforeLineMs); members.Count > 0 && i < events.Count && events[i].TimeMs <= endMs; ++i)
            if (events[i] is { Type: SniffEventType.Spawn, Guid: { } guid } && members.Remove(guid))
                spawns.Add(events[i]);
        spawns.RemoveAll(spawn => events.Count(e => e.Type == SniffEventType.Spawn && e.Entry == spawn.Entry && !SaysIt(e.TimeMs)) >= ManyWithoutIt);
        return spawns;

        // the same scene can be played for others as well
        bool SaysIt(long aroundMs)
        {
            for (int i = events.FirstAt(aroundMs - (endMs - first.TimeMs)); i < events.Count && events[i].TimeMs <= aroundMs + BeforeLineMs; ++i)
                if (events[i] is { Type: SniffEventType.Chat } line && line.Entry == first.Entry)
                    return true;
            return false;
        }
    }
}
