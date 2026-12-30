using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Managers;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;
using WDE.PacketViewer.Processing.Processors.ActionReaction;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Mcp.SniffEvents;

public sealed class SniffRelatedInput
{
    [Description("Index of the packet viewer document (packet_documents)")]
    public required int DocumentIndex { get; init; }
    [Description("A packet of the scene, e.g. of a line which a creature says (sniff_events), or of what the player does to start it")]
    public required int PacketId { get; init; }
    [Description("true = the packet viewer then shows only these packets, as after 'Find related packets' there: a dumper, e.g. 'Sniff Replay', is then of the scene alone")]
    public bool ApplyFilter { get; init; }
}

public sealed class SniffRelatedActor
{
    public required string Guid { get; init; }
    public required uint Entry { get; init; }
    public string? Name { get; init; }
    public required UniversalHighGuid ObjectType { get; init; }
    [Description("true = it came during the scene: a script has to summon it")]
    public bool ComesWithIt { get; init; }
}

public sealed class SniffRelatedOutput
{
    [Description("The range for sniff_scene_draft and sniff_events")]
    public required int FromPacket { get; init; }
    public required int ToPacket { get; init; }
    [Description("What the player did right before it. Omitted = nothing which could have started it")]
    public int? TriggerPacket { get; init; }
    [Description("Who takes part, the ones who speak first: the creatures of them are the actors for sniff_scene_draft")]
    public required IReadOnlyList<SniffRelatedActor> Actors { get; init; }
    [Description("What the player does in it, and what is about nobody (phases, quests)")]
    public required IReadOnlyList<int> OtherPackets { get; init; }
}

[AutoRegister]
[SingleInstance]
public class SniffRelatedTool : McpTool<SniffRelatedInput, SniffRelatedOutput>
{
    private const int MaxOtherPackets = 100;

    private readonly IDocumentManager documentManager;
    private readonly SniffEventIndexService index;
    private readonly ICachedDatabaseProvider database;

    public SniffRelatedTool(IDocumentManager documentManager, SniffEventIndexService index, ICachedDatabaseProvider database)
    {
        this.documentManager = documentManager;
        this.index = index;
        this.database = database;
    }

    public override string Name => "sniff_related";
    public override string Description => "Finds the scene which a packet of an open sniff belongs to, like 'Find related packets' of the packet viewer: the packet range, who takes part and what the player did " +
        "to start it. Creatures which only stand there, walk around or repeat what they always do are left out. It is a guess, but a good start for sniff_scene_draft when you know one line of the scene.";

    protected override async Task<SniffRelatedOutput> Execute(SniffRelatedInput input, CancellationToken token)
    {
        var sniff = await SniffQueryHelpers.Load(documentManager, index, input.DocumentIndex, token);
        var at = sniff.Events.FirstOfPacket(input.PacketId);
        if (at == sniff.Events.Count)
            throw new McpToolException($"Nothing happens in packet {input.PacketId} or later");
        var scene = RelatedSceneFinder.Of(sniff).Find(input.PacketId, sniff.Events[at].TimeMs, null, out var failure) ?? throw new McpToolException(RelatedSceneFinder.Describe(failure));

        if (input.ApplyFilter)
        {
            var document = PacketMcpHelpers.GetPacketDocument(documentManager, input.DocumentIndex);
            await PacketMcpHelpers.WaitUntilIdle(document, token);
            await document.ShowRelatedPackets(input.PacketId, token);
            await PacketMcpHelpers.WaitUntilIdle(document, token);
        }

        var speakers = new HashSet<string>();
        for (int i = sniff.Events.FirstOfPacket(scene.FromPacket); i < sniff.Events.Count && sniff.Events[i].Packet <= scene.ToPacket; ++i)
            if (sniff.Events[i] is { Type: SniffEventType.Chat, Guid: { } speaker })
                speakers.Add(speaker);
        var actors = scene.Actors.ToHashSet();
        return new SniffRelatedOutput
        {
            FromPacket = scene.FromPacket, ToPacket = scene.ToPacket, TriggerPacket = scene.TriggerPacket,
            OtherPackets = [.. scene.Packets.Order().Take(MaxOtherPackets)],
            Actors = [.. sniff.Objects.Values.Where(o => actors.Contains(o.Guid)).OrderByDescending(o => speakers.Contains(o.Guid)).ThenBy(o => o.FirstPacket).Select(o => new SniffRelatedActor
            {
                Guid = o.Guid, Entry = o.Entry, ObjectType = o.ObjectType, Name = SniffQueryHelpers.Name(database, sniff, o.ObjectType, o.Entry),
                ComesWithIt = o.Spawned && o.FirstPacket >= scene.FromPacket && o.FirstPacket <= scene.ToPacket
            })]
        };
    }
}
