namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <summary>The server told the client that this creature or object takes the quest back: the player doesn't have to go there.</summary>
public readonly record struct NamedQuestEnder(int Packet, uint Quest, uint Entry, bool IsGameObject);
