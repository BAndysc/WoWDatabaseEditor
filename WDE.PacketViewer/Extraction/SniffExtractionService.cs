using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction;

[AutoRegister]
[SingleInstance]
public class SniffExtractionService
{
    private readonly ICachedDatabaseProvider database;
    private readonly ISniffScriptUsageProvider? scriptUsage;

    public SniffExtractionService(ICachedDatabaseProvider database, IEnumerable<ISniffCandidateExtractor> extractors,
        IEnumerable<ISniffScriptUsageProvider> scriptUsage)
    {
        this.scriptUsage = scriptUsage.FirstOrDefault();
        this.database = database;
        Extractors = extractors.OrderBy(e => e.Kind, StringComparer.Ordinal).ToList();
    }

    public IReadOnlyList<ISniffCandidateExtractor> Extractors { get; }

    /// <summary>Runs the extractors of the given kinds, null = all.</summary>
    public async Task<List<SniffCandidate>> Extract(IReadOnlyList<SniffEventCollector> sniffs, IReadOnlyCollection<string>? kinds,
        uint? entry, bool includeExisting, CancellationToken token)
    {
        await database.GetCreatureTemplatesAsync();
        await database.GetGameObjectTemplatesAsync();
        var context = await SniffExtractionContext.Create(sniffs, database, scriptUsage, entry, includeExisting, token);
        var result = new List<SniffCandidate>();
        foreach (var extractor in Extractors)
            if (kinds == null || kinds.Contains(extractor.Kind, StringComparer.OrdinalIgnoreCase))
                await extractor.Extract(context, result, token);
        return result;
    }
}
