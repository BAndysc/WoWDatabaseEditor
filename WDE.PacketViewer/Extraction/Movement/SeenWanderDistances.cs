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
    /// <summary>Who went only a bit further has the same distance: the measure is not that exact.</summary>
    private const float SameDistance = 1.15f;

    private readonly Dictionary<(uint entry, int map), float> usual;

    public SeenWanderDistances(IEnumerable<SniffedObject> creatures)
    {
        usual = creatures.Where(c => c.Moves >= EnoughMoves).GroupBy(c => (c.Entry, c.Map))
            .Select(same => (same.Key, Distances: same.Select(c => WanderArea.Of([c])?.Distance).OfType<float>().Order().ToList()))
            .Where(same => same.Distances.Count >= MinUnits)
            .ToDictionary(same => same.Key, same => same.Distances[same.Distances.Count / 2]);
    }

    /// <summary>null = too few of them were seen wandering.</summary>
    public float? Of(SniffedObject creature) => usual.TryGetValue((creature.Entry, creature.Map), out var distance) ? distance : null;

    /// <summary>The distance of a creature which was seen going <paramref name="seen"/> yards far.</summary>
    public float Settle(SniffedObject creature, float seen, List<string> notes)
    {
        if (Of(creature) is not { } others || seen > others * SameDistance)
            return seen;
        if (seen < others)
            notes.Add($"It was seen going only {seen:0} yd far, but most others of the entry wander up to {others:0} yd");
        return others;
    }
}
