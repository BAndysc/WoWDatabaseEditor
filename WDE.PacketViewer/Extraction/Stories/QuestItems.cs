using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Stories;

/// <summary>Something the player loots.</summary>
/// <param name="Entry">of it</param>
/// <param name="IsGameObject">false = a creature</param>
internal readonly record struct LootSource(uint Entry, bool IsGameObject);

/// <summary>An item which completed a quest.</summary>
/// <param name="Quest">which wanted it</param>
/// <param name="Item">the last one it wanted</param>
/// <param name="Packet">of the first loot</param>
/// <param name="Sources">what the player looted for it, the most frequent first</param>
/// <param name="Dead">the entries whose death makes the first source appear, e.g. a boss which leaves an egg</param>
internal sealed record QuestItem(uint Quest, uint Item, int Packet, IReadOnlyList<LootSource> Sources, IReadOnlyList<uint> Dead);

/// <summary>Finds from what the player got the items of quests. The packets don't tell that an item is of a quest, but the quest is complete with the last one.</summary>
internal static class QuestItems
{
    /// <summary>Both are in the same update of the server.</summary>
    private const int CompleteMs = 100;
    /// <summary>From the opening of the loot to the item.</summary>
    private const int TakesMs = 5000;
    /// <summary>What a dead creature leaves appears that soon.</summary>
    private const int AppearsMs = 3000;
    /// <summary>In yards.</summary>
    private const float SamePlace = 5;

    /// <param name="events">in the order of time</param>
    /// <param name="objects">of the sniff</param>
    public static IEnumerable<QuestItem> Find(IReadOnlyList<SniffEvent> events, IReadOnlyDictionary<string, SniffObjectInfo> objects)
    {
        foreach (var (done, index) in events.Select((e, i) => (e, i)))
        {
            if (done is not { Type: SniffEventType.QuestObjectivesComplete, Quest: { } quest } || LastItem(events, index) is not { } item)
                continue;
            var loots = LootsOf(events, item, index);
            if (loots.Count == 0)
                continue;
            yield return new QuestItem(quest, item, loots[0].Packet, [.. loots.CountBy(l => new LootSource(l.Entry!.Value, !l.IsOfCreature)).OrderByDescending(s => s.Value).Select(s => s.Key)],
                [.. loots.Select(l => objects.GetValueOrDefault(l.Guid!)).OfType<SniffObjectInfo>().DistinctBy(o => o.Guid).Select(o => WhoLeft(o, events, objects)).OfType<uint>().Distinct()]);
        }
    }

    private static uint? LastItem(IReadOnlyList<SniffEvent> events, int complete)
    {
        for (int i = complete - 1; i >= 0 && events[complete].TimeMs - events[i].TimeMs <= CompleteMs; --i)
            if (events[i].Type == SniffEventType.ItemReceived)
                return events[i].Id;
        return null;
    }

    /// <summary>What was open when the player got the item, each time until the quest was complete.</summary>
    private static List<SniffEvent> LootsOf(IReadOnlyList<SniffEvent> events, uint item, int until)
    {
        var loots = new List<SniffEvent>();
        SniffEvent? open = null;
        for (int i = 0; i < until; ++i)
            if (events[i] is { Type: SniffEventType.Loot, Entry: not null, Guid: not null } loot)
                open = loot;
            else if (events[i] is { Type: SniffEventType.ItemReceived } got && got.Id == item && open != null && got.TimeMs - open.TimeMs <= TakesMs)
                loots.Add(open);
        return loots;
    }

    /// <returns>the creature which died there right before the object came, null = it was there already, or something else makes it</returns>
    private static uint? WhoLeft(SniffObjectInfo source, IReadOnlyList<SniffEvent> events, IReadOnlyDictionary<string, SniffObjectInfo> objects)
    {
        if (source.IsCreature || ScenePosition.Of(source.FirstPosition) is not { } place)
            return null;
        var appears = events.FirstOfPacket(source.FirstPacket);
        for (int i = appears - 1; i >= 0 && appears < events.Count && events[appears].TimeMs - events[i].TimeMs <= AppearsMs; --i)
            if (events[i] is { Type: SniffEventType.Death, IsOfCreature: true, Guid: { } dead, Entry: { } entry } && objects.ContainsKey(dead) && LastPlace(dead, i) is { } at && at.DistanceTo(place) <= SamePlace)
                return entry;
        return null;

        ScenePosition? LastPlace(string guid, int until)
        {
            for (int i = until; i >= 0; --i)
                if (events[i].Guid == guid && ScenePosition.Of(events[i].Position) is { } seen)
                    return seen;
            return null;
        }
    }
}
