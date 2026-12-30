using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Drafts;

namespace WDE.PacketViewer.Test.Extraction;

public class SceneTurnsTests
{
    [Test]
    public void WhoIsOnItsWayDoesNotTurn()
    {
        static SceneStep Turn(long time, bool toPlayer = false) => new() { Kind = SceneStepKind.Turn, Entry = 7, Time = time, TargetsPlayer = toPlayer };
        List<SceneStep> steps = [Turn(500), new() { Kind = SceneStepKind.Move, Entry = 7, Time = 1000, MovesMs = 10000 }, Turn(5000), Turn(6000, true), Turn(11000)];
        Assert.That(SceneTurns.RemoveOnTheWay(steps).Single().Count, Is.EqualTo(1));
        Assert.That(steps.Select(s => s.Time), Is.EqualTo(new[] { 500, 1000, 6000, 11000 }));
    }

    [Test]
    public void WhoGoesAwayDoesNotTurn()
    {
        static SceneStep Of(SceneStepKind kind, string actor, long time) => new() { Kind = kind, Entry = 7, Actor = actor, Time = time };
        List<SceneStep> steps = [Of(SceneStepKind.Turn, "a", 1000), Of(SceneStepKind.Turn, "b", 5000), Of(SceneStepKind.Turn, "a", 5000), Of(SceneStepKind.Despawn, "a", 5000)];
        Assert.That(SceneTurns.RemoveBeforeDespawn(steps).Single().Count, Is.EqualTo(1));
        Assert.That(steps.Select(s => (s.Actor, s.Time)), Is.EqualTo(new[] { ("a", 1000L), ("b", 5000L), ("a", 5000L) }));
    }
}
