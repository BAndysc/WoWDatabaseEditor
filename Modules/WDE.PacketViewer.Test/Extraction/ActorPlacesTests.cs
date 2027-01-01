using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class ActorPlacesTests
{
    private const uint Main = 7, Other = 8;
    private const int SceneStart = 1000;

    private static SniffEvent At(string guid, long time, SniffEventType type, float x) => new() { Guid = guid, TimeMs = time, Type = type, Position = [x, 0, 0] };

    /// <summary>The main actor stands at 0, the other one walks from 20 to 120 in 10 s, a second after the start.</summary>
    private static ActorPlaces Places(bool isPassenger = false)
    {
        var walk = At("other", SceneStart + 1000, SniffEventType.Move, 120);
        (walk.From, walk.DurationMs) = ([20, 0, 0], 10000);
        var objects = new Dictionary<string, SniffObjectInfo>
        {
            ["main"] = new() { Guid = "main", Entry = Main },
            ["other"] = new() { Guid = "other", Entry = Other, IsPassenger = isPassenger }
        };
        return new ActorPlaces([At("main", 0, SniffEventType.InRange, 0), At("other", 0, SniffEventType.InRange, 20), walk], ["main", "other"], objects, SceneStart);
    }

    [Test]
    public void AWalkingActorIsOnItsWay()
    {
        var places = Places();
        Assert.That(places.DistanceOf(Main, Other, 0), Is.EqualTo(20));
        Assert.That(places.DistanceOf(Main, Other, 6000), Is.EqualTo(70).Within(0.1));
        Assert.That(places.DistanceOf(Main, Other, 60000), Is.EqualTo(120));
        Assert.That(places.DistanceOf(Main, Main, 0), Is.Null, "there is only one");
        Assert.That(Places(isPassenger: true).DistanceOf(Main, Other, 0), Is.Null);
    }

    /// <summary>E.g. a guide which is summoned for the player, though one of its entry stands in the city as well.</summary>
    [TestCase(SniffEventType.Spawn, 5)]
    [TestCase(SniffEventType.InRange, 80, Description = "it can have walked already")]
    public async Task WhoAppearsInTheSceneDoesNotStartAtASpawnOfTheDatabase(SniffEventType appears, float x)
    {
        var spawn = Substitute.For<ICreature>();
        spawn.X.Returns(80);
        var database = Substitute.For<IDatabaseProvider>();
        database.GetCreaturesByEntryAsync(Other).Returns([spawn]);
        database.GetCreatureSpawnChoicesAsync().Returns([]);
        var places = new ActorPlaces([At("other", SceneStart + 10, appears, 5)], ["other"], new Dictionary<string, SniffObjectInfo> { ["other"] = new() { Guid = "other", Entry = Other } }, SceneStart);
        Assert.That((await PathTravel.StartOf(database, places, Other, new ScenePosition(70, 0, 0)))!.Value.X, Is.EqualTo(x));
    }

    /// <summary>Its own place is the one on the vehicle, until it gets off.</summary>
    [Test]
    public void ARiderIsWhereItsVehicleIs()
    {
        var vehicle = new UniversalGuid { Entry = 9, Type = UniversalHighGuid.Vehicle };
        var ride = At(vehicle.ToHexString(), SceneStart, SniffEventType.Move, 60);
        (ride.From, ride.DurationMs) = ([200, 0, 0], 1000);
        var objects = new Dictionary<string, SniffObjectInfo>
        {
            ["main"] = new() { Guid = "main", Entry = Main },
            ["other"] = new() { Guid = "other", Entry = Other, IsPassenger = true, RidesOn = vehicle }
        };
        var places = new ActorPlaces([At("main", 0, SniffEventType.InRange, 0), At("other", SceneStart, SniffEventType.Spawn, 1), ride,
            new SniffEvent { Guid = "other", TimeMs = SceneStart + 2000, Type = SniffEventType.VehicleExit }, At("other", SceneStart + 3000, SniffEventType.Move, 50)], ["main", "other"], objects, SceneStart);
        Assert.That((places.DistanceOf(Main, Other, 0), places.DistanceOf(Main, Other, 1500), places.DistanceOf(Main, Other, 4000)), Is.EqualTo(((float?)200, (float?)60, (float?)50)));
        Assert.That(places.SpawnOf(Other), Is.EqualTo(0));
        Assert.That(places.SpawnOf(Main), Is.Null);
    }

    /// <summary>E.g. on a wagon which is pulled.</summary>
    [Test]
    public void AVehicleOnAnotherOneTakesItsRidersAlong()
    {
        var harness = new UniversalGuid { Entry = 9, Type = UniversalHighGuid.Vehicle };
        var wagon = new UniversalGuid { Entry = 10, Type = UniversalHighGuid.Vehicle };
        var ride = At(harness.ToHexString(), SceneStart, SniffEventType.Move, 60);
        (ride.From, ride.DurationMs) = ([200, 0, 0], 1000);
        var objects = new Dictionary<string, SniffObjectInfo>
        {
            ["main"] = new() { Guid = "main", Entry = Main },
            [wagon.ToHexString()] = new() { Entry = wagon.Entry, IsPassenger = true, RidesOn = harness },
            ["other"] = new() { Guid = "other", Entry = Other, IsPassenger = true, RidesOn = wagon }
        };
        var places = new ActorPlaces([At("main", 0, SniffEventType.InRange, 0), At("other", SceneStart, SniffEventType.Spawn, 1), ride], ["main", "other"], objects, SceneStart);
        Assert.That(places.DistanceOf(Main, Other, 1500), Is.EqualTo(60));
    }

    [TestCase(2, VerificationResult.Confirmed)]
    [TestCase(9000, VerificationResult.NotSeen, Description = "something else gives it the aura")]
    public void ACastOfTheSpawnLeavesOnlyItsAura(int auraMs, VerificationResult expected)
    {
        const uint buff = 500;
        var objects = new Dictionary<string, SniffObjectInfo> { ["main"] = new() { Guid = "main", Entry = Main } };
        var places = new ActorPlaces([At("main", SceneStart, SniffEventType.Spawn, 0), new SniffEvent { Guid = "main", TimeMs = SceneStart + auraMs, Type = SniffEventType.AuraApplied, Spell = buff }], ["main"], objects, SceneStart);
        var script = new ScriptedScene { Name = "script", Origin = ScriptOrigin.Draft };
        script.Steps.Add(new ScriptedStep { Place = new ScriptRow("script", 0), Kind = SceneStepKind.Cast, Entry = Main, Time = default, Ids = [buff] });
        SceneStep Say(long time) => new() { Kind = SceneStepKind.Talk, Entry = Main, Time = time, Text = "x" };

        var result = SceneVerifier.Verify(script, [], [Say(0), Say(9000)], [Main], Substitute.For<IDbcSpellService>(), places);

        Assert.That(result.Steps.Single().Result, Is.EqualTo(expected));
    }

    /// <summary>The jump is no step of the scene, because a spell makes it. A script which jumps, too, is told so and not that nothing happened.</summary>
    [TestCase(4000, VerificationResult.CantTell)]
    [TestCase(8000, VerificationResult.NotSeen, Description = "another jump")]
    public void WhatTheSceneLeavesOutDidHappen(int jumpMs, VerificationResult expected)
    {
        var objects = new Dictionary<string, SniffObjectInfo> { ["main"] = new() { Guid = "main", Entry = Main } };
        var places = new ActorPlaces([At("main", 0, SniffEventType.InRange, 0)], ["main"], objects, SceneStart) { LeftOut = [new SceneStep { Kind = SceneStepKind.Jump, Entry = Main, Time = jumpMs, Position = [5, 5, 5] }] };
        var script = new ScriptedScene { Name = "script", Origin = ScriptOrigin.Draft };
        script.Steps.Add(new ScriptedStep { Place = new ScriptRow("script", 0), Kind = SceneStepKind.Talk, Entry = Main, Time = default, Texts = ["x"] });
        script.Steps.Add(new ScriptedStep { Place = new ScriptRow("script", 1), Kind = SceneStepKind.Jump, Entry = Main, Time = new TimeRange(4000, 4000), Position = new ScenePosition(5, 5, 5) });
        SceneStep Say(long time) => new() { Kind = SceneStepKind.Talk, Entry = Main, Time = time, Text = "x" };

        Assert.That(SceneVerifier.Verify(script, [], [Say(0), Say(9000)], [Main], Substitute.For<IDbcSpellService>(), places).Steps[1].Result, Is.EqualTo(expected));
    }

    /// <summary>It looked there already, so the turn is no step of the scene.</summary>
    [TestCase(5000, VerificationResult.Confirmed)]
    [TestCase(null, VerificationResult.NotSeen)]
    public void ATurnToWhereItLooksIsOne(int? turnMs, VerificationResult expected)
    {
        var objects = new Dictionary<string, SniffObjectInfo> { ["main"] = new() { Guid = "main", Entry = Main } };
        List<SniffEvent> events = [At("main", 0, SniffEventType.InRange, 0)];
        if (turnMs is { } ms)
            events.Add(new SniffEvent { Guid = "main", TimeMs = SceneStart + ms, Type = SniffEventType.Turn });
        var script = new ScriptedScene { Name = "script", Origin = ScriptOrigin.Draft };
        script.Steps.Add(new ScriptedStep { Place = new ScriptRow("script", 0), Kind = SceneStepKind.Turn, Entry = Main, Time = new TimeRange(5000, 5000) });
        SceneStep Say(long time) => new() { Kind = SceneStepKind.Talk, Entry = Main, Time = time, Text = "x" };

        var result = SceneVerifier.Verify(script, [], [Say(0), Say(9000)], [Main], Substitute.For<IDbcSpellService>(), new ActorPlaces(events, ["main"], objects, SceneStart));

        Assert.That(result.Steps.Single().Result, Is.EqualTo(expected));
    }

    [Test]
    public void ACreditWhichCameLongBeforeIsTold()
    {
        const uint credit = 30327, gives = 56545;
        var objects = new Dictionary<string, SniffObjectInfo> { ["main"] = new() { Guid = "main", Entry = Main } };
        var script = new ScriptedScene { Name = "script", Origin = ScriptOrigin.Database };
        script.Steps.Add(new ScriptedStep { Place = new ScriptRow("script", 0), Kind = SceneStepKind.KillCredit, Entry = Main, Time = new TimeRange(120000, 120000), Ids = [credit] });

        var check = SceneVerifier.Verify(script, [], [new SceneStep { Kind = SceneStepKind.Talk, Entry = Main, Time = 0, Text = "Hello" }], [Main], Substitute.For<IDbcSpellService>(),
            new ActorPlaces([At("main", 0, SniffEventType.InRange, 0)], ["main"], objects, SceneStart) { Credits = [new SeenCredit(credit, 20, 5, gives)] }).Steps.Single();

        Assert.That((check.Result, check.Packet, check.Why?.Contains("earlier in the sniff")), Is.EqualTo((VerificationResult.Differs, (int?)5, (bool?)true)));
    }

    /// <summary>The range goes on after the last step of the scene: what the creature doesn't do there is wrong, unless nobody sees it any more.</summary>
    [TestCase(20000, null, VerificationResult.NotSeen)]
    [TestCase(5000, null, VerificationResult.CantTell)]
    [TestCase(20000, 6000, VerificationResult.CantTell)]
    public void ALineAfterTheLastStepIsCompared(int endMs, int? leavesMs, VerificationResult expected)
    {
        var objects = new Dictionary<string, SniffObjectInfo> { ["main"] = new() { Guid = "main", Entry = Main } };
        List<SniffEvent> events = [At("main", 0, SniffEventType.InRange, 0)];
        if (leavesMs is { } ms)
            events.Add(new SniffEvent { Guid = "main", TimeMs = SceneStart + ms, Type = SniffEventType.OutOfRange });
        var script = new ScriptedScene { Name = "script", Origin = ScriptOrigin.Draft };
        script.Steps.Add(new ScriptedStep { Place = new ScriptRow("script", 0), Kind = SceneStepKind.Talk, Entry = Main, Time = new TimeRange(12000, 12000), Texts = ["Farewell"] });

        var result = SceneVerifier.Verify(script, [], [new SceneStep { Kind = SceneStepKind.Talk, Entry = Main, Time = 0, Text = "Hello" }], [Main],
            Substitute.For<IDbcSpellService>(), new ActorPlaces(events, ["main"], objects, SceneStart) { EndMs = endMs });

        Assert.That(result.Steps.Single().Result, Is.EqualTo(expected));
    }

    [TestCase(20, VerificationResult.NotSeen)]
    [TestCase(90, VerificationResult.CantTell)]
    public void ALineIsNotHeardFromFarAway(int yards, VerificationResult expected)
    {
        var objects = new Dictionary<string, SniffObjectInfo> { ["main"] = new() { Guid = "main", Entry = Main } };
        var player = new PlayerTrack();
        player.Add(0, new ScenePosition(500, 0, 0));
        player.Add(SceneStart, new ScenePosition(yards, 0, 0));
        var script = new ScriptedScene { Name = "script", Origin = ScriptOrigin.Draft };
        script.Steps.Add(new ScriptedStep { Place = new ScriptRow("script", 0), Kind = SceneStepKind.Talk, Entry = Main, Time = new TimeRange(2000, 2000), Texts = ["Farewell"] });

        var result = SceneVerifier.Verify(script, [], [new SceneStep { Kind = SceneStepKind.Emote, Id = 1, Entry = Main, Time = 0 }], [Main],
            Substitute.For<IDbcSpellService>(), new ActorPlaces([At("main", 0, SniffEventType.InRange, 0)], ["main"], objects, SceneStart) { EndMs = 9000, Player = player });

        Assert.That(result.Steps.Single().Result, Is.EqualTo(expected));
    }

    [Test]
    public void ASearchWhichIsTooShortDiffersOnce()
    {
        var script = new ScriptedScene { Name = "script", Origin = ScriptOrigin.Draft };
        ScriptedSearch In(int row, int yards, int time) => new(new ScriptRow("script", row), Main, Other, yards, new TimeRange(time, time));
        script.Searches.AddRange([In(0, 30, 0), In(1, 30, 11000), In(2, 30, 12000), In(3, 200, 12000)]);

        var result = SceneVerifier.Verify(script, [], [], [Main, Other], Substitute.For<IDbcSpellService>(), Places());

        var check = result.Steps.Single();
        Assert.That((check.Place.Row, check.Result), Is.EqualTo((1, VerificationResult.Differs)));
        Assert.That(check.Why, Does.Contain("120 yd"));
    }

    [TestCase(Main, "Differs")]
    [TestCase(Other, "Confirmed")]
    public void TheDeadRunNoScript(uint runner, string expected)
    {
        var objects = new Dictionary<string, SniffObjectInfo> { ["main"] = new() { Guid = "main", Entry = Main } };
        var places = new ActorPlaces([At("main", 0, SniffEventType.InRange, 0), At("main", SceneStart + 2000, SniffEventType.Death, 0)], ["main"], objects, SceneStart);
        var script = new ScriptedScene { Name = "script", Origin = ScriptOrigin.Draft };
        script.Steps.Add(new ScriptedStep { Place = new ScriptRow("script", 0), Kind = SceneStepKind.Talk, Entry = Main, Runner = runner, Time = new TimeRange(6000, 6000), Texts = ["One"] });

        var result = SceneVerifier.Verify(script, [], [new SceneStep { Kind = SceneStepKind.Talk, Entry = Main, Time = 6000, Text = "One" }], [Main], Substitute.For<IDbcSpellService>(), places);

        Assert.That(result.Steps.Single().Result.ToString(), Is.EqualTo(expected));
    }

    /// <summary>Nothing tells what the script would have done, but its own event of the death runs.</summary>
    [TestCase(SceneTriggerKind.QuestAccept, "Two", 2900, "CantTell")]
    [TestCase(SceneTriggerKind.Death, "One", 0, "Confirmed")]
    public void AfterTheDeathOnlyItsOwnEventRuns(SceneTriggerKind kind, string says, int time, string expected)
    {
        var objects = new Dictionary<string, SniffObjectInfo> { ["main"] = new() { Guid = "main", Entry = Main } };
        var places = new ActorPlaces([At("main", 0, SniffEventType.InRange, 0), At("main", SceneStart, SniffEventType.Death, 0)], ["main"], objects, SceneStart);
        var script = new ScriptedScene { Name = "script", Origin = ScriptOrigin.Draft, Trigger = new ScriptedTrigger(kind) };
        script.Steps.Add(new ScriptedStep { Place = new ScriptRow("script", 0), Kind = SceneStepKind.Talk, Entry = Main, Runner = Main, Time = new TimeRange(time, time), Texts = [says] });

        var result = SceneVerifier.Verify(script, [], [new SceneStep { Kind = SceneStepKind.Talk, Entry = Main, Time = 3000, Text = "One" }], [Main], Substitute.For<IDbcSpellService>(), places, 3000);

        Assert.That(result.Steps.Single().Result.ToString(), Is.EqualTo(expected));
    }

    [Test]
    public void TheMovesOfAFightAreNoSteps()
    {
        SniffEvent Event(SniffEventType type, int time) => new() { Type = type, TimeMs = SceneStart + time, Guid = "main", Entry = Main };
        SceneStep Move(int time, string actor) => new() { Kind = SceneStepKind.Move, Entry = Main, Actor = actor, Time = time, Position = [0, 0, 0] };
        List<SceneStep> steps = [Move(1000, "main"), Move(4900, "main"), Move(6000, "main"), Move(6000, "other"), Move(9000, "main")];

        var left = SceneFights.RemoveMoves(steps, [Event(SniffEventType.CombatEnter, 5000), Event(SniffEventType.CombatExit, 8000)], SceneStart);

        Assert.That(left.Single().Count, Is.EqualTo(2));
        Assert.That(steps.Select(s => (s.Time, s.Actor)), Is.EqualTo(new[] { (1000L, "main"), (6000L, "other"), (9000L, "main") }));
    }

    [Test]
    public void AnActorFarAwayIsSearchedFarAway()
    {
        SceneStep Step(float? fromMain) => new() { Kind = SceneStepKind.Emote, Entry = Other, Time = 0, FromMain = fromMain };
        Assert.That(Step(null).SearchDistance, Is.EqualTo(50));
        Assert.That(Step(12).SearchDistance, Is.EqualTo(50));
        Assert.That(Step(71).SearchDistance, Is.EqualTo(90));
        Assert.That(new SceneStep { Kind = SceneStepKind.Cast, Entry = 7, Time = 0, ToTarget = 68 }.TargetSearchDistance, Is.EqualTo(80));
    }

    [TestCase(20f, 0, true)]
    [TestCase(20f, 9000, false)]
    [TestCase(120f, 30000, true)]
    public void WhoWalksAwayIsNotThereAnyMore(float x, int time, bool isThere) =>
        Assert.That(Places().IsAt(Other, new ScenePosition(x, 0, 0), time, 2), Is.EqualTo(isThere));

    [Test]
    public void ATargetWhichIsNoActorIsFoundWhereItWasSeen()
    {
        var events = new[] { At("main", 0, SniffEventType.InRange, 0), At("far", 0, SniffEventType.InRange, 90), At("near", 0, SniffEventType.InRange, 70), At("late", 9000, SniffEventType.InRange, 5) }.ToLookup(e => e.Guid!);
        Assert.That(ActorWay.DistanceToClosest(events, "main", ["main", "far", "near", "late"], 1000), Is.EqualTo(70));
        Assert.That(ActorWay.DistanceToClosest(events, "main", ["late"], 1000), Is.Null);
    }

    [Test]
    public void TheStartIsWhereItAppearsOrStands()
    {
        var objects = new[] { ("main", 1u), ("other", 2u), ("a", 3u), ("b", 3u) }.ToDictionary(o => o.Item1, o => new SniffObjectInfo { Guid = o.Item1, Entry = o.Item2 });
        var places = new ActorPlaces([At("main", 0, SniffEventType.InRange, 7), At("a", 0, SniffEventType.InRange, 1), At("b", 0, SniffEventType.InRange, 2),
            At("other", SceneStart + 5000, SniffEventType.Spawn, 30)], ["main", "other", "a", "b"], objects, SceneStart);
        Assert.That(places.StartOf(1)?.X, Is.EqualTo(7));
        Assert.That(places.StartOf(2)?.X, Is.EqualTo(30), "it comes later");
        Assert.That(places.StartOf(3), Is.Null, "nobody knows which one");
    }
}
