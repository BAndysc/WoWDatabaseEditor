using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.Common.CoreVersion;
using WDE.QueryGenerators.Base;
using WDE.QueryGenerators.Models;
using WDE.SqlQueryGenerator;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class NewSpawnPathsTests
{
    private const uint Entry = 5;
    private const float Yards = 40;

    /// <summary>Walks along the x axis, from one end to the other as often as it is told.</summary>
    private static SeenPlace Walker(int ways, int firstPacket = 0, float startsAt = 0)
    {
        var track = new MovementTrack();
        track.Points.Add(new TrackPoint(new Vector3(startsAt, 0, 0)));
        for (int i = 0; i < ways; ++i)
            track.Points.Add(new TrackPoint(new Vector3(i % 2 == 0 ? Yards : 0, 0, 0), i == ways - 1 ? null : 5000));
        track.MoveSeconds = track.Length / 2.5f;
        var unit = new SniffedObject
        {
            Guid = new UniversalGuid { Entry = Entry, Type = UniversalHighGuid.Creature }, GuidString = firstPacket.ToString(), Map = 0, Moves = ways,
            Sightings = { new Sighting(0, new SniffObjectInfo { FirstPacket = firstPacket, LastPacket = firstPacket + 10, FirstPosition = [startsAt, 0, 0] }) }, Tracks = { track }
        };
        return new SeenPlace(new Vector3(startsAt, 0, 0), [unit]);
    }

    private static NewSpawnPaths Paths(params SeenPlace[] places)
    {
        List<SniffedObject> creatures = [.. places.SelectMany(p => p.Units)];
        return new NewSpawnPaths(new SniffExtractionContext
        {
            Sniffs = [], Creatures = creatures, GameObjects = [], UnknownEntries = [], CreatureSpawns = new Dictionary<uint, IReadOnlyList<ICreature>> { [Entry] = [] }, GameObjectSpawns = new GameObjectSpawns(), Addons = new CreatureAddons(Substitute.For<IDatabaseProvider>(), true),
            OtherScripts = CreatureScriptUses.None, Spells = Substitute.For<IDbcSpellService>(), CoreMajorVersion = 0, WanderDistances = new SeenWanderDistances(creatures)
        }, PatrolPathWriterTests.Writer(WaypointColumns.None));
    }

    [TestCase(5, true)]
    [TestCase(1, false, Description = "nobody saw where it goes after that")]
    public void OnlyAWholePathIsAdded(int ways, bool isAdded)
    {
        var place = Walker(ways);
        Assert.That(Paths(place).Of(place, null)?.Path.Shape, Is.EqualTo(isAdded ? PatrolShape.BackAndForth : (PatrolShape?)null));
    }

    [Test]
    public void ThePathIsOfTheEntryWhenThereIsNoOther()
    {
        SeenPlace first = Walker(5), second = Walker(5, startsAt: 20);
        Assert.That(Paths(first).Of(first, null)!.IsOnlyOne, Is.True);
        Assert.That(Paths(first, second).Of(first, null)!.IsOnlyOne, Is.False);
    }

    [TestCase(100, true)]
    [TestCase(5, false, Description = "both were there at the same time")]
    public void WhoStandsOnThePathLaterIsTheSame(int firstPacket, bool isSame)
    {
        SeenPlace first = Walker(5), second = Walker(1, firstPacket, 20);
        var paths = Paths(first, second);
        paths.Of(first, null);
        Assert.That(paths.SameWalker(second), Is.EqualTo(isSame ? first : null));
    }
}
