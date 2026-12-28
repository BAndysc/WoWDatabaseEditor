using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Managers;
using WDE.Common.Services.Mcp;
using WDE.PacketViewer.ViewModels;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Mcp.SniffEvents;

internal static class SniffQueryHelpers
{
    /// <summary>A full guid as sniff_objects lists it, or its last hex digits ("3D397F") when they identify one
    /// object of the sniff.</summary>
    public static string ResolveGuid(SniffEventCollector collector, string guid, uint? entry = null)
    {
        var wanted = guid.Trim();
        if (collector.Objects.Values.Any(o => string.Equals(o.Guid, wanted, StringComparison.OrdinalIgnoreCase)))
            return wanted;
        var suffix = wanted.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? wanted[2..] : wanted;
        if (suffix.Length == 0 || !suffix.All(Uri.IsHexDigit))
            return wanted;
        var matches = collector.Objects.Values.Where(o => o.Guid.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) &&
                                                          (entry == null || o.Entry == entry)).ToList();
        if (matches.Count == 1)
            return matches[0].Guid;
        if (matches.Count > 1)
            throw new McpToolException($"'{guid}' matches {matches.Count} objects: " +
                                       string.Join(", ", matches.Take(8).Select(o => $"{o.Guid} (entry {o.Entry})")) +
                                       (matches.Count > 8 ? ", ..." : "") + " - give more digits, the full guid or the entry");
        return wanted;
    }

    public static async Task<(PacketDocumentViewModel, SniffEventCollector)> Load(IDocumentManager documentManager,
        SniffEventIndexService index, int documentIndex, CancellationToken token)
    {
        var document = PacketMcpHelpers.GetPacketDocument(documentManager, documentIndex);
        await PacketMcpHelpers.WaitUntilIdle(document, token);
        var task = index.Get(document);
        var winner = await Task.WhenAny(task, Task.Delay(TimeSpan.FromMinutes(5), token));
        token.ThrowIfCancellationRequested();
        if (winner != task)
            throw new McpToolException("Indexing the sniff takes too long - try again in a moment");
        return (document, await task);
    }

    public static string? Name(ICachedDatabaseProvider db, SniffEventCollector sniff, UniversalHighGuid? objectType, uint? entry)
    {
        if (entry is not { } e || e == 0)
            return null;
        return objectType switch
        {
            UniversalHighGuid.GameObject => db.GetCachedGameObjectTemplate(e)?.Name ?? sniff.GameObjectNames.GetValueOrDefault(e),
            UniversalHighGuid.Player => null,
            _ => db.GetCachedCreatureTemplate(e)?.Name ?? sniff.CreatureNames.GetValueOrDefault(e)
        };
    }
}
