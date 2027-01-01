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

    private static readonly ILookup<string, SniffEvent> NoEvents = Enumerable.Empty<SniffEvent>().ToLookup(e => e.Guid!);

    /// <summary>The player casts a spell for each of three companions when a quest is accepted.</summary>
    [TestCase(0, 1)]
    [TestCase(20_000, 2, Description = "the other one comes later")]
    public void ASpellForEachAtTheSameMomentIsOneSummon(int later, int left)
    {
        var objects = new Dictionary<string, SniffObjectInfo> { ["main"] = new() { Entry = Hatchling, CreatedBySpell = Summons }, ["other"] = new() { Entry = Hatchling, CreatedBySpell = Summons + 1 } };
        List<SceneStep> steps = [Cast("main", 1), Cast("other", 1)];
        List<string> actors = ["main", "other"];
        List<SniffEvent> events = [new() { Type = SniffEventType.Spawn, Guid = "main", TimeMs = 5000 }, new() { Type = SniffEventType.Spawn, Guid = "other", TimeMs = 5000 + later }];
        SummonedTwins.Remove(steps, actors, objects, events.ToLookup(e => e.Guid!), Substitute.For<IDbcSpellService>());
        Assert.That((actors[0], actors.Count, steps.Count), Is.EqualTo(("main", left, left)));
    }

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
        var notes = SummonedTwins.Remove(steps, actors, objects, NoEvents, Substitute.For<IDbcSpellService>());
        Assert.That(steps.Select(s => s.Actor).Distinct().Count(), Is.EqualTo(left));
        Assert.That(actors, Has.Count.EqualTo(left + 1));
        if (left == 1)
        {
            Assert.That(steps[0].Actor, Is.EqualTo("a"), "its way is the whole one");
            Assert.That(notes.Single(), Does.Contain($"{Slow}"));
        }
    }

    /// <summary>One of many went a way of its own at the end, the longest of all.</summary>
    [TestCase(4, true)]
    [TestCase(2, false, Description = "one of three is not a few")]
    public void AStrayDoesNotNeedAScriptOfItsOwn(int alike, bool isOneScript)
    {
        var objects = new Dictionary<string, SniffObjectInfo> { ["main"] = new() { Entry = Controller }, ["stray"] = new() { Entry = Hatchling, CreatedBySpell = Summons } };
        List<SceneStep> steps = [Goes("stray", 400, 40_000)];
        for (int i = 0; i < alike; ++i)
        {
            objects[$"{i}"] = new() { Entry = Hatchling, CreatedBySpell = Summons };
            steps.Add(Goes($"{i}", 100, 10_000));
        }
        List<string> actors = [.. objects.Keys];
        SummonedTwins.Remove(steps, actors, objects, NoEvents, Substitute.For<IDbcSpellService>());
        Assert.That(actors, isOneScript ? Is.EqualTo(new[] { "main", "0" }) : Has.Count.EqualTo(alike + 2));
    }

    /// <summary>They run in all directions and are gone.</summary>
    [TestCase(true, 2)]
    [TestCase(false, 4, Description = "each has a place where it stays")]
    public void WhoScattersDoesTheSame(bool areGone, int left)
    {
        var objects = new Dictionary<string, SniffObjectInfo> { ["main"] = new() { Entry = Controller } };
        List<SceneStep> steps = [];
        for (int i = 1; i <= 3; ++i)
        {
            objects[$"{i}"] = new() { Entry = Hatchling, CreatedBySpell = Summons };
            steps.Add(Goes($"{i}", 100 * i, 10_000));
            if (areGone)
                steps.Add(new() { Kind = SceneStepKind.Despawn, Entry = Hatchling, Actor = $"{i}", Time = 13_000 });
        }
        List<string> actors = [.. objects.Keys];
        var notes = SummonedTwins.Remove(steps, actors, objects, NoEvents, Substitute.For<IDbcSpellService>());
        Assert.That(actors, Has.Count.EqualTo(left));
        Assert.That(notes.Exists(n => n.Contains("somewhere else")), Is.EqualTo(areGone));
    }
}
