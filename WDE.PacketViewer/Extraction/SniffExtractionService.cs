using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction;

[AutoRegister]
[SingleInstance]
public class SniffExtractionService
{
    private readonly ICachedDatabaseProvider database;
    private readonly ISniffScriptUsageProvider? scriptUsage;
    private readonly ISniffScriptComposer? composer;

    public SniffExtractionService(ICachedDatabaseProvider database, IEnumerable<ISniffCandidateExtractor> extractors,
        IEnumerable<ISniffScriptUsageProvider> scriptUsage, IEnumerable<ISniffScriptComposer> composers)
    {
        composer = composers.FirstOrDefault();
        this.scriptUsage = scriptUsage.FirstOrDefault();
        this.database = database;
        Extractors = extractors.OrderBy(e => e.Kind, StringComparer.Ordinal).ToList();
    }

    public IReadOnlyList<ISniffCandidateExtractor> Extractors { get; }

    /// <summary>Runs the extractors of the given kinds, null = all. The drafts are ready to be written.</summary>
    public async Task<List<SniffCandidate>> Extract(IReadOnlyList<SniffEventCollector> sniffs, IReadOnlyCollection<string>? kinds,
        uint? entry, bool includeExisting, CancellationToken token)
    {
        var result = await ExtractToMerge(sniffs, kinds, entry, includeExisting, token);
        if (composer != null)
            foreach (var candidate in result)
                if (candidate is { Entry: { } creature, Drafts.Count: > 0 })
                {
                    var native = await composer.UseNative(new NativeRequest(creature, false), candidate.Drafts);
                    candidate.Drafts = native.Drafts;
                    candidate.Notes.AddRange(native.Notes);
                }
        return result;
    }

    /// <summary>The same, but all of a creature is in its script: to put it together with the one which is there.</summary>
    public async Task<List<SniffCandidate>> ExtractToMerge(IReadOnlyList<SniffEventCollector> sniffs, IReadOnlyCollection<string>? kinds,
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
