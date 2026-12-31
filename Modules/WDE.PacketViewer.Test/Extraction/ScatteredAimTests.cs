using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class ScatteredAimTests
{
    private const uint Trigger = 23409, Soldier = 35158;

    private static SniffedObject At(uint entry, string guid, float x, float y) => new()
    {
        Guid = new UniversalGuid { Entry = entry }, GuidString = guid, Map = 1,
        Sightings = { new Sighting(0, new SniffObjectInfo { Guid = guid, FirstPosition = [x, y, 0], FirstOrientation = 0 }) }
    };

    /// <summary>All over a circle: the places are further apart outside, so that each part of it gets as many as another one.</summary>
    private static IEnumerable<AimedCast> Around(float x, float y, float radius, int count) =>
        Enumerable.Range(1, count).Select(i => (Angle: i * 2.4f, Yards: radius * MathF.Sqrt((float)i / count))).Select(p => new AimedCast("catapult", new Vector3(x + p.Yards * MathF.Cos(p.Angle), y + p.Yards * MathF.Sin(p.Angle), 0)));

    private static readonly SniffedObject[] Battle =
    [
        At(1, "catapult", 0, 0), At(Trigger, "t1", 100, 0), At(Trigger, "t2", 120, 60),
        // (they stand everywhere)
        .. Enumerable.Range(0, 100).Select(i => At(Soldier, $"s{i}", 60 + i % 10 * 10, -30 + i / 10 * 12))
    ];

    [Test]
    public void ItLandsAroundInvisibleTriggers()
    {
        var aim = ScatteredAim.Find([.. Around(100, 0, 20, 12), .. Around(120, 60, 20, 13)], Battle);
        Assert.That(aim, Is.EqualTo(new ScatteredAim(Trigger, 20, new TimeRange(100, 134), true, 25, 25)));
        Assert.That(ScatteredAim.Find([.. Around(100, 0, 20, 20), .. Around(500, 0, 20, 10)], Battle), Is.EqualTo(new ScatteredAim(Trigger, 20, new TimeRange(100, 100), false, 20, 30)), "the others were out of sight");
    }

    [Test]
    public void NothingTellsAtWhomItWasThrown()
    {
        Assert.That(ScatteredAim.Find([.. Around(100, 0, 20, 9)], Battle), Is.Null, "too few");
        Assert.That(ScatteredAim.Find([.. Around(100, 0, 50, 30)], Battle), Is.Null, "too far around it");
        Assert.That(ScatteredAim.Find([.. Around(100, 0, 20, 20)], [.. Battle.Where(c => c.Entry != Trigger)]), Is.Null, "some soldier is always near");
    }
}
