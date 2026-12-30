using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;
using static WDE.Common.Database.GameDefines;

namespace WDE.PacketViewer.Extraction;

/// <summary>What happens to a creature each time after a click: a used one is gone, or nobody can click it again.</summary>
/// <param name="IsLocked">nobody can click it any more</param>
/// <param name="Gone">from the click to the despawn, null = it stays</param>
/// <param name="Times">so many creatures were clicked</param>
public sealed record ClickAftermath(bool IsLocked, TimeRange? Gone, int Times)
{
    /// <summary>What comes later has another reason.</summary>
    private const int LatestMs = 20000;
    /// <summary>One can be chance.</summary>
    private const int LeastTimes = 2;
    /// <summary>In percent of the clicked creatures.</summary>
    private const int NearlyEach = 80;

    /// <param name="Events">all of the creature</param>
    /// <param name="Packet">of the click</param>
    public readonly record struct Clicked(IReadOnlyList<SniffEvent> Events, int Packet);

    /// <param name="clicks">each creature only once, with the last click</param>
    /// <returns>null = nothing comes after nearly each of them</returns>
    public static ClickAftermath? Find(IReadOnlyList<Clicked> clicks)
    {
        if (clicks.Count < LeastTimes)
            return null;
        int locked = 0;
        List<int> gone = [];
        foreach (var (events, packet) in clicks)
        {
            if (events.FirstOrDefault(e => e.Packet == packet) is not { TimeMs: var time })
                continue;
            var next = events.Where(e => e.Packet > packet && e.TimeMs <= time + LatestMs).ToList();
            if (next.Exists(e => e.Type == SniffEventType.UnitFlagsChanged && Locks(e)))
                locked++;
            if (next.Find(e => e.Type == SniffEventType.Despawn) is { } end)
                gone.Add((int)(end.TimeMs - time));
        }
        var result = new ClickAftermath(Amounts.IsAtLeast(locked, clicks.Count, NearlyEach), Amounts.IsAtLeast(gone.Count, clicks.Count, NearlyEach) ? TimeRange.Of(gone) : null, clicks.Count);
        return result is { IsLocked: false, Gone: null } ? null : result;
    }

    private static bool Locks(SniffEvent change) => ((UnitFlags)(change.Id ?? 0) & ~(UnitFlags)(change.OldValue ?? 0) & UnitFlags.Uninteractible) != 0;

    /// <summary>For the author of the script.</summary>
    public string Describe()
    {
        var gone = Gone is { } after ? $"it despawns {after} after the click" : null;
        var locked = IsLocked ? "nobody can click it any more (unit flag Uninteractible)" : null;
        return $"Each of the {Times} clicked ones was used up: {string.Join(", and ", new[] { locked, gone }.OfType<string>())}. The click alone does not do that, the script of the creature has to";
    }
}
