using System;
using System.Threading;

namespace WDE.PacketViewer.Processing;

/// <summary>
/// Set while a dumper runs only to show its output (MCP packet_dump, packet_dump_apply without execute): dumpers that
/// allocate ids (the spawn dumpers take a guid range from the id generator) use placeholders instead, so a preview does
/// not use up the user's guid range. Flows into the dumper's background run (AsyncLocal).
/// </summary>
public static class DumperDryRun
{
    private static readonly AsyncLocal<bool> active = new();

    public static bool IsActive => active.Value;

    public static IDisposable Begin()
    {
        var previous = active.Value;
        active.Value = true;
        return new Scope(previous);
    }

    private sealed class Scope : IDisposable
    {
        private readonly bool previous;
        public Scope(bool previous) => this.previous = previous;
        public void Dispose() => active.Value = previous;
    }
}
