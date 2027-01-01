using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Test.Extraction;

public class SceneTimesTests
{
    private static SceneStep At(long time, long? appearedAt = null) => new() { Kind = SceneStepKind.Emote, Entry = 1, Time = time, AppearedAt = appearedAt };

    [TestCase(0, new long[] { 0, 176, 3624, 3800, 9100 }, new long[] { 0, 0, 3500, 3500, 9000 }, Description = "the lag of the server is no pause")]
    [TestCase(0, new long[] { 0, 3240, 6480, 9720 }, new long[] { 0, 3000, 6500, 9500 }, Description = "the error does not grow")]
    [TestCase(0, new long[] { 0, 200, 400 }, new long[] { 0, 0, 500 }, Description = "many short pauses are a long one")]
    [TestCase(-700, new long[] { 0, 1000 }, new long[] { -200, 800 }, Description = "0.5 and 1.5 seconds after the trigger")]
    public void TimesCountFromTheStartOfTheScript(long start, long[] seen, long[] written) =>
        Assert.That(SceneTimes.Round([.. seen.Select(t => At(t))], start).Select(s => s.Time), Is.EqualTo(written));

    [TestCase(1204, 1204, 1500)]
    [TestCase(1000, 1204, 1000)]
    [TestCase(2700, 1204, 1000, Description = "it turns on its way")]
    public void WhoWalksDoesNotTurn(int movesMs, long turns, long written)
    {
        List<SceneStep> steps = [new() { Kind = SceneStepKind.Move, Entry = 1, Actor = "a", Time = 0, MovesMs = movesMs }, new() { Kind = SceneStepKind.Turn, Entry = 1, Actor = "a", Time = turns }];
        Assert.That(SceneTimes.Round(steps, 0)[1].Time, Is.EqualTo(written));
    }

    /// <summary>The script waits for the arrival, but only for what comes after the move.</summary>
    [TestCase(300, 700, 1000)]
    [TestCase(3000, 3400, 3500, Description = "it has another time anyway")]
    [TestCase(3000, 350, 500, Description = "in the moment in which it leaves")]
    public void WhatItDoesAtAThingComesAfterTheWayToIt(int movesMs, long acts, long written)
    {
        List<SceneStep> steps =
        [
            At(0), new() { Kind = SceneStepKind.Move, Entry = 1, Actor = "a", Time = 330, MovesMs = movesMs, Goal = new SceneGoal(new SpellTargetEntry(SpellTargetKind.GameObject, 5), 1, false) },
            new() { Kind = SceneStepKind.Emote, Entry = 1, Actor = "a", Time = acts }
        ];
        Assert.That(SceneTimes.Round(steps, 0).Select(s => s.Time), Is.EqualTo(new[] { 0, 500, written }));
    }

    [Test]
    public void WhoIsSummonedIsThereForItsSteps()
    {
        var summoned = SceneTimes.Round([At(0), At(2640), At(2700, 2640)], 0)[2];
        Assert.That((summoned.Time, summoned.AppearedAt), Is.EqualTo((2500, 2500)));
    }
}
