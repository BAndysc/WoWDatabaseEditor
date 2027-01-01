using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.RegularExpressions;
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
    [Description("Packet numbers as returned by packet_list and the sniff_* tools, all you need in one call")]
    public required IReadOnlyList<int> PacketIds { get; init; }
    [Description("Only the lines which match this regex (case ignored), e.g. 'spell ?id|target|position'. The first line of each packet always stays")]
    public string? Lines { get; init; }
    [Description("First character of the text to return (0-based), for paging one huge packet")]
    public int OffsetChars { get; init; } = 0;
    [Description("Maximum number of characters to return of each packet (default: 20000 shared by all of them)")]
    public int? LimitChars { get; init; }
}

public sealed class PacketGetOutput
{
    [Description("In the order of the sniff")]
    public required IReadOnlyList<PacketGetPacket> Packets { get; init; }
    [Description("Packets which the sniff doesn't have, omitted when none")]
    public IReadOnlyList<int>? NotFound { get; init; }
}

public sealed class PacketGetPacket
{
    public required int Id { get; init; }
    public required string Opcode { get; init; }
    [Description("Packet timestamp (yyyy-MM-dd HH:mm:ss.fff)")]
    public required string Time { get; init; }
    [Description("Related entry (creature/gameobject/quest...), omitted when none")]
    public uint? Entry { get; init; }
    [Description("Length of the packet text in characters, with 'lines' only of the lines which match")]
    public required int TotalCharacters { get; init; }
    [Description("The packet text, possibly a page of it")]
    public required string Text { get; init; }
    [Description("True if there is more text after this page")]
    public required bool Truncated { get; init; }
}

[AutoRegister]
[SingleInstance]
public class PacketGetTool(IDocumentManager documentManager) : McpTool<PacketGetInput, PacketGetOutput>
{
    private const int DefaultLimitChars = 20000;
    private const int MaxPackets = 200;
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(2);

    public override string Name => "packet_get";
    public override string Description => "Returns the parsed text of packets of an open packet viewer document (what the user sees in the packet detail view), also of those which the filter hides. Ask for all you need in one call, and for the 'lines' you need: packets with many objects are huge.";

    protected override async Task<PacketGetOutput> Execute(PacketGetInput input, CancellationToken token)
    {
        var wanted = input.PacketIds.ToHashSet();
        if (wanted.Count is 0 or > MaxPackets)
            throw new McpToolException($"Give 1 to {MaxPackets} packetIds");
        var lines = LinesRegex(input.Lines);
        var document = PacketMcpHelpers.GetPacketDocument(documentManager, input.DocumentIndex);
        await PacketMcpHelpers.WaitUntilIdle(document, token);

        List<PacketViewModel> found = [.. document.PacketsOf(wanted)];
        wanted.ExceptWith(found.Select(p => p.Id));
        var limit = Math.Max(1, input.LimitChars ?? DefaultLimitChars / Math.Max(1, found.Count));
        var packets = new List<PacketGetPacket>(found.Count);
        foreach (var packet in found)
        {
            token.ThrowIfCancellationRequested();
            var text = await document.GetPacketTextAsync(packet);
            if (lines != null)
                text = MatchingLines(text, lines);
            var offset = Math.Clamp(input.OffsetChars, 0, text.Length);
            var page = text.Substring(offset, Math.Min(limit, text.Length - offset));
            packets.Add(new PacketGetPacket
            {
                Id = packet.Id,
                Opcode = packet.Opcode,
                Time = packet.Time.ToString("yyyy-MM-dd HH:mm:ss.fff"),
                Entry = packet.Entry == 0 ? null : packet.Entry,
                TotalCharacters = text.Length,
                Text = page,
                Truncated = offset + page.Length < text.Length
            });
        }
        return new PacketGetOutput { Packets = packets, NotFound = wanted.Count == 0 ? null : [.. wanted.Order()] };
    }

    private static Regex? LinesRegex(string? pattern)
    {
        if (string.IsNullOrEmpty(pattern))
            return null;
        try
        {
            return new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout);
        }
        catch (ArgumentException e)
        {
            throw new McpToolException($"'lines' is no valid regex: {e.Message}");
        }
    }

    /// <summary>The first line tells which packet it is: it always stays.</summary>
    internal static string MatchingLines(string text, Regex lines) =>
        string.Join('\n', text.Split('\n').Select(l => l.TrimEnd('\r')).Where((line, index) => index == 0 || lines.IsMatch(line)));
}
