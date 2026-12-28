using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Managers;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;
using WDE.PacketViewer.ViewModels;

namespace WDE.PacketViewer.Mcp;

public sealed class PacketGetInput
{
    [Description("Index of the packet viewer document as returned by packet_documents")]
    public required int DocumentIndex { get; init; }
    [Description("Packet number/id as returned by packet_list")]
    public required int PacketId { get; init; }
    [Description("First character of the packet text to return (0-based), for paging huge packets")]
    public int OffsetChars { get; init; } = 0;
    [Description("Maximum number of characters to return (default 20000)")]
    public int LimitChars { get; init; } = 20000;
}

public sealed class PacketGetOutput
{
    public required int Id { get; init; }
    public required string Opcode { get; init; }
    [Description("Packet timestamp (yyyy-MM-dd HH:mm:ss.fff)")]
    public required string Time { get; init; }
    [Description("Related entry (creature/gameobject/quest...), omitted when none")]
    public uint? Entry { get; init; }
    [Description("Total length of the full packet text in characters")]
    public required int TotalCharacters { get; init; }
    [Description("Offset of the first returned character")]
    public required int Offset { get; init; }
    [Description("The packet text (the detail view content), possibly a page of it")]
    public required string Text { get; init; }
    [Description("True if there is more text after this page")]
    public required bool Truncated { get; init; }
}

[AutoRegister]
[SingleInstance]
public class PacketGetTool : McpTool<PacketGetInput, PacketGetOutput>
{
    private readonly IDocumentManager documentManager;

    public PacketGetTool(IDocumentManager documentManager)
    {
        this.documentManager = documentManager;
    }

    public override string Name => "packet_get";
    public override string Description => "Returns the full parsed text of a single packet of an open packet viewer document (what the user sees in the packet detail view), paged by characters for huge packets. The packet must be in the current filtered list (see packet_list; clear or adjust the filter with packet_set_filter if it is not).";

    protected override async Task<PacketGetOutput> Execute(PacketGetInput input, CancellationToken token)
    {
        var document = PacketMcpHelpers.GetPacketDocument(documentManager, input.DocumentIndex);
        await PacketMcpHelpers.WaitUntilIdle(document, token);

        PacketViewModel? packet = null;
        foreach (var candidate in document.FilteredPackets)
        {
            if (candidate.Id == input.PacketId)
            {
                packet = candidate;
                break;
            }
        }

        if (packet == null)
            throw new McpToolException($"Packet {input.PacketId} is not in the current filtered packet list of '{document.Title}'; use packet_list to see available packets or packet_set_filter to change/clear the filter");

        var text = await document.GetPacketTextAsync(packet);
        int offset = Math.Clamp(input.OffsetChars, 0, text.Length);
        int limit = Math.Max(1, input.LimitChars);
        var page = text.Substring(offset, Math.Min(limit, text.Length - offset));
        return new PacketGetOutput
        {
            Id = packet.Id,
            Opcode = packet.Opcode,
            Time = packet.Time.ToString("yyyy-MM-dd HH:mm:ss.fff"),
            Entry = packet.Entry == 0 ? null : packet.Entry,
            TotalCharacters = text.Length,
            Offset = offset,
            Text = page,
            Truncated = offset + page.Length < text.Length
        };
    }
}
