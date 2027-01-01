using System;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Processing.Processors.Utils;

/// <summary>A unit began to fight on its way: what it does until it is back there is no part of the way.</summary>
/// <param name="since">when the fight began</param>
/// <param name="at">where the unit left its way, null = not known yet</param>
public sealed class PathInterruption(DateTime since, Vec3? at)
{
    /// <summary>The client is told that a unit fights so long after the unit went to its enemy.</summary>
    public static readonly TimeSpan OpeningTime = TimeSpan.FromMilliseconds(500);
    /// <summary>Who has a way goes on that soon after the fight.</summary>
    private static readonly TimeSpan MaxReturnTime = TimeSpan.FromSeconds(10);
    private const float SamePlace = 3;

    public DateTime Since { get; private set; } = since;
    public DateTime? Until { get; private set; }
    public Vec3? At { get; private set; } = at;

    /// <summary>The first thing which the unit does in the fight tells where it was.</summary>
    public void LeavesWayAt(Vec3 position) => At ??= position;

    /// <summary>The unit went on with its way in the fight, and only stops now.</summary>
    public void StopsAt(Vec3 position, DateTime time)
    {
        if (At == null)
            (At, Since) = (position, time);
    }

    public void End(DateTime time) => Until ??= time;

    /// <summary>The unit walks from where it fought to where it left its way.</summary>
    public bool IsReturn(Vec3 from, Vec3 to, DateTime time) => IsSoon(time) && At is { } at && !IsClose(from, at) && IsClose(to, at);

    /// <summary>The unit goes on with its way.</summary>
    public bool IsResumedAt(Vec3 from, DateTime time) => IsSoon(time) && At is { } at && IsClose(from, at);

    /// <summary>It fights again, and did not get back to its way in between.</summary>
    /// <returns>false = the last fight is too long ago</returns>
    public bool Reopen(DateTime time)
    {
        if (!IsSoon(time))
            return false;
        Until = null;
        return true;
    }

    private bool IsSoon(DateTime time) => Until is not { } until || time - until <= MaxReturnTime;

    private static bool IsClose(Vec3 a, Vec3 b) => a.Distance3D(b) <= SamePlace;
}
