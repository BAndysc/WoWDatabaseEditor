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

    private readonly ServerScripts serverScripts = new(context.Sniffs, database);

    private readonly ILookup<uint, SniffedObject> creatures = context.Creatures.ToLookup(c => c.Entry);
    /// <param name="Name">of a script in the code</param>
    /// <param name="At">where a creature with it was seen</param>
    private readonly record struct SeenScript(string Name, ScenePosition At);

    /// <summary>The ones in the code, by the map of the dungeon.</summary>
    private readonly ILookup<int, SeenScript> scriptsOfMap = context.Sniffs.SelectMany(sniff => sniff.Objects.Values.Where(o => o is { IsCreature: true, Map: { } map } && sniff.IsDungeon(map)))
        .Where(o => database.GetCachedCreatureTemplate(o.Entry) is { ScriptName.Length: > 0 } && o.FirstPosition != null)
        .ToLookup(o => o.Map!.Value, o => new SeenScript(database.GetCachedCreatureTemplate(o.Entry)!.ScriptName, ScenePosition.Of(o.FirstPosition)!.Value));

    /// <summary>The closest one first: that is the most likely one.</summary>
    private List<string> ScriptsAround(uint entry, int map)
    {
        var places = creatures[entry].Select(c => c.Position).OfType<Vector3>().Select(p => new ScenePosition(p.X, p.Y, p.Z)).ToList();
        return [.. scriptsOfMap[map].GroupBy(s => s.Name).OrderBy(s => places.Count == 0 ? 0 : s.Min(seen => places.Min(place => place.DistanceTo(seen.At)))).ThenBy(s => s.Key).Select(s => s.Key)];
    }

    /// <summary>Tells it when somebody else can play what is suggested as a script.</summary>
    public void Doubt(SniffCandidate candidate)
    {
        if (candidate is not { Entry: { } entry, IsGameObject: false } || MostOf(candidate.Kind) is not { } most)
            return;
        if (serverScripts.NoteOf(entry) is { } own)
        {
            // (some tell it themselves)
            if (!candidate.Notes.Contains(own))
                Lower(candidate, most, own);
        }
        else if (creatures[entry].Select(c => c.Map).Distinct().ToList() is [var map] && ScriptsAround(entry, map) is { Count: > 0 } scripts && (IsOnlyOne(entry, map) ? "is there only once" : IsOnlySummoned(entry) ? "is only summoned there" : null) is { } how)
            Lower(candidate, most, $"The code of the server has scripts for this dungeon (the closest first: {string.Join(", ", scripts.Take(ShownNames))}{(scripts.Count > ShownNames ? $" and {scripts.Count - ShownNames} more" : "")}), " +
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
