using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>A creature which stands at its home, goes to one of a few other places now and then, and comes back. It stays at home for another time each time: a script
/// with a timer sends it, and no path, whose points always wait as long.</summary>
/// <param name="Places">where each of its ways goes, by the packet</param>
internal sealed record HomeTrips(IReadOnlyDictionary<int, uint> Places)
{
    /// <summary>The number of the place where it stands most of the time. The others count from 1.</summary>
    public const uint Home = 0;

    /// <summary>Two ways go to the same place then.</summary>
    private const float SamePlaceYards = 1.5f;
    /// <summary>Who goes to more of them wanders.</summary>
    private const int MostPlaces = 5;
    private const int LeastStays = 2;
    /// <summary>With so many of them a single long one can come from a player who talks to it.</summary>
    private const int ManyStays = 4;
    /// <summary>The stays at a point of a path differ by less.</summary>
    private const int SameStayMs = 5000, PartOfStay = 10;

    private sealed class Place(ScenePosition position)
    {
        public ScenePosition Position => position;
        public int Visits { get; set; }
        /// <summary>From its coming to its going.</summary>
        public List<long> Stays { get; } = [];
    }

    /// <param name="events">of one creature, in order</param>
    /// <returns>null = it walks another way, or not at all</returns>
    public static HomeTrips? Of(IReadOnlyList<SniffEvent> events)
    {
        var places = new List<Place>();
        var ways = new List<(int Packet, Place To)>();
        (Place At, long Since)? stay = null;
        foreach (var e in events)
        {
            if (e.Type is SniffEventType.OutOfRange or SniffEventType.InRange or SniffEventType.Death || e.InCombat == true)
                stay = null;
            else if (e.Type == SniffEventType.Move && ScenePosition.Of(e.Position) is { } to)
            {
                if (stay is { } before)
                    before.At.Stays.Add(e.TimeMs - before.Since);
                var place = places.Find(p => p.Position.DistanceTo(to) <= SamePlaceYards);
                if (place == null)
                {
                    if (places.Count == MostPlaces)
                        return null;
                    places.Add(place = new Place(to));
                }
                ++place.Visits;
                ways.Add((e.Packet, place));
                stay = (place, e.TimeMs + (e.DurationMs ?? 0));
            }
        }
        if (places.Count < 2 || places.MaxBy(p => p.Stays.Sum()) is not { } home || !AreDifferent(home.Stays))
            return null;
        var others = places.Where(p => p != home).ToList();
        return new HomeTrips(ways.ToDictionary(w => w.Packet, w => w.To == home ? Home : (uint)others.IndexOf(w.To) + 1));
    }

    private static bool AreDifferent(List<long> stays)
    {
        if (stays.Count < LeastStays)
            return false;
        var sorted = stays.Order().ToList();
        var longest = sorted[^(stays.Count >= ManyStays ? 2 : 1)];
        return longest - sorted[0] > Math.Max(SameStayMs, longest / PartOfStay);
    }
}
