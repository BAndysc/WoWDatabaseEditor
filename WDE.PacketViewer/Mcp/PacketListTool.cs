using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Managers;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;

namespace WDE.PacketViewer.Mcp;

public sealed class PacketListInput
{
    [Description("Index of the packet viewer document as returned by packet_documents")]
    public required int DocumentIndex { get; init; }
    [Description("First packet row to return (0-based index into the visible packet list), for paging")]
    public int Offset { get; init; } = 0;
    [Description("Maximum number of packets to return (default 100, max 1000)")]
    public int Limit { get; init; } = 100;
}

public sealed class PacketListItem
{
    [Description("Packet number/id, pass it to packet_get")]
    public required int Id { get; init; }
    public required string Opcode { get; init; }
    [Description("Packet timestamp (yyyy-MM-dd HH:mm:ss.fff)")]
    public required string Time { get; init; }
    [Description("Related entry (creature/gameobject/quest...), omitted when none")]
    public uint? Entry { get; init; }
    [Description("Name of the main object of the packet, if known")]
    public string? ObjectName { get; init; }
    [Description("First line of the packet text, truncated to 120 characters")]
    public required string Preview { get; init; }
}

public sealed class PacketListOutput
{
    [Description("Total number of packets in the visible (filtered) list")]
    public required int TotalCount { get; init; }
    public required int Offset { get; init; }
    public required List<PacketListItem> Packets { get; init; }
    [Description("True if there are more packets after this page")]
    public required bool Truncated { get; init; }
}

[AutoRegister]
[SingleInstance]
public class PacketListTool : McpTool<PacketListInput, PacketListOutput>
{
    /// <summary>Characters of the first line of a packet.</summary>
    private const int MaxPreview = 120;

    private readonly IDocumentManager documentManager;

    public PacketListTool(IDocumentManager documentManager)
    {
        this.documentManager = documentManager;
    }

    public override string Name => "packet_list";
    public override string Description => "Pages through the packet list of an open packet viewer document as the user currently sees it in the grid (the filtered list, minus player-move packets when that hiding option is enabled). Returns per packet: id, opcode, time, entry, object name and a one-line preview. Use packet_get for the full packet text and packet_set_filter to change what is listed.";

    protected override async Task<PacketListOutput> Execute(PacketListInput input, CancellationToken token)
    {
        var document = PacketMcpHelpers.GetPacketDocument(documentManager, input.DocumentIndex);
        await PacketMcpHelpers.WaitUntilIdle(document, token);

        int offset = Math.Max(0, input.Offset);
        int limit = Math.Clamp(input.Limit, 1, 1000);
        var visible = document.VisiblePackets;
        var packets = new List<PacketListItem>();
        for (int i = offset; i < visible.Count && packets.Count < limit; ++i)
        {
            token.ThrowIfCancellationRequested();
            var packet = visible[i];
            var text = await document.GetPacketTextAsync(packet);
            var newLine = text.IndexOf('\n');
            var preview = (newLine >= 0 ? text[..newLine] : text).TrimEnd('\r').Trim();
            if (preview.Length > MaxPreview)
                preview = preview[..MaxPreview];
            packets.Add(new PacketListItem
            {
                Id = packet.Id,
                Opcode = packet.Opcode,
                Time = packet.Time.ToString("yyyy-MM-dd HH:mm:ss.fff"),
                Entry = packet.Entry == 0 ? null : packet.Entry,
                ObjectName = packet.ObjectName,
                Preview = preview
            });
        }

        return new PacketListOutput
        {
            TotalCount = visible.Count,
            Offset = offset,
            Packets = packets,
            Truncated = offset + packets.Count < visible.Count
        };
    }
}
