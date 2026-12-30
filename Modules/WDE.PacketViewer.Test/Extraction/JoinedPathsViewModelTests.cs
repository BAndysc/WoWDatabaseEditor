using System;
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.Common.Types;
using WDE.PacketViewer.Processing;
using WDE.PacketViewer.Processing.Processors;
using WDE.PacketViewer.Processing.Processors.Paths.ViewModels;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class JoinedPathsViewModelTests
{
    /// <summary>Around a square of 100 yd, seen for a part of the round at a time.</summary>
    private static IWaypointProcessor.UnitMovementState Seen(params (float From, float To)[] parts)
    {
        var state = new IWaypointProcessor.UnitMovementState();
        foreach (var (from, to) in parts)
        {
            var segment = new IWaypointProcessor.Segment((uint)((to - from) * 400), to - from, At(from), null);
            for (var way = from + 5; way <= to; way += 5)
                segment.Waypoints.Add(At(way));
            state.Paths.Add(new IWaypointProcessor.Path { PathStartTime = DateTime.UnixEpoch.AddMinutes(10 * state.Paths.Count), Segments = { segment } });
        }
        return state;
    }

    private static Vec3 At(float way) => ((int)(way / 100) % 4, way % 100) switch
    {
        (0, var x) => new Vec3 { X = x }, (1, var x) => new Vec3 { X = 100, Y = x }, (2, var x) => new Vec3 { X = 100 - x, Y = 100 }, (_, var x) => new Vec3 { Y = 100 - x }
    };

    private static CreatureGuidViewModel Creature(IWaypointProcessor.UnitMovementState state) =>
        new(new SniffWaypointsDocumentViewModel(Substitute.For<ICachedDatabaseProvider>(), Substitute.For<INativeTextDocument>(), Substitute.For<IParsingSettings>(), Substitute.For<ITextDocumentService>()),
            new UniversalGuid(), 0, state);

    [Test]
    public void PartsOfALoopBecomeOnePathAndPartsAgain()
    {
        var creature = Creature(Seen((50, 265), (250, 465)));
        Assert.That(creature.Paths, Has.Count.EqualTo(2));

        creature.Show(true);
        Assert.That(creature.Paths, Has.Count.EqualTo(1));
        Assert.That(creature.Paths[0].Title, Is.EqualTo("Loop"));
        Assert.That(creature.Paths[0].IsClosed, Is.True);
        Assert.That(creature.Paths[0].Waypoints.Max(p => p.X) - creature.Paths[0].Waypoints.Min(p => p.X), Is.EqualTo(100).Within(1));
        Assert.That(creature.JoinedNote, Does.Contain("loop"));

        creature.Show(false);
        Assert.That(creature.Paths, Has.Count.EqualTo(2));
        Assert.That(creature.JoinedNote, Is.Null);
    }

    [Test]
    public void WithoutAPathThePartsStay()
    {
        var creature = Creature(new IWaypointProcessor.UnitMovementState());
        creature.Show(true);
        Assert.That(creature.Paths, Is.Empty);
        Assert.That(creature.JoinedNote, Does.Contain("No path"));
    }
}
