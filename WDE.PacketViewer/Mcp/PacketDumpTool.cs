using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Managers;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;
using WDE.PacketViewer.Processing.ProcessorProviders;
using WDE.PacketViewer.ViewModels;

namespace WDE.PacketViewer.Mcp;

public sealed class PacketDumpInput
{
    [Description("Index of the packet viewer document as returned by packet_documents")]
    public required int DocumentIndex { get; init; }
    [Description("Dumper name exactly as returned by packet_dumpers, i.e. 'Story teller'")]
    public required string Dumper { get; init; }
    [Description("Optional: set and apply this packet filter first (same syntax and behavior as packet_set_filter). Omit to use the document's current filter, pass empty string to clear the filter")]
    public string? Filter { get; init; }
    [Description("First line of the output to return (0-based), for paging")]
    public int OffsetLines { get; init; } = 0;
    [Description("Maximum number of lines to return (default 500, max 5000)")]
    public int LimitLines { get; init; } = 500;
}

public sealed class PacketDumpOutput
{
    [Description("Total number of lines the dumper produced; page through them with offsetLines/limitLines")]
    public required int TotalLines { get; init; }
    [Description("Total size of the whole output in characters")]
    public required int TotalCharacters { get; init; }
    [Description("Offset of the first returned line")]
    public required int Offset { get; init; }
    public required List<string> Lines { get; init; }
    [Description("True if there are more lines after this page")]
    public required bool Truncated { get; init; }
}

[AutoRegister]
[SingleInstance]
public class PacketDumpTool : McpTool<PacketDumpInput, PacketDumpOutput>
{
    private readonly IDocumentManager documentManager;
    private readonly IEnumerable<IPacketDumperProvider> dumperProviders;

    public PacketDumpTool(IDocumentManager documentManager,
        IEnumerable<IPacketDumperProvider> dumperProviders)
    {
        this.documentManager = documentManager;
        this.dumperProviders = dumperProviders;
    }

    public override string Name => "packet_dump";
    public override string Description => "Runs a packet dumper/processor (see packet_dumpers) over the current (filtered) packets of an open packet viewer document and returns its text output, paged by lines. Equivalent to the UI's 'run processors' flow, but headless for text dumpers: no result document is opened. Interactive dumpers (e.g. 'Sniff Replay', shown in the 3D view) are opened in the editor UI instead. May change document state: applies 'filter' when given and auto-enables 'split UPDATE_OBJECT' when the dumper requires it. Start with the 'Story teller' dumper to understand a sniff.";
    // Not strictly read-only: the optional filter and the automatic split-update enable change the open document.
    public override bool Mutating => true;

    protected override async Task<PacketDumpOutput> Execute(PacketDumpInput input, CancellationToken token)
    {
        var document = PacketMcpHelpers.GetPacketDocument(documentManager, input.DocumentIndex);
        await PacketMcpHelpers.WaitUntilIdle(document, token);

        var dumperName = input.Dumper.Trim();
        var processor = document.Processors.FirstOrDefault(p => string.Equals(p.Name, dumperName, StringComparison.OrdinalIgnoreCase));
        if (processor == null)
            throw new McpToolException($"Unknown dumper '{input.Dumper}'. Available dumpers: {string.Join(", ", document.Processors.Select(p => p.Name))}");

        if (input.Filter != null)
            await PacketMcpHelpers.SetFilterAndApply(document, input.Filter, token);

        var provider = dumperProviders.FirstOrDefault(p => string.Equals(p.Name, processor.Name, StringComparison.OrdinalIgnoreCase));
        if (provider is {RequiresSplitUpdateObject: true} && !document.SplitUpdate)
        {
            // Enable 'split UPDATE_OBJECT' exactly like ticking the checkbox: this splits the
            // packets and re-applies the current filter (otherwise the run would pop a dialog).
            document.SplitUpdate = true;
            await PacketMcpHelpers.WaitUntilIdle(document, token);
        }

        var single = new List<ProcessorViewModel> {processor};
        string text;
        if (processor.IsTextDumper)
        {
            // packet_dump only shows the output: no ids are allocated
            using var dryRun = WDE.PacketViewer.Processing.DumperDryRun.Begin();
            text = await document.RunProcessorsThreaded(single, token)
                   ?? throw new McpToolException("The dumper run was cancelled");
        }
        else
        {
            var generatedDocuments = await document.RunDocumentProcessorsThreaded(single, token)
                                     ?? throw new McpToolException("The dumper run was cancelled");
            if (generatedDocuments.Count == 0)
                throw new McpToolException("The dumper produced no output");
            var generated = generatedDocuments[0];
            if (generated is StoryTellerDocumentViewModel story)
            {
                text = story.Document.ToString();
                // the generated document is never opened in the UI, dispose it right away
                (generated as IDisposable)?.Dispose();
            }
            else
            {
                // an interactive result (e.g. the sniff replay, shown in the 3D view) has no text form:
                // open it in the UI exactly like 'run processors' does
                document.OpenDumperResults(generatedDocuments);
                text = $"Dumper '{processor.Name}' produces an interactive result ({generated.GetType().Name}); it was opened in the editor UI.";
            }
        }

        var lines = text.ReplaceLineEndings("\n").Split('\n');
        int offset = Math.Max(0, input.OffsetLines);
        int limit = Math.Clamp(input.LimitLines, 1, 5000);
        var page = lines.Skip(offset).Take(limit).ToList();
        return new PacketDumpOutput
        {
            TotalLines = lines.Length,
            TotalCharacters = text.Length,
            Offset = offset,
            Lines = page,
            Truncated = offset + page.Count < lines.Length
        };
    }
}
