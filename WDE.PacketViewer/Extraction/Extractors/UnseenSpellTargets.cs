using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Movement;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>Spells which go to the closest creature of an entry, and the client knew nobody at that place: the target is invisible for players. Without it the spell fails.</summary>
/// <param name="database">of the server</param>
/// <param name="spells">of the client</param>
/// <param name="check">knows the names</param>
/// <param name="targets">of the core</param>
/// <param name="visible">what players can see: the sniffs have it</param>
internal sealed class UnseenSpellTargets(ICachedDatabaseProvider database, IDbcSpellService spells, SpellTargetCheck check, ISpellTargetProvider targets, IReadOnlySet<SpellTargetEntry> visible)
{
    /// <summary>In yards: a spell which scatters goes so far away from its target.</summary>
    private const float ScatterYards = 40;

    /// <returns>null = somebody was seen, the database knows what the spell looks for, or it goes to another place each time (its target moves)</returns>
    public async Task<SniffCandidate?> Suggest(SeenSpellTargets seen)
    {
        if (seen.Hits.Count > 0 || PlaceOf(seen) is not { } place || !(await targets.GetTargets(seen.Spell)).IsEmpty || (await database.GetSpellScriptNames((int)seen.Spell)).Count > 0)
            return null;
        var name = spells.Named(seen.Spell);
        var isAround = seen.EmptyPlaces.Count > 1;
        var target = isAround ? null : await FindStanding(place);
        return new SniffCandidate
        {
            Id = $"{SpellTargetExtractor.CandidateKind}:{seen.Spell}", Kind = SpellTargetExtractor.CandidateKind, Subject = name, SniffGuids = [.. seen.Units.Take(SniffCandidate.MaxGuids)], Packets = [.. seen.Packets.Take(SniffCandidate.MaxPackets)],
            Notes =
            [
                $"The spell takes the closest creature or object of an entry, and the database does not say which one: {SpellTargetCheck.EffectOf(seen.Search)}",
                target is { } known ? $"The client knew nobody there, but the database has {check.Describe(known)} at that place"
                    : (isAround ? $"It went to {seen.EmptyPlaces.Count} places around that one: the spell chooses a random point next to its target. " : "") + "The client knew nobody there, so the target is invisible for players, or a script of the server chooses the place. No SQL is written: " +
                      "put an invisible trigger creature there and let the spell look for its entry, or set the place in a script of the spell"
            ],
            Confidence = ExtractionConfidence.Medium,
            Title = target is { } standing ? $"{name}: looks for {check.Describe(standing)}" : $"{name}: goes {(isAround ? "around" : "to")} {SpellPlaceExtractor.Describe(place)}, to somebody whom players can't see",
            Details = new SpellPlaceExtractor.SeenPlaces(seen.Spell, [new SeenSpellPlace(place, seen.Casts)], []),
            CreateQuery = target is { } found ? async _ => await targets.Add(seen.Spell, seen.Search.EffectMask, [new NewSpellTarget(found)], name) : null
        };
    }

    /// <summary>Where the target stands: the place of all casts, or the middle of them when the spell scatters.</summary>
    /// <returns>null = it moves</returns>
    internal static SpellPlace? PlaceOf(SeenSpellTargets seen)
    {
        if (seen.EmptyPlaces is [var only])
            return only;
        if (seen.EmptyPlaces is not [var first, ..] || !seen.Search.Scatters)
            return null;
        var middle = first with { Position = seen.EmptyPlaces.Aggregate(default(Vector3), (sum, p) => sum + p.Position) / seen.EmptyPlaces.Count };
        return seen.EmptyPlaces.TrueForAll(p => p.Map == first.Map && Vector3.Distance(p.Position, middle.Position) <= ScatterYards) ? middle : null;
    }

    /// <summary>What the database has at the place.</summary>
    /// <returns>null = nothing, or only what the client would have known</returns>
    private async Task<SpellTargetEntry?> FindStanding(SpellPlace place)
    {
        foreach (var creature in await database.GetCreaturesByMapAsync(place.Map))
            if (IsAt(place, creature.X, creature.Y, creature.Z) && new SpellTargetEntry(SpellTargetKind.Creature, creature.Entry) is var target && !visible.Contains(target))
                return target;
        foreach (var item in await database.GetGameObjectsByMapAsync(place.Map))
            if (IsAt(place, item.X, item.Y, item.Z) && new SpellTargetEntry(SpellTargetKind.GameObject, item.Entry) is var target && !visible.Contains(target))
                return target;
        return null;
    }

    private static bool IsAt(SpellPlace place, float x, float y, float z) => SpellPlaceFinder.IsSame(place, place with { Position = new Vector3(x, y, z) });
}
