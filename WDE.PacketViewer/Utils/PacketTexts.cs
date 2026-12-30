using System;

namespace WDE.PacketViewer.Utils;

/// <summary>Finds things in the text of a packet as the parser writes it.</summary>
public static class PacketTexts
{
    /// <summary>In an update packet: here begins what is told about an object.</summary>
    private const string BeginOfObject = "Object Guid: Full: ";

    /// <param name="text">of the packet</param>
    /// <param name="guid">as hexadecimal number</param>
    /// <returns>where the packet tells about the object, or else where it is named first. null = it is not in there</returns>
    public static int? FindObject(string text, string guid)
    {
        var begin = text.IndexOf(BeginOfObject + guid, StringComparison.OrdinalIgnoreCase);
        return begin >= 0 ? begin : text.IndexOf(guid, StringComparison.OrdinalIgnoreCase) is >= 0 and var named ? named : null;
    }
}
