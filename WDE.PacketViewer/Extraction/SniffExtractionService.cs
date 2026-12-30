using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.CoreVersion;
using WDE.Common.DBC;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Formations;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Extraction;

[AutoRegister]
[SingleInstance]
public class SniffExtractionService
{
    private readonly ICachedDatabaseProvider database;
    private readonly ISniffScriptUsageProvider? scriptUsage;
    private readonly ISniffScriptComposer? composer;
    private readonly ICurrentCoreVersion core;
    private readonly IDbcSpellService spells;
    private readonly IMapAreaStore maps;
    private readonly SpawnPaths paths;
    private readonly SpawnFormationsLoader formations;

    public SniffExtractionService(ICachedDatabaseProvider database, IEnumerable<ISniffCandidateExtractor> extractors,
        IEnumerable<ISniffScriptUsageProvider> scriptUsage, IEnumerable<ISniffScriptComposer> composers, ICurrentCoreVersion core, IDbcSpellService spells, IMapAreaStore maps,
        IEnumerable<ICreaturePathAttachmentProvider> attachments, SpawnFormationsLoader formations)
    {
        this.formations = formations;
        paths = new SpawnPaths(database, attachments.ToList());
        this.maps = maps;
        this.spells = spells;
        this.core = core;
        composer = composers.FirstOrDefault();
        this.scriptUsage = scriptUsage.FirstOrDefault();
        this.database = database;
        Extractors = extractors.OrderBy(e => e.Kind, StringComparer.Ordinal).ToList();
    }

    public IReadOnlyList<ISniffCandidateExtractor> Extractors { get; }

    /// <summary>What to know about the sniffs before anything of them is used. null = nothing special</summary>
    public string? WarningOf(IEnumerable<SniffEventCollector> sniffs) =>
        new SniffAge(sniffs.Select(s => s.ClientMajorVersion).DefaultIfEmpty().Max(), (uint)core.Current.Version.Major).Warning;

    /// <summary>Runs the extractors of the given kinds, null = all. The drafts are ready to be written.</summary>
    public async Task<List<SniffCandidate>> Extract(IReadOnlyList<SniffEventCollector> sniffs, IReadOnlyCollection<string>? kinds,
        uint? entry, bool includeExisting, CancellationToken token)
    {
        var result = await ExtractToMerge(sniffs, kinds, entry, includeExisting, token);
        if (composer != null)
            foreach (var candidate in result)
                if (candidate is { Entry: { } creature, Drafts.Count: > 0 })
                {
                    var native = await composer.UseNative(new NativeRequest(creature, false) { SpellsOnCreatures = candidate.SpellsOnCreatures }, candidate.Drafts);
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
        var context = await SniffExtractionContext.Create(sniffs, database, spells, scriptUsage, entry, includeExisting, token, (uint)core.Current.Version.Major,
            await MissingMaps.Find(sniffs, maps, database));
        await new PatrolsOnTheirWay(context, paths, await context.FormationsOf(formations)).Assign(token);
        var result = new List<SniffCandidate>();
        foreach (var extractor in Extractors)
            if (kinds == null || kinds.Contains(extractor.Kind, StringComparer.OrdinalIgnoreCase))
                await extractor.Extract(context, result, token);
        DoubtOtherWorlds(context, result);
        var dungeons = new DungeonScripts(context, database);
        result.ForEach(dungeons.Doubt);
        DoubtSuggestedScripts(result);
        return result;
    }

    /// <summary>"It casts and has no script" says nothing new when a script which does it is suggested.</summary>
    internal static void DoubtSuggestedScripts(List<SniffCandidate> candidates)
    {
        var scripted = candidates.Where(c => c.Kind != CoverageExtractor.CoverageKind && c.Drafts.Count > 0 && c.Confidence > ExtractionConfidence.Low).Select(c => c.Entry).ToHashSet();
        // (of several things some can be missing)
        candidates.RemoveAll(c => IsScripted(c) && c.IsSingleDeed);
        foreach (var candidate in candidates.Where(IsScripted))
        {
            candidate.Confidence = ExtractionConfidence.Low;
            candidate.Notes.Add("Another suggestion has a script for it, look if it does all of this");
        }
        JoinWithoutDraft(candidates);
        PointToScenes(candidates);

        bool IsScripted(SniffCandidate candidate) => candidate.Kind == CoverageExtractor.CoverageKind && candidate.Entry != null && scripted.Contains(candidate.Entry);
    }

    /// <summary>What a creature does again and again, but no draft can do, is a part of the work which there is to do for it.</summary>
    private static void JoinWithoutDraft(List<SniffCandidate> candidates)
    {
        var toDo = candidates.Where(c => c is { Kind: CoverageExtractor.CoverageKind, Entry: not null }).ToLookup(c => c.Entry);
        candidates.RemoveAll(candidate =>
        {
            if (candidate is not { Kind: AmbientExtractor.KindName, Drafts.Count: 0, CreateQuery: null } || toDo[candidate.Entry].FirstOrDefault() is not { } ofCreature)
                return false;
            DraftQuestion.Add(ofCreature.Notes, candidate.Notes);
            return true;
        });
    }

    /// <summary>The lines of a creature without a script are the ones of a scene which is suggested as well.</summary>
    private static void PointToScenes(List<SniffCandidate> candidates)
    {
        var scenes = candidates.Where(c => c is { Scene: not null, Confidence: > ExtractionConfidence.Low }).ToList();
        foreach (var candidate in candidates.Where(c => c.Kind == CoverageExtractor.CoverageKind))
        {
            if (scenes.Find(s => s.Scene!.Actors.Any(candidate.SniffGuids.Contains)) is not { } scene)
                continue;
            candidate.Notes.Insert(0, $"It takes part in a suggested scene, begin with that one: {scene.Title}");
            // (it is only that high because it speaks)
            if (candidate.Confidence == ExtractionConfidence.High)
                candidate.Confidence = ExtractionConfidence.Medium;
        }
    }

    /// <summary>What was seen on the old continents by a client from after Cataclysm says little about them before it.</summary>
    private static void DoubtOtherWorlds(SniffExtractionContext context, List<SniffCandidate> candidates)
    {
        var objects = context.Creatures.Concat(context.GameObjects).ToDictionary(o => o.GuidString);
        foreach (var candidate in candidates)
        {
            if (candidate.SniffGuids.Count == 0 || !objects.TryGetValue(candidate.SniffGuids[0], out var item) ||
                context.AgeOf(item) is var age && !age.IsOtherWorld(item.Map))
                continue;
            candidate.Notes.Add(age.OtherWorldNote);
            if (candidate.Confidence == ExtractionConfidence.High)
                candidate.Confidence = ExtractionConfidence.Medium;
        }
    }
}
