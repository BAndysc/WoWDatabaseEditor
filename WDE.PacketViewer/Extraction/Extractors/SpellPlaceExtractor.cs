using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Services;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Movement;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>Spells which go to a place of the database, e.g. teleports and summons of a quest: the sniff shows the place.</summary>
[AutoRegister]
[SingleInstance]
public class SpellPlaceExtractor : ISniffCandidateExtractor
{
    public const string CandidateKind = "spellplace";
    private const int MaxShown = 5;

    private readonly IDbcSpellService spells;
    private readonly ISpellPlaceProvider? places;

    public SpellPlaceExtractor(IDbcSpellService spells, IEnumerable<ISpellPlaceProvider> places)
    {
        this.spells = spells;
        this.places = places.FirstOrDefault();
    }

    public string Kind => CandidateKind;
    public string Description => "Spells which take somebody to a place that only the server knows (teleports, summons), and the database does not have it: they do nothing";

    /// <summary>For the reader of the suggestion.</summary>
    public sealed record SeenPlaces(uint Spell, IReadOnlyList<SeenSpellPlace> Places, IReadOnlyList<SpellPlace> Database);

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        if (places == null)
            return;
        foreach (var seen in SpellPlaceFinder.Find(context.Sniffs, spells).OrderBy(s => s.Spell))
        {
            token.ThrowIfCancellationRequested();
            if (context.OnlyEntry is { } only && !seen.Actors.Contains(only))
                continue;
            var known = await places.GetPlaces(seen.Spell);
            var isKnown = seen.Places.All(p => known.Any(p.IsAt));
            if (!isKnown || context.IncludeExisting)
                result.Add(Suggest(seen, known, isKnown));
        }
    }

    private SniffCandidate Suggest(SeenSpellPlaces seen, IReadOnlyList<SpellPlace> known, bool isKnown)
    {
        var name = spells.Named(seen.Spell);
        var (place, isMapKnown) = (seen.Places[0].Place, seen.Places[0].IsMapKnown);
        // (several places are a choice of a script, and the server has room for one)
        var isOne = seen.Places.Count == 1;
        var notes = new List<string>();
        if (!isOne)
            notes.Add($"It went to {seen.Places.Count} places: {string.Join(", ", seen.Places.Take(MaxShown).Select(p => $"{Describe(p.Place)} {p.Times} times"))}. A script or another spell chooses between them, so no SQL is written");
        if (!isMapKnown)
            notes.Add("Nobody was seen arriving there: the sniff tells the place, but not on which map it is, so no SQL is written");
        if (known.Count > 0)
            notes.Add($"The database has {string.Join(", ", known.Take(MaxShown).Select(Describe))}");
        return new SniffCandidate
        {
            Id = $"{Kind}:{seen.Spell}", Kind = Kind, Subject = name, SniffGuids = [.. seen.Guids.Take(SniffCandidate.MaxGuids)], Packets = [.. seen.Casts.Take(SniffCandidate.MaxPackets)], Notes = notes,
            Confidence = !isOne || !isMapKnown ? ExtractionConfidence.Low : known.Count > 0 ? ExtractionConfidence.Medium : ExtractionConfidence.High,
            Title = $"{name}: goes to {(isMapKnown ? Describe(place) : DescribePoint(place))}",
            Details = new SeenPlaces(seen.Spell, seen.Places, known),
            CreateQuery = isKnown || !isOne || !isMapKnown ? null : _ => Task.FromResult<IQuery?>(places!.Set(seen.Spell, seen.Effects, place, name))
        };
    }

    internal static string Describe(SpellPlace place) => $"{DescribePoint(place)} on map {place.Map}";

    private static string DescribePoint(SpellPlace place) => $"{place.Position.X:0.#} {place.Position.Y:0.#} {place.Position.Z:0.#}";
}
