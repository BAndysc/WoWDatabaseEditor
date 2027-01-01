using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.Common.DBC;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Processing.Processors;
using WDE.PacketViewer.Processing.Processors.Utils;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class ScriptTimesTests
{
    private const uint Entry = 7;
    private const int Minute = 60_000;

    /// <summary>Says the lines of the scene after the pauses of a list, after other ones when there is a draft.</summary>
    private sealed class Script(int[] pauses, int[] corrected) : ISniffSceneReader
    {
        public Task<IReadOnlyList<ScriptedScene>> Read(SceneScripts scripts, SceneContent content)
        {
            var scene = new ScriptedScene { Name = "TimedActionList 700", Origin = ScriptOrigin.Database };
            var time = 0;
            foreach (var (row, pause) in (scripts.Drafts.All.Count > 0 ? corrected : pauses).Index())
                scene.Steps.Add(new ScriptedStep { Place = new ScriptRow(scene.Name, row), Kind = SceneStepKind.Talk, Entry = Entry, Time = new TimeRange(time += pause, time), Texts = [$"{row}"] });
            return Task.FromResult<IReadOnlyList<ScriptedScene>>([scene]);
        }
    }

    private static async Task<WrongTimes?> Find(int[] script, int[] corrected, params int[][] plays)
    {
        var sniff = new SniffEventCollector(Substitute.For<IWaypointProcessor>(), Substitute.For<IChatEmoteSoundProcessor>(), Substitute.For<IRandomMovementDetector>(),
            Substitute.For<IDespawnDetector>(), Substitute.For<ISpellCastProcessor>(), Substitute.For<IAuraSlotTracker>(), Substitute.For<IUpdateObjectFollower>(),
            Substitute.For<IPlayerGuidFollower>(), Substitute.For<IUnitPositionFollower>(), Substitute.For<IMapAreaStore>());
        sniff.Objects[new UniversalGuid { Entry = Entry }] = new SniffObjectInfo { Guid = "a", Entry = Entry, ObjectType = UniversalHighGuid.Creature };
        var seen = new List<SeenScene>();
        foreach (var (play, pauses) in plays.Index())
        {
            var time = play * Minute;
            List<SniffEvent> lines = [.. pauses.Select((pause, i) => new SniffEvent { Packet = (time += pause) + 1, TimeMs = time, Type = SniffEventType.Chat, Guid = "a", Entry = Entry, ObjectType = UniversalHighGuid.Creature, Text = $"{i}" })];
            sniff.Events.AddRange(lines);
            seen.Add(new SeenScene { Sniff = 0, Lines = lines, FromPacket = lines[0].Packet, ToPacket = lines[^1].Packet, StartMs = lines[0].TimeMs });
        }
        var composer = Substitute.For<ISniffScriptComposer>();
        composer.WithWaits(Arg.Any<SeenList>()).Returns(new CorrectedList("TimedActionList 700", new SniffScriptDraft { Tool = "tool", Arguments = new JsonObject() }, [new CorrectedWait(1, default, default)], []));
        var spells = Substitute.For<IDbcSpellService>();
        var reader = new Script(script, corrected);
        return await new ScriptTimes(Substitute.For<IDatabaseProvider>(), spells, reader, null, new WaitCorrector(composer, reader, null, new Lazy<IDbcSpellService>(spells)), null).Find([sniff], seen);
    }

    private static readonly int[] Fast = [0, 1000, 1000, 1000], Seen = [0, 6000, 5000, 7000], Other = [0, 1000, 1000, 1100];

    [Test]
    public async Task TheScriptHasOtherPauses()
    {
        var found = await Find(Fast, Seen, Seen);
        Assert.That((found?.Corrected, found?.Changes.Count), Is.EqualTo((100, 1)));
        Assert.That(found!.Value.Score, Is.LessThan(100));
    }

    [Test]
    public async Task TheRightScriptIsLeftAlone() => Assert.That(await Find(Seen, Seen, Seen), Is.Null);

    [Test]
    public async Task AnotherPlayHasToAgree()
    {
        Assert.That(await Find(Fast, Seen, Seen, Seen), Is.Not.Null);
        Assert.That(await Find(Fast, Seen, Seen, Other), Is.Null, "the pauses are other ones each time");
    }

    [Test]
    public async Task WhatStaysWrongIsNotOnlyLate() => Assert.That(await Find(Fast, [0, 6000, 20000, 30000], Seen), Is.Null);
}
