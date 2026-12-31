using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Extraction.Pools;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.PacketViewer.Extraction;

/// <summary>A spawn which is only in a wrong phase.</summary>
/// <param name="Place">where it was seen</param>
/// <param name="Spawn">of the database</param>
/// <param name="Phases">where it seems to belong</param>
/// <param name="Notes">how that is known</param>
internal sealed record WrongPhase(SeenPlace Place, PlacedSpawn Spawn, IReadOnlyList<uint> Phases, IReadOnlyList<string> Notes)
{
    public SniffedObject Item => Place.Units[0];
    public string Old { get; } = string.Join(", ", Spawn.Phases ?? []);
    /// <summary>The phase which it gets, null = that is not sure.</summary>
    public uint? New { get; } = Phases is [var phase] && WrongPhases.CanMoveTo(phase, Place.Units[0], Spawn) ? phase : null;
}

/// <summary>When a whole village is in another phase, one line for each of its guards helps nobody.</summary>
/// <param name="writer">of a core whose spawns have the id of a phase</param>
internal sealed class WrongPhaseSuggestions(ISpawnPhaseProvider writer)
{
    private readonly List<WrongPhase> all = [];

    public void Add(WrongPhase spawn) => all.Add(spawn);

    /// <returns>one for all spawns of an entry with the same change, a few stay alone</returns>
    public IEnumerable<SniffCandidate> Suggest() =>
        CreatureAddonExtractor.ManyTogether(all, s => (s.Item.IsGameObject, s.Item.Entry, s.Item.Map, s.Old, s.New)).Select(same => same is [var only] ? SuggestOne(only) : SuggestMany(same));

    private SniffCandidate SuggestOne(WrongPhase one)
    {
        var (item, at) = (one.Item, one.Place.Position);
        return ToCandidate([one], $"spawn:{item.GuidString}", one.Spawn.Guid,
            $"{TitleOf(one, "is", "its spawn")} ({at.X:0} {at.Y:0} {at.Z:0}, map {item.Map})",
            [$"The spawn {one.Spawn.Guid} of the entry is on the very spot, in the phase {one.Old}, and the player did not have that one when this was seen: a new spawn would double it{DoubtOf(one)}",
                .. one.Notes, $"When it is in the phase {one.Old} as well, add a second spawn instead"],
            new { map = item.Map, x = at.X, y = at.Y, z = at.Z, phases = one.Phases, inDatabase = one.Spawn.Phases });
    }

    private SniffCandidate SuggestMany(List<WrongPhase> same)
    {
        var first = same[0];
        return ToCandidate(same, $"spawn:{first.Item.GuidString}+{same.Count - 1}", null, $"{TitleOf(first, "are", "their spawns")}, {same.Count} spawns (map {first.Item.Map})",
            [$"The spawns {same.ConvertAll(s => s.Spawn.Guid).First(ShownItems.InNote)} of the entry are on the very spots, in the phase {first.Old}, and the player did not have that one when these were seen: new spawns would double them{DoubtOf(first)}",
                .. same.SelectMany(s => s.Notes).CountBy(n => n).OrderByDescending(n => n.Value).Take(ShownItems.InNote).Select(n => n.Value == same.Count ? n.Key : $"{n.Value} of them: {n.Key}"),
                $"When they are in the phase {first.Old} as well, add second spawns instead"],
            new
            {
                map = first.Item.Map, phases = first.Phases, inDatabase = first.Spawn.Phases,
                spawns = same.Select(s => new { guid = s.Spawn.Guid, x = s.Place.Position.X, y = s.Place.Position.Y, z = s.Place.Position.Z, packet = s.Item.First.FirstPacket })
            });
    }

    private static string DoubtOf(WrongPhase one) => one.New != null ? "" : ". In which phase it belongs is not sure: nothing is written";

    private static string TitleOf(WrongPhase one, string verb, string spawns) => $"{one.Item.Name} ({one.Item.Entry}) {verb} in {(one.New is { } phase ? $"phase {phase}" : "another phase")}, and {spawns} in {one.Old}";

    private SniffCandidate ToCandidate(List<WrongPhase> same, string id, uint? spawn, string title, List<string> notes, object details)
    {
        var item = same[0].Item;
        return new SniffCandidate
        {
            Id = id, Kind = SpawnExtractor.KindName, Entry = item.Entry, IsGameObject = item.IsGameObject, DatabaseGuid = spawn, Title = title, Notes = notes, Details = details,
            SniffGuids = [.. same.Select(s => s.Item.GuidString).Take(SniffCandidate.MaxGuids)], Packets = [.. same.Select(s => s.Item.First.FirstPacket).Order().Take(SniffCandidate.MaxPackets)],
            Confidence = same[0].New != null ? ExtractionConfidence.Medium : ExtractionConfidence.Low,
            CreateQuery = same[0].New is { } phase ? _ => Task.FromResult(writer.SetPhase(item.IsGameObject, [.. same.Select(s => s.Spawn.Guid)], phase, item.Name)) : null
        };
    }
}
