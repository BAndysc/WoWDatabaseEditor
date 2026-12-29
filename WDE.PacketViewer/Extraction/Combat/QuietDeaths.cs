using System.Collections.Generic;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>Creatures which nobody fought and which still died, each of them the same time after its spawn: a script kills them.</summary>
public sealed class QuietDeaths
{
    private const int EnoughDeaths = 2;
    /// <summary>In milliseconds: the server looks at its timers only from time to time.</summary>
    private const int UsualSpread = 2000;

    private readonly List<int> afterSpawn = [];

    /// <summary>The packet of the first death.</summary>
    public int FirstPacket { get; private set; }
    /// <summary>So many creatures died like this.</summary>
    public int Count => afterSpawn.Count;

    /// <param name="afterSpawnMs">since its spawn</param>
    /// <param name="packet">of the death</param>
    internal void Add(int afterSpawnMs, int packet)
    {
        if (afterSpawn.Count == 0)
            FirstPacket = packet;
        afterSpawn.Add(afterSpawnMs);
    }

    /// <summary>When it dies by itself, null = it does not, or not always at the same time.</summary>
    public TimeRange? Timer => afterSpawn.Count >= EnoughDeaths && TimeRange.Of(afterSpawn) is { } times && times.Max - times.Min <= UsualSpread ? times : null;
}
