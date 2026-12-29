using System;
using System.Collections.Generic;
using System.Linq;

namespace WDE.PacketViewer.Extraction.Movement;

/// <summary>How far the creatures of an entry wander in the sniffs. Who was seen for a few moves only did not get everywhere yet,
/// but the ones of an entry usually wander equally far.</summary>
public sealed class SeenWanderDistances
{
    /// <summary>After that many moves a creature was nearly as far from its home as it goes.</summary>
    private const int EnoughMoves = 8;
    /// <summary>One or two can be special.</summary>
    private const int MinUnits = 3;
    /// <summary>So many tell it as well when none of them was seen for long.</summary>
    private const int MinUnitsOfFewMoves = 6;
    /// <summary>Who went only a bit further has the same distance: the measure is not that exact.</summary>
    private const float SameDistance = 1.15f;

    /// <summary>What happens so rarely has a reason.</summary>
    private const float Accident = 0.01f;

    /// <summary>Not the middle one: nobody gets further than allowed, but many did not get that far yet.</summary>
    private const float UsualPart = 0.75f;

    private readonly Dictionary<(uint entry, int map), float> usual;

    public SeenWanderDistances(IEnumerable<SniffedObject> creatures)
    {
        usual = creatures.Where(c => c.Moves >= WanderArea.MinMoves).GroupBy(c => (c.Entry, c.Map))
            .Select(same => (same.Key, Distance: UsualOf([.. same])))
            .Where(same => same.Distance != null)
            .ToDictionary(same => same.Key, same => same.Distance!.Value);
    }

    private static float? UsualOf(IReadOnlyList<SniffedObject> same)
    {
        var distances = DistancesOf(same.Where(c => c.Moves >= EnoughMoves));
        if (distances.Count >= MinUnits)
            return Usual(distances);
        distances = DistancesOf(same);
        return distances.Count >= MinUnitsOfFewMoves ? Usual(distances) : null;

        static List<float> DistancesOf(IEnumerable<SniffedObject> units) => units.Select(c => WanderArea.Of([c])?.Distance).OfType<float>().Order().ToList();
        static float Usual(List<float> distances) => distances[(int)((distances.Count - 1) * UsualPart)];
    }

    /// <summary>null = too few of them were seen wandering.</summary>
    public float? Of(SniffedObject creature) => usual.TryGetValue((creature.Entry, creature.Map), out var distance) ? distance : null;

    /// <summary>How far from its home the creature can have been all the time, 0 = it does not wander.</summary>
    public float CanBeAway(SniffedObject creature) =>
        creature.Moves < WanderArea.MinMoves || creature.RandomRatio > Extractors.PatrolExtractor.RandomMovementRatio ? Of(creature) ?? 0 : 0;

    /// <summary>The creature never was further away than one which wanders like the others of its entry gets.</summary>
    /// <param name="units">the same creature, once for each time it was in sight</param>
    public bool Explains(IReadOnlyList<SniffedObject> units)
    {
        if (Of(units[0]) is not { } distance)
            return false;
        // the furthest two places of a circle
        var furthest = 2 * distance * SameDistance;
        Vector3? first = null;
        foreach (var unit in units)
            foreach (var track in unit.Tracks)
                foreach (var point in track.Points)
                    if (Vector3.Distance(first ??= point.Position, point.Position) > furthest)
                        return false;
        return true;
    }

    /// <summary>The distance of a creature which was seen going <paramref name="seen"/> yards far.</summary>
    /// <param name="creature">one of the units of the spawn</param>
    /// <param name="seen">how far it went</param>
    /// <param name="moves">of all its units</param>
    /// <param name="notes">get the reason</param>
    public float Settle(SniffedObject creature, float seen, int moves, List<string> notes)
    {
        if (Of(creature) is not { } others || seen > others * SameDistance)
            return seen;
        // servers choose the distance of each move evenly: so many short ones in a row are no accident
        if (MathF.Pow(seen * SameDistance / others, moves) < Accident)
            return seen;
        if (seen * SameDistance < others)
            notes.Add($"It was seen going only {seen:0} yd far, but most others of the entry wander up to {others:0} yd");
        return others;
    }
}
