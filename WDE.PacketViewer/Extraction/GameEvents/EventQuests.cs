using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Extraction.GameEvents;

/// <summary>A creature or an object which starts or ends a quest.</summary>
public readonly record struct QuestGiver(QuestRelationObjectType Type, uint Entry);

/// <summary>The quests of the holidays: the database has them apart, they are offered only during their game event.</summary>
public sealed class EventQuests
{
    private readonly ILookup<uint, GameEventQuest> ofQuest;
    private readonly ILookup<int, ushort> ofCategory;

    /// <param name="quests">with their events</param>
    /// <param name="categoryOf">the zone of a quest, or with a minus what else it is about, e.g. a holiday</param>
    public EventQuests(IReadOnlyCollection<GameEventQuest> quests, Func<uint, int?> categoryOf)
    {
        ofQuest = quests.ToLookup(q => q.Quest);
        ofCategory = quests.Select(q => (Category: categoryOf(q.Quest), q.Event)).Where(q => q.Category < 0).Distinct()
            .ToLookup(q => q.Category!.Value, q => q.Event);
    }

    /// <summary>Who starts the quest during an event only.</summary>
    public IEnumerable<QuestGiver> StartersOf(uint quest) =>
        ofQuest[quest].Where(q => q.Starter.HasValue).Select(q => new QuestGiver(q.Type, q.Starter!.Value));

    /// <summary>The event of a quest which a creature or an object starts, null = the quest is there all year, or nobody knows.</summary>
    /// <param name="quest">the quest</param>
    /// <param name="category">of the quest</param>
    /// <param name="ofStarter">the events during which the starter is there, none = always</param>
    public ushort? Find(uint quest, int category, IReadOnlyList<short> ofStarter)
    {
        if (ofQuest[quest].Select(q => (ushort?)q.Event).FirstOrDefault() is { } known)
            return known;
        var events = ofStarter.Where(e => e > 0).Select(e => (ushort)e).ToList();
        // somebody is there on many holidays, but has a quest for one
        var both = events.Intersect(ofCategory[category]).ToList();
        return both.Count == 1 ? both[0] : both.Count == 0 && events.Count == 1 ? events[0] : null;
    }
}
