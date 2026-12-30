namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>The emotes with a text which players do, rows of EmotesText.</summary>
public static class TextEmotes
{
    private const uint Sit = 86, Stand = 141, Read = 456;

    /// <summary>The client does them on its own, at whoever is the target: with the key to sit, or when the map opens.</summary>
    public static bool IsByClient(uint textEmote) => textEmote is Sit or Stand or Read;
}
