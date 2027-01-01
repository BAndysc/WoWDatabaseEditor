using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Creatures which run to a place and are gone there, e.g. freed prisoners: from each spawn it takes another time.</summary>
public static class LastWays
{
    /// <summary>It is gone that soon after it is there.</summary>
    private const int GoneMs = 1500;
    /// <summary>In yards. Others which start so far away have another way.</summary>
    private const float OtherPlace = 10;

    /// <param name="steps">of the scene, in their order. The last way of each actor is marked</param>
    /// <param name="objects">all objects of the sniff by the guid</param>
    public static void Mark(IReadOnlyList<SceneStep> steps, IReadOnlyDictionary<string, SniffObjectInfo> objects)
    {
        foreach (var own in steps.Where(s => s.Actor != null).GroupBy(s => s.Actor!))
            if (own.TakeLast(2).ToList() is [{ Kind: SceneStepKind.Move, Route: null, Position: not null } way, { Kind: SceneStepKind.Despawn } gone]
                && Math.Abs(gone.Time - way.Time - way.MovesMs) <= GoneMs && StartsElsewhere(own.Key, objects))
                way.WaitsForArrival = true;
    }

    private static bool StartsElsewhere(string actor, IReadOnlyDictionary<string, SniffObjectInfo> objects) =>
        objects.GetValueOrDefault(actor) is { } own && ScenePosition.Of(own.FirstPosition) is { } from
        && objects.Values.Any(o => o.Entry == own.Entry && o.IsCreature && o.Guid != actor && ScenePosition.Of(o.FirstPosition) is { } other && other.DistanceTo(from) > OtherPlace);
}
