using System;
using System.Collections.Generic;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Who does what the sniff shows, but not by whom.</summary>
internal static class SceneStandIn
{
    /// <summary>The main actor. When it is gone by then, it runs no script: the actor who did something last.</summary>
    /// <param name="steps">of the scene</param>
    /// <param name="mainActor">the guid</param>
    /// <param name="time">in the scene</param>
    /// <param name="isGone">whether an actor is dead or away at this time</param>
    /// <param name="except">somebody who can't do it, null = nobody</param>
    public static string Of(IReadOnlyList<SceneStep> steps, string mainActor, long time, Func<string, bool> isGone, string? except = null)
    {
        if (!isGone(mainActor))
            return mainActor;
        for (int i = steps.Count - 1; i >= 0; --i)
            if (steps[i] is { Actor: { } actor } step && step.Time <= time && actor != except && !isGone(actor))
                return actor;
        return mainActor;
    }
}
