using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>A line of a creature and how it says it.</summary>
/// <param name="Text">what it says</param>
/// <param name="Emote">0 = none</param>
/// <param name="Voice">the sound, 0 = none</param>
/// <param name="ChatType">null = not known</param>
/// <param name="Language">null = the one which everybody understands</param>
public readonly record struct SpokenLine(string Text, uint Emote = 0, uint Voice = 0, int? ChatType = null, int? Language = null)
{
    public static SpokenLine Of(SniffEvent e) => new(e.Text ?? "", (uint)(e.Emote ?? 0), e.Sound ?? 0, e.ChatType, e.Language);
}
