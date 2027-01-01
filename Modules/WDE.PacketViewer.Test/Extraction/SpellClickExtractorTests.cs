using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.Common.Parameters;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Processing.Processors;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class SpellClickExtractorTests
{
    private const uint Clucker = 38111, Fireworks = 71170;

    /// <summary>Without any objects.</summary>
    internal static SniffExtractionContext ContextOf(SniffEventCollector sniff) => new()
    {
        Sniffs = [sniff], Creatures = [], GameObjects = [], UnknownEntries = [], CreatureSpawns = new Dictionary<uint, IReadOnlyList<ICreature>>(), GameObjectSpawns = new GameObjectSpawns(), Addons = new CreatureAddons(Substitute.For<IDatabaseProvider>(), true),
        OtherScripts = CreatureScriptUses.None, Spells = Substitute.For<IDbcSpellService>(), CoreMajorVersion = 0, WanderDistances = new SeenWanderDistances([])
    };

    [TestCase(false, 0u, "npc_spellclick_spells")]
    [TestCase(true, 0u, "npc flag")]
    [TestCase(true, 628u, null, Description = "a vehicle gets the flag by itself")]
    public async Task AScriptNeedsAClickWhichCanHappen(bool hasSpell, uint vehicle, string? missing)
    {
        var database = Substitute.For<ICachedDatabaseProvider>();
        database.GetCachedCreatureTemplate(Clucker).Returns(new AbstractCreatureTemplate { Entry = Clucker, Name = "Clucker", VehicleId = vehicle });
        var clicks = Substitute.For<ISpellClickProvider>();
        clicks.GetSpells(Clucker).Returns(hasSpell ? [(Fireworks, NpcSpellClickFlags.CasterClicker)] : []);
        Assert.That(await new ClickCheck(database, [clicks]).WhatIsMissing(Clucker), missing == null ? Is.Null : Does.Contain(missing));
    }

    [TestCase(default(GameDefines.NpcFlags), 0u, true, true)]
    [TestCase(GameDefines.NpcFlags.SpellClick, 0u, true, false, Description = "it can be clicked")]
    [TestCase(default(GameDefines.NpcFlags), 628u, true, false, Description = "a vehicle gets the flag by itself")]
    [TestCase(default(GameDefines.NpcFlags), 0u, false, false, Description = "the core gives the flag to all which have a spell")]
    public async Task WhoLacksTheFlagCannotBeClicked(GameDefines.NpcFlags flags, uint vehicle, bool needsFlag, bool isTold)
    {
        var database = Substitute.For<ICachedDatabaseProvider>();
        database.GetCachedCreatureTemplate(Clucker).Returns(new AbstractCreatureTemplate { Entry = Clucker, Name = "Clucker", NpcFlags = flags, VehicleId = vehicle });
        var query = Substitute.For<IQuery>();
        var clicks = Substitute.For<ISpellClickProvider>();
        clicks.GetSpells(Clucker).Returns([(Fireworks, NpcSpellClickFlags.CasterClicker)]);
        clicks.LetClick(Clucker, Arg.Any<string>()).Returns(needsFlag ? query : null);
        var player = Substitute.For<IPlayerGuidFollower>();
        player.PlayerGuid.Returns(new UniversalGuid { Type = UniversalHighGuid.Player, KindCase = UniversalGuid.KindOneofCase.Guid64, Guid64 = new UniversalGuid64 { Low = 1 } });
        var sniff = SceneDoubtsTests.NewSniff(player);
        sniff.Events.Add(new SniffEvent { Type = SniffEventType.PlayerSpellClick, Entry = Clucker, Guid = "clucker", ObjectType = UniversalHighGuid.Creature, Packet = 1 });
        List<SniffCandidate> found = [];
        await new SpellClickExtractor(database, Substitute.For<IParameterFactory>(), [clicks]).Extract(ContextOf(sniff), found, default);
        Assert.That(found.Select(c => c.Title), Is.EqualTo(isTold ? ["Clucker (38111) can't be clicked: its template lacks the npc flag"] : Array.Empty<string>()));
        if (isTold)
            Assert.That(await found[0].CreateQuery!(false), Is.EqualTo(query));
    }
}
