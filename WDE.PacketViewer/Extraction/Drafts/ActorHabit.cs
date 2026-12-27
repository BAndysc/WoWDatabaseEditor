using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>One kind of an action, to tell what a creature does all the time from what it does in a scene.</summary>
/// <param name="Who">the guid, or the entry when all creatures of it are meant</param>
/// <param name="Type">of the event</param>
/// <param name="Spell">0 = it is no spell</param>
/// <param name="Emote">0 = it is no emote</param>
public readonly record struct ActorHabit<TWho>(TWho Who, SniffEventType Type, uint Spell, int Emote);

public static class ActorHabit
{
    public static ActorHabit<TWho> Of<TWho>(TWho who, SniffEvent e) => new(who, e.Type, e.Spell ?? 0, e.Emote ?? 0);
}
