using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class SceneSteeringTests
{
    private const uint Drake = 29709;

    private static SniffObjectInfo DrakeInfo(string guid) => new() { Guid = guid, Entry = Drake, ObjectType = UniversalHighGuid.Vehicle, FirstPosition = [0, 0, 0], Controlled = { new ControlledTime(0, null) } };

    private static SniffEvent[] Ride(string drake, long gotOn, int after, float x, float y) =>
    [
        new() { Type = SniffEventType.VehicleEnter, TimeMs = gotOn, Guid = "player", ObjectType = UniversalHighGuid.Player, Target = drake },
        new() { Type = SniffEventType.Move, Packet = (int)gotOn, TimeMs = gotOn + after, Guid = drake, Entry = Drake, ObjectType = UniversalHighGuid.Vehicle, From = [x, y, 0], Position = [500, 900, 0] }
    ];

    private static List<string> NotesOf(params SniffEvent[][] rides) => NotesOf(DrakeInfo, rides);

    private static List<string> NotesOf(Func<string, SniffObjectInfo> infoOf, params SniffEvent[][] rides) => [.. SceneSteering.NotesOf([.. rides.SelectMany(r => r)], new[] { "a", "b", "c" }.ToDictionary(g => g, infoOf),
        [new SceneStep { Kind = SceneStepKind.Move, Entry = Drake, Actor = "a", Time = 30_000, Packet = 1000 }], 1000)];

    [Test]
    public void TheEndOfASteeredRideIsNoTimer()
    {
        var note = NotesOf(Ride("a", 1000, 30_500, 100, 590), Ride("b", 100_000, 32_500, 160, 587), Ride("c", 200_000, 38_400, 220, 598)).Single();
        Assert.That(note, Does.Contain("3 rides").And.Contain("30.5 - 38.4 s").And.Contain("y = 587 to 598"));
    }

    /// <summary>The sniff lacks a part of the way, but nobody controls it.</summary>
    [Test]
    public void ASeatWithoutControlSteersNothing()
    {
        Assert.That(NotesOf(guid =>
        {
            var info = DrakeInfo(guid);
            info.Controlled.Clear();
            return info;
        }, Ride("a", 1000, 30_500, 100, 590)), Is.Empty);
    }

    [Test]
    public void WhereTheServerSendsItFromTheBeginningIsAScene() => Assert.That(NotesOf(Ride("a", 1000, 30_500, 3, 0)), Is.Empty);
}
