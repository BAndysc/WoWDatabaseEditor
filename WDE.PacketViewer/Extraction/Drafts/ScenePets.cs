using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Creatures which the player charmed: until they are free again they go where the player sends them, or behind the player.</summary>
public static class ScenePets
{
    /// <param name="steps">of the scene, without these moves and turns afterwards</param>
    /// <param name="events">of the sniff</param>
    /// <param name="startMs">when the scene starts in the sniff</param>
    /// <param name="objects">all objects of the sniff by the guid</param>
    public static IReadOnlyList<LeftOutSteps> RemoveMoves(List<SceneStep> steps, IReadOnlyList<SniffEvent> events, long startMs, IReadOnlyDictionary<string, SniffObjectInfo> objects)
    {
        var charmed = steps.Where(IsUnderControl).Select(s => s.Actor!).ToHashSet();
        if (charmed.Count == 0)
            return [];
        // (a script can drive a vehicle while the player sits in it)
        foreach (var e in events)
            if (e is { Type: SniffEventType.VehicleEnter, Target: { } vehicle })
                charmed.Remove(vehicle);
        return LeftOutSteps.Remove(steps, s => IsUnderControl(s) && charmed.Contains(s.Actor!), "the player controls it then: a pet goes where the player sends it");

        bool IsUnderControl(SceneStep step) => step is { Kind: SceneStepKind.Move or SceneStepKind.Turn, Actor: { } actor }
            && objects.GetValueOrDefault(actor) is { } info && info.IsControlledAt(startMs + step.Time);
    }
}
