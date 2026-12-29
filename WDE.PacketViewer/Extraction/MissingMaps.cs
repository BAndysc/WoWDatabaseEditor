using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.DBC;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Extraction;

/// <summary>Maps of newer expansions: a creature which the core has as well can be on one of them, but it can't have a spawn there.</summary>
internal static class MissingMaps
{
    /// <returns>none when the editor has no client data: then nothing tells which maps the core has</returns>
    public static async Task<IReadOnlySet<int>> Find(IReadOnlyList<SniffEventCollector> sniffs, IMapAreaStore client, IDatabaseProvider database)
    {
        var missing = new HashSet<int>();
        if (client.Maps.Count == 0)
            return missing;
        foreach (var map in sniffs.SelectMany(s => s.Objects.Select(o => MapOf(o.Key, o.Value))).Distinct())
            // (the client data can be older than the database)
            if (client.GetMapById((uint)map) == null && (await database.GetCreaturesByMapAsync(map)).Count == 0 && (await database.GetGameObjectsByMapAsync(map)).Count == 0)
                missing.Add(map);
        return missing;
    }

    public static int MapOf(UniversalGuid guid, SniffObjectInfo info) => guid.KindCase == UniversalGuid.KindOneofCase.Guid128 ? guid.GetMapId() : info.Map ?? 0;
}
