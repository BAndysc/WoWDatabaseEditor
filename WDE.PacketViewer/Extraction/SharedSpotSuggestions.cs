using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Pools;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.PacketViewer.Extraction;

/// <summary>Suggests to let several creatures or objects share one spawn, in the way of the core.</summary>
[AutoRegister]
[SingleInstance]
public class SharedSpotSuggestions(ICachedDatabaseProvider database, IEnumerable<ISharedSpawnProvider> providers, IEnumerable<ICreatureEquipmentProvider> equipments)
{
    private readonly ISharedSpawnProvider? provider = providers.FirstOrDefault();
    private readonly ICreatureEquipmentProvider? equipment = equipments.FirstOrDefault();

    /// <summary>The core has a table for it. Else it needs a pool with a spawn for each of them.</summary>
    internal bool HasTableFor(SharedSpot spot) => provider?.CanShare(spot.IsGameObject, spot.Entries.Count) ?? false;

    /// <summary>What to do before one more can be added.</summary>
    /// <param name="spot">which it shares</param>
    /// <param name="item">the one more</param>
    /// <param name="used">the pool of the spawn on the spot. null = it has none</param>
    internal string WhatIsFirst(SharedSpot spot, SniffedObject item, SpawnPool? used) => used != null
        ? $"The spawn {spot.Spawn.Guid} of {string.Join(", ", spot.Known.Select(e => NameOf(spot, e)))} is on the same spot, and never both were there. It is in the pool {used.Id} '{used.Name}' with others: a pool for the spot has to take its place there"
        : $"It takes turns with {string.Join(", ", spot.Entries.Where(e => e != item.Entry).Select(e => NameOf(spot, e)))} on the same spot: add them first and look for suggestions again, then it joins their pool";

    /// <param name="earlier">another one without a spawn, on the same spot</param>
    internal static string WhatIsFirst(SeenPlace earlier) =>
        $"It takes turns on the spot with {NameOf(earlier.Units[0])}, which has no spawn either: add that one first and look for suggestions again, then they share it";

    private static string NameOf(SniffedObject item) => $"{item.Name} ({item.Entry})";

    private string NameOf(SharedSpot spot, uint entry) => NameOf(spot.IsGameObject, entry);

    private string NameOf(bool isGameObject, uint entry) =>
        $"{TemplateName(isGameObject, entry)} ({entry})";

    private string? TemplateName(bool isGameObject, uint entry) => isGameObject ? database.GetCachedGameObjectTemplate(entry)?.Name : database.GetCachedCreatureTemplate(entry)?.Name;

    /// <summary>They are there next to the shared spawn.</summary>
    private string? NoteOfDoubles(SharedSpot spot) => spot.AlsoThere.Count == 0 ? null
        : $"{string.Join(", ", spot.AlsoThere.Select(s => $"The spawn {s.Guid} of {NameOf(spot, s.Entry)}"))} stands on the same spot: delete it, the shared one has its entry then";

    internal string NamesOf(SharedSpot spot) => string.Join(" / ", spot.Entries.Select(e => NameOf(spot, e)));

    /// <returns>null = nobody else is known to appear on such spots</returns>
    internal string? NoteOfPartners(SharedSpots spots, bool isGameObject, IReadOnlyList<uint> entries) => spots.PartnersOf(isGameObject, entries, (one, other) => TemplateName(isGameObject, one) is { } name && name == TemplateName(isGameObject, other)) is not { Count: > 0 } partners ? null
        : $"{partners.First(ShownItems.InNote, e => NameOf(isGameObject, e), ", ")} {(partners.Count == 1 ? "takes" : "take")} turns with {(entries.Count == 1 ? "it" : "all of them")} on other spots: probably here as well, though nobody saw it";

    internal string TitleOf(SharedSpot spot, IEnumerable<SniffedObject> added)
    {
        var (guid, map, position) = spot.Spawn.Place;
        return $"{string.Join(", ", added.Select(NameOf))} {(spot.IsNoChoice ? "was seen instead of what is" : "can appear")} at the spawn {guid} of {string.Join(", ", spot.Known.Select(e => NameOf(spot, e)))} ({position.X:0} {position.Y:0} {position.Z:0}, map {map})";
    }

    /// <summary>The spawn is there, only what appears on it is not complete. (when the core has a table for it)</summary>
    internal async Task<SniffCandidate> Suggest(SharedSpot spot, SharedSpots spots)
    {
        var (spawn, units) = (spot.Spawn, spot.Places.Select(p => p.Units[0]).ToList());
        var item = units[0];
        var notes = new List<string> { spot.Note };
        if (!spot.IsReplaced && NoteOfPartners(spots, spot.IsGameObject, spot.Entries) is { } partners)
            notes.Add(partners);
        if (NoteOfDoubles(spot) is { } doubles)
            notes.Add(doubles);
        // (the number of the set counts for all of them)
        if (!spot.IsGameObject && spawn.EquipmentId > 0 && equipment is { Rules.HasManySets: true })
            foreach (var unit in units)
                if ((await equipment.GetSets(unit.Entry)).All(s => s.Id != spawn.EquipmentId))
                    notes.Add($"The spawn has the equipment set {spawn.EquipmentId}, and {unit.Name} ({unit.Entry}) has none with this number");
        return new SniffCandidate
        {
            Id = $"spawn:{item.GuidString}", Kind = SpawnExtractor.KindName, Entry = item.Entry, IsGameObject = spot.IsGameObject, DatabaseGuid = spawn.Guid, SniffGuids = [.. units.Select(u => u.GuidString)], Packets = [.. units.Select(u => u.First.FirstPacket)],
            Confidence = spot.Confidence, Notes = notes,
            Title = TitleOf(spot, units),
            Details = new { map = spawn.Place.Map, x = spawn.Position.X, y = spawn.Position.Y, z = spawn.Position.Z, entries = spot.Entries },
            CreateQuery = spot.IsNoChoice ? null : _ => Task.FromResult<IQuery?>(provider!.Share(spot.IsGameObject, spawn.Guid, spot.Entries, NamesOf(spot))),
            Preview = SniffPreview.Spawn.Of(item, spot.Places[0].Position, [])
        };
    }
}
