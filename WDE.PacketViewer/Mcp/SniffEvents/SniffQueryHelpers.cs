using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Managers;
using WDE.Common.Services.Mcp;
using WDE.PacketViewer.Extraction;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Mcp.SniffEvents;

internal static class SniffQueryHelpers
{
    private static readonly TimeSpan MaxIndexing = TimeSpan.FromMinutes(5);
    private const int ShownMatches = 8;
    /// <summary>In a short guid: the entry is before it, the last digits come after it.</summary>
    public const char EntrySeparator = '#';

    /// <summary>A full guid as sniff_objects lists it, its last hex digits ("3D397F"), or the entry and them ("27741#3D397F"), when they identify one
    /// object of the sniff.</summary>
    public static string ResolveGuid(SniffEventCollector collector, string guid, uint? entry = null)
    {
        var wanted = guid.Trim();
        if (collector.Objects.Values.Any(o => string.Equals(o.Guid, wanted, StringComparison.OrdinalIgnoreCase)))
            return wanted;
        if (wanted.Split(EntrySeparator) is [var entryBefore, var digits])
        {
            wanted = digits;
            entry = uint.TryParse(entryBefore, out var known) ? known : entry;
        }
        var suffix = wanted.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? wanted[2..] : wanted;
        if (suffix.Length == 0 || !suffix.All(Uri.IsHexDigit))
            return wanted;
        var matches = collector.Objects.Values.Where(o => o.Guid.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) &&
                                                          (entry == null || o.Entry == entry)).ToList();
        if (matches.Count == 1)
            return matches[0].Guid;
        if (matches.Count > 1)
            throw new McpToolException($"'{guid}' matches {matches.Count} objects: " +
                                       matches.First(ShownMatches, o => $"{o.Guid} (entry {o.Entry})") + " - give more digits, the full guid or the entry");
        return wanted;
    }

    public static async Task<SniffEventCollector> Load(IDocumentManager documentManager,
        SniffEventIndexService index, int documentIndex, CancellationToken token)
    {
        var document = PacketMcpHelpers.GetPacketDocument(documentManager, documentIndex);
        await PacketMcpHelpers.WaitUntilIdle(document, token);
        var task = index.Get(document);
        var winner = await Task.WhenAny(task, Task.Delay(MaxIndexing, token));
        token.ThrowIfCancellationRequested();
        if (winner != task)
            throw new McpToolException("Indexing the sniff takes too long - try again in a moment");
        return await task;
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
