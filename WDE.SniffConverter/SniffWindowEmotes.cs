namespace WDE.SniffRenderer.Rendering;

/// <param name="Emote">a row of Emotes.dbc</param>
/// <param name="DelayMs">since the one before it ended, or since the window opened</param>
public readonly record struct WindowEmote(int Emote, uint DelayMs);

/// <summary>What an npc does while the player reads a gossip or a quest: the server tells it with the window, not as emotes.</summary>
public sealed record SniffWindowEmotes(int PacketId, IReadOnlyList<WindowEmote> Emotes);
