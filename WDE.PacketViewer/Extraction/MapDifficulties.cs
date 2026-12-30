using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction;

/// <summary>The difficulties of a dungeon in which a new spawn is there: with one which the map does not have the core never shows it.</summary>
/// <param name="Mask">for cores with a mask, null = not known</param>
/// <param name="List">for cores with a list of ids</param>
/// <param name="Note">where they are from</param>
internal readonly record struct MapDifficulties(uint? Mask, string List, string Note)
{
    /// <summary>What a spawn of the map has: one of both.</summary>
    public readonly record struct OfSpawn(uint? Mask, string? List);

    private const char Separator = ',';

    /// <param name="seen">when the new one was in sight</param>
    /// <param name="isRaid">the map is one</param>
    /// <param name="others">the spawns of the map in the database</param>
    /// <returns>what most of the others have which are there in that difficulty, too. Without them only that one</returns>
    public static MapDifficulties Of(SeenDifficulty seen, bool isRaid, IEnumerable<OfSpawn> others)
    {
        var (mask, id) = (seen.Mask, seen.IdOn(isRaid).ToString());
        var usual = others.Where(o => o.Mask is { } of && (of & mask) != 0 || o.List?.Split(Separator, StringSplitOptions.TrimEntries).Contains(id) == true)
            .GroupBy(o => o).MaxBy(g => g.Count())?.Key;
        if (usual is { } known)
            return new MapDifficulties(known.Mask, known.List ?? id, $"It gets the difficulties which most spawns of the map have ({known.List ?? $"mask {known.Mask}"})");
        return new MapDifficulties(mask == 0 ? null : mask, id, $"It was only seen in the difficulty {id}, so it is only there: add the other ones of the map");
    }
}
