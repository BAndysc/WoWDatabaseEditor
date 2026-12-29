using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Extraction;

/// <summary>In dungeons the code of the server plays the bosses, and with them creatures which have no script of their own: helpers, triggers, or what a boss turns into.</summary>
/// <param name="context">of the sniffs</param>
/// <param name="database">for the templates</param>
internal sealed class DungeonScripts(SniffExtractionContext context, ICachedDatabaseProvider database)
{
    private const int ShownNames = 4;

    private readonly ILookup<uint, SniffedObject> creatures = context.Creatures.ToLookup(c => c.Entry);
    /// <summary>The names of the ones in the code, by the map of the dungeon.</summary>
    private readonly Dictionary<int, IReadOnlyList<string>> scriptsOfMap = context.Creatures.Where(c => context.Sniffs.Any(s => s.IsDungeon(c.Map))).GroupBy(c => c.Map).ToDictionary(c => c.Key,
        IReadOnlyList<string> (ofMap) => [.. ofMap.Select(c => database.GetCachedCreatureTemplate(c.Entry)?.ScriptName).OfType<string>().Where(name => name.Length > 0).Distinct().Order()]);

    /// <summary>Tells it when somebody else can play what is suggested as a script.</summary>
    public void Doubt(SniffCandidate candidate)
    {
        if (candidate is not { Entry: { } entry, IsGameObject: false } || MostOf(candidate.Kind) is not { } most)
            return;
        if (ServerScript.NoteOf(database.GetCachedCreatureTemplate(entry)) is { } own)
        {
            // (the others tell it themselves)
            if (candidate.Kind == PathScriptExtractor.KindName)
                Lower(candidate, most, own);
        }
        else if (creatures[entry].Select(c => c.Map).Distinct().ToList() is [var map] && scriptsOfMap.GetValueOrDefault(map) is { Count: > 0 } scripts && (IsOnlyOne(entry, map) ? "is there only once" : IsOnlySummoned(entry) ? "is only summoned there" : null) is { } how)
            Lower(candidate, most, $"The code of the server has scripts for this dungeon ({string.Join(", ", scripts.Take(ShownNames))}{(scripts.Count > ShownNames ? $" and {scripts.Count - ShownNames} more" : "")}), " +
                                   $"and this creature {how}: one of them can play it, so look there first");
    }

    /// <returns>how sure a script of the creature can be then, null = it is no script</returns>
    private static ExtractionConfidence? MostOf(string kind) => kind switch
    {
        CombatExtractor.KindName or AmbientExtractor.KindName or PathScriptExtractor.KindName => ExtractionConfidence.Low,
        SceneExtractor.KindName or CoverageExtractor.CoverageKind => ExtractionConfidence.Medium,
        _ => null
    };

    private bool IsOnlyOne(uint entry, int map) => creatures[entry].Take(2).Count() == 1 || context.CreatureSpawns.GetValueOrDefault(entry)?.Count(s => s.Map == map) == 1;

    private bool IsOnlySummoned(uint entry) => creatures[entry].All(c => c.IsSummon) && context.CreatureSpawns.GetValueOrDefault(entry) is not { Count: > 0 };

    private static void Lower(SniffCandidate candidate, ExtractionConfidence most, string note)
    {
        candidate.Notes.Insert(0, note);
        if (candidate.Confidence > most)
            candidate.Confidence = most;
    }
}
