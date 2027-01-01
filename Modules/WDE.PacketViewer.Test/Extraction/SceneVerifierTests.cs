using System.Collections.Generic;
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class SceneVerifierTests
{
    [TestCase(CreatureTextType.Yell, 0)]
    [TestCase(CreatureTextType.Say, 1)]
    public void ALineOfAnotherTypeIsTold(CreatureTextType type, int notes)
    {
        var script = new ScriptedScene { Name = "script", Origin = ScriptOrigin.Draft };
        script.Steps.Add(new ScriptedStep { Place = new ScriptRow("script", 0), Kind = SceneStepKind.Talk, Entry = 7, Time = default, Texts = ["Halt!"], LineType = type });
        var seen = new SceneStep { Kind = SceneStepKind.Talk, Entry = 7, Time = 0, Text = "Halt!", ChatType = (int)CreatureTextType.Yell };

        Assert.That(SceneVerifier.Verify(script, [], [seen], [7], Substitute.For<IDbcSpellService>()).Notes, Has.Count.EqualTo(notes));
    }

    [TestCase(4, 1, null, true)]
    [TestCase(4, 2, null, false)]
    [TestCase(2, 0, null, false, Description = "too few to tell")]
    [TestCase(4, 4, "nothing starts it", true)]
    public void ADraftWithoutMostOfTheSceneIsWrong(int compared, int confirmed, string? neverStarts, bool isWrong) =>
        Assert.That(new SceneVerification { Script = "script", Origin = ScriptOrigin.Draft, StartsAt = 0, Steps = [], Missing = [], Notes = [], Compared = compared, Confirmed = confirmed, NeverStarts = neverStarts }
            .IsMostlyWrong, Is.EqualTo(isWrong));

    private const uint Actor = 7;
    private const uint Bow = 2;

    private readonly IDbcSpellService spells = Substitute.For<IDbcSpellService>();
    private List<SceneStep> seen = null!;
    private ScriptedScene script = null!;

    [SetUp]
    public void Clear()
    {
        seen = new();
        script = NewScript("script");
    }

    private static ScriptedScene NewScript(string name) => new() { Name = name, Origin = ScriptOrigin.Draft };

    private void Says(long time, string text) => seen.Add(new SceneStep { Kind = SceneStepKind.Talk, Entry = Actor, Time = time, Text = text });
    private void Emotes(long time, uint emote) => seen.Add(new SceneStep { Kind = SceneStepKind.Emote, Entry = Actor, Time = time, Id = emote });
    private void Moves(long time, float x, bool runs = false) => seen.Add(new SceneStep { Kind = SceneStepKind.Move, Entry = Actor, Time = time, Position = [x, 0, 0], Runs = runs });

    private static ScriptedStep Step(ScriptedScene scene, int time, SceneStepKind kind) =>
        new() { Place = new ScriptRow(scene.Name, scene.Steps.Count), Kind = kind, Entry = Actor, Time = new TimeRange(time, time) };

    private void ScriptSays(int time, params string[] texts) => script.Steps.Add(Step(script, time, SceneStepKind.Talk) with { Texts = texts });
    private void ScriptEmotes(int time, uint emote) => script.Steps.Add(Step(script, time, SceneStepKind.Emote) with { Ids = [emote] });
    private void ScriptMoves(int time, float x, bool? runs = null) => script.Steps.Add(Step(script, time, SceneStepKind.Move) with { Position = new ScenePosition(x, 0, 0), Runs = runs });

    /// <summary>The server plays the emote of a line, and only who is close hears the line.</summary>
    [TestCase(15, 25u, VerificationResult.NotSeen, 1, Description = "it would have been heard")]
    [TestCase(30, 25u, VerificationResult.Confirmed, 0)]
    [TestCase(60, 25u, VerificationResult.Confirmed, 0)]
    [TestCase(60, 6u, VerificationResult.CantTell, 1, Description = "the emote of another line")]
    public void TheEmoteOfALineIsSeenFartherAwayThanTheLineIsHeard(float yards, uint emoteOfLine, VerificationResult expected, int missing)
    {
        Emotes(0, 1);
        Emotes(4000, 25);
        ScriptEmotes(0, 1);
        script.Steps.Add(Step(script, 4000, SceneStepKind.Talk) with { Texts = ["Embrace it."], LineEmotes = [emoteOfLine] });
        var player = new PlayerTrack();
        player.Add(0, new ScenePosition(yards, 0, 0));
        var places = new ActorPlaces([new SniffEvent { Guid = "speaker", TimeMs = 0, Type = SniffEventType.InRange, Position = [0, 0, 0] }], ["speaker"],
            new Dictionary<string, SniffObjectInfo> { ["speaker"] = new() { Guid = "speaker", Entry = Actor } }, 0) { Player = player };

        var result = SceneVerifier.Verify(script, [], seen, [Actor], spells, places);

        Assert.That((result.Steps[1].Result, result.Missing.Count), Is.EqualTo((expected, missing)));
        Assert.That(result.SaysLine, Is.False);
    }

    [TestCase(4200, VerificationResult.Confirmed)]
    [TestCase(7300, VerificationResult.Differs, Description = "it gets on later")]
    [TestCase(40000, VerificationResult.NotSeen, Description = "that is another ride")]
    public void TheSeatTellsARideWhoseCastIsNotThere(int ridesAt, VerificationResult expected)
    {
        const uint ride = 46598;
        spells.Exists(ride).Returns(true);
        spells.GetSpellEffectsCount(ride).Returns(1);
        spells.GetSpellAuraType(ride, 0).Returns(SpellAuraType.ControlVehicle);
        Emotes(0, 1);
        Emotes(60000, Bow);
        ScriptEmotes(0, 1);
        script.Steps.Add(Step(script, 4000, SceneStepKind.Cast) with { Ids = [ride] });
        ScriptEmotes(60000, Bow);
        var places = new ActorPlaces([new SniffEvent { Guid = "rider", TimeMs = 0, Type = SniffEventType.InRange, Position = [0, 0, 0] },
            new SniffEvent { Guid = "rider", Target = "horse", TimeMs = ridesAt, Packet = 9, Type = SniffEventType.VehicleEnter }], ["rider"],
            new Dictionary<string, SniffObjectInfo> { ["rider"] = new() { Guid = "rider", Entry = Actor } }, 0);

        Assert.That(SceneVerifier.Verify(script, [], seen, [Actor], spells, places).Steps[1].Result, Is.EqualTo(expected));
    }

    [TestCase(7000, VerificationResult.Differs, 0, Description = "3 s earlier than in the script")]
    [TestCase(4000, VerificationResult.CantTell, 1, Description = "too early to be the one of the line")]
    [TestCase(13000, VerificationResult.CantTell, 1, Description = "after the next step")]
    public void TheEmoteOfALineComesAtAnotherTime(int emoteAt, VerificationResult expected, int missing)
    {
        const uint ofLine = 25;
        Emotes(0, 1);
        Emotes(emoteAt, ofLine);
        Emotes(12000, Bow);
        ScriptEmotes(0, 1);
        script.Steps.Add(Step(script, 10000, SceneStepKind.Talk) with { Texts = ["Embrace it."], LineEmotes = [ofLine] });
        ScriptEmotes(12000, Bow);
        seen.Sort((a, b) => a.Time.CompareTo(b.Time));
        var player = new PlayerTrack();
        player.Add(0, new ScenePosition(60, 0, 0));
        var places = new ActorPlaces([new SniffEvent { Guid = "speaker", TimeMs = 0, Type = SniffEventType.InRange, Position = [0, 0, 0] }], ["speaker"],
            new Dictionary<string, SniffObjectInfo> { ["speaker"] = new() { Guid = "speaker", Entry = Actor } }, 0) { Player = player };

        var result = SceneVerifier.Verify(script, [], seen, [Actor], spells, places);

        Assert.That((result.Steps[1].Result, result.Missing.Count), Is.EqualTo((expected, missing)));
    }

    [TestCase(true, 0, VerificationResult.Differs)]
    [TestCase(false, 0, VerificationResult.Confirmed, Description = "it has the flag")]
    [TestCase(true, 6000, VerificationResult.Confirmed, Description = "the player gets on later")]
    public void AScriptStopsWhileAPlayerSteers(bool stops, int controlledFrom, VerificationResult expected)
    {
        Emotes(4000, Bow);
        script.Steps.Add(Step(script, 4000, SceneStepKind.Emote) with { Ids = [Bow], Runner = Actor, StopsUnderControl = stops });
        var places = new ActorPlaces([], ["horse"], new Dictionary<string, SniffObjectInfo> { ["horse"] = new() { Guid = "horse", Entry = Actor, Controlled = { new ControlledTime(controlledFrom, null) } } }, 0);
        Assert.That(SceneVerifier.Verify(script, [], seen, [Actor], spells, places).Steps.Single().Result, Is.EqualTo(expected));
    }

    [TestCase(new uint[0], 1)]
    [TestCase(new[] { 5u }, 0, Description = "another one is a difference of the text, not of the script")]
    [TestCase(null, 0)]
    public void ALineWithoutItsEmoteIsMissing(uint[]? emotes, int missing)
    {
        seen.Add(new SceneStep { Kind = SceneStepKind.Talk, Entry = Actor, Time = 0, Text = "Halt!", Id = 25 });
        script.Steps.Add(Step(script, 0, SceneStepKind.Talk) with { Texts = ["Halt!"], LineEmotes = emotes });
        Assert.That(Verify().Missing, Has.Count.EqualTo(missing));
    }

    private SceneVerification Verify(params ScriptedScene[] others) => SceneVerifier.Verify(script, others, seen, [Actor], spells);

    /// <summary>It can also be hostile: then it needs no action.</summary>
    [Test]
    public void AnAttackIsCompared([Values] bool isScripted)
    {
        Says(0, "Die!");
        seen.Add(new SceneStep { Kind = SceneStepKind.Attack, Entry = Actor, Time = 3000, TargetsPlayer = true });
        ScriptSays(0, "Die!");
        if (isScripted)
            script.Steps.Add(Step(script, 3000, SceneStepKind.Attack));

        var result = Verify();

        Assert.That(result.Steps, Has.All.Property(nameof(SceneStepCheck.Result)).EqualTo(VerificationResult.Confirmed));
        Assert.That(result.Missing.Select(m => m.Kind), Is.EqualTo(isScripted ? [] : new SceneStepKind?[] { SceneStepKind.Attack }));
    }

    /// <summary>All pauses are twice as long as in the sniff: each step is wrong by its own pause, and not by all of them.</summary>
    [Test]
    public void WrongPausesDoNotAddUp()
    {
        const int Pause = 3500;
        string[] lines = ["one", "two", "three", "four"];
        foreach (var (i, line) in lines.Index())
        {
            ScriptSays(2 * Pause * i, line);
            Says(Pause * i, line);
        }
        Assert.That(Verify().Steps.Skip(1).Select(s => s.Why), Is.All.StartsWith("It comes 3.5 s earlier"));
    }

    [TestCase("script", 14000, VerificationResult.Confirmed)]
    [TestCase("script", 18000, VerificationResult.Differs)]
    [TestCase("Creature 7", 18000, VerificationResult.Confirmed, Description = "two timers")]
    public void ARandomWaitMovesAllStepsOfAListTogether(string name, int pause, VerificationResult expected)
    {
        const int random = 100000;
        script = NewScript(name);
        script.Steps.Add(Step(script, 0, SceneStepKind.Talk) with { Texts = ["a"], Time = new TimeRange(0, random) });
        script.Steps.Add(Step(script, 0, SceneStepKind.Talk) with { Texts = ["b"], Time = new TimeRange(pause, pause + random) });
        Says(0, "a");
        Says(14000, "b");
        Assert.That(Verify().Steps[1].Result, Is.EqualTo(expected));
    }

    [TestCase(2f, VerificationResult.Confirmed)]
    [TestCase(0.5f, VerificationResult.Differs)]
    public void ASummonLooksWhereItDoesInTheSniff(float orientation, VerificationResult expected)
    {
        const uint summon = Actor + 1;
        script.Steps.Add(Step(script, 0, SceneStepKind.Summon) with { Ids = [summon], Orientation = orientation });
        seen.Add(new SceneStep { Kind = SceneStepKind.Summon, Entry = Actor, Time = 0, Id = summon, Orientation = 2.1f });
        Assert.That(Verify().Steps.Single().Result, Is.EqualTo(expected));
    }

    [TestCase(2000, 0)]
    [TestCase(20000, 1)]
    public void AWaitWhichFitsEverythingIsTold(int longest, int notes)
    {
        ScriptSays(0, "a");
        script.Steps.Add(Step(script, 0, SceneStepKind.Talk) with { Texts = ["b"], Time = new TimeRange(0, longest) });
        Says(0, "a");
        Says(1000, "b");
        Assert.That(Verify().Notes, Has.Count.EqualTo(notes));
    }

    [TestCase(3000, VerificationResult.Differs)]
    [TestCase(30000, VerificationResult.Confirmed)]
    public void ASummonWhichActsLongerThanTheScriptLetsIt(int staysMs, VerificationResult expected)
    {
        const uint summon = Actor + 1;
        script.Steps.Add(Step(script, 0, SceneStepKind.Summon) with { Ids = [summon] });
        script.Summons.Add(new ScriptedSummon(summon, default, staysMs));
        seen.Add(new SceneStep { Kind = SceneStepKind.Summon, Entry = Actor, Time = 0, Id = summon });
        seen.Add(new SceneStep { Kind = SceneStepKind.Emote, Entry = summon, Actor = "summon", Time = 10000, Id = Bow });
        Assert.That(SceneVerifier.Verify(script, [], seen, [Actor, summon], spells).Steps.Single().Result, Is.EqualTo(expected));
    }

    [TestCase(35u, 5000, VerificationResult.Confirmed)]
    [TestCase(14u, 5000, VerificationResult.Differs)]
    [TestCase(14u, 9000, VerificationResult.CantTell)]
    public void AnotherStateAtTheSameTimeDiffers(uint seenFaction, int time, VerificationResult expected)
    {
        ScriptSays(1000, "a");
        script.Steps.Add(Step(script, 5000, SceneStepKind.Faction) with { Ids = [35] });
        Says(1000, "a");
        seen.Add(new SceneStep { Kind = SceneStepKind.Faction, Entry = Actor, Time = time, Id = seenFaction });
        Emotes(12000, Bow);
        Assert.That(Verify().Steps[1].Result, Is.EqualTo(expected));
    }

    [Test]
    public void ALineOfAnotherScriptInTheSameSceneIsSaidTwice()
    {
        ScriptSays(5000, "a");
        script.Steps.Add(new ScriptedStep { Place = new ScriptRow("other", 0), Kind = SceneStepKind.Talk, Entry = Actor, Time = new TimeRange(7000, 7000), Texts = ["a"] });
        Says(5000, "a");
        Emotes(12000, Bow);
        Assert.That(Verify().Steps.Single(s => s.Result == VerificationResult.Differs).Repeats, Is.Not.Null);
    }

    [Test]
    public void TheEmoteOfALateLineIsLateWithIt()
    {
        ScriptSays(0, "a");
        ScriptEmotes(5000, Bow);
        ScriptSays(5000, "b");
        Says(0, "a");
        seen.Add(new SceneStep { Kind = SceneStepKind.Talk, Entry = Actor, Time = 6800, Text = "b", Id = Bow });
        Assert.That(Verify().Steps.Select(s => s.Result), Is.EqualTo(new[] { VerificationResult.Confirmed, VerificationResult.Confirmed, VerificationResult.Differs }));
    }

    [Test]
    public void NothingComesBeforeTheTrigger()
    {
        ScriptSays(5000, "a");
        Says(1000, "a");
        var verified = SceneVerifier.Verify(script, [], seen, [Actor], spells, triggeredAt: 0);
        Assert.That((verified.StartsAt, verified.Steps.Single().Result), Is.EqualTo((0L, VerificationResult.Differs)));
    }

    [Test]
    public void ACastOfTheFightIsNotMissing([Values] bool isOfFight)
    {
        Says(0, "Die!");
        seen.Add(new SceneStep { Kind = SceneStepKind.Cast, Entry = Actor, Time = 3000, Id = 100, IsOfFight = isOfFight });
        ScriptSays(0, "Die!");
        Assert.That(Verify().Missing, Has.Count.EqualTo(isOfFight ? 0 : 1));
    }

    [Test]
    public void TheRightEmoteIsMissingWhenAnotherOneIsScripted()
    {
        ScriptSays(0, "a");
        ScriptEmotes(0, 5);
        Says(0, "a");
        Emotes(0, 6);
        Assert.That(Verify().Missing, Has.Count.EqualTo(1));
    }

    [Test]
    public void WhatAnotherScriptDoesTooIsTold()
    {
        ScriptSays(0, "a");
        script.Steps.Add(Step(script, 500, SceneStepKind.Talk) with { Place = new ScriptRow("other", 3), Texts = ["a"] });
        Says(0, "a");
        var twice = Verify().Steps.Single(s => s.Result == VerificationResult.Differs);
        Assert.That(twice.Why, Does.Contain("twice"));
    }

    [TestCase(TurnTo.Player, true, VerificationResult.Confirmed)]
    [TestCase(TurnTo.Player, false, VerificationResult.Differs)]
    [TestCase(TurnTo.Home, true, VerificationResult.Differs)]
    [TestCase(TurnTo.Home, false, VerificationResult.CantTell)]
    public void ATurnHasItsTarget(TurnTo to, bool toPlayer, VerificationResult result)
    {
        script.Steps.Add(Step(script, 0, SceneStepKind.Turn) with { TurnsTo = to });
        seen.Add(new SceneStep { Kind = SceneStepKind.Turn, Entry = Actor, Time = 0, Orientation = 1, TargetsPlayer = toPlayer });
        Assert.That(Verify().Steps.Single().Result, Is.EqualTo(result));
    }

    [TestCase(null, -18000)]
    [TestCase(0, 0)]
    public void TheTriggerTellsTheStart(int? triggeredAt, int start)
    {
        // most of the steps come too late in the script
        ScriptSays(0, "a");
        ScriptSays(20000, "b");
        ScriptSays(22000, "c");
        Says(0, "a");
        Says(2000, "b");
        Says(4000, "c");
        Assert.That(SceneVerifier.Verify(script, [], seen, [Actor], spells, null, triggeredAt).StartsAt, Is.EqualTo(start));
    }

    [Test]
    public void TheResultCanBeSentAsJson()
    {
        script.Steps.Add(Step(script, 0, SceneStepKind.Talk) with { Texts = ["a"] });
        seen.Add(new SceneStep { Kind = SceneStepKind.Talk, Entry = Actor, Time = 0, Text = "a" });
        var result = Verify();
        Assert.That(System.Text.Json.JsonSerializer.Serialize(result), Does.Contain("\"Score\":100").And.Not.Contain("\"Compared\""));
        var trigger = new TriggerCheck { Script = "x", Result = VerificationResult.Differs };
        Assert.That(result.With(trigger).Score, Is.EqualTo(50));
        Assert.That(result.With(trigger with { Result = VerificationResult.CantTell }).Score, Is.EqualTo(100));
    }

    [Test]
    public void AStepBeforeTheRangeCanBeCutOff()
    {
        ScriptEmotes(0, 9);
        ScriptSays(1000, "a");
        ScriptSays(5000, "b");
        Says(0, "a");
        Says(4000, "b");
        Assert.That(Results(Verify()), Is.EqualTo("CantTell Confirmed Confirmed"));
    }

    [TestCase(false, "second", VerificationResult.Differs)]
    [TestCase(true, "second", VerificationResult.Confirmed)]
    [TestCase(true, "first", VerificationResult.Differs)]
    [TestCase(null, "second", VerificationResult.Confirmed, Description = "the script does not tell it")]
    public void OneOfTwoCreaturesOfAnEntryDoesIt(bool? isByAnother, string actor, VerificationResult expected)
    {
        foreach (var (time, text, who) in new[] { (0, "a", "first"), (4000, "b", "first"), (8000, "c", actor) })
        {
            script.Steps.Add(Step(script, time, SceneStepKind.Talk) with { Texts = [text], IsByAnother = text == "c" ? isByAnother : false });
            seen.Add(new SceneStep { Kind = SceneStepKind.Talk, Entry = Actor, Actor = who, Time = time, Text = text });
        }
        Assert.That(Verify().Steps[2].Result, Is.EqualTo(expected));
    }

    [Test]
    public void NoSniffTellsWhoGivesTheCredit()
    {
        foreach (var (time, text) in new[] { (0, "a"), (4000, "b") })
        {
            script.Steps.Add(Step(script, time, SceneStepKind.Talk) with { Texts = [text], IsByAnother = false });
            seen.Add(new SceneStep { Kind = SceneStepKind.Talk, Entry = Actor, Actor = "first", Time = time, Text = text });
        }
        script.Steps.Add(Step(script, 8000, SceneStepKind.KillCredit) with { Ids = [5], IsByAnother = false });
        seen.Add(new SceneStep { Kind = SceneStepKind.KillCredit, Entry = Actor, Actor = "second", Time = 8000, Id = 5, TargetsPlayer = true });
        Assert.That(Verify().Steps[2].Result, Is.EqualTo(VerificationResult.Confirmed));
    }

    [TestCase(true, true, VerificationResult.Confirmed)]
    [TestCase(false, true, VerificationResult.Differs, Description = "the script has the place of one play")]
    [TestCase(true, false, VerificationResult.Differs)]
    public void AMoveToThePlayerHasNoFixedPlace(bool isScripted, bool isSeen, VerificationResult expected)
    {
        script.Steps.Add(Step(script, 0, SceneStepKind.Move) with { ToPlayer = isScripted, Position = isScripted ? null : new ScenePosition(5, 0, 0) });
        seen.Add(new SceneStep { Kind = SceneStepKind.Move, Entry = Actor, Time = 0, Position = [5, 0, 0], ToPlayer = isSeen });
        Assert.That(Verify().Steps.Single().Result, Is.EqualTo(expected));
    }

    /// <summary>Two creatures of the entry are summoned, each runs the script. One of them does something else as well.</summary>
    [TestCase(SceneTriggerKind.Spawn, 1)]
    [TestCase(SceneTriggerKind.QuestAccept, 3, Description = "only the quest giver gets the event")]
    public void EachCreatureOfTheEntryRunsTheScript(SceneTriggerKind kind, int missing)
    {
        foreach (var (time, text) in new[] { (0, "a"), (4000, "b") })
        {
            script.Steps.Add(Step(script, time, SceneStepKind.Talk) with { Texts = [text], IsByAnother = false });
            seen.Add(new SceneStep { Kind = SceneStepKind.Talk, Entry = Actor, Actor = "first", Time = time, Text = text });
            seen.Add(new SceneStep { Kind = SceneStepKind.Talk, Entry = Actor, Actor = "second", Time = time + 9000, Text = text });
        }
        seen.Add(new SceneStep { Kind = SceneStepKind.Talk, Entry = Actor, Actor = "second", Time = 20000, Text = "c" });
        script.Trigger = new ScriptedTrigger(kind);

        Assert.That(Verify().Missing.Count(m => m.DoneBy == null), Is.EqualTo(missing));
    }

    [TestCase(false, VerificationResult.Differs)]
    [TestCase(true, VerificationResult.Confirmed)]
    public void WhoSummonsIsOnlyComparedWhenItIsKnown(bool isUnknown, VerificationResult expected)
    {
        const uint summoned = 99;
        foreach (var (time, text) in new[] { (0, "a"), (4000, "b") })
        {
            script.Steps.Add(Step(script, time, SceneStepKind.Talk) with { Texts = [text], IsByAnother = false });
            seen.Add(new SceneStep { Kind = SceneStepKind.Talk, Entry = Actor, Actor = "first", Time = time, Text = text });
        }
        script.Steps.Add(Step(script, 8000, SceneStepKind.Summon) with { Ids = [summoned], IsByAnother = false });
        seen.Add(new SceneStep { Kind = SceneStepKind.Summon, Entry = Actor, Actor = "second", Time = 8000, Id = summoned, IsSummonerUnknown = isUnknown });
        Assert.That(Verify().Steps[2].Result, Is.EqualTo(expected));
    }

    [Test]
    public void ACreatureWhichDoesTheSameAsTheOtherIsNotTheWrongOne()
    {
        foreach (var (time, text) in new[] { (0, "a"), (4000, "b"), (8000, "c") })
        {
            script.Steps.Add(Step(script, time, SceneStepKind.Talk) with { Texts = [text], IsByAnother = false });
            seen.Add(new SceneStep { Kind = SceneStepKind.Talk, Entry = Actor, Actor = "first", Time = time, Text = text });
        }
        seen.Insert(2, new SceneStep { Kind = SceneStepKind.Talk, Entry = Actor, Actor = "second", Time = 8000, Text = "c" });
        Assert.That(Results(Verify()), Is.EqualTo("Confirmed Confirmed Confirmed"));
    }

    [TestCase(20f, VerificationResult.Confirmed)]
    [TestCase(5f, VerificationResult.Differs)]
    [TestCase(null, VerificationResult.Confirmed)]
    public void TheSpeedOnAPathIsCompared(float? speed, VerificationResult expected)
    {
        ScenePosition from = new(0, 0, 0), to = new(60, 0, 0);
        seen.Add(new SceneStep { Kind = SceneStepKind.Move, Entry = Actor, Time = 0, Position = [60, 0, 0], Route = new SceneRoute(from, [to], 0, 19.99f, false) });
        script.Steps.Add(Step(script, 0, SceneStepKind.Move) with { Route = [from, to], Position = to, Arrival = new TimeRange(9000, 9000), Speed = speed });
        Assert.That(Verify().Steps.Single().Result, Is.EqualTo(expected));
    }

    [Test]
    public void EachPathIsComparedWithItsOwnCreature()
    {
        ScenePosition from = new(0, 0, 0), north = new(30, 15, 0), south = new(30, -15, 0), to = new(60, 0, 0);
        foreach (var (actor, over) in new[] { ("first", north), ("second", south) })
            seen.Add(new SceneStep { Kind = SceneStepKind.Move, Entry = Actor, Actor = actor, Time = 0, Position = [60, 0, 0], Route = new SceneRoute(from, [over, to], 15, 7, false) });
        foreach (var over in new[] { south, north })
            script.Steps.Add(Step(script, 0, SceneStepKind.Move) with { Route = [from, over, to], Position = to, Arrival = new TimeRange(9000, 9000) });
        Assert.That(Results(Verify()), Is.EqualTo("Confirmed Confirmed"));
    }

    [Test]
    public void ADetourOfThePathDiffers()
    {
        ScenePosition Place(float x, float y) => new(x, y, 0);
        ScriptedStep Walk(params ScenePosition[] route) => Step(script, 0, SceneStepKind.Move) with { Route = route, Position = route[^1], Arrival = new TimeRange(9000, 9000) };
        seen.Add(new SceneStep { Kind = SceneStepKind.Move, Entry = Actor, Time = 0, Position = [60, 0, 0] });
        script.Steps.Add(Walk(Place(0, 0), Place(60, 0)));
        Assert.That(Results(Verify()), Is.EqualTo("Confirmed"));
        script.Steps.Clear();
        script.Steps.Add(Walk(Place(0, 0), Place(30, 80), Place(40, 0), Place(60, 0)));
        Assert.That(Verify().Steps.Single().Why, Does.Contain("80 yd off its way"));
        // it could have gone on after what was seen
        script.Steps.Clear();
        script.Steps.Add(Walk(Place(0, 0), Place(60, 0), Place(60, 90)));
        Assert.That(Results(Verify()), Is.EqualTo("Confirmed"));
    }

    [TestCase("Watch this, $r.", true, VerificationResult.Differs)]
    [TestCase("Watch this, $r.", null, VerificationResult.Confirmed)]
    [TestCase("Watch this.", true, VerificationResult.Confirmed, Description = "nobody sees to whom it speaks")]
    public void ALineWithThePlayerIsSaidToThePlayer(string text, bool? onSelf, VerificationResult expected)
    {
        seen.Add(new SceneStep { Kind = SceneStepKind.Talk, Entry = Actor, Time = 0, Text = text, TargetsPlayer = true });
        script.Steps.Add(Step(script, 0, SceneStepKind.Talk) with { Texts = [text], OnSelf = onSelf });
        Assert.That(Verify().Steps.Single().Result, Is.EqualTo(expected));
    }

    [TestCase(9u, VerificationResult.Differs)]
    [TestCase(null, VerificationResult.Confirmed)]
    public void ACastOnAnotherCreatureIsNotOnTheStarter(uint? target, VerificationResult expected)
    {
        seen.Add(new SceneStep { Kind = SceneStepKind.Cast, Entry = Actor, Time = 0, Id = Bow, TargetEntry = target, TargetsPlayer = target == null });
        script.Steps.Add(Step(script, 0, SceneStepKind.Cast) with { Ids = [Bow], OnStarter = true });
        Assert.That(Verify().Steps.Single().Result, Is.EqualTo(expected));
    }

    [TestCase("c", true)]
    [TestCase("b", false)]
    public void ARandomLineWhichWasNeverHeardIsTold(string third, bool isTold)
    {
        seen.Add(new SceneStep { Kind = SceneStepKind.Talk, Entry = Actor, Time = 0, Text = "a", Others = [new SpokenLine("b", 0, 0, null, null)] });
        ScriptSays(0, "a", "b", third);
        var step = Verify().OnlyProblems().Steps.SingleOrDefault();
        Assert.That(step?.Result, Is.EqualTo(isTold ? VerificationResult.Confirmed : null));
    }

    private static string Results(SceneVerification result) => string.Join(" ", result.Steps.Select(s => s.Result));

    [Test]
    public void AWrongPauseOfOneActorDoesNotMoveTheOthers()
    {
        var other = NewScript("other");
        string[] own = ["a0", "a1", "a2", "a3"], others = ["b0", "b1", "b2", "b3"];
        for (int i = 0; i < own.Length; ++i)
        {
            Says(i * 5000, own[i]);
            Says(i * 5000 + 2000, others[i]);
            script.Steps.Add(Step(script, i * 5000, SceneStepKind.Talk) with { Texts = [own[i]] });
            script.Steps.Add(Step(other, i * 5000 + 2000 + (i > 1 ? 4000 : 0), SceneStepKind.Talk) with { Texts = [others[i]] });
        }
        Assert.That(Verify().Steps.Count(s => s.Result == VerificationResult.Differs), Is.EqualTo(1));
    }

    [Test]
    public void ItCantLeaveBeforeItSpeaks()
    {
        Says(0, "a0");
        Says(20000, "a1");
        script.Steps.Add(Step(script, 0, SceneStepKind.Talk) with { Texts = ["a0"] });
        script.Steps.Add(Step(script, 5000, SceneStepKind.Despawn));
        script.Steps.Add(Step(script, 20000, SceneStepKind.Talk) with { Texts = ["a1"], Lost = LostReason.SourceIsGone });
        var steps = Verify().Steps;
        Assert.That(steps.Select(s => s.Result), Is.EqualTo(new[] { VerificationResult.Confirmed, VerificationResult.Differs, VerificationResult.Differs }));
        Assert.That(steps[1].Why, Does.Contain("still there"));
    }

    [Test]
    public void APulseIsMissingOnce()
    {
        Says(0, "One");
        for (int i = 0; i < 6; ++i)
            Emotes(1000 + i * 500, Bow);
        ScriptSays(0, "One");
        var result = Verify();
        Assert.That((result.Missing.Single().Times, result.Missing.Single().SeenAt), Is.EqualTo(((int?)6, 1000L)));
        Assert.That(result.Score, Is.EqualTo(50));
    }

    [Test]
    public void TheScriptCanStartAtAnotherTime()
    {
        Says(0, "One");
        Says(5000, "Two for $n");
        ScriptSays(3000, "One", "Another one");
        ScriptSays(8200, "Two for Bob");
        // (the sniff has the name of the player)
        seen[1] = new SceneStep { Kind = SceneStepKind.Talk, Entry = Actor, Time = 5000, Text = "Two for Bob" };
        var result = Verify();
        Assert.That(Results(result), Is.EqualTo("Confirmed Confirmed"));
        Assert.That(result.Score, Is.EqualTo(100));
        Assert.That(result.StartsAt, Is.EqualTo(-3000).Within(200));
    }

    [Test]
    public void OneActionCanBeOfAllCreaturesAround()
    {
        SceneStep Salute(string actor, long time) => new() { Kind = SceneStepKind.Emote, Entry = Actor, Actor = actor, Time = time, Id = Bow };
        seen.AddRange([Salute("a", 0), Salute("b", 100), Salute("c", 300), Salute("a", 600)]);
        script.Steps.Add(Step(script, 0, SceneStepKind.Emote) with { Ids = [Bow], IsOfAll = true });
        Assert.That(Verify().Missing.Select(m => m.SeenAt), Is.EqualTo(new[] { 600 }));
    }

    [Test]
    public void ACreatureWhichIsNoActorIsNotCompared()
    {
        Says(0, "One");
        ScriptSays(0, "One");
        script.Steps.Add(Step(script, 0, SceneStepKind.Emote) with { Entry = Actor + 1, Ids = [Bow] });
        Assert.That(Results(Verify()), Is.EqualTo("Confirmed CantTell"));
    }

    [Test]
    public void AWrongPauseIsReportedOnce()
    {
        Says(0, "One");
        Says(5000, "Two");
        Says(15000, "Three");
        Says(20000, "Four");
        ScriptSays(0, "One");
        ScriptSays(5000, "Two");
        ScriptSays(10000, "Three");
        ScriptSays(15000, "Four");
        var result = Verify();
        Assert.That(result.Steps.Count(s => s.Result == VerificationResult.Differs), Is.EqualTo(1));
        Assert.That(result.Steps[2].Why, Does.Contain("5 s later"));
    }

    [Test]
    public void OneStepAtTheWrongTime()
    {
        Says(0, "One");
        Emotes(4000, Bow);
        Says(8000, "Two");
        ScriptSays(0, "One");
        ScriptEmotes(1000, Bow);
        ScriptSays(8000, "Two");
        Assert.That(Results(Verify()), Is.EqualTo("Confirmed Differs Confirmed"));
    }

    [Test]
    public void PlacesAndRunningAreCompared()
    {
        Moves(0, 100);
        Moves(5000, 200, true);
        Moves(9000, 300);
        ScriptMoves(0, 101, false);
        ScriptMoves(5000, 200, false);
        ScriptMoves(9000, 305);
        var result = Verify();
        Assert.That(Results(result), Is.EqualTo("Confirmed Differs Differs"));
        Assert.That(result.Steps[1].Why, Does.Contain("runs"));
        Assert.That(result.Steps[2].Why, Does.Contain("5 yd away"));
    }

    [Test]
    public void WhatOnlyOneOfThemDoes()
    {
        Says(0, "One");
        Emotes(2000, Bow);
        Says(4000, "Two");
        ScriptSays(0, "One");
        ScriptSays(2000, "Something else");
        ScriptSays(4000, "Two");
        var result = Verify();
        Assert.That(Results(result), Is.EqualTo("Confirmed NotSeen Confirmed"));
        Assert.That(result.Missing.Single().SeenAt, Is.EqualTo(2000));
        Assert.That(result.Missing.Single().DoneBy, Is.Null);
    }

    [Test]
    public void AnotherScriptDoesTheRest()
    {
        Says(0, "One");
        Says(4000, "Two");
        ScriptSays(0, "One");
        var other = NewScript("other");
        other.Steps.Add(Step(other, 0, SceneStepKind.Talk) with { Texts = ["Two"] });
        var result = Verify(other);
        Assert.That(result.Missing.Single().DoneBy, Is.EqualTo(new ScriptRow("other", 0)));
        Assert.That(result.Score, Is.EqualTo(100));
    }

    [TestCase(true, Description = "that script plays the creature")]
    [TestCase(false, Description = "every script despawns somebody")]
    public void AnotherScriptWhichPlaysTheCreatureDespawnsIt(bool saysItToo)
    {
        Says(0, "One");
        Says(4000, "Two");
        seen.Add(new SceneStep { Kind = SceneStepKind.Despawn, Entry = Actor, Time = 9000 });
        ScriptSays(0, "One");
        var other = NewScript("other");
        other.Steps.Add(Step(other, 0, SceneStepKind.Talk) with { Texts = [saysItToo ? "Two" : "Something else"] });
        other.Steps.Add(Step(other, 60000, SceneStepKind.Despawn));
        Assert.That(Verify(other).Missing.Single(m => m.Kind == SceneStepKind.Despawn).DoneBy, saysItToo ? Is.EqualTo(new ScriptRow("other", 1)) : Is.Null);
    }

    /// <summary>A player spoke to it on its way: the script did start with the accept, and only the end is late.</summary>
    [Test]
    public void AWayWithPausesDoesNotMoveTheStart()
    {
        ScenePosition from = new(0, 0, 0), to = new(18, 0, 0);
        script.Steps.Add(Step(script, 0, SceneStepKind.Move) with { Route = [from, to], Position = to, Arrival = new TimeRange(7500, 7500) });
        script.Steps.Add(Step(script, 7500, SceneStepKind.Turn));
        seen.Add(new SceneStep { Kind = SceneStepKind.Move, Entry = Actor, Time = 0, MovesMs = 12000, PausesMs = 4500, Position = [18, 0, 0], Route = new SceneRoute(from, [to], 0, 2.5f, false) });
        seen.Add(new SceneStep { Kind = SceneStepKind.Turn, Entry = Actor, Time = 12000 });
        var result = Verify();
        Assert.That((result.StartsAt, Results(result)), Is.EqualTo((0L, "Confirmed Confirmed")));
    }

    [Test]
    public void AfterTheEndOfThePacketRange()
    {
        Says(0, "One");
        ScriptSays(0, "One");
        ScriptSays(60000, "Much later");
        Assert.That(Results(Verify()), Is.EqualTo("Confirmed CantTell"));
    }

    [Test]
    public void AScriptDoesNotExplainWhatItDoesTooRarely()
    {
        Says(0, "One");
        Says(4000, "One");
        ScriptSays(0, "One");
        // the same event, read as the script of the creature
        var creature = NewScript(script.Name);
        creature.Steps.Add(script.Steps[0]);
        Assert.That(Verify(creature).Missing.Single().DoneBy, Is.Null);
    }

    [Test]
    public void AWalkOnAPathCanBeSeveralMoves()
    {
        Moves(0, 10);
        Moves(4000, 20);
        // the other way
        Moves(8000, -30);
        script.Steps.Add(Step(script, 0, SceneStepKind.Move) with
        {
            Position = new ScenePosition(20, 0, 0), Route = [new(0, 0, 0), new(15, 1, 0), new(20, 0, 0)], Arrival = new TimeRange(7000, 9000), Runs = false
        });
        var result = Verify();
        Assert.That(Results(result), Is.EqualTo("Confirmed"));
        Assert.That(result.Missing.Single().SeenAt, Is.EqualTo(8000));
    }

    [Test]
    public void TheEmoteOfALineIsOneStep()
    {
        seen.Add(new SceneStep { Kind = SceneStepKind.Talk, Entry = Actor, Time = 0, Text = "One", Id = Bow });
        Says(3000, "Two");
        ScriptSays(0, "One");
        ScriptEmotes(0, Bow);
        ScriptEmotes(500, Bow);
        ScriptSays(3000, "Two");
        Assert.That(Results(Verify()), Is.EqualTo("Confirmed Confirmed NotSeen Confirmed"));
    }

    [Test]
    public void ASpellOnThePlayerIsNotOneOnTheCaster()
    {
        seen.Add(new SceneStep { Kind = SceneStepKind.Cast, Entry = Actor, Time = 0, Id = 5, TargetsPlayer = true });
        script.Steps.Add(Step(script, 0, SceneStepKind.Cast) with { Ids = [5], OnSelf = true });
        Assert.That(Verify().Steps.Single().Why, Does.Contain("on the player"));
    }

    [Test]
    public void ACreatureWhichAppearsCanBeTheSummonedOne()
    {
        const uint summoned = Actor + 1;
        SceneStep Appears(long time, float x) => new() { Kind = SceneStepKind.Summon, Entry = Actor + 2, Time = time, Id = summoned, Position = [x, 0, 0], IsSummonerUnknown = true };
        Says(0, "One");
        seen.Add(Appears(2000, 5));
        seen.Add(Appears(2000, 50));
        ScriptSays(0, "One");
        script.Steps.Add(Step(script, 2000, SceneStepKind.Summon) with { Ids = [summoned], Position = new ScenePosition(5, 0, 0) });
        var result = Verify();
        Assert.That(Results(result), Is.EqualTo("Confirmed Confirmed"));
        // the other one can be a respawn
        Assert.That(result.Missing, Is.Empty);
    }

    [TestCase(5, "Confirmed Differs")]
    [TestCase(500, "Confirmed CantTell")]
    public void AnotherCreatureAtThePlaceOfTheSummonDiffers(float x, string expected)
    {
        Says(0, "One");
        seen.Add(new SceneStep { Kind = SceneStepKind.Summon, Entry = Actor, Time = 2000, Id = Actor + 1, Position = [5, 0, 0] });
        ScriptSays(0, "One");
        script.Steps.Add(Step(script, 2000, SceneStepKind.Summon) with { Ids = [Actor + 3], Position = new ScenePosition(x, 0, 0) });
        Assert.That(Results(Verify()), Is.EqualTo(expected));
    }

    [TestCase(20, 10, "Confirmed")]
    [TestCase(5, 10, "Differs")]
    [TestCase(20, 60, "Differs")]
    public void AJumpHasItsSpeed(float horizontal, float vertical, string expected)
    {
        seen.Add(new SceneStep { Kind = SceneStepKind.Jump, Entry = Actor, Time = 2000, Position = [5, 0, 0], Jump = JumpSpeed.WithVertical(18, 11) });
        script.Steps.Add(Step(script, 2000, SceneStepKind.Jump) with { Position = new ScenePosition(5, 0, 0), Jump = JumpSpeed.WithVertical(horizontal, vertical) });
        Assert.That(Results(Verify()), Is.EqualTo(expected));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void AnActorWhichNothingSummonsIsTold(bool summons)
    {
        const uint summoned = Actor + 1;
        Says(0, "One");
        seen.Add(new SceneStep { Kind = SceneStepKind.Summon, Entry = Actor, Time = 2000, Id = summoned, Position = [5, 0, 0], IsSummonerUnknown = true, NeedsSummon = true });
        seen.Add(new SceneStep { Kind = SceneStepKind.Talk, Entry = summoned, Time = 3000, Text = "Two" });
        ScriptSays(0, "One");
        script.Steps.Add(Step(script, 3000, SceneStepKind.Talk) with { Entry = summoned, Texts = ["Two"] });
        // (a spell of the script does it)
        if (summons)
            script.Summons.Add(new ScriptedSummon(summoned, new TimeRange(2000, 2000), null));
        var result = Verify();
        Assert.That(Results(result), Is.EqualTo(summons ? "Confirmed Confirmed" : "Confirmed CantTell"));
        Assert.That(result.Missing, Has.Count.EqualTo(summons ? 0 : 1));
    }

    [TestCase(300, "Differs")]
    [TestCase(5000, "Confirmed")]
    public void ASummonDoesNothingAfterItsTime(int stays, string expected)
    {
        const uint summoned = Actor + 1;
        seen.Add(new SceneStep { Kind = SceneStepKind.Talk, Entry = summoned, Time = 3000, Text = "Two" });
        seen.Add(new SceneStep { Kind = SceneStepKind.Despawn, Entry = summoned, Time = 5000 });
        script.Steps.Add(Step(script, 3000, SceneStepKind.Talk) with { Entry = summoned, Texts = ["Two"] });
        script.Summons.Add(new ScriptedSummon(summoned, default, stays));
        var result = Verify();
        Assert.That(Results(result), Is.EqualTo(expected));
        if (expected == "Confirmed")
            Assert.That(result.Missing, Is.Empty);
    }

    [Test]
    public void ACastOnAnotherCreatureDiffers()
    {
        seen.Add(new SceneStep { Kind = SceneStepKind.Cast, Entry = Actor, Time = 0, Id = 5, TargetEntry = Actor + 1 });
        script.Steps.Add(Step(script, 0, SceneStepKind.Cast) with { Ids = [5], TargetEntry = Actor + 2 });
        Assert.That(Verify().Steps.Single().Why, Does.Contain($"on {Actor + 1}"));
    }

    private const uint Blood = 100;
    private void Casts(long time) => seen.Add(new SceneStep { Kind = SceneStepKind.Cast, Entry = Actor, Time = time, Packet = (int)time, Id = Blood });
    private void ScriptCasts(int time) => script.Steps.Add(Step(script, time, SceneStepKind.Cast) with { Ids = [Blood] });

    [TestCase(2, true)]
    [TestCase(1, false, Description = "the script does it once too often")]
    public void TheSameCastSeveralTimesInOneMomentIsCounted(int casts, bool isRight)
    {
        for (int i = 0; i < casts; ++i)
            Casts(0);
        Says(5000, "One");
        ScriptCasts(0);
        ScriptCasts(0);
        ScriptSays(5000, "One");
        Assert.That(Verify().Steps.All(s => s.Result == VerificationResult.Confirmed), Is.EqualTo(isRight));
    }

    [Test]
    public void TheFirstOfSeveralCastsIsTheFirstOneOfTheScript()
    {
        Says(0, "Charged!");
        foreach (var time in new[] { 900, 2500, 4000 })
            Casts(time);
        ScriptSays(0, "Charged!");
        foreach (var time in new[] { 1500, 2500, 3500 })
            ScriptCasts(time);
        Assert.That(Verify().Steps.Skip(1).Select(s => s.Packet), Is.EqualTo(new int?[] { 900, 2500, 4000 }));
    }

    [TestCase(11600, null, Description = "the one before it was 0.8 s late already")]
    [TestCase(14000, "3.2 s later")]
    public void ASmallDelayIsNoFaultOfTheNextSteps(int last, string? expected)
    {
        Says(0, "One");
        Says(5800, "Two");
        Says(last, "Three");
        ScriptSays(0, "One");
        ScriptSays(5000, "Two");
        ScriptSays(10000, "Three");
        var why = Verify().Steps[2].Why;
        Assert.That(why, expected == null ? Is.Null : Does.Contain(expected));
    }

    /// <summary>The second script starts 5 s late because the one which starts it is late: only its own second is wrong.</summary>
    [Test]
    public void AScriptIsAsLateAsTheOneWhichStartsIt()
    {
        Says(0, "One");
        Says(10000, "Two");
        Says(12500, "Three");
        ScriptSays(0, "One");
        ScriptSays(5000, "Two");
        script.Steps.Add(Step(script, 6000, SceneStepKind.Talk) with { Place = new ScriptRow("started", 0), Texts = ["Three"] });
        Assert.That(Verify().Steps[2].Why, Does.Contain("1.5 s later"));
    }

    /// <summary>The next change tells what it was before: the script did not run.</summary>
    [TestCase(35u, VerificationResult.CantTell)]
    [TestCase(14u, VerificationResult.Differs)]
    public void TheNextChangeTellsTheStateBefore(uint before, VerificationResult expected)
    {
        ScriptSays(1000, "a");
        script.Steps.Add(Step(script, 5000, SceneStepKind.Faction) with { Ids = [35] });
        Says(1000, "a");
        seen.Add(new SceneStep { Kind = SceneStepKind.Faction, Entry = Actor, Time = 12000, Id = 113, Previous = before });
        Assert.That(Verify().Steps[1].Result, Is.EqualTo(expected));
    }

    /// <summary>Two creatures have each other's lines.</summary>
    [Test]
    public void ALineOfTheWrongCreatureIsTold([Values] bool isOptional)
    {
        const uint other = Actor + 1;
        script.Steps.Add(Step(script, 1000, SceneStepKind.Talk) with { Texts = ["First I speak."], IsOptional = isOptional });
        script.Steps.Add(Step(script, 6000, SceneStepKind.Talk) with { Texts = ["Then it is my turn."], Entry = other, IsOptional = isOptional });
        Says(1000, "Then it is my turn.");
        seen.Add(new SceneStep { Kind = SceneStepKind.Talk, Entry = other, Time = 6000, Text = "First I speak." });
        var result = Verify();
        Assert.That(result.Steps.Select(s => (s.Result, s.Why)), Is.EqualTo(new[]
        {
            (VerificationResult.Differs, $"In the sniff {other} says it, not {Actor}"), (VerificationResult.Differs, $"In the sniff {Actor} says it, not {other}")
        }));
    }

    /// <summary>What comes after the range is not compared, also when it is done only sometimes.</summary>
    [TestCase(3000, "only sometimes")]
    [TestCase(90000, "wider range")]
    public void ARareStepAfterTheRangeNeedsAWiderRange(int time, string why)
    {
        ScriptSays(0, "a");
        script.Steps.Add(Step(script, time, SceneStepKind.Emote) with { Ids = [Bow], IsOptional = true });
        Says(0, "a");
        Says(5000, "b");
        Assert.That(Verify().Steps[1].Why, Does.Contain(why));
    }

    /// <summary>What a script does at a point of the way waits for the end of the fight.</summary>
    [TestCase(20000, VerificationResult.Confirmed)]
    [TestCase(5000, VerificationResult.Differs)]
    public void AFightOnTheWayMakesTheNextStepLate(int pauses, VerificationResult expected)
    {
        ScenePosition from = new(0, 0, 0), to = new(60, 0, 0);
        Says(0, "Go!");
        ScriptSays(0, "Go!");
        script.Steps.Add(Step(script, 0, SceneStepKind.Move) with { Route = [from, to], Position = to, Arrival = new TimeRange(9000, 9000) });
        seen.Add(new SceneStep { Kind = SceneStepKind.Move, Entry = Actor, Time = 0, MovesMs = 9000 + pauses, PausesMs = pauses, Position = [60, 0, 0], Route = new SceneRoute(from, [to], 0, 7, false) });
        ScriptSays(9000, "Here we are");
        Says(29000, "Here we are");
        Assert.That(Verify().Steps[2].Result, Is.EqualTo(expected));
    }

    /// <summary>The same walk at another time is no step which is missing.</summary>
    [TestCase(0, VerificationResult.Confirmed, 0)]
    [TestCase(15000, VerificationResult.Differs, 0)]
    [TestCase(60000, VerificationResult.NotSeen, 1, Description = "that is another walk")]
    public void AWalkCanStartLater(int late, VerificationResult expected, int missing)
    {
        ScenePosition from = new(0, 0, 0), to = new(60, 0, 0);
        Says(0, "Go!");
        ScriptSays(0, "Go!");
        script.Steps.Add(Step(script, 1000, SceneStepKind.Move) with { Route = [from, to], Position = to, Arrival = new TimeRange(9000, 9000) });
        seen.Add(new SceneStep { Kind = SceneStepKind.Move, Entry = Actor, Time = 1000 + late, Position = [60, 0, 0], Route = new SceneRoute(from, [to], 0, 7, false) });
        Emotes(90000, Bow);
        var result = Verify();
        Assert.That(result.Steps[1].Result, Is.EqualTo(expected));
        Assert.That(result.Missing.Count(m => m.Kind == SceneStepKind.Move), Is.EqualTo(missing));
    }

    [Test]
    public void ALineOfATimerIsSaidAgain([Values] bool isRepeated)
    {
        script.Steps.Add(Step(script, 0, SceneStepKind.Talk) with { Texts = ["one", "two"], IsRepeated = isRepeated });
        Says(0, "one");
        Says(14000, "two");
        Assert.That(Verify().Missing.Single().DoneBy, isRepeated ? Is.EqualTo(script.Steps[0].Place) : Is.Null);
    }

    [TestCase(113u, VerificationResult.Differs)]
    [TestCase(0u, VerificationResult.CantTell, Description = "back to its own, which can be the same one")]
    public void TheLastChangeTellsTheState(uint before, VerificationResult expected)
    {
        ScriptSays(0, "a");
        script.Steps.Add(Step(script, 5000, SceneStepKind.Faction) with { Ids = [250] });
        Says(0, "a");
        seen.Insert(0, new SceneStep { Kind = SceneStepKind.Faction, Entry = Actor, Time = 0, Id = before });
        Says(9000, "b");
        Assert.That(Verify().Steps[1].Result, Is.EqualTo(expected));
    }
}
