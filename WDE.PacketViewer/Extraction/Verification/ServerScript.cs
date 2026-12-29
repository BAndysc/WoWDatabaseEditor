using WDE.Common.Database;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>A script which is compiled into the server. All cores ask it for the AI first, before EventAI or SmartAI.</summary>
public static class ServerScript
{
    /// <param name="template">of the creature</param>
    /// <param name="isInDatabaseToo">it has a script in the database as well</param>
    /// <returns>null = the creature has none</returns>
    public static string? NoteOf(ICreatureTemplate? template, bool isInDatabaseToo = false) => string.IsNullOrEmpty(template?.ScriptName) ? null
        : $"{template.Name} ({template.Entry}) has the script '{template.ScriptName}' of the server (creature_template.ScriptName). " +
          (isInDatabaseToo ? "The database has a script for it as well, and some AIs of the server run that one, too (on CMaNGOS the ones made of CreatureEventAI): read the code before you change it, and keep the ScriptName"
              : "It can do already what the sniff shows, and when it has an AI, the core never runs the script of the database: leave the creature as it is, or clear its ScriptName");
}
