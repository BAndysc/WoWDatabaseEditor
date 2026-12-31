using System;
using System.Collections.Generic;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Movement;

/// <summary>Tells how long a creature surely stood at the end of its last move.</summary>
internal static class StandingCreature
{
    /// <summary>In yards.</summary>
    private const float SamePlace = 1;
    /// <summary>It can have walked away and back while it was out of sight for longer.</summary>
    private const long ShortlyMs = 30_000;

    /// <param name="events">of the creature, in the order of time</param>
    /// <param name="sinceMs">when it came there</param>
    /// <param name="place">where it stands</param>
    /// <returns>in milliseconds</returns>
    public static uint StoodFor(IEnumerable<SniffEvent> events, long sinceMs, Vector3 place)
    {
        var until = sinceMs;
        long? goneAt = null;
        var isDead = false;
        foreach (var e in events)
        {
            // (who dies on the way lies where the way was cut off: a corpse does not stop there)
            if (e.TimeMs < sinceMs)
            {
                isDead = e.Type == SniffEventType.Death || isDead && e.Type != SniffEventType.Spawn;
                // (it can go out of sight on the way)
                goneAt = e.Type == SniffEventType.OutOfRange ? e.TimeMs : null;
                continue;
            }
            if (isDead)
                return 0;
            switch (e.Type)
            {
                case SniffEventType.InRange when e.Position is { Length: 3 } at && Vector3.Distance(new Vector3(at[0], at[1], at[2]), place) <= SamePlace && e.TimeMs - (goneAt ?? e.TimeMs) <= ShortlyMs:
                    goneAt = null;
                    until = e.TimeMs;
                    break;
                case SniffEventType.OutOfRange:
                    until = e.TimeMs;
                    goneAt = e.TimeMs;
                    break;
                case SniffEventType.CombatEnter or SniffEventType.AiReaction or SniffEventType.Death or SniffEventType.Despawn:
                    return goneAt == null ? Length(e.TimeMs) : Length(until);
                case SniffEventType.Move or SniffEventType.MoveRandom or SniffEventType.Jump or SniffEventType.Teleported or SniffEventType.InRange or SniffEventType.Spawn or SniffEventType.VehicleEnter:
                    return Length(until);
                default:
                    if (goneAt == null)
                        until = e.TimeMs;
                    break;
            }
        }
        return Length(until);

        uint Length(long end) => (uint)Math.Max(0, end - sinceMs);
    }
}
