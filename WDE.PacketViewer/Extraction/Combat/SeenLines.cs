using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Combat;

/// <param name="First">the first time it was said</param>
/// <param name="Count">how many times</param>
public readonly record struct SeenLine(SniffEvent First, int Count);

/// <summary>What creatures said, by the text.</summary>
public sealed class SeenLines : Dictionary<string, SeenLine>
{
    /// <summary>All of them together.</summary>
    public int Times => Values.Sum(l => l.Count);

    /// <param name="line">has a text</param>
    public void Remove(SniffEvent line)
    {
        if (TryGetValue(line.Text!, out var said) && said.Count > 1)
            this[line.Text!] = said with { Count = said.Count - 1 };
        else
            Remove(line.Text!);
    }

    /// <param name="line">has a text</param>
    public void Add(SniffEvent line) => this[line.Text!] = TryGetValue(line.Text!, out var said) ? said with { Count = said.Count + 1 } : new SeenLine(line, 1);
}
