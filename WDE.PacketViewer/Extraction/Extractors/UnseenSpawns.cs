using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Movement;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>Things which no player ever sees, but creatures go and turn to them: scripts need their spawns.</summary>
internal sealed class UnseenSpawns(ICachedDatabaseProvider database, NewSpawnWriter writer)
{
    /// <summary>In yards: seen from several sniffs, or by several creatures.</summary>
    private const float SamePlace = 2;

    /// <param name="context">the sniffs</param>
    /// <param name="previewIndex">the first free one</param>
    public async Task<List<SniffCandidate>> Suggest(SniffExtractionContext context, uint previewIndex)
    {
        var result = new List<SniffCandidate>();
        var visits = context.Creatures.Select(c => c.Entry).Distinct().Where(e => context.OnlyEntry is not { } only || only == e)
            .SelectMany(entry => context.Sniffs.Select(sniff => (Entry: entry, Sniff: sniff, Visits: sniff.Visits.Of(entry))))
            .SelectMany(v => (v.Visits?.Targets ?? []).Where(t => t.IsUnseen).Select(t => (v.Entry, v.Sniff, Thing: t))).GroupBy(v => v.Thing.Target);
        foreach (var same in visits)
        {
            // (e.g. what a spell puts there: the client did not know only this one)
            if (IsSeen(context, same.Key) || await IsInDatabase(database, same.Key) || await NameOf(database, same.Key) is not { } name)
                continue;
            var places = new List<MapPlace>();
            foreach (var (_, sniff, thing) in same)
            {
                var objects = sniff.ObjectsByGuid();
                foreach (var place in thing.UnseenPlaces)
                    if (objects.GetValueOrDefault(place.Visitor)?.Map is { } map && !places.Exists(p => p.Map == map && p.At.DistanceTo(place.At) <= SamePlace))
                        places.Add(new MapPlace(map, place.At));
            }
            if (places.Count == 0)
                continue;
            var index = previewIndex++;
            var visitors = same.Select(v => v.Entry).Distinct().ToList();
            var isObject = same.Key.Kind == SpellTargetKind.GameObject;
            result.Add(new SniffCandidate
            {
                Id = $"{SpawnExtractor.KindName}:unseen:{(isObject ? "object" : "creature")}:{same.Key.Entry}", Kind = SpawnExtractor.KindName, Entry = same.Key.Entry, IsGameObject = isObject, Confidence = ExtractionConfidence.Medium,
                SniffGuids = [.. same.SelectMany(v => v.Thing.Visits).Select(v => v.Creature).Distinct().Take(SniffCandidate.MaxGuids)],
                Packets = [.. same.SelectMany(v => v.Thing.Visits).Select(v => v.Packet).Order().Take(SniffCandidate.MaxPackets)],
                Title = $"{name} ({same.Key.Entry}), which no player sees, has no spawn: {places.Count} place{(places.Count == 1 ? "" : "s")}",
                Notes =
                [
                    $"{string.Join(", ", visitors.Take(ShownItems.InNote).Select(e => $"{database.GetCachedCreatureTemplate(e)?.Name} ({e})"))} went there {same.Sum(v => v.Thing.Visits.Count)} times and turned to it: scripts look for the closest one of it",
                    "The place is told by where they stand and look" + (same.All(v => v.Thing.Yards != null) ? "" : ". Nobody came to one of them from two sides, so how far away it is from them is only guessed (1 yd)") + ". There can be more of them where the player did not come"
                ],
                Details = places, CreateQuery = execute => writer.WriteUnseen(same.Key, places, name, execute ? null : index)
            });
        }
        return result;
    }

    private static bool IsSeen(SniffExtractionContext context, SpellTargetEntry thing) => context.Sniffs.Any(s => s.Objects.Values.Any(o => SpellTargetFinder.EntryOf(o) == thing));

    internal static async Task<bool> IsInDatabase(IDatabaseProvider database, SpellTargetEntry thing) => thing.Kind == SpellTargetKind.GameObject
        ? await database.GetGameObjectsByEntryAsync(thing.Entry) is { Count: > 0 } : await database.GetCreaturesByEntryAsync(thing.Entry) is { Count: > 0 };

    /// <returns>null = the database does not know it</returns>
    internal static async Task<string?> NameOf(ICachedDatabaseProvider database, SpellTargetEntry thing) => thing.Kind == SpellTargetKind.GameObject
        ? (await database.GetGameObjectTemplate(thing.Entry))?.Name : database.GetCachedCreatureTemplate(thing.Entry)?.Name;
}
