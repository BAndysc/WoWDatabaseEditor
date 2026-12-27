using System;
using System.Collections.Generic;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Verification;

public enum ScriptedStartKind
{
    /// <summary>A timer which runs since the spawn.</summary>
    Timer,
    /// <summary>The creature leaves a fight and goes home.</summary>
    Evade
}

/// <summary>An event of a creature which starts a script, and which no packet tells directly. What happened before can still speak against it.</summary>
/// <param name="Kind">of the event</param>
/// <param name="After">the first time of the timer</param>
/// <param name="Repeats">the timer runs again and again</param>
public readonly record struct ScriptedStart(ScriptedStartKind Kind, TimeRange After = default, bool Repeats = false)
{
    private const int ToleranceMs = 2000;
    private const int AtOnceMs = 1500;

    /// <summary>It is one more way to do something at the spawn.</summary>
    public bool IsAtSpawn => Kind == ScriptedStartKind.Timer && !Repeats && Math.Max(After.Min, After.Max) <= AtOnceMs;

    /// <returns>null = another event, or only in some phase: nobody knows when that begins</returns>
    public static ScriptedStart? Of(EventAiEvent e) => e.PhaseMask is > 0 ? null : e.Id switch
    {
        EventAiEventType.TimerOutOfCombat or EventAiEventType.Timer => new ScriptedStart(ScriptedStartKind.Timer,
            new TimeRange((int)e.Params[0], (int)e.Params[1]), e.Flags?.HasFlag(EventAiEventFlags.Repeatable) == true),
        EventAiEventType.Evade => new ScriptedStart(ScriptedStartKind.Evade),
        _ => null
    };

    /// <returns>null = another event, or only in some phase: nobody knows when that begins</returns>
    public static ScriptedStart? Of(SmartEvent e) => e.Phases is > 0 ? null : e.Id switch
    {
        SmartEventType.UpdateOutOfCombat or SmartEventType.Update => new ScriptedStart(ScriptedStartKind.Timer,
            new TimeRange((int)e.Params[0], (int)e.Params[1]), e.Flags?.HasFlag(SmartEventFlags.NotRepeatable) != true),
        SmartEventType.Evade => new ScriptedStart(ScriptedStartKind.Evade),
        _ => null
    };

    /// <param name="events">of the sniff, in the order of time</param>
    /// <param name="mainActor">who has the script</param>
    /// <param name="startMs">when the script had to start</param>
    /// <returns>null = nothing speaks against it</returns>
    public TriggerCheck? Check(IReadOnlyList<SniffEvent> events, string mainActor, long startMs)
    {
        long? spawn = null;
        var wasInFight = false;
        foreach (var e in events)
        {
            if (e.TimeMs > startMs + ToleranceMs)
                break;
            if (e.Guid != mainActor)
                continue;
            if (e.Type == SniffEventType.Spawn)
                (spawn, wasInFight) = (e.TimeMs, false);
            else if (e.Type is SniffEventType.CombatEnter or SniffEventType.CombatExit or SniffEventType.AiReaction)
                wasInFight = true;
        }
        var why = Kind switch
        {
            // (it can have fought before the player saw it)
            ScriptedStartKind.Evade when spawn != null && !wasInFight => "It was in no fight between its spawn and this moment",
            // (a fight stops the timer, or starts it again)
            ScriptedStartKind.Timer when spawn is { } since && !wasInFight => WhyNotAfter(startMs - since),
            _ => null
        };
        return why == null ? null : new TriggerCheck { Script = ToString(), Result = VerificationResult.Differs, Why = why };
    }

    private string? WhyNotAfter(long sinceSpawn) => sinceSpawn < After.Min - ToleranceMs || !Repeats && sinceSpawn > After.Max + ToleranceMs
        ? $"In the sniff it is {Math.Max(0, sinceSpawn) / 1000f:0.#} s after the spawn" : null;

    public override string ToString() => Kind == ScriptedStartKind.Evade ? "it leaves a fight" : $"{After} after the spawn";
}
