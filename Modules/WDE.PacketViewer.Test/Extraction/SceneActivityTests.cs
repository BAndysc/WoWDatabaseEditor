using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Drafts;

namespace WDE.PacketViewer.Test.Extraction;

public class SceneActivityTests
{
    private const uint Main = 7, Other = 8;

    private static SceneStep Step(SceneStepKind kind, long time, uint entry = Main, int movesMs = 0, uint summons = 0) =>
        new() { Kind = kind, Entry = entry, Time = time, MovesMs = movesMs, Id = summons, SummonedNumber = summons != 0 ? 1 : 0 };

    private static string Keep(bool canSummonActive, params SceneStep[] steps) => string.Join(" ", SceneActivity.Keep(steps, canSummonActive).Select(s =>
        $"{s.Kind}{(s.Kind == SceneStepKind.Active ? s.Id : "")}{(s.SummonsActive ? "Active" : "")}:{s.Entry}@{s.Time}"));

    private static string Keep(params SceneStep[] steps) => Keep(true, steps);

    [Test]
    public void AWalkerIsActiveUntilItArrives() =>
        Assert.That(Keep(Step(SceneStepKind.Talk, 0), Step(SceneStepKind.Move, 1000, movesMs: 9000)), Is.EqualTo("Talk:7@0 Active1:7@1000 Move:7@1000 Active0:7@10000"));

    [Test]
    public void ItIsActiveUntilItsLastStep() =>
        Assert.That(Keep(Step(SceneStepKind.Move, 0, movesMs: 9000), Step(SceneStepKind.Talk, 20000), Step(SceneStepKind.Talk, 25000, Other)),
            Is.EqualTo("Active1:7@0 Move:7@0 Talk:7@20000 Active0:7@20000 Talk:8@25000"));

    [Test]
    public void ItIsFoundWhereItIsAtTheEnd()
    {
        var walk = Step(SceneStepKind.Move, 0, movesMs: 9000);
        (walk.FromMain, walk.FromMainAtEnd) = (5, 107);
        Assert.That(SceneActivity.Keep([walk], true).Where(s => s.Kind == SceneStepKind.Active).Select(s => s.SearchDistance), Is.EqualTo(new[] { 50, 120 }));
    }

    [Test]
    public void AFewStepsNeedNothing() => Assert.That(Keep(Step(SceneStepKind.Move, 0, movesMs: 2000)), Is.EqualTo("Move:7@0"));

    [Test]
    public void WhoLeavesTakesItAlong() =>
        Assert.That(Keep(Step(SceneStepKind.Move, 0, movesMs: 9000), Step(SceneStepKind.Despawn, 9000)), Is.EqualTo("Active1:7@0 Move:7@0 Despawn:7@9000"));

    [Test]
    public void AScriptWhichStopsBeforeEndsItBefore() =>
        Assert.That(Keep(Step(SceneStepKind.Move, 0, Other, 9000), Step(SceneStepKind.Despawn, 5000)), Is.EqualTo("Active1:8@0 Move:8@0 Active0:8@5000 Despawn:7@5000"));

    [TestCase(true, "SummonActive:7@0 Move:8@1000")]
    [TestCase(false, "Summon:7@0 Active1:8@1000 Move:8@1000")]
    public void ASummonedWalker(bool canSummonActive, string expected) =>
        Assert.That(Keep(canSummonActive, Step(SceneStepKind.Summon, 0, summons: Other), Step(SceneStepKind.Move, 1000, Other, 9000)), Is.EqualTo(expected));
}
