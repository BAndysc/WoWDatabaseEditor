using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>A spell which is thrown at a creature and lands at a random place around it, e.g. the shots of a catapult at invisible triggers. The packets have only the places.</summary>
/// <param name="Target">the entry which it is thrown at</param>
/// <param name="Radius">so far away from the target it lands at most, in yards</param>
/// <param name="Yards">from the casters to the targets</param>
/// <param name="IsAnyOfSeveral">mostly another one is closer to the caster</param>
/// <param name="Known">so many casts landed around one which was seen</param>
/// <param name="Casts">all of them</param>
internal sealed record ScatteredAim(uint Target, int Radius, TimeRange Yards, bool IsAnyOfSeveral, int Known, int Casts)
{
    /// <summary>With fewer casts the places can be there by chance.</summary>
    public const int MinCasts = 10;
    /// <summary>One in so many has to land around a seen one: the player does not see all of the area.</summary>
    private const int SeenOf = 4;
    private const float MaxRadius = 30;
    /// <summary>Nothing lands between the radius and this distance. What is even farther away was thrown at one which the player did not see.</summary>
    private const float EmptyYards = 60;
    /// <summary>What lands closer to it than this goes to the creature itself.</summary>
    private const float Exactly = 1.5f;
    /// <summary>In percent: a quarter of the casts lands in the inner half of the circle.</summary>
    private const int LeastInside = 10, MostInside = 45;
    /// <summary>Where creatures stand everywhere, each place is next to one of them.</summary>
    private const int MinCastsPerPlace = 3;

    private readonly record struct Shot(AimedCast Cast, Vector3 At, float Yards);

    /// <param name="casts">of one spell</param>
    /// <param name="creatures">all of the sniffs</param>
    /// <returns>null = nothing tells it</returns>
    public static ScatteredAim? Find(IReadOnlyList<AimedCast> casts, IReadOnlyList<SniffedObject> creatures)
    {
        if (casts.Count < MinCasts)
            return null;
        var casters = casts.Select(c => c.Caster).ToHashSet();
        var placeOfCaster = creatures.Where(c => casters.Contains(c.GuidString) && c.Position != null).ToDictionary(c => c.GuidString, c => (c.Map, At: c.Position!.Value));
        if (placeOfCaster.Values.Select(p => p.Map).Distinct().Take(2).ToList() is not [var map])
            return null;
        ScatteredAim? best = null;
        foreach (var ofEntry in creatures.Where(c => c is { IsGameObject: false, Moves: 0, Position: not null } && c.Map == map && !casters.Contains(c.GuidString)).GroupBy(c => c.Entry))
            if (Around(ofEntry.Key, ofEntry.Select(c => c.Position!.Value).Distinct().ToList(), casts, placeOfCaster.ToDictionary(p => p.Key, p => p.Value.At)) is { } aim
                && (best == null || (aim.Known, -aim.Radius).CompareTo((best.Known, -best.Radius)) > 0))
                best = aim;
        return best;
    }

    private static ScatteredAim? Around(uint entry, IReadOnlyList<Vector3> places, IReadOnlyList<AimedCast> casts, IReadOnlyDictionary<string, Vector3> casters)
    {
        var shots = new List<Shot>();
        foreach (var cast in casts)
        {
            var closest = places[0];
            foreach (var place in places)
                if (Vector3.DistanceSquared(place, cast.Place) < Vector3.DistanceSquared(closest, cast.Place))
                    closest = place;
            if (Vector3.Distance(closest, cast.Place) is <= EmptyYards and var yards)
                shots.Add(new Shot(cast, closest, yards));
        }
        if (shots.Count < MinCasts || shots.Count * SeenOf < casts.Count || shots.Max(s => s.Yards) is not (<= MaxRadius and var radius)
            || shots.Select(s => s.At).Distinct().Count() * MinCastsPerPlace > shots.Count)
            return null;
        if (radius > Exactly && Amounts.Percent(shots.Count(s => s.Yards <= radius / 2), shots.Count) is not (>= LeastInside and <= MostInside))
            return null;
        var distances = shots.Where(s => casters.ContainsKey(s.Cast.Caster)).Select(s => Vector3.Distance(casters[s.Cast.Caster], s.At)).ToList();
        if (distances.Count == 0)
            return null;
        var closestYards = casters.ToDictionary(c => c.Key, c => places.Min(place => Vector3.Distance(c.Value, place)));
        var toClosest = shots.Count(s => closestYards.TryGetValue(s.Cast.Caster, out var least) && Vector3.Distance(casters[s.Cast.Caster], s.At) <= least + Exactly);
        return new ScatteredAim(entry, (int)MathF.Round(radius), new TimeRange((int)distances.Min(), (int)distances.Max()), toClosest * 2 <= distances.Count, shots.Count, casts.Count);
    }

    /// <param name="spell">the name</param>
    /// <param name="target">the name</param>
    public string Describe(string spell, string target) =>
        $"{spell} is thrown at {target}, {Yards.Min} - {Yards.Max} yd away: {Known} of {Casts} casts landed {(Radius <= Exactly ? "exactly there" : $"at random places up to {Radius} yd around one of them")}" +
        (Known < Casts ? ", and where the others landed the player saw none" : "") +
        $". The draft casts it on {(IsAnyOfSeveral ? "a random one of them" : "the closest one")}";
}
