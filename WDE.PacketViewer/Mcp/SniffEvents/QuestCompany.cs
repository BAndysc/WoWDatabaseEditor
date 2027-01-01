using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <summary>Tells who belongs to a quest, and who only lives where the player does it.</summary>
internal sealed class QuestCompany
{
    private readonly record struct Kind(bool IsGameObject, uint Entry);

    private readonly HashSet<Kind> ofQuest = [];
    /// <summary>What the objects do before and after the quest, without the ones of the quest.</summary>
    private readonly HashSet<Kind> seenOutside = [];
    private readonly HashSet<string> linesOutside = [];

    private static Kind KindOf(UniversalHighGuid? type, uint entry) => new(type == UniversalHighGuid.GameObject, entry);

    /// <param name="sniff">with all events</param>
    /// <param name="window">the events of the quest</param>
    /// <param name="quest">its id</param>
    /// <param name="objectives">of the database</param>
    /// <param name="templateOf">an entry</param>
    public static QuestCompany Find(SniffEventCollector sniff, IReadOnlyList<SniffEvent> window, uint quest, IReadOnlyList<IQuestObjective> objectives, Func<uint, ICreatureTemplate?> templateOf)
    {
        var result = new QuestCompany();
        foreach (var ender in sniff.QuestEnders.Where(e => e.Quest == quest))
            result.ofQuest.Add(new Kind(ender.IsGameObject, ender.Entry));
        foreach (var objective in objectives)
            if (objective.Type is QuestObjectiveType.Monster or QuestObjectiveType.TalkTo)
                result.ofQuest.UnionWith(CountingFor((uint)objective.ObjectId, sniff.Events, templateOf).Prepend((uint)objective.ObjectId).Select(entry => new Kind(false, entry)));
            else if (objective.Type == QuestObjectiveType.GameObject)
                result.ofQuest.Add(new Kind(true, (uint)objective.ObjectId));
        var items = objectives.Where(o => o.Type == QuestObjectiveType.Item).Select(o => o.ObjectId).ToHashSet();
        foreach (var loot in sniff.Loots.Where(l => l.Items.Any(i => !i.IsCurrency && items.Contains(i.Item))))
            result.ofQuest.Add(new Kind(loot.IsGameObject, loot.Entry));
        foreach (var e in window)
            if (e.Entry is { } entry && (e.Quest == quest || e.IsOfService == false && e.Type is SniffEventType.GossipSelect or SniffEventType.PlayerSpellClick or SniffEventType.PlayerUseGameobject
                    or SniffEventType.GameobjectForQuest))
                result.ofQuest.Add(KindOf(e.ObjectType, entry));
        var (from, to) = window.Count == 0 ? (0, 0) : (window[0].Packet, window[^1].Packet);
        foreach (var e in sniff.Events)
            if (e.Entry is { } entry && (e.Packet < from || e.Packet > to))
            {
                result.seenOutside.Add(KindOf(e.ObjectType, entry));
                if (e is { Type: SniffEventType.Chat, Text: { } text })
                    result.linesOutside.Add(text);
            }
        return result;
    }

    /// <returns>the other creatures of the sniff whose death counts as the one of the entry</returns>
    public static List<uint> CountingFor(uint entry, IEnumerable<SniffEvent> events, Func<uint, ICreatureTemplate?> templateOf) => [.. events.Where(e => e.IsOfCreature && e.Entry != null).Select(e => e.Entry!.Value)
        .Distinct().Where(other => other != entry && templateOf(other) is { } template && (template.KillCredit1 == entry || template.KillCredit2 == entry))];

    public bool IsOfQuest(UniversalHighGuid type, uint entry) => ofQuest.Contains(KindOf(type, entry));

    /// <summary>It is there without the quest, too, and says nothing new.</summary>
    /// <param name="type">of the object</param>
    /// <param name="entry">of the object</param>
    /// <param name="events">what it did in the window</param>
    public bool IsBystander(UniversalHighGuid type, uint entry, IEnumerable<SniffEvent> events) => !IsOfQuest(type, entry) && seenOutside.Contains(KindOf(type, entry))
        && !events.Any(e => e is { Type: SniffEventType.Chat, Text: { } text } && !linesOutside.Contains(text));
}
