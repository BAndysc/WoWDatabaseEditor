using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>Who is played by the code of the server, also when it has the script since it was another creature.</summary>
/// <param name="sniffs">which show who turns into whom</param>
/// <param name="database">for the templates</param>
internal sealed class ServerScripts(IEnumerable<SniffEventCollector> sniffs, ICachedDatabaseProvider database)
{
    /// <param name="Entry">what it was before</param>
    /// <param name="Packet">which changes it</param>
    private readonly record struct Former(uint Entry, int Packet);

    private readonly Dictionary<uint, Former> formers = sniffs.SelectMany(s => s.Events).Where(e => e is { Type: SniffEventType.EntryChanged, Id: > 0, OldValue: > 0 })
        .GroupBy(e => e.Id!.Value).ToDictionary(g => g.Key, g => new Former((uint)g.First().OldValue!.Value, g.First().Packet));

    /// <summary>The creature which brings the script: itself, or what it was before.</summary>
    /// <param name="Template">with the name of the script</param>
    /// <param name="ChangePacket">when it turned into the asked one, null = it is that one</param>
    private readonly record struct Owner(ICreatureTemplate Template, int? ChangePacket);

    private Owner? OwnerOf(uint entry)
    {
        var visited = new HashSet<uint> { entry };
        int? packet = null;
        for (var at = entry; ;)
        {
            if (database.GetCachedCreatureTemplate(at) is { ScriptName: { Length: > 0 } } template)
                return new Owner(template, packet);
            if (!formers.TryGetValue(at, out var former) || !visited.Add(former.Entry))
                return null;
            (at, packet) = (former.Entry, former.Packet);
        }
    }

    /// <returns>the name of the script which plays the creature, null = none is known</returns>
    public string? NameOf(uint entry) => OwnerOf(entry)?.Template.ScriptName;

    /// <param name="entry">of the creature</param>
    /// <param name="isInDatabaseToo">it has a script in the database as well</param>
    /// <returns>null = no code of the server is known for it</returns>
    public string? NoteOf(uint entry, bool isInDatabaseToo = false) => OwnerOf(entry) switch
    {
        null => null,
        { ChangePacket: null } own => ServerScript.NoteOf(own.Template, isInDatabaseToo),
        { Template: var before, ChangePacket: var packet } => $"{before.Name} ({before.Entry}) turns into {database.GetCachedCreatureTemplate(entry)?.Name} ({entry}) (packet {packet}) and keeps its AI: " +
            $"the script '{before.ScriptName}' of the server goes on playing it, and the core runs no script of the database for the new entry then"
    };
}
