using System;
using System.Collections.Generic;

namespace WDE.Common.Database
{
    /// <summary>The objectives of the cores which have them as columns of quest_template.</summary>
    /// <param name="Object">a creature, negative = a gameobject, 0 = none</param>
    /// <param name="Count">how many</param>
    /// <param name="Text">null or empty = the client takes the name of the object</param>
    public readonly record struct RequiredObject(int Object, int Count, string? Text);

    /// <param name="Item">0 = none</param>
    /// <param name="Count">how many</param>
    public readonly record struct RequiredItem(uint Item, int Count);

    public static class QuestRequirements
    {
        /// <returns>the used ones, with their places in the columns</returns>
        public static IReadOnlyList<IQuestObjective> ToObjectives(uint quest, ReadOnlySpan<RequiredObject> objects, ReadOnlySpan<RequiredItem> items)
        {
            var result = new List<IQuestObjective>();
            for (int i = 0; i < objects.Length; ++i)
                if (objects[i] is { Object: not 0 } required)
                    Add(required.Object > 0 ? QuestObjectiveType.Monster : QuestObjectiveType.GameObject, i, Math.Abs(required.Object), required.Count, required.Text);
            for (int i = 0; i < items.Length; ++i)
                if (items[i] is { Item: not 0 } required)
                    Add(QuestObjectiveType.Item, i, (int)required.Item, required.Count, null);
            return result;

            void Add(QuestObjectiveType type, int index, int id, int count, string? text) => result.Add(new AbstractQuestObjective
            {
                QuestId = quest, Type = type, StorageIndex = index, OrderIndex = result.Count, ObjectId = id, Amount = count, Description = string.IsNullOrEmpty(text) ? null : text
            });
        }
    }
}
