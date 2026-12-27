using WDE.Common.Database;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>A script which is compiled into the server. All cores ask it for the AI first, before EventAI or SmartAI.</summary>
public static class ServerScript
{
    /// <returns>null = the creature has none</returns>
    public static string? NoteOf(ICreatureTemplate? template) => string.IsNullOrEmpty(template?.ScriptName) ? null
        : $"{template.Name} ({template.Entry}) has the script '{template.ScriptName}' of the server (creature_template.ScriptName). " +
            "It can do already what the sniff shows, and when it has an AI, the core never runs the script of the database: " +
          "leave the creature as it is, or clear its ScriptName";
}
