extern alias parser;
using System;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using WDE.MapRenderer.Managers;
using WDE.MpqReader.Structures;
using WDE.SniffRenderer.Rendering;
using Written = parser::WowPacketParser.Proto;

namespace WDE.MapSpawns.Test;

public class MoveDirectionTests
{
    private const float Quarter = MathF.PI / 2;

    // looks along y, goes to the given place
    [TestCase(0, 5, MoveDirection.Forward)]
    [TestCase(-5, 5, MoveDirection.ForwardLeft)]
    [TestCase(-5, 0, MoveDirection.Left)]
    [TestCase(-5, -5, MoveDirection.BackwardLeft)]
    [TestCase(0, -5, MoveDirection.Backward)]
    [TestCase(5, -5, MoveDirection.BackwardRight)]
    [TestCase(5, 0, MoveDirection.Right)]
    [TestCase(5, 5, MoveDirection.ForwardRight)]
    public void DirectionIsToldFromWhereOneLooks(float x, float y, MoveDirection expected)
    {
        Assert.AreEqual(expected, MoveDirections.Find(default, new Vector3(x, y, 0), Quarter, Quarter));
        // the same angle, told another way
        Assert.AreEqual(expected, MoveDirections.Find(default, new Vector3(x, y, 0), Quarter + MathF.Tau, Quarter));
    }

    [Test]
    public void WhoStaysGoesNowhere() => Assert.IsNull(MoveDirections.Find(default, new Vector3(0.01f, 0, 3), 0, 0));

    [TestCase(0.5f)]
    [TestCase(-0.5f)]
    [TestCase(1.5f)]
    public void RunningAlongABendIsNotStrafing(float turn)
    {
        for (float facing = 0; facing < MathF.Tau; facing += 0.3f)
        {
            // a part of a circle: from its start to its end one goes where one looks in the middle
            var end = new Vector3(MathF.Cos(facing + turn / 2), MathF.Sin(facing + turn / 2), 0) * 4;
            Assert.AreEqual(MoveDirection.Forward, MoveDirections.Find(default, end, facing, (facing + turn) % MathF.Tau));
            var aside = new Vector3(-end.Y, end.X, 0);
            Assert.AreEqual(MoveDirection.Left, MoveDirections.Find(default, aside, facing, (facing + turn) % MathF.Tau));
        }
    }

    [Test]
    public void TheLegsGoWhereTheUnitGoes()
    {
        foreach (var direction in Enum.GetValues<MoveDirection>())
        {
            float legs = direction.GetBodyTurn() + (direction.IsBackward() ? MathF.PI : 0);
            Assert.AreEqual(0, MoveDirections.AngleBetween((int)direction * MathF.PI / 4, legs), 0.001f, direction.ToString());
        }
    }

    [Test]
    public void ThePlayerLooksWhereItsClientSaysAndNotWhereItGoes()
    {
        var player = SniffPackets.Player(1);
        Written.PacketClientMove At(float x, float y, float facing) => new() { Mover = player, Position = SniffPackets.Place(x, y, 10, facing) };
        var replay = new SniffPackets()
            .Add(0, p => p.ClientMove = At(0, 0, Quarter))
            .Add(500, p => p.ClientMove = At(0, 3, Quarter)) // ahead
            .Add(1000, p => p.ClientMove = At(-3, 3, Quarter)) // to the left
            .Add(1500, p => p.ClientMove = At(-3, 1, Quarter)) // back
            .Add(2000, p => p.ClientMove = At(-3, 1, 2 * Quarter)) // turns in place
            .Build();

        var obj = replay.AllObjects[replay.PlayerGuid];
        Assert.AreEqual(Quarter, obj.Orientation.GetValueAt(1200), 0.001f);
        Assert.AreEqual(1.5f * Quarter, obj.Orientation.GetValueAt(1750), 0.05f);
        Assert.AreEqual(2 * Quarter, obj.Orientation.GetValueAt(2000), 0.001f);
        Assert.AreEqual(MoveDirection.Forward, obj.MoveDirection.GetValueAt(250));
        Assert.AreEqual(MoveDirection.Left, obj.MoveDirection.GetValueAt(501));
        Assert.AreEqual(MoveDirection.Left, obj.MoveDirection.GetValueAt(999));
        Assert.AreEqual(MoveDirection.Backward, obj.MoveDirection.GetValueAt(1250));
    }

    // a passenger's client confirms the way of its vehicle: it flew straight to the end then, and sideways
    [Test]
    public void WhoConfirmsTheWayOfTheServerDoesNotEndIt()
    {
        var player = SniffPackets.Player(1);
        var machine = SniffPackets.Creature(28710, 1);
        var way = new Written.PacketMonsterMove { Mover = machine, Position = SniffPackets.Point(0, 0, 0), MoveTime = 20000 };
        way.PackedPoints.Add(SniffPackets.Point(100, 0, 0));
        way.Points.Add(SniffPackets.Point(100, 100, 0));
        var replay = new SniffPackets()
            .Create(0, machine, 0, 0, 0)
            .Add(0, p => p.ClientMove = new Written.PacketClientMove { Mover = player, Position = SniffPackets.Place(1, 0, 0) })
            .Add(1000, p => p.MonsterMove = way)
            .Add(1001, p => p.ClientMove = new Written.PacketClientMove { Mover = machine, Position = SniffPackets.Place(1, 0, 0, 3) })
            .Build();

        var obj = replay.AllObjects.Single(o => o.Key.Entry == 28710).Value;
        Assert.AreEqual(100, obj.Position.GetValueAt(11000).X, 1f);
        Assert.AreEqual(0, obj.Position.GetValueAt(11000).Y, 1f);
        Assert.AreEqual(MoveDirection.Forward, obj.MoveDirection.GetValueAt(11000));

        // it does go another way
        Assert.IsFalse(obj.IsOnItsWayAt(11000, new Vector3(50, 50, 0)));
    }

    [Test]
    public void WithoutAFacingThePlayerLooksWhereItGoes()
    {
        var player = SniffPackets.Player(1);
        var replay = new SniffPackets()
            .Add(0, p => p.ClientMove = new Written.PacketClientMove { Mover = player, Position = SniffPackets.Place(0, 0, 10) })
            .Add(500, p => p.ClientMove = new Written.PacketClientMove { Mover = player, Position = SniffPackets.Place(0, 5, 10) })
            .Build();

        var obj = replay.AllObjects.Single().Value;
        Assert.AreEqual(Quarter, obj.Orientation.GetValueAt(500), 0.001f);
        Assert.AreEqual(MoveDirection.Forward, obj.MoveDirection.GetValueAt(250));
    }

    [Test]
    public void BackAndHeadTogetherLookAhead()
    {
        foreach (var angle in new[] { Quarter, -Quarter, Quarter / 2, 0.1f })
        {
            var (spine, head) = BodyTwist.Split(angle, true, true);
            Assert.AreEqual(angle, spine + head, 0.001f);
        }
        Assert.AreEqual((0f, Quarter / 2), BodyTwist.Split(Quarter, false, true), "on a mount only the head turns");
    }

    [TestCase(MoveDirection.Forward, M2AnimationType.Swim)]
    [TestCase(MoveDirection.ForwardLeft, M2AnimationType.SwimLeft)]
    [TestCase(MoveDirection.Right, M2AnimationType.SwimRight)]
    [TestCase(MoveDirection.Backward, M2AnimationType.SwimBackwards)]
    public void SwimmingHasItsOwnAnimations(MoveDirection direction, M2AnimationType expected) =>
        Assert.AreEqual(expected, ReplayMoveAnimation.GetSwim(direction));
}
