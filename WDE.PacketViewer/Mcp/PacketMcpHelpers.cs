using System;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Managers;
using WDE.Common.Services.Mcp;
using WDE.PacketViewer.Services;
using WDE.PacketViewer.ViewModels;

namespace WDE.PacketViewer.Mcp;

internal static class PacketMcpHelpers
{
    public static PacketDocumentViewModel GetPacketDocument(IDocumentManager documentManager, int index)
    {
        if (index < 0 || index >= documentManager.OpenedDocuments.Count)
            throw new McpToolException($"No document with index {index}; call packet_documents (or documents_list) first");
        if (documentManager.OpenedDocuments[index] is not PacketDocumentViewModel packetDocument)
            throw new McpToolException($"Document '{documentManager.OpenedDocuments[index].Title}' is not a packet viewer document; call packet_documents to list packet viewer documents");
        return packetDocument;
    }

    /// <summary>Waits until the document is neither loading the sniff nor filtering packets. Fails when the sniff
    /// couldn't be loaded.</summary>
    public static async Task WaitUntilIdle(PacketDocumentViewModel document, CancellationToken token)
    {
        while (document.LoadingInProgress || document.FilteringInProgress)
        {
            token.ThrowIfCancellationRequested();
            await Task.Delay(50, token);
        }
        if (document.LoadError is { } error)
            throw new McpToolException($"'{document.Title}' has no packets, it couldn't be loaded: {error}");
    }

    /// <summary>Sets the filter text and applies it exactly like the user typing it and pressing apply.</summary>
    public static async Task<int> SetFilterAndApply(PacketDocumentViewModel document, string filter, CancellationToken token)
    {
        await WaitUntilIdle(document, token);
        // an invalid filter would open the modal "Filtering error" box and block the editor (and this call)
        if (document.ValidateFilter(filter) is { } error)
            throw new McpToolException(error.StartsWith("Invalid filter", StringComparison.OrdinalIgnoreCase) ? error : "Invalid filter: " + error);
        // (nothing typed can still leave the objects and the packets of "Find related packets")
        if (string.IsNullOrWhiteSpace(filter) && !document.FilterData.IsEmpty)
            await document.ShowOnly(new FilterData(), "Clear the filter");
        else
        {
            document.FilterText.FromString(filter);
            await document.ApplyFilterCommand.ExecuteAsync();
        }
        await WaitUntilIdle(document, token);
        return document.FilteredPackets.Count;
    }
}
