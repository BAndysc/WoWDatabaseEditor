using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>A creature which stands at its home, goes to one of a few other places now and then, and comes back.</summary>
/// <param name="Places">where each of its ways goes, by the packet</param>
/// <param name="HasTimer">it stays at home for another time each time: a script with a timer sends it, and no path, whose points always wait as long</param>
internal sealed record HomeTrips(IReadOnlyDictionary<int, uint> Places, bool HasTimer)
{
    /// <summary>It never goes from one of the other places to the next one.</summary>
    public bool AlwaysComesHome { get; private init; }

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

    /// <summary>A path rarely comes back to its start after each of so many places.</summary>
    private const int ManyPlaces = 3;

    /// <summary>It has several places to go to.</summary>
    /// <returns>null = a path can be it as well</returns>
    public string? DescribeErrands()
    {
        var away = Places.Where(p => p.Value != Home).DistinctBy(p => p.Value).ToList();
        return away.Count < ManyPlaces || !AlwaysComesHome ? null
            : $"No path is written: it stands at its home, goes from there to one of {away.Count} places and comes back (packets {away.First(ShownItems.InNote, p => $"{p.Key}", ", ")}). " +
              "A timer out of combat with a random choice of one list for each place does that. sniff_scene_draft drafts one of them";
    }

    private sealed class Place(ScenePosition position)
    {
        public ScenePosition Position => position;
        /// <summary>From its coming to its going.</summary>
        public List<long> Stays { get; } = [];
    }

    /// <param name="events">of one creature, in order</param>
    /// <returns>null = it walks another way, or not at all</returns>
    public static HomeTrips? Of(IReadOnlyList<SniffEvent> events)
    {
        var places = new List<Place>();
        var ways = new List<(int Packet, ScenePosition? From, Place To)>();
        (Place At, long Since)? stay = null;
        // it counts when it has arrived: when it went out of sight or into a fight before, nobody knows where it would have gone
        SniffEvent? way = null;
        foreach (var e in events)
        {
            if (way != null && e.TimeMs >= ArrivesAt(way) && ScenePosition.Of(way.Position) is { } to)
            {
                var place = places.Find(p => p.Position.DistanceTo(to) <= SamePlaceYards);
                if (place == null)
                {
                    if (places.Count == MostPlaces)
                        return null;
                    places.Add(place = new Place(to));
                }
                ways.Add((way.Packet, ScenePosition.Of(way.From), place));
                stay = (place, ArrivesAt(way));
                way = null;
            }
            if (e.Type is SniffEventType.OutOfRange or SniffEventType.InRange or SniffEventType.Death or SniffEventType.CombatEnter or SniffEventType.Jump || e.InCombat == true)
                (stay, way) = (null, null);
            else if (e.Type == SniffEventType.Move)
            {
                if (stay is { } before)
                    before.At.Stays.Add(e.TimeMs - before.Since);
                (stay, way) = (null, e);
            }
        }
        if (places.Count < 2 || places.MaxBy(p => p.Stays.Sum()) is not { Stays.Count: > 0 } home)
            return null;
        var others = places.Where(p => p != home).ToList();
        return new HomeTrips(ways.ToDictionary(w => w.Packet, w => w.To == home ? Home : (uint)others.IndexOf(w.To) + 1), AreDifferent(home.Stays))
        {
            AlwaysComesHome = ways.TrueForAll(w => w.To == home || w.From?.DistanceTo(home.Position) <= SamePlaceYards)
        };
    }

    private static long ArrivesAt(SniffEvent move) => move.TimeMs + (move.DurationMs ?? 0);

    private static bool AreDifferent(List<long> stays)
    {
        if (stays.Count < LeastStays)
            return false;
        var sorted = stays.Order().ToList();
        var longest = sorted[^(stays.Count >= ManyStays ? 2 : 1)];
        return longest - sorted[0] > Math.Max(SameStayMs, longest / PartOfStay);
    }
}
