using System.Collections.Generic;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Extraction.Stories;

/// <summary>Whom the player clicked, or whom the item of the player hit.</summary>
/// <param name="Guid">of it</param>
/// <param name="HitMs">when that was</param>
internal readonly record struct DeedTarget(string Guid, long HitMs)
{
    /// <summary>An item hits that soon, unless its spell has a cast time.</summary>
    private const int HitsAfterMs = 1000;

    /// <param name="events">in the order of time</param>
    /// <param name="deed">of the player</param>
    /// <returns>null = it is for nobody</returns>
    public static DeedTarget? Of(IReadOnlyList<SniffEvent> events, SniffEvent deed)
    {
        if (deed.Guid is { } clicked)
            return new DeedTarget(clicked, deed.TimeMs);
        if (deed is not { Type: SniffEventType.PlayerUseItem, Spell: { } spell })
            return null;
        for (int i = events.FirstOfPacket(deed.Packet); i < events.Count && events[i].TimeMs <= deed.TimeMs + HitsAfterMs; ++i)
            if (events[i] is { Type: SniffEventType.SpellCast, ObjectType: UniversalHighGuid.Player, Target: { } target } cast && cast.Spell == spell && target != cast.Guid)
                return new DeedTarget(target, cast.TimeMs);
        return null;
    }

    /// <summary>What it does then is an answer to the player.</summary>
    public bool IsAnswer(long timeMs) => timeMs >= HitMs && timeMs - HitMs <= SceneBuilder.SameMomentMs;

    /// <summary>It casts something at once.</summary>
    /// <param name="events">in the order of time</param>
    public bool Answers(IReadOnlyList<SniffEvent> events)
    {
        for (int i = events.FirstAt(HitMs); i < events.Count && IsAnswer(events[i].TimeMs); ++i)
            if (events[i].Type == SniffEventType.SpellCast && events[i].Guid == Guid)
                return true;
        return false;
    }
}
