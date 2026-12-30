using System.Collections.Generic;
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class SummonedTwinsTests
{
    private const uint Controller = 47855, Hatchling = 47853, Summons = 89006, Appears = 89033, Slow = 89025, Fast = 89030;

    private static SceneStep Cast(string actor, uint spell) => new() { Kind = SceneStepKind.Cast, Entry = Hatchling, Actor = actor, Time = 100, Id = spell, TargetsSelf = true };

    private static SceneStep Goes(string actor, float x, int ms) => new() { Kind = SceneStepKind.Move, Entry = Hatchling, Actor = actor, Time = 3000, Position = [x, 0, 0], MovesMs = ms };

    [TestCase(100, 1, Description = "the way of the second one was only seen in part")]
    [TestCase(-100, 2, Description = "each has a place of its own")]
    public void OneScriptIsEnoughForWhoDoTheSame(float endOfTheSecond, int left)
    {
        var objects = new Dictionary<string, SniffObjectInfo>
        {
            ["main"] = new() { Entry = Controller }, ["a"] = new() { Entry = Hatchling, CreatedBySpell = Summons }, ["b"] = new() { Entry = Hatchling, CreatedBySpell = Summons }
        };
        var whole = Goes("a", 700, 100_000);
        List<SceneStep> steps = [Cast("b", Appears), Cast("a", Appears), Cast("b", Slow), Cast("a", Fast), Goes("b", endOfTheSecond, 40_000), new()
        {
            Kind = whole.Kind, Entry = whole.Entry, Actor = whole.Actor, Time = whole.Time, Position = whole.Position, MovesMs = whole.MovesMs,
            StraightWay = new SceneRoute(new(0, 0, 0), [new(700, 0, 0)], 0, 7, false)
        }];
        List<string> actors = ["main", "b", "a"];
        var notes = SummonedTwins.Remove(steps, actors, objects, Substitute.For<IDbcSpellService>());
        Assert.That(steps.Select(s => s.Actor).Distinct().Count(), Is.EqualTo(left));
        Assert.That(actors, Has.Count.EqualTo(left + 1));
        if (left == 1)
        {
            Assert.That(steps[0].Actor, Is.EqualTo("a"), "its way is the whole one");
            Assert.That(notes.Single(), Does.Contain($"{Slow}"));
        }
    }
}
