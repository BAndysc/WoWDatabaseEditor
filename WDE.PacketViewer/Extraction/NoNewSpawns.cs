using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Movement;

namespace WDE.PacketViewer.Extraction;

/// <summary>Why nothing is written for something without a spawn.</summary>
internal enum NoSpawnReason
{
    /// <summary>A spawn nearby was not seen.</summary>
    UnseenSpawn,
    /// <summary>The spawn was seen before it died.</summary>
    Respawn,
    /// <summary>The database has as many as were ever there at once.</summary>
    EnoughInDatabase,
    /// <summary>Its home was not seen.</summary>
    OnlyInFight,
    /// <summary>Its home was not seen.</summary>
    OnlyCorpse,
    /// <summary>Its home was not seen.</summary>
    OnTheWay
}

/// <param name="Reason">why it is no new spawn</param>
/// <param name="Spawn">which it probably is, null = not known</param>
internal readonly record struct NoNewSpawn(NoSpawnReason Reason, uint? Spawn = null);

/// <summary>There is nothing to do for something which is no new spawn. So all such ones of an entry are one suggestion.</summary>
internal sealed class NoNewSpawns(string kind)
{
    /// <param name="Suggestion">of it alone</param>
    /// <param name="Place">where it was seen</param>
    /// <param name="Why">it is no new one</param>
    private readonly record struct Told(SniffCandidate Suggestion, SeenPlace Place, NoNewSpawn Why);

    private readonly Dictionary<(bool IsGameObject, uint Entry, int Map), List<Told>> byEntry = new();

    public void Add(SniffCandidate suggestion, SeenPlace place, NoNewSpawn why)
    {
        var item = place.Units[0];
        var key = (item.IsGameObject, item.Entry, item.Map);
        if (!byEntry.TryGetValue(key, out var ofEntry))
            byEntry[key] = ofEntry = [];
        ofEntry.Add(new Told(suggestion, place, why));
    }

    /// <returns>one for each entry, without SQL</returns>
    public IEnumerable<SniffCandidate> Suggest() => byEntry.Values.Select(all => all is [var only] ? only.Suggestion : SuggestAll(all));

    private SniffCandidate SuggestAll(List<Told> all)
    {
        var item = all[0].Place.Units[0];
        List<string> notes = ["Nothing is written for them: new spawns would double the ones of the database, or stand where nobody lives"];
        notes.AddRange(all.GroupBy(t => t.Why.Reason).OrderBy(g => g.Key).Select(g => Describe(g.Key, [.. g])));
        return new SniffCandidate
        {
            Id = $"{kind}:known:{(item.IsGameObject ? "object:" : "")}{item.Entry}:{item.Map}", Kind = kind, Entry = item.Entry, IsGameObject = item.IsGameObject, Confidence = ExtractionConfidence.Low, Notes = notes,
            SniffGuids = [.. all.SelectMany(t => t.Suggestion.SniffGuids).Take(SniffCandidate.MaxGuids)],
            Packets = [.. all.SelectMany(t => t.Suggestion.Packets).Distinct().Order().Take(SniffCandidate.MaxPackets)],
            Title = $"{item.Name} ({item.Entry}): {all.Count} seen without a spawn, but probably none is a new one (map {item.Map})",
            Details = new
            {
                map = item.Map,
                places = all.Select(t => new { x = t.Place.Position.X, y = t.Place.Position.Y, z = t.Place.Position.Z, packet = t.Place.Units[0].First.FirstPacket, why = $"{t.Why.Reason}", spawn = t.Why.Spawn })
            }
        };
    }

    private static string Describe(NoSpawnReason reason, List<Told> all)
    {
        var spawns = all.Select(t => t.Why.Spawn).OfType<uint>().Distinct().Order().ToList();
        var names = $"{(spawns.Count == 1 ? "spawn" : "spawns")} {spawns.First(ShownItems.InNote)}";
        return reason switch
        {
            NoSpawnReason.UnseenSpawn => $"{all.Count} of them: probably the {names}, which {(spawns.Count == 1 ? "was" : "were")} not seen elsewhere",
            NoSpawnReason.Respawn => $"{all.Count} of them: probably the {names} after a respawn, they were never there at once",
            NoSpawnReason.EnoughInDatabase => $"{all.Count} of them: the database has as many around as were ever there at once, rather those at other points",
            NoSpawnReason.OnlyInFight => $"{all.Count} of them: only seen in a fight, nobody saw them at home{(spawns.Count > 0 ? $". Perhaps the {names}, not seen elsewhere" : "")}",
            NoSpawnReason.OnlyCorpse => $"{all.Count} of them: only seen dead, nobody saw them at home{(spawns.Count > 0 ? $". Perhaps the {names}, not seen elsewhere" : "")}",
            _ => $"{all.Count} of them: they went away and no path was found, where they belong is not known, or a script moves them"
        };
    }
}
