using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Managers;
using WDE.Common.Services;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Mcp.SniffEvents;

public class SniffCreatureDraftInput
{
    [Description("The 'index' of the open sniffs in packet_documents, a list. More sniffs with the creature = more fights to learn from")]
    public required List<int> DocumentIndexes { get; init; }
    [Description("Creature entries. Omitted = all creatures of the sniffs whose scripts can be made better, the pets, guardians and totems of players as the last ones")]
    public List<uint>? Entries { get; init; }
    [Description("True = a new script only from the sniffs, false (default) = the script which is there is kept, only what the sniffs show in another way is replaced and what is missing is added")]
    public bool IgnoreExisting { get; init; }
    [Description("Low, Medium or High (default Low = everything)")]
    public ExtractionConfidence MinConfidence { get; init; }
    [Description("True = without the scripts, the notes and what is only doubtful: what the drafts do and change, their open questions and what is still wrong. Good for an overview of many creatures, then ask for the ones you want")]
    public bool OnlySummary { get; init; }
    public int Offset { get; init; }
    [Description("Max creatures to return (default 10)")]
    public int Limit { get; init; } = 10;
}

public sealed class SniffCreatureDraftOutput
{
    public required int Total { get; init; }
    [Description("What makes all drafts less reliable. Omitted = nothing")]
    public string? Warning { get; init; }
    [Description("What is true for all drafts")]
    public required string Note { get; init; }
    [Description("The entries which were asked for and have no draft, and why")]
    public IReadOnlyList<CreatureWithoutDraft>? WithoutDraft { get; init; }
    [Description("Only with 'entries': what the core does on its own for these creatures and the database lacks or has in another way (auras and emote states, equipment, flags, seats, " +
                 "paths, formations, gossip). It belongs into these tables and not into a script. Look at them with sniff_extract_candidates (kind, entry, details), write them with sniff_apply_candidates. Omitted = nothing")]
    public IReadOnlyList<NativeSuggestions>? TableSuggestions { get; init; }
    public required IReadOnlyList<CreatureDraft> Creatures { get; init; }
}

/// <param name="Entry">of the creature</param>
/// <param name="Kind">for sniff_extract_candidates</param>
/// <param name="Count">of the suggestions: spawns have their own ones</param>
/// <param name="First">the best of them</param>
public sealed record NativeSuggestions(uint Entry, string Kind, int Count, IReadOnlyList<NativeSuggestion> First);

/// <param name="Id">for sniff_apply_candidates</param>
/// <param name="Title">what is suggested</param>
/// <param name="Confidence">that it is right</param>
public sealed record NativeSuggestion(string Id, string Title, ExtractionConfidence Confidence);

[AutoRegister]
[SingleInstance]
public class SniffCreatureDraftTool : McpTool<SniffCreatureDraftInput, SniffCreatureDraftOutput>
{
    /// <summary>What needs no script.</summary>
    private static readonly string[] NativeKinds = ["addon", "equipment", "formation", "gossip", "pathscript", "patrol", "spellclick", "template", "vehicle", "visibility", "wander"];
    private const int MaxSuggestionsOfKind = 3;

    private readonly IDocumentManager documentManager;
    private readonly SniffEventIndexService index;
    private readonly Lazy<SniffExtractionService> service;
    private readonly Lazy<CreatureDrafter> drafter;
    private readonly Lazy<IDbcSpellService> spells;

    public SniffCreatureDraftTool(IDocumentManager documentManager, SniffEventIndexService index, Lazy<SniffExtractionService> service, Lazy<CreatureDrafter> drafter,
        Lazy<IDbcSpellService> spells)
    {
        this.documentManager = documentManager;
        this.index = index;
        this.service = service;
        this.drafter = drafter;
        this.spells = spells;
    }

    public override string Name => "sniff_creature_draft";
    public override string Description => "Writes the script of creatures from the sniffs in one step: " +
        "spells and lines of fights, running for help, and what they repeat outside of combat (SmartScript or EventAI). " +
        "A script which is there already is checked against the sniffs first (sniff_verify_creature): what is confirmed, or can't be seen in a sniff, stays; " +
        "what differs is replaced and what is missing is added. The result is checked again. Give the drafts to the named script tools, first with execute=false; " +
        "when you change one, check it with sniff_verify_creature (drafts). Creatures whose scripts have problems which can't be solved so come without drafts, " +
        "with notes. What needs no script but a row of a table (auras, equipment, paths...) is listed too when you ask for entries. Answer the openQuestions first and read the notes: what makes a creature cast can't be seen in a sniff, only guessed. Scenes are drafted with sniff_scene_draft.";

    private const string ScoreIsNoProof = "The score of a draft compares it with the packets it was made of: 100 tells that nothing contradicts it, not that a timer is really a timer " +
        "and not a part of a scene, a talk or a signal. Look with sniff_events at what others do right before";

    protected override async Task<SniffCreatureDraftOutput> Execute(SniffCreatureDraftInput input, CancellationToken token)
    {
        if (!drafter.Value.IsSupported)
            throw new McpToolException("No script system for this core");
        if (input.DocumentIndexes.Count == 0)
            throw new McpToolException("Give at least one packet document index");
        var entries = input.Entries is { Count: > 0 } ? input.Entries.ToHashSet() : null;
        var sniffs = new List<SniffEventCollector>();
        foreach (var document in input.DocumentIndexes.Distinct())
            sniffs.Add(await SniffQueryHelpers.Load(documentManager, index, document, token));
        var (creatures, without) = await drafter.Value.Draft(sniffs, new CreatureDraftRequest(entries, input.IgnoreExisting, input.MinConfidence), token);
        IReadOnlyList<NativeSuggestions> native = entries == null ? [] : await NativeSuggestionsOf(sniffs, entries, input.MinConfidence, token);
        return new SniffCreatureDraftOutput
        {
            Total = creatures.Count, Warning = spells.Value.WarningOfMissingData(), Note = $"{CombatExtractor.MomentsAreGuesses}. {ScoreIsNoProof}",
            Creatures = [.. creatures.Skip(input.Offset).Take(input.Limit).Select(c => input.OnlySummary ? c.Summary() : c)], WithoutDraft = without.Count > 0 ? without : null,
            TableSuggestions = native.Count > 0 ? native : null
        };
    }

    private async Task<IReadOnlyList<NativeSuggestions>> NativeSuggestionsOf(IReadOnlyList<SniffEventCollector> sniffs, HashSet<uint> entries, ExtractionConfidence minConfidence, CancellationToken token)
    {
        var only = entries.Count == 1 ? entries.First() : (uint?)null;
        var candidates = await Task.Run(() => service.Value.Extract(sniffs, NativeKinds, only, false, token), token);
        return [.. candidates.Where(c => c.Entry is { } entry && entries.Contains(entry) && c.Confidence >= minConfidence)
            .GroupBy(c => (Entry: c.Entry!.Value, c.Kind)).OrderBy(g => g.Key.Entry)
            .Select(g => new NativeSuggestions(g.Key.Entry, g.Key.Kind, g.Count(),
                [.. g.OrderByDescending(c => c.Confidence).Take(MaxSuggestionsOfKind).Select(c => new NativeSuggestion(c.Id, c.Title, c.Confidence))]))];
    }
}
