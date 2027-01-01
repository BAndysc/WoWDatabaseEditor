using System.Collections.Generic;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <summary>Where the player who records the sniff was: the places which the client told.</summary>
public sealed class PlayerTrack
{
    private readonly record struct Step(long TimeMs, ScenePosition At, int? Map);

    private readonly List<Step> steps = [];

    /// <param name="timeMs">not before the last one</param>
    /// <param name="at">the place</param>
    /// <param name="map">null = not known</param>
    public void Add(long timeMs, ScenePosition at, int? map = null) => steps.Add(new Step(timeMs, at, map));

    /// <summary>Whether the player was so close to the place.</summary>
    public bool WasNear(int map, ScenePosition place, float yards) => steps.Exists(step => step.Map == map && step.At.DistanceTo(place) <= yards);

    /// <summary>Where it moved the first time, null = it never did.</summary>
    public ScenePosition? FirstPlace => steps.Count == 0 ? null : steps[0].At;

    /// <returns>null = the player did not move yet</returns>
    public ScenePosition? PlaceAt(long timeMs)
    {
        int from = 0, to = steps.Count;
        while (from < to)
        {
            var middle = (from + to) / 2;
            if (steps[middle].TimeMs <= timeMs)
                from = middle + 1;
            else
                to = middle;
        }
        return from == 0 ? null : steps[from - 1].At;
    }
}
