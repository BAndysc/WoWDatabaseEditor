using System.Collections.Generic;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Managers;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;
using WDE.PacketViewer.ViewModels;

namespace WDE.PacketViewer.Mcp;

public sealed class PacketDocumentInfo
{
    [Description("Index of the document in the shared open-documents index space (same as documents_list)")]
    public required int Index { get; init; }
    public required string Title { get; init; }
    [Description("Total number of loaded packets (split packets if 'split UPDATE_OBJECT' is enabled)")]
    public required int TotalPackets { get; init; }
    [Description("Number of packets matching the current filter")]
    public required int FilteredPackets { get; init; }
    [Description("Current packet filter text (empty = no filter)")]
    public required string FilterText { get; init; }
    [Description("Besides the text, the filter chooses objects, opcodes or packets (e.g. after 'Find related packets'). packet_set_filter with an empty text clears that, too")]
    public required bool HasOtherFilters { get; init; }
    [Description("Whether 'split UPDATE_OBJECT' mode is enabled (each object in an UPDATE_OBJECT packet becomes its own pseudo packet)")]
    public required bool SplitUpdateEnabled { get; init; }
    [Description("True while the document is still loading the sniff or filtering; other packet tools wait for this automatically")]
    public required bool Busy { get; init; }
    [Description("Set when the sniff couldn't be parsed: the message of the parser. The document has no packets and closes when the user dismisses the error box.")]
    public string? Error { get; init; }
}

[AutoRegister]
[SingleInstance]
public class PacketDocumentsTool : McpTool<EmptyInput, List<PacketDocumentInfo>>
{
    private readonly IDocumentManager documentManager;

    public PacketDocumentsTool(IDocumentManager documentManager)
    {
        this.documentManager = documentManager;
    }

    public override string Name => "packet_documents";
    public override string Description => "Lists open packet viewer (sniff) documents with their packet counts and current filter. The returned index is shared with documents_list and is used by packet_set_filter and packet_dump.";

    protected override Task<List<PacketDocumentInfo>> Execute(EmptyInput input, CancellationToken token)
    {
        var result = new List<PacketDocumentInfo>();
        for (int i = 0; i < documentManager.OpenedDocuments.Count; ++i)
        {
            if (documentManager.OpenedDocuments[i] is not PacketDocumentViewModel packetDocument)
                continue;
            result.Add(new PacketDocumentInfo
            {
                Index = i,
                Title = packetDocument.Title,
                TotalPackets = packetDocument.TotalPacketCount,
                FilteredPackets = packetDocument.FilteredPackets.Count,
                FilterText = packetDocument.FilterText.ToString(),
                HasOtherFilters = !packetDocument.FilterData.IsEmpty,
                SplitUpdateEnabled = packetDocument.SplitUpdate,
                Busy = packetDocument.LoadingInProgress || packetDocument.FilteringInProgress,
                Error = packetDocument.LoadError
            });
        }
        return Task.FromResult(result);
    }
}
