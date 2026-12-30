using System;
using System.ComponentModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Prism.Events;
using WDE.Common.Events;
using WDE.Common.Managers;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;
using WDE.PacketViewer.Solutions;
using WDE.PacketViewer.ViewModels;

namespace WDE.PacketViewer.Mcp;

public sealed class PacketOpenInput
{
    [Description("Absolute path to the sniff file to open (.pkt/.bin raw sniff or .dat parsed packets)")]
    public required string Path { get; init; }

    [Description("Opens the sniff once more when it is open already, e.g. to have two filters side by side. Default: the open document is returned.")]
    public bool OpenAgain { get; init; }
}

public sealed class PacketOpenOutput
{
    [Description("Title of the opened packet viewer document")]
    public required string Title { get; init; }
    [Description("Index of the document in the shared open-documents index space, if it is already listed")]
    public int? DocumentIndex { get; init; }
    public required string Message { get; init; }
}

[AutoRegister]
[SingleInstance]
public class PacketOpenTool : McpTool<PacketOpenInput, PacketOpenOutput>
{
    private readonly IDocumentManager documentManager;
    private readonly IEventAggregator eventAggregator;
    private readonly PacketDocumentSolutionNameProvider solutionNameProvider;

    public PacketOpenTool(IDocumentManager documentManager,
        IEventAggregator eventAggregator,
        PacketDocumentSolutionNameProvider solutionNameProvider)
    {
        this.documentManager = documentManager;
        this.eventAggregator = eventAggregator;
        this.solutionNameProvider = solutionNameProvider;
    }

    public override string Name => "packet_open";
    public override string Description => "Opens a sniff file (.pkt/.bin raw sniff or .dat parsed packets) in the packet viewer, exactly like File -> Open. Parsing and loading continue asynchronously after this returns; call packet_documents to see loading state and packet counts.";
    public override bool Mutating => true;

    protected override Task<PacketOpenOutput> Execute(PacketOpenInput input, CancellationToken token)
    {
        if (!File.Exists(input.Path))
            throw new McpToolException($"File '{input.Path}' does not exist");
        // another extension makes the loader ask the user in a dialog how to open the file
        var extension = Path.GetExtension(input.Path).ToLowerInvariant();
        if (extension is not (".pkt" or ".bin" or ".dat"))
            throw new McpToolException($"'{input.Path}' is not a sniff: expected a .pkt or .bin raw sniff or a .dat parsed packets file");

        if (!input.OpenAgain && FindDocument(item => IsSameFile(item.File, input.Path)) is { } open)
            return Task.FromResult(new PacketOpenOutput
            {
                Title = documentManager.OpenedDocuments[open].Title,
                DocumentIndex = open,
                Message = "The sniff is open already, with the filter it has. Use packet_documents to check it."
            });

        var solutionItem = new PacketDocumentSolutionItem(input.Path);
        // the same event the File -> Open flow publishes to open a solution item as a document
        eventAggregator.GetEvent<EventRequestOpenItem>().Publish(solutionItem);

        return Task.FromResult(new PacketOpenOutput
        {
            Title = solutionNameProvider.GetName(solutionItem),
            DocumentIndex = FindDocument(item => ReferenceEquals(item, solutionItem)),
            Message = "Sniff opened, loading started (parsing can take a while). Use packet_documents to check whether the document is still busy and how many packets are loaded."
        });
    }

    private static bool IsSameFile(string? open, string path) => open != null && Path.GetFullPath(open) == Path.GetFullPath(path);

    private int? FindDocument(Func<PacketDocumentSolutionItem, bool> isIt)
    {
        for (int i = 0; i < documentManager.OpenedDocuments.Count; ++i)
            if (documentManager.OpenedDocuments[i] is PacketDocumentViewModel { SolutionItem: PacketDocumentSolutionItem item } && isIt(item))
                return i;
        return null;
    }
}
