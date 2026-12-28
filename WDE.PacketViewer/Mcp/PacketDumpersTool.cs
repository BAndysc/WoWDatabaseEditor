using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;
using WDE.PacketViewer.Processing.ProcessorProviders;

namespace WDE.PacketViewer.Mcp;

public sealed class PacketDumpersInput
{
    [Description("Optional case-insensitive substring to filter dumpers by name or description")]
    public string? Filter { get; init; }
}

public sealed class PacketDumperInfo
{
    [Description("Dumper name, pass it to packet_dump")]
    public required string Name { get; init; }
    public required string Description { get; init; }
    [Description("'text' = produces plain text, 'document' = produces an editor document")]
    public required string Kind { get; init; }
    [Description("True if packet_dump can return this dumper's output as text (all 'text' dumpers and the story teller document dumpers)")]
    public required bool ProducesText { get; init; }
    [Description("True if the dumper needs 'split UPDATE_OBJECT' mode; packet_dump enables it automatically when needed")]
    public required bool RequiresSplitUpdateObject { get; init; }
    [Description("Output file extension for text dumpers (i.e. 'txt', 'sql')")]
    public string? Extension { get; init; }
}

[AutoRegister]
[SingleInstance]
public class PacketDumpersTool : McpTool<PacketDumpersInput, List<PacketDumperInfo>>
{
    private readonly IEnumerable<IPacketDumperProvider> dumperProviders;

    public PacketDumpersTool(IEnumerable<IPacketDumperProvider> dumperProviders)
    {
        this.dumperProviders = dumperProviders;
    }

    public override string Name => "packet_dumpers";
    public override string Description => "Lists the packet dumpers/processors available in the packet viewer (the same list the UI offers under 'run processors'). Use packet_dump to run one. The most useful one for understanding a sniff is 'Story teller' which produces a human readable narrative of the sniff.";

    protected override Task<List<PacketDumperInfo>> Execute(PacketDumpersInput input, CancellationToken token)
    {
        var result = new List<PacketDumperInfo>();
        foreach (var provider in dumperProviders)
        {
            if (!string.IsNullOrEmpty(input.Filter) &&
                !provider.Name.Contains(input.Filter, StringComparison.OrdinalIgnoreCase) &&
                !provider.Description.Contains(input.Filter, StringComparison.OrdinalIgnoreCase))
                continue;

            var textProvider = provider as ITextPacketDumperProvider;
            // Story teller dumpers technically produce a document, but that document is a plain text
            // story which packet_dump knows how to extract, so they are marked as producing text.
            bool producesText = textProvider != null ||
                                provider is StoryTellerDumperProvider ||
                                provider is PerGuidStoryTellerDumperProvider;
            result.Add(new PacketDumperInfo
            {
                Name = provider.Name,
                Description = provider.Description,
                Kind = textProvider != null ? "text" : "document",
                ProducesText = producesText,
                RequiresSplitUpdateObject = provider.RequiresSplitUpdateObject,
                Extension = textProvider?.Extension
            });
        }
        return Task.FromResult(result);
    }
}
