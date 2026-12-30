using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Managers;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;

namespace WDE.PacketViewer.Mcp;

public sealed class PacketSetFilterInput
{
    [Description("Index of the packet viewer document as returned by packet_documents")]
    public required int DocumentIndex { get; init; }
    [Description("Packet filter expression, exactly as typed in the filter box. Empty string clears the filter, also the objects which were chosen in another way. Fields: packet.opcode (string), packet.id (number), packet.original_id, packet.entry, packet.text (full packet text). Operators: == != < <= > >= && || ! 'in' (substring test), strings in single or double quotes. Examples: \"packet.opcode == 'SMSG_SPELL_GO'\", \"'QUEST' in packet.opcode || packet.entry == 12345\", \"'Hogger' in packet.text\"")]
    public required string Filter { get; init; }
}

public sealed class PacketSetFilterOutput
{
    [Description("Number of packets matching the new filter")]
    public required int FilteredPackets { get; init; }
    public required int TotalPackets { get; init; }
}

[AutoRegister]
[SingleInstance]
public class PacketSetFilterTool : McpTool<PacketSetFilterInput, PacketSetFilterOutput>
{
    private readonly IDocumentManager documentManager;

    public PacketSetFilterTool(IDocumentManager documentManager)
    {
        this.documentManager = documentManager;
    }

    public override string Name => "packet_set_filter";
    public override string Description => "Sets and applies the packet filter of an open packet viewer document, exactly like the user typing the filter and pressing apply. Returns the resulting filtered packet count. An invalid filter is rejected with an error message (nothing is applied, no dialog is shown).";
    public override bool Mutating => true;

    protected override async Task<PacketSetFilterOutput> Execute(PacketSetFilterInput input, CancellationToken token)
    {
        var document = PacketMcpHelpers.GetPacketDocument(documentManager, input.DocumentIndex);
        var filtered = await PacketMcpHelpers.SetFilterAndApply(document, input.Filter, token);
        return new PacketSetFilterOutput
        {
            FilteredPackets = filtered,
            TotalPackets = document.TotalPacketCount
        };
    }
}
