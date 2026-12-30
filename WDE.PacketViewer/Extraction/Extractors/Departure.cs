using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>A creature goes away and is gone at the end of its way: a script sends it there and removes it.</summary>
/// <param name="Guid">of the creature</param>
/// <param name="FromPacket">its spawn, when it sets off right after it, or the first thing which it does before it goes</param>
/// <param name="ToPacket">it is gone</param>
/// <param name="End">of its way</param>
/// <param name="Yards">from the start to the end, as the crow flies</param>
/// <param name="SpellsAtEnd">which it casts there</param>
internal sealed record Departure(string Guid, int FromPacket, int ToPacket, ScenePosition End, float Yards, IReadOnlyList<uint> SpellsAtEnd)
{
    /// <summary>It comes for that.</summary>
    public bool IsFromSpawn { get; init; }
    /// <summary>The way has no place, e.g. a spirit which floats up. null = it goes somewhere.</summary>
    public RelativeMove? Relative { get; init; }

    /// <summary>A few steps to the side, and then something else removes it.</summary>
    private const int ShortestWalkMs = 3000, ShortestYards = 10;
    /// <summary>The server removes it so soon after it has arrived. (The last yards can be cut off, too.)</summary>
    private const int EarlyMs = 500, GoneAfterMs = 3000;
    /// <summary>What it did before a longer pause has nothing to do with it.</summary>
    private const int MaxPauseMs = 10_000;

    /// <param name="own">the events of the creature, in the order of time</param>
    /// <returns>null = it stays, dies, fights, or something else removes it</returns>
    public static Departure? Find(IReadOnlyList<SniffEvent> own)
    {
        if (own.Count == 0 || own[^1] is not { Type: SniffEventType.Despawn, Guid: { } guid } gone || own.Any(e => e.Type is SniffEventType.Death or SniffEventType.CombatEnter or SniffEventType.VehicleEnter || e.InCombat == true))
            return null;
        var last = own.LastOrDefault(e => e.Type == SniffEventType.Move);
        if (last?.DurationMs is not { } walk || walk < ShortestWalkMs || ScenePosition.Of(last.Position) is not { } end || gone.TimeMs - (last.TimeMs + walk) is < -EarlyMs or > GoneAfterMs)
            return null;
        // back to where it began
        var first = last;
        SniffEvent? spawn = null;
        for (int i = own.Count - 1; i >= 0; --i)
        {
            var e = own[i];
            if (e.Packet >= first.Packet)
                continue;
            if (first.TimeMs - (e.TimeMs + (e.Type == SniffEventType.Move ? e.DurationMs ?? 0 : 0)) > MaxPauseMs)
                break;
            if (e.Type == SniffEventType.Spawn)
            {
                spawn = e;
                break;
            }
            if (SceneBuilder.IsStep(e))
                first = e;
        }
        var start = own.First(e => e.Type == SniffEventType.Move && e.Packet >= first.Packet);
        if (ScenePosition.Of(start.From ?? spawn?.Position) is not { } from || from.DistanceTo(end) is var yards && yards < ShortestYards)
            return null;
        return new Departure(guid, (spawn ?? first).Packet, gone.Packet, end, yards,
            [.. own.Where(e => e is { Type: SniffEventType.SpellCast, Spell: > 0 } && e.TimeMs >= last.TimeMs + walk - EarlyMs).Select(e => e.Spell!.Value).Distinct()]) { IsFromSpawn = spawn != null, Relative = start == last ? SceneRoute.RelativeMoveOf(last, null) : null };
    }
}
