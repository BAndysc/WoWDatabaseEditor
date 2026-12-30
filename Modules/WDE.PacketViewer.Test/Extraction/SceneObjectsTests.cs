using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.Common.Services.Mcp;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class SceneObjectsTests
{
    private const uint Main = 7, Cask = 190643, Spell = 50;
    private const string Actor = "a", Object = "cask";
    private const long StartMs = 1000, AppearsMs = 3500;

    private IDbcSpellService spells = null!;
    private IDatabaseProvider database = null!;
    private Dictionary<string, SniffObjectInfo> objects = null!;
    private List<SniffEvent> events = null!;

    [SetUp]
    public void Create()
    {
        spells = Substitute.For<IDbcSpellService>();
        database = Substitute.For<IDatabaseProvider>();
        Spawns();
        objects = new Dictionary<string, SniffObjectInfo> { [Actor] = new() { Guid = Actor, Entry = Main, Map = 0, FirstPosition = [0, 0, 0] } };
        events = [];
        Appear(Object, 10, AppearsMs);
    }

    private void Appear(string guid, float distance, long time)
    {
        objects[guid] = new SniffObjectInfo { Guid = guid, Entry = Cask, Map = 0, FirstPosition = [distance, 0, 0], FirstOrientation = 2 };
        events.Add(new SniffEvent { Type = SniffEventType.Spawn, Packet = 5, TimeMs = time, Guid = guid, Entry = Cask, ObjectType = UniversalHighGuid.GameObject });
    }

    private void Spawns(params (uint Guid, float X, int SpawnTimeSecs)[] spawns)
    {
        var rows = spawns.Select(spawn =>
        {
            var row = Substitute.For<IGameObject>();
            row.Guid.Returns(spawn.Guid);
            row.X.Returns(spawn.X);
            row.WaitsForScript.Returns(spawn.SpawnTimeSecs < 0);
            return row;
        }).ToList();
        database.GetGameObjectsByEntryAsync(Cask).Returns(rows);
    }

    private async Task<List<SceneStep>> Steps()
    {
        var steps = new List<SceneStep> { new() { Kind = SceneStepKind.Talk, Entry = Main, Actor = Actor, Time = 0 }, new() { Kind = SceneStepKind.Emote, Entry = Main, Actor = Actor, Time = 4000 } };
        await new SceneObjects(events, objects, spells, database).Add(steps, [Actor], StartMs, 10);
        return steps.Where(s => s.Kind == SceneStepKind.SummonObject).ToList();
    }

    /// <summary>It can have walked away from where it was seen first, and the object can have other spawns.</summary>
    [TestCase(Actor, 1)]
    [TestCase("other", 0)]
    public async Task AnObjectOfAnActorIsItsStepWhereverItIs(string owner, int expected)
    {
        events.Clear();
        Appear(Object, 500, AppearsMs);
        objects[Object].SummonedBy = owner;
        Spawns((1, 500, 60));

        Assert.That((await Steps()).Select(s => s.Actor), Is.EqualTo(Enumerable.Repeat(Actor, expected)));
    }

    private void Creates(uint spell)
    {
        spells.Exists(spell).Returns(true);
        spells.GetSpellEffectsCount(spell).Returns(1);
        spells.GetSpellEffectType(spell, 0).Returns(SpellEffectType.SummonObjectWild);
        spells.GetSpellEffectMiscValueA(spell, 0).Returns(Cask);
    }

    [Test]
    public async Task ASpawnWhichWaitsIsRespawned()
    {
        Spawns((100, 10.5f, -180), (101, 500, 300));
        events.Add(new SniffEvent { Type = SniffEventType.Despawn, Packet = 90, TimeMs = AppearsMs + 60200, Guid = Object, Entry = Cask, ObjectType = UniversalHighGuid.GameObject });
        var step = (await Steps()).Single();
        Assert.That((step.Id, step.Time, step.ObjectSpawn, step.StaysMs), Is.EqualTo((Cask, AppearsMs - StartMs, (uint?)100u, (int?)60000)));
    }

    [Test]
    public async Task WhatTheDatabaseNeverSpawnsIsSummoned() => Assert.That((await Steps()).Single().ObjectSpawn, Is.Null);

    [TestCase(10.5f)]
    [TestCase(500f, Description = "the database can lack the spawn here")]
    public async Task TheServerRespawnsTheUsualOnes(float x)
    {
        Spawns((100, x, 300));
        Assert.That(await Steps(), Is.Empty);
    }

    [TestCase(GameobjectType.Generic, 1)]
    [TestCase(GameobjectType.Chest, 0, Description = "somebody took it before")]
    public async Task ADecorationNeverRespawns(GameobjectType type, int steps)
    {
        Spawns((100, 500, 300));
        var template = Substitute.For<IGameObjectTemplate>();
        template.Type.Returns(type);
        database.GetGameObjectTemplate(Cask).Returns(template);
        Assert.That(await Steps(), Has.Count.EqualTo(steps));
    }

    [Test]
    public async Task ASpellOfTheSceneMakesTheObjectOnItsOwn()
    {
        Creates(Spell);
        events.Insert(0, new SniffEvent { Type = SniffEventType.SpellCast, Packet = 4, TimeMs = AppearsMs - 500, Guid = Actor, Entry = Main, Spell = Spell });
        Assert.That(await Steps(), Is.Empty);
    }

    [Test]
    public async Task FarAwayIsAnotherScene()
    {
        objects[Object].FirstPosition = [90, 0, 0];
        Assert.That(await Steps(), Is.Empty);
    }

    [TestCase(10f, 1)]
    [TestCase(90f, 0, Description = "far away")]
    public void AnObjectWhichDisappearsIsTold(float distance, int notes)
    {
        objects[Object].FirstPosition = [distance, 0, 0];
        events = [new SniffEvent { Packet = 5, TimeMs = 1500, Type = SniffEventType.Despawn, Guid = Object, Entry = Cask, ObjectType = UniversalHighGuid.GameObject }];
        Assert.That(new SceneObjects(events, objects, spells, database).NotesOf([], [Actor], 1, 10, StartMs).Count(), Is.EqualTo(notes));
    }

    // ---- drafts ------------------------------------------------------------------------------------

    private static SceneStep CaskOf(uint? spawn, long time = 1000) => new()
    {
        Kind = SceneStepKind.SummonObject, Entry = Main, Actor = Actor, Time = time, Id = Cask, ObjectSpawn = spawn, StaysMs = 60000, Position = [1, 2, 3], Orientation = 2, TargetsSelf = true, ToTarget = 10
    };

    private static string Json(IReadOnlyList<SniffScriptDraft> drafts) => string.Join("\n", drafts.Select(d => JsonSerializer.Serialize(d.Arguments)));

    private static async Task<string> Mangos(List<string> notes, params SceneStep[] steps) => Json(await new MangosScriptDraftWriter(DispatchProxy.Create<IDatabaseProvider, SmartScriptDraftWriterTests.EmptyDatabase>(),
        DispatchProxy.Create<IMySqlExecutor, MangosScriptDraftWriterTests.NoRows>(), new NoMcpToolCaller()).Scene(Main, steps, null, null, notes));

    [Test]
    public async Task MangosRespawnsTheClosestOne()
    {
        var json = await Mangos([], CaskOf(100));
        Assert.That(json, Does.Contain("\"Command\":9").And.Contain($"\"Entry\":{Cask}").And.Contain("\"IsGameObject\":true").And.Contain("{\"Name\":\"Despawn delay\",\"Value\":60}").And.Not.Contain("\"Value\":100"));
    }

    [Test]
    public async Task SeveralObjectsHaveTheirGuids()
    {
        var json = await Mangos([], CaskOf(100), CaskOf(101));
        Assert.That(json, Does.Contain("{\"Name\":\"Gameobject\",\"Value\":100}").And.Contain("{\"Name\":\"Gameobject\",\"Value\":101}"));
    }

    [Test]
    public async Task MangosNeedsASpawn()
    {
        var notes = new List<string>();
        Assert.That(await Mangos(notes, CaskOf(null)), Does.Not.Contain("\"Command\":9"));
        Assert.That(notes, Has.Some.Contains("-60"));
    }

    [TestCase(100u, "\"Id\":70")]
    [TestCase(null, "\"Id\":50")]
    public async Task SmartScriptsSummonWhatHasNoSpawn(uint? spawn, string expected)
    {
        var writer = new SmartScriptDraftWriter(DispatchProxy.Create<IDatabaseProvider, PathStopTests.NoScripts>(), new NoMcpToolCaller(), new WrathSmartScriptDialect());
        Assert.That(Json(await writer.Scene(Main, [CaskOf(spawn)], null, null, [])), Does.Contain(expected));
    }
}
