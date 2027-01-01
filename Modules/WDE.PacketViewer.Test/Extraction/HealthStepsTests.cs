using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Drafts;

namespace WDE.PacketViewer.Test.Extraction;

public class HealthStepsTests
{
    [TestCase(new[] { 73.5f, 47.2f, 20.5f, 73.8f, 47.5f, 21.3f }, 2, new[] { 75, 50, 25 })]
    [TestCase(new[] { 73.5f, 47.2f, 73.8f, 47.5f, 21.3f }, 2, null, Description = "the last one only once: too little")]
    [TestCase(new[] { 100f, 47.2f, 99f, 47.5f }, 2, null, Description = "it begins the fight with it")]
    [TestCase(new[] { 80f, 70f, 60f, 79f, 71f, 61f }, 2, null, Description = "a timer")]
    [TestCase(new[] { 94.5f, 85f, 93.8f, 85f }, 2, null, Description = "too close to each other")]
    [TestCase(new[] { 48f, 47f, 20f, 20f }, 1, null, Description = "of one fight")]
    [TestCase(new[] { 54.5f, 9.2f, 58.7f, 0.4f }, 2, new[] { 60, 10 }, Description = "the last hit was a big one")]
    public void TheHealthStartsWhatComesAtTheSameStepsInEveryFight(float[] health, int fights, int[]? steps) => Assert.That(HealthSteps.Find(health, fights), Is.EqualTo(steps));

    [TestCase(new[] { 77.8f, 55.6f, 12.3f, 12.3f }, new[] { 21900, 41200, 9700 }, 1, true)]
    [TestCase(new[] { 17.3f }, new int[0], 1, true)]
    [TestCase(new[] { 80f }, new int[0], 1, false, Description = "hardly hurt")]
    [TestCase(new[] { 77.8f, 55.6f, 30f }, new[] { 10000, 11000 }, 1, false, Description = "a regular timer")]
    [TestCase(new[] { 77.8f, 75f, 30f }, new[] { 10000, 41000 }, 1, false, Description = "twice at the same health")]
    [TestCase(new[] { 17.3f }, new int[0], 2, false, Description = "several fights tell")]
    public void OneFightCanNotTellATimerFromTheHealth(float[] health, int[] pauses, int fights, bool isPossible)
    {
        var seen = new CombatObservation { Spell = 1, Health = [.. health], HealthOfFirst = [.. Enumerable.Repeat(health[0], fights)], Repeat = [.. pauses] };
        Assert.That(HealthSteps.IsPossible(seen), Is.EqualTo(isPossible));
    }

    [Test]
    public void EachStepHasItsOwnWords()
    {
        int[] steps = [75, 50, 25];
        var line = SceneStep.Saying(1, [new SpokenLine("larger"), new SpokenLine("even larger"), new SpokenLine("ouch")]);
        var health = new[] { ("larger", 73.9f), ("larger", 71f), ("even larger", 47f), ("ouch", 74f), ("ouch", 46f) }.ToLookup(h => h.Item1, h => h.Item2);

        Assert.That(HealthSteps.LineAt(line, 75, steps, health)!.Texts, Is.EqualTo(new[] { "larger", "ouch" }));
        Assert.That(HealthSteps.LineAt(line, 50, steps, health)!.Texts, Is.EqualTo(new[] { "even larger", "ouch" }));
        Assert.That(HealthSteps.LineAt(line, 25, steps, health), Is.Null);
    }
}
