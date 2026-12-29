using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;

namespace WDE.PacketViewer.Extraction;

/// <summary>How soon creatures come back, for entries without another spawn: what most creatures of the same rank have on the map.</summary>
public sealed class UsualRespawns(ICachedDatabaseProvider database)
{
    /// <summary>Fewer creatures of a rank tell nothing usual.</summary>
    private const int EnoughSpawns = 5;

    private readonly Dictionary<int, IReadOnlyDictionary<byte, RespawnTime>> ofMaps = [];

    /// <returns>null = not known</returns>
    public async Task<RespawnTime?> Of(uint entry, int map)
    {
        if (database.GetCachedCreatureTemplate(entry) is not { } template)
            return null;
        if (!ofMaps.TryGetValue(map, out var ofRanks))
            ofMaps[map] = ofRanks = ByRank(await database.GetCreaturesByMapAsync(map));
        return ofRanks.TryGetValue(template.Rank, out var usual) ? usual : null;
    }

    private Dictionary<byte, RespawnTime> ByRank(IReadOnlyList<ICreature> spawns)
    {
        var result = new Dictionary<byte, RespawnTime>();
        foreach (var rank in spawns.Where(s => s.Respawn.IsKnown).GroupBy(s => database.GetCachedCreatureTemplate(s.Entry)?.Rank))
            if (rank.Key is { } known && rank.Count() >= EnoughSpawns)
                result[known] = rank.GroupBy(s => s.Respawn).MaxBy(g => g.Count())!.Key;
        return result;
    }
}
