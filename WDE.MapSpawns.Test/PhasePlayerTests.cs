using System.Linq;
using NUnit.Framework;
using WDE.MapSpawns.Models.Phases;
using WDE.QueryGenerators.Models;

namespace WDE.MapSpawns.Test;

public class PhasePlayerTests
{
    private static PhaseCheck Quest(uint quest, bool negated, params PlayerQuestState[] states) =>
        new() { Quest = quest, Negated = negated, QuestStates = states.Sum(s => 1 << (int)s) };

    private static PhaseCheck Other(string key, string? oneOf = null) => new() { Key = key, Text = key, OneOf = oneOf };

    private static PhaseConditions Any(params PhaseCheck[][] groups) => new() { Groups = groups };

    [Test]
    public void AllOfAGroup_AnyOfTheGroups()
    {
        var conditions = Any(
            new[] { Quest(1, false, PlayerQuestState.Rewarded), Quest(2, true, PlayerQuestState.Rewarded) },
            new[] { Quest(3, false, PlayerQuestState.InProgress, PlayerQuestState.Complete) });
        var player = new PhasePlayer();
        Assert.That(player.Meets(conditions), Is.False);
        player.SetQuest(1, PlayerQuestState.Rewarded);
        Assert.That(player.Meets(conditions), Is.True);
        player.SetQuest(2, PlayerQuestState.Rewarded);
        Assert.That(player.Meets(conditions), Is.False);
        player.SetQuest(3, PlayerQuestState.Complete);
        Assert.That(player.Meets(conditions), Is.True);
        player.SetQuest(3, PlayerQuestState.Rewarded);
        Assert.That(player.Meets(conditions), Is.False);
    }

    [Test]
    public void NoConditions_AreMet() => Assert.That(new PhasePlayer().Meets(PhaseConditions.None), Is.True);

    [Test]
    public void SharedConditions_CanBeNegated()
    {
        var shared = Any(new[] { Quest(1, false, PlayerQuestState.NotTaken) });
        var player = new PhasePlayer();
        var check = new PhaseCheck { Shared = shared, Negated = true };
        Assert.That(player.Meets(check), Is.False);
        player.SetQuest(1, PlayerQuestState.InProgress);
        Assert.That(player.Meets(check), Is.True);
        Assert.That(PhasePlayer.ChecksOf(Any(new[] { check, Other("a") })).Select(c => (c.Quest, c.Key)), Is.EqualTo(new[] { (1u, ""), (0u, "a") }));
    }

    [Test]
    public void OnlyOneOfAKindIsTrue()
    {
        var player = new PhasePlayer();
        PhaseCheck horde = Other("h", "faction"), alliance = Other("a", "faction"), aura = Other("x");
        player.SetTrue(aura, true);
        player.SetTrue(horde, true);
        player.SetTrue(alliance, true);
        Assert.That((player.IsTrue(horde), player.IsTrue(alliance), player.IsTrue(aura)), Is.EqualTo((false, true, true)));
        player.SetTrue(alliance, false);
        Assert.That(player.IsTrue(alliance), Is.False);
    }

    [Test]
    public void RowOfTheAreaReplacesTheOneOfItsParent()
    {
        PhaseRule Rule(uint area, uint phase) => new() { Area = area, Phase = phase };
        var rules = new[] { Rule(1, 100), Rule(2, 100), Rule(2, 200), Rule(3, 300) }.ToLookup(r => r.Area);
        var found = PhasePlayer.RulesFor(new uint[] { 1, 2 }, rules);
        Assert.That(found.Select(r => (r.Area, r.Phase)), Is.EqualTo(new[] { (1u, 100u), (2u, 200u) }));
    }
}
