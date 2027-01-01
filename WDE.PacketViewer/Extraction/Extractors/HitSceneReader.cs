using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>Creatures without a script which a spell sets off, e.g. the item of a quest wakes them, and they go back to their work: scenes which begin with the hit.</summary>
internal sealed class HitSceneReader(ICachedDatabaseProvider database, IDbcSpellService spells)
{
    /// <summary>In the details.</summary>
    private const int ShownPlays = 10;

    /// <summary>Of the suggestion.</summary>
    public static string IdOf(uint entry, uint spell) => $"{SceneExtractor.KindName}:{entry}:hit:{spell}";

    public async Task<List<SniffCandidate>> Find(SniffExtractionContext context, CancellationToken token)
    {
        var result = new List<SniffCandidate>();
        foreach (var entry in context.Creatures.Select(c => c.Entry).Distinct())
        {
            token.ThrowIfCancellationRequested();
            if (context.OnlyEntry is { } only && only != entry || database.GetCachedCreatureTemplate(entry) is not { } template || context.ScriptsOf(template) != null && !context.IncludeExisting
                || context.HasNothingToScript(entry) || context.HitScenes.Of(entry) is not { } scene
                || context.DeathAnswers.Of(entry) != null) // (the dead one can cast the spell: the scene of the death has all of it)
                continue;
            result.Add(await Suggest(template, scene, context.ScriptsOf(template)));
        }
        return result;
    }

    private async Task<SniffCandidate> Suggest(ICreatureTemplate template, HitScene scene, string? existing)
    {
        var (lines, best) = (scene.Lines, scene.Plays[0]);
        var spell = spells.Named(lines.To);
        var notes = new List<string>
        {
            $"{spell} hits it and starts all of it: what it says ({lines.Line.Lines.Count()} different line(s), {lines.Count} of {lines.Hits} hits), and then the way. The draft of the scene begins with that hit",
            best.IsWhole ? $"{scene.Plays.Count(p => p.IsWhole)} of {scene.Plays.Count} plays were seen up to the end{(scene.Plays.Count(p => p.IsWhole) > 1 ? ", the scene is the shortest one of them" : ", that one is the scene")}"
                : "No play was seen up to the end: it got out of sight, fought, or went on with something else. Look at what it does last"
        };
        if (existing != null)
            notes.Add($"The creature acts by a script already ({existing}): {SniffCandidate.MergeHint}");
        foreach (var thing in scene.Things)
            notes.Add(await Describe(thing));
        return new SniffCandidate
        {
            Id = IdOf(template.Entry, lines.To), Kind = SceneExtractor.KindName, Entry = template.Entry, Notes = notes,
            SniffGuids = [.. scene.Plays.Select(p => p.Guid).Distinct().Take(SniffCandidate.MaxGuids)], Packets = [best.FromPacket, best.ToPacket],
            Scene = new SniffSceneRange(best.Sniff, best.FromPacket, best.ToPacket, [best.Guid]) { StartedBySpell = lines.To },
            Confidence = lines.IsSure && best.IsWhole ? ExtractionConfidence.High : ExtractionConfidence.Medium,
            Title = $"{template.Name} ({template.Entry}): {spell} sets it off, it says \"{SceneText.Shorten(lines.Line.Text!)}\" and goes {(scene.Things.Count > 0 ? "to its work" : "away")}",
            Details = new
            {
                sniff = best.Sniff, fromPacket = best.FromPacket, toPacket = best.ToPacket, actors = new[] { best.Guid },
                plays = scene.Plays.Skip(1).Take(ShownPlays).Select(p => new { sniff = p.Sniff, guid = p.Guid, fromPacket = p.FromPacket, toPacket = p.ToPacket, isWhole = p.IsWhole }).ToList()
            }
        };
    }

    private async Task<string> Describe(VisitedTarget thing)
    {
        var name = await UnseenSpawns.NameOf(database, thing.Target);
        var known = $"It goes to the {SceneGoal.Describe(thing.Target)}{(name != null ? $" '{name}'" : "")} {thing.Visits.Count} times{(thing.Yards is { } yards ? $" and stops {yards:0.#} yd away" : "")}";
        if (!thing.IsUnseen)
            return known;
        return known + ". Players never see that one, only the turns to it tell of it" + (await UnseenSpawns.IsInDatabase(database, thing.Target) ? "" : ". The database has no spawn of it, and the script needs it: another suggestion adds the spawns");
    }
}
