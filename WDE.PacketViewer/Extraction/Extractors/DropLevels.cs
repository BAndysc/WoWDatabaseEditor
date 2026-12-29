using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>Of which level the creatures are which drop something in the database.</summary>
internal sealed class DropLevels(ICachedDatabaseProvider database)
{
    /// <summary>One or two rows can be mistakes.</summary>
    private const int EnoughSources = 5;

    private Dictionary<uint, short>? levelOfLoot;

    /// <returns>of the lowest creature which drops it, null = too few drop it, or their levels are not known</returns>
    public short? LowestOf(UsualDrop drop)
    {
        if (drop.LootIds is not { Count: >= EnoughSources } ids)
            return null;
        levelOfLoot ??= Load();
        short lowest = short.MaxValue;
        foreach (var id in ids)
            if (levelOfLoot.TryGetValue(id, out var level))
                lowest = Math.Min(lowest, level);
        return lowest is short.MaxValue or 0 ? null : lowest;
    }

    /// <summary>The highest level of the creatures with each loot.</summary>
    private Dictionary<uint, short> Load()
    {
        var levels = new Dictionary<uint, short>();
        foreach (var template in database.GetCachedCreatureTemplates() ?? [])
            for (int i = 0; i < template.LootCount; ++i)
                if (template.GetLootId(i) is > 0 and var id)
                    levels[id] = Math.Max(levels.GetValueOrDefault(id), template.MaxLevel);
        return levels;
    }
}
