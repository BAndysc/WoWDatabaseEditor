using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Drafts;

namespace WDE.PacketViewer.Test.Extraction;

public class SceneCrowdsTests
{
    private const uint Main = 1, Soldier = 2;

    private static SceneStep Emote(int number, uint emote, long time, uint entry = Soldier) => new() { Kind = SceneStepKind.Emote, Entry = entry, Number = number, Id = emote, Time = time };

    [TestCase(11u, 1000, 1, Description = "they cheer together")]
    [TestCase(12u, 1000, 0)]
    [TestCase(11u, 3000, 0, Description = "one after the other")]
    public void OnlyWhoDoTheSameTogetherHaveOnePart(uint emoteOfSecond, int timeOfSecond, int crowds)
    {
        SceneStep[] steps = [Emote(1, 5, 0, Main), Emote(1, 11, 1000), Emote(2, emoteOfSecond, timeOfSecond)];
        Assert.That(SceneCrowds.Find(steps, Main).Count(), Is.EqualTo(crowds));
    }

    [Test]
    public void TheMainActorHasItsOwnPart() => Assert.That(SceneCrowds.Find([Emote(1, 11, 0), Emote(2, 11, 0)], Soldier), Is.Empty);
}
