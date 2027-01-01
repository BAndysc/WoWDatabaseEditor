using System.Collections.Generic;
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class SceneNotesTests
{
    private const uint Spell = 500;

    private static SniffEvent Of(int packet, long time, SniffEventType type, string guid = "a") =>
        new() { Packet = packet, TimeMs = time, Type = type, Guid = guid, Entry = 7, ObjectType = UniversalHighGuid.Creature, Text = "x" };

    private static SniffEvent Cast(int packet, long time, string target) =>
        new() { Packet = packet, TimeMs = time, Type = SniffEventType.SpellCast, Guid = "p", ObjectType = UniversalHighGuid.Player, Spell = Spell, Target = target };

    private static List<string> NotesOf(params SniffEvent[] events) => SceneNotes.OfPlayer(events, new HashSet<string> { "a" }, 1, 100, 0, new HashSet<uint>()).ToList();

    [TestCase("a b c a b", true)]
    [TestCase("a b a c d", false, Description = "one line which is said again")]
    [TestCase("a a a a", false, Description = "a shout")]
    public void AConversationWhichStartsAgainIsTold(string lines, bool isTold)
    {
        var steps = lines.Split(' ').Select((line, i) => new SceneStep { Kind = SceneStepKind.Talk, Entry = 7, Actor = line, Time = i * 1000, Packet = i, Text = line }).ToList();
        Assert.That(SceneNotes.OfRepeats(steps).Any(), Is.EqualTo(isTold));
    }

    [Test]
    public void TheObjectWhichSummonsALateActorIsTold()
    {
        const uint egg = 206848;
        SniffEvent[] events =
        [
            new() { Packet = 3, TimeMs = 300, Type = SniffEventType.SpellCast, Guid = "egg", Entry = egg, ObjectType = UniversalHighGuid.GameObject, Spell = Spell },
            Of(4, 400, SniffEventType.Spawn)
        ];
        var objects = new Dictionary<string, SniffObjectInfo> { ["a"] = new() { Guid = "a", Entry = 7, FirstPacket = 4, CreatedBySpell = Spell } };
        List<SceneStep> steps = [new() { Kind = SceneStepKind.Talk, Entry = 7, Actor = "a", Time = 400, AppearedAt = 400 }];
        Assert.That(SceneNotes.OfLateActors(events, steps, objects, Substitute.For<IDbcSpellService>()).Single(), Does.Contain($"cast by the object {egg} (packet 3)"));
    }

    [Test]
    public void NoStepSummonsWhatTheItemOfThePlayerSummons()
    {
        SniffEvent[] events = [new() { Packet = 1, TimeMs = 100, Type = SniffEventType.PlayerUseItem, Spell = Spell }, Cast(3, 1900, "a"), Of(4, 2000, SniffEventType.Spawn)];
        var objects = new Dictionary<string, SniffObjectInfo> { ["a"] = new() { Guid = "a", Entry = 7, FirstPacket = 4, CreatedBySpell = Spell } };
        List<SceneStep> steps = [new() { Kind = SceneStepKind.Talk, Entry = 7, Actor = "a", Time = 1600, AppearedAt = 1500 }];
        Assert.That(SceneNotes.OfLateActors(events, steps, objects, Substitute.For<IDbcSpellService>()), Is.Empty);
        Assert.That(SceneNotes.OfLateActors(events[1..], steps, objects, Substitute.For<IDbcSpellService>()), Has.Count.EqualTo(1), "a script made the player cast it");
    }

    [TestCase(10f, 0, true)]
    [TestCase(10f, 5, false, Description = "it jumps all the time")]
    [TestCase(90f, 0, false, Description = "far away")]
    public void WhoDoesSomethingUnusualNearbyIsTold(float distance, int timesBefore, bool isTold)
    {
        SniffObjectInfo At(string guid, float x) => new() { Guid = guid, FirstPosition = [x, 0, 0] };
        var objects = new Dictionary<string, SniffObjectInfo> { ["a"] = At("a", 0), ["b"] = At("b", distance) };
        List<SniffEvent> events = [.. Enumerable.Range(1, timesBefore).Select(i => Of(i, i, SniffEventType.Jump, "b")), Of(10, 1000, SniffEventType.Chat), Of(11, 2000, SniffEventType.Jump, "b")];
        Assert.That(SceneNotes.OfOthersNearby(events, objects, new HashSet<string> { "a" }, 10, 20, 1000).Any(), Is.EqualTo(isTold));
    }

    [TestCase(SniffEventType.Chat, "a", "b", 1)]
    [TestCase(SniffEventType.Chat, "a", null, 0)]
    [TestCase(SniffEventType.FactionChanged, "b", null, 1)]
    [TestCase(SniffEventType.Emote, "b", null, 0, Description = "what enemies do in their fights is no part of the scene")]
    public void APartnerIsToldAlsoWhenItFights(SniffEventType type, string guid, string? target, int notes)
    {
        static SniffObjectInfo At(string guid, float x) => new() { Guid = guid, Entry = (uint)x, ObjectType = UniversalHighGuid.Creature, FirstPosition = [x, 0, 0] };
        var objects = new Dictionary<string, SniffObjectInfo> { ["a"] = At("a", 1), ["b"] = At("b", 10) };
        SniffEvent[] events = [new() { Type = SniffEventType.CombatEnter, Guid = "b", Packet = 10, ObjectType = UniversalHighGuid.Creature },
            new() { Type = type, Guid = guid, Target = target, Packet = 11, TimeMs = 1000, ObjectType = UniversalHighGuid.Creature }];
        Assert.That(SceneNotes.OfOthersNearby(events, objects, new HashSet<string> { "a" }, 10, 20, 0).Count(), Is.EqualTo(notes));
    }

    [Test]
    public void TheSpellsWhichTheActorsAnswerAreOneNote()
    {
        var notes = NotesOf(Of(1, 0, SniffEventType.Chat), Cast(2, 5000, "a"), Of(3, 5100, SniffEventType.Chat), Cast(4, 9000, "a"), Of(5, 9100, SniffEventType.Chat));
        Assert.That(notes.Single(), Does.Contain("5000 ms (packet 2), 9000 ms (packet 4)"));
    }

    [TestCase(17500, 1, Description = "the one who gave it waits before it talks")]
    [TestCase(30000, 0)]
    public void AQuestTakenInTheMiddleIsTold(long line, int notes) => Assert.That(NotesOf(Of(1, 0, SniffEventType.Chat),
        new SniffEvent { Packet = 2, TimeMs = 15000, Type = SniffEventType.QuestAccept, Quest = 24744 }, Of(3, line, SniffEventType.Chat)), Has.Count.EqualTo(notes));

    [Test]
    public void WhatHasNoAnswerOrBelongsToAFightIsNotTold()
    {
        Assert.That(NotesOf(Of(1, 0, SniffEventType.Chat), Cast(2, 5000, "a"), Of(3, 9000, SniffEventType.Chat)), Is.Empty);
        Assert.That(NotesOf(Of(1, 0, SniffEventType.Chat), Cast(2, 5000, "b"), Of(3, 5100, SniffEventType.Chat)), Is.Empty);
        Assert.That(NotesOf(Of(1, 0, SniffEventType.Chat), Cast(2, 5000, "a"), Of(3, 5100, SniffEventType.CombatEnter), Of(4, 5200, SniffEventType.Chat)), Is.Empty);
    }

    [TestCase(5, 0, Description = "the scene has the whole cast")]
    [TestCase(6, 1)]
    public void ACastWhichBeganBeforeTheSceneIsTold(int fromPacket, int notes)
    {
        var (start, end) = (Of(5, 0, SniffEventType.SpellCastStart), Of(8, 12000, SniffEventType.SpellCast));
        (start.Spell, start.CastTimeMs, end.Spell) = (Spell, 12000, Spell);
        Assert.That(SceneNotes.OfCastsBefore([start, end], new HashSet<string> { "a" }, fromPacket, 10, Substitute.For<IDbcSpellService>()).Count(), Is.EqualTo(notes));
    }

    [TestCase(9000, 1)]
    [TestCase(60000, 0, Description = "it has nothing to do with the scene")]
    public void ADespawnRightAfterTheSceneIsTold(long time, int notes) =>
        Assert.That(SceneNotes.OfLaterDespawns([Of(1, 0, SniffEventType.Chat), Of(12, time, SniffEventType.Despawn)], [], new HashSet<string> { "a" }, 1, 10).Count(), Is.EqualTo(notes));

    [TestCase(false, false, 1)]
    [TestCase(true, false, 0, Description = "its corpse goes")]
    [TestCase(false, true, 0, Description = "the script summons it for some time")]
    public void WhoCameForTheSceneHasToGo(bool dies, bool isSummoned, int notes)
    {
        List<SceneStep> steps = isSummoned ? [new() { Kind = SceneStepKind.Summon, Entry = 9, Id = 1, Time = 0 }] : [];
        var (comes, middle) = (Of(2, 0, SniffEventType.Spawn), Of(11, 90_000, dies ? SniffEventType.Death : SniffEventType.Emote));
        comes.Entry = 1;
        Assert.That(SceneNotes.OfLaterDespawns([comes, Of(9, 20_000, SniffEventType.Chat), middle, Of(12, 120_000, SniffEventType.Despawn)], steps, new HashSet<string> { "a" }, 1, 10).Count(), Is.EqualTo(notes));
    }

    [TestCase(false, 1)]
    [TestCase(true, 0, Description = "it can be clicked again")]
    public void WhatWasUsedHasToGo(bool isGivenBack, int notes)
    {
        List<SceneStep> steps = [new() { Kind = SceneStepKind.RemoveNpcFlags, Entry = 1, Actor = "a", Time = 0 }];
        if (isGivenBack)
            steps.Add(new() { Kind = SceneStepKind.AddNpcFlags, Entry = 1, Actor = "a", Time = 1000 });
        var told = SceneNotes.OfLaterDespawns([Of(1, 0, SniffEventType.Chat), Of(12, 50_000, SniffEventType.Despawn)], steps, new HashSet<string> { "a" }, 1, 10).ToList();
        Assert.That(told.Count(DraftQuestion.Is), Is.EqualTo(notes));
    }

    [TestCase(0, 0)]
    [TestCase(5000, 1)]
    [TestCase(5000, 0, true, Description = "the player sends its pet")]
    public void AFightInTheMiddleIsTold(long fight, int notes, bool isPet = false) =>
        Assert.That(SceneNotes.OfFights([Of(1, 0, SniffEventType.Chat), Of(2, fight, SniffEventType.CombatEnter)], [], new HashSet<string> { "a" }, 1, 100, 0, _ => isPet).Count(), Is.EqualTo(notes));

    [TestCase(5000, 1)]
    [TestCase(null, 0, Description = "nobody has to die")]
    [TestCase(20000, 0, Description = "it has its flags back before")]
    public void FlagsWhichWaitForADeathAreTold(int? death, int notes)
    {
        List<SceneStep> steps = [new() { Kind = SceneStepKind.RemoveNpcFlags, Entry = 1, Actor = "a", Time = 0 }, new() { Kind = SceneStepKind.AddNpcFlags, Entry = 1, Actor = "a", Time = 9000 }];
        List<SniffEvent> events = [Of(1, 0, SniffEventType.Chat)];
        if (death is { } at)
            events.Add(Of(2, at, SniffEventType.Death, "b"));
        Assert.That(SceneNotes.OfFlagsAfterFights(events, steps, new HashSet<string> { "a", "b" }, 1, 100, 0).Count(), Is.EqualTo(notes));
    }

    [Test]
    public void AfterTheFightOfAPetNothingComesAtAFixedTime() => Assert.That(SceneNotes.OfFights([Of(2, 5000, SniffEventType.CombatEnter)],
        [new SceneStep { Kind = SceneStepKind.Cast, Entry = 1, Actor = "a", Time = 44_000 }], new HashSet<string> { "a" }, 1, 100, 0, _ => true).Single(), Does.Contain("fixed time"));

    [Test]
    public void TheSecondFightOfOneWhichFightsFromTheStartIsNoNews() => Assert.That(SceneNotes.OfFights(
        [Of(1, 0, SniffEventType.CombatEnter), Of(2, 100, SniffEventType.Chat), Of(3, 15000, SniffEventType.CombatEnter)], [], new HashSet<string> { "a" }, 1, 100, 0, _ => false), Is.Empty);

    [TestCase(100, 0, Description = "who disappears leaves its vehicle first")]
    [TestCase(9000, 1)]
    public void LeavingTheVehicleIsToldWhenItStaysAfterwards(long despawn, int notes) => Assert.That(SceneNotes.OfVehicles(
        [Of(1, 0, SniffEventType.VehicleExit), Of(2, despawn, SniffEventType.Despawn)], new HashSet<string> { "a" }, 1, 100, 0).Count(), Is.EqualTo(notes));

    [Test]
    public void ActorsWhichOneSpellSummonsAreOneNote()
    {
        var objects = new[] { "a", "b", "c" }.ToDictionary(g => g, g => new SniffObjectInfo { Guid = g, CreatedBySpell = Spell });
        SniffEvent[] events = [Of(1, 0, SniffEventType.Spawn), Of(1, 0, SniffEventType.Spawn, "b"), Of(1, 0, SniffEventType.Spawn, "c"), Of(2, 2000, SniffEventType.Chat)];
        Assert.That(SceneNotes.OfSpawnsBefore(events, ["a", "b", "c"], [], objects, Substitute.For<IDbcSpellService>(), 2000).Count(), Is.EqualTo(1));
    }

    [TestCase(SceneTriggerKind.SpellClick, true)]
    [TestCase(SceneTriggerKind.QuestAccept, false, Description = "the quest can cast it")]
    public void WithoutItsSummonedActorsTheDraftPlaysNothing(SceneTriggerKind trigger, bool isQuestion)
    {
        var objects = new Dictionary<string, SniffObjectInfo> { ["b"] = new() { Guid = "b", CreatedBySpell = Spell } };
        var note = SceneNotes.OfSpawnsBefore([Of(1, 0, SniffEventType.Spawn, "b"), Of(2, 2000, SniffEventType.Chat)], ["a", "b"], [], objects, Substitute.For<IDbcSpellService>(), 2000,
            new SceneTrigger { Kind = trigger, Id = 0, TimeMs = 0, Description = "" }).Single();
        Assert.That(DraftQuestion.Is(note), Is.EqualTo(isQuestion));
    }

    [TestCase(Spell, "a", true)]
    [TestCase(Spell, "x", false, Description = "somebody else casts the same")]
    [TestCase(Spell + 1, "a", false)]
    public void WhoIsSummonedByACastOfTheSceneIsKnown(uint createdBy, string summoner, bool isKnown)
    {
        var objects = new Dictionary<string, SniffObjectInfo> { ["a"] = new() { Guid = "a" }, ["b"] = new() { Guid = "b", CreatedBySpell = createdBy, SummonedBy = summoner } };
        var cast = new SceneStep { Kind = SceneStepKind.Cast, Entry = 1, Id = Spell, Actor = "a", Time = 0 };
        Assert.That(SceneNotes.SummonedBy([cast], ["a", "b"], objects, Substitute.For<IDbcSpellService>()).Contains("b"), Is.EqualTo(isKnown));
    }

    [Test]
    public void WhatCarriesAnActorIsToldWhenItMoves()
    {
        var harness = new UniversalGuid { Entry = 45436, Type = UniversalHighGuid.Creature };
        var guid = harness.ToHexString();
        var objects = new Dictionary<string, SniffObjectInfo> { ["a"] = new() { Guid = "a", Entry = 7, RidesOn = harness }, [guid] = new() { Guid = guid, Entry = 45436 } };
        SniffEvent[] events = [Of(1, 0, SniffEventType.Chat), Of(2, 1000, SniffEventType.Move, guid), Of(3, 2000, SniffEventType.Move, guid)];
        IEnumerable<string> With(params string[] actors) => SceneNotes.OfCarriers(events, objects, actors.ToHashSet(), 1, 100, 0);
        Assert.That(With("a").Count(), Is.EqualTo(1));
        Assert.That(With("a", guid), Is.Empty);
    }

    [TestCase(SniffEventType.VehicleExit, 1)]
    [TestCase(SniffEventType.Emote, 0)]
    public void ARideIsTold(SniffEventType type, int notes) =>
        Assert.That(SceneNotes.OfVehicles([Of(1, 0, type)], new HashSet<string> { "a" }, 1, 100, 0).Count(), Is.EqualTo(notes));

    [Test]
    public void TheSpellOfAPlayerRightBeforeStartsTheScene()
    {
        SceneTrigger? Find(long time) => SceneTrigger.Find([Cast(1, time, "a"), Of(2, 5000, SniffEventType.Emote), Of(3, 6000, SniffEventType.Chat)], "a", new HashSet<string> { "a" }, 6000);
        Assert.That(Find(4900), Is.EqualTo(Find(4900)! with { Kind = SceneTriggerKind.UseItem, Id = Spell, HitsMainActor = true }));
        Assert.That(Find(3000), Is.Null);
    }

    [TestCase(CreatureTextType.BossWhisper, 1)]
    [TestCase((CreatureTextType)1, 0, Description = "what a player says itself")]
    public void LinesWithThePlayerAsTheSpeakerAreTold(CreatureTextType type, int notes)
    {
        SniffEvent[] events = [new() { Packet = 5, TimeMs = 1500, Type = SniffEventType.Chat, ObjectType = UniversalHighGuid.Player, Guid = "P", Target = "P", Text = "I think it needs...", ChatType = (int)type }];
        Assert.That(SceneNotes.OfLinesOfPlayer(events, 1, 9, 1000).Count(), Is.EqualTo(notes));
    }

    /// <summary>The player throws the item of a quest at a creature which fights: that is no fight of the player.</summary>
    [TestCase(true, 1)]
    [TestCase(false, 0)]
    public void AnItemIsNoSpellOfTheFight(bool isItem, int notes)
    {
        var cast = Cast(4, 5000, "a");
        cast.InCombat = true;
        List<SniffEvent> events = [Of(1, 0, SniffEventType.Chat), Of(2, 100, SniffEventType.CombatEnter), cast, Of(5, 5100, SniffEventType.Chat)];
        if (isItem)
            events.Insert(2, new SniffEvent { Packet = 3, TimeMs = 4900, Type = SniffEventType.PlayerUseItem, Spell = Spell });
        Assert.That(NotesOf([.. events]), Has.Count.EqualTo(notes));
    }

    [TestCase(60_000, 1)]
    [TestCase(8000, 0, Description = "nobody waits so shortly")]
    [TestCase(70_000, 0, Description = "too long after it")]
    public void AnAreaTriggerAfterALongWaitStartsTheRest(long goesOnAt, int notes)
    {
        List<SceneStep> steps =
        [
            new() { Kind = SceneStepKind.Cast, Entry = 7, Actor = "a", Time = 0 }, new() { Kind = SceneStepKind.Emote, Entry = 7, Actor = "a", Time = goesOnAt - 5000 },
            new() { Kind = SceneStepKind.Talk, Entry = 8, Actor = "b", Time = goesOnAt }
        ];
        var enters = Of(1, goesOnAt == 70_000 ? 40_000 : goesOnAt - 3000, SniffEventType.PlayerEnterAreatrigger);
        enters.Id = 9095;
        Assert.That(SceneNotes.OfAreaTriggers([enters], steps, 0).Count(), Is.EqualTo(notes));
    }

    [TestCase(6000, 1)]
    [TestCase(20000, 0, Description = "too late for an answer")]
    public void WhoIsHitByTheSameSpellHasItsOwnScene(long answersAt, int notes)
    {
        var trigger = new SceneTrigger { Kind = SceneTriggerKind.UseItem, Id = Spell, HitsMainActor = true, TimeMs = 0, Description = "" };
        List<SceneStep> steps = [new() { Kind = SceneStepKind.Talk, Entry = 7, Actor = "a", Time = 0 }, new() { Kind = SceneStepKind.Talk, Entry = 8, Actor = "b", Time = answersAt }];
        List<SniffEvent> events = [Cast(1, 0, "a"), Cast(2, 5000, "b")];
        Assert.That(SceneNotes.OfOwnStarts(events, steps, ["a", "b"], trigger, 0).Count(), Is.EqualTo(notes));
    }
}
