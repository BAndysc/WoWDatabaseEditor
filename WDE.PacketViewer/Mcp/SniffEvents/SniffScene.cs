using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services;
using WDE.Common.Services.Mcp;
using WDE.PacketViewer.Extraction.Drafts;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <summary>What the actors do in a packet range.</summary>
/// <param name="Actors">their guids, the main one first</param>
/// <param name="Objects">all objects of the sniff by the guid</param>
/// <param name="Steps">in the order of time</param>
public sealed record SniffScene(List<string> Actors, IReadOnlyDictionary<string, SniffObjectInfo> Objects, List<SceneStep> Steps)
{
    public uint MainEntry => Objects[Actors[0]].Entry;

    /// <param name="sniff">the events</param>
    /// <param name="actorNames">full guids or their last digits</param>
    /// <param name="fromPacket">the first packet</param>
    /// <param name="toPacket">the last packet</param>
    /// <param name="spells">of the client</param>
    /// <param name="notes">what the reader of the scene has to know is added</param>
    public static SniffScene Load(SniffEventCollector sniff, IReadOnlyList<string> actorNames, int fromPacket, int toPacket, IDbcSpellService spells, List<string> notes)
    {
        if (actorNames.Count == 0)
            throw new McpToolException("Give the guids of the actors");
        var actors = actorNames.Select(a => SniffQueryHelpers.ResolveGuid(sniff, a)).ToList();
        var objects = sniff.Objects.Values.GroupBy(o => o.Guid).ToDictionary(g => g.Key, g => g.First());
        if (actors.FirstOrDefault(a => !objects.ContainsKey(a)) is { } missing)
            throw new McpToolException($"'{missing}' is not in the sniff");
        if (actors.FirstOrDefault(a => objects[a].ObjectType is not (UniversalHighGuid.Creature or UniversalHighGuid.Vehicle)) is { } other)
            throw new McpToolException($"'{other}' is a {objects[other].ObjectType}, only creatures can be actors");
        if (SceneBuilder.RemoveRepeatingActors(actors, sniff.Events, fromPacket, toPacket) is > 0 and var removed)
            notes.Add($"{removed} other creatures of the same entry do the same later in this range (a reaction of each of them): only the first one is taken");
        return new SniffScene(actors, objects, SceneBuilder.Build(sniff, actors.ToHashSet(), objects, fromPacket, toPacket, spells, actors[0]));
    }
}
