using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.Common.DBC;
using WDE.Common.DBC.Structs;
using WDE.PacketViewer.Extraction.Combat;

namespace WDE.PacketViewer.Test.Extraction;

public class FightStartsTests
{
    private const uint Trainee = 1, Dummy = 2, Enemy = 3, OfUnknownFaction = 4;
    private const ushort Orcs = 10, Neutral = 11, Humans = 12;

    private static ICreatureTemplate Creature(uint entry, uint faction, GameDefines.UnitFlags flags = 0)
    {
        var template = Substitute.For<ICreatureTemplate>();
        template.Entry.Returns(entry);
        template.FactionTemplate.Returns(faction);
        template.UnitFlags.Returns(flags);
        return template;
    }

    private static FactionTemplate Faction(ushort faction, params ushort[] enemies) => new() { TemplateId = faction, Faction = faction, Friends = [], Enemies = enemies };

    [TestCase(true, new[] { Dummy }, true)]
    [TestCase(false, new[] { Dummy }, false, Description = "a player can attack it")]
    [TestCase(true, new[] { Dummy, Enemy }, false, Description = "the enemy attacks it")]
    [TestCase(true, new[] { OfUnknownFaction }, false)]
    [TestCase(true, new[] { Trainee }, false, Description = "it only helps the others")]
    [TestCase(true, new uint[0], false)]
    public void NothingStartsTheFightWithADummy(bool isImmune, uint[] opponents, bool isTold)
    {
        var factions = Substitute.For<IFactionTemplateStore>();
        factions.GetFactionTemplate(Arg.Any<uint>()).Returns((FactionTemplate?)null);
        factions.GetFactionTemplate(Orcs).Returns(Faction(Orcs));
        factions.GetFactionTemplate(Neutral).Returns(Faction(Neutral));
        factions.GetFactionTemplate(Humans).Returns(Faction(Humans, Orcs));
        var trainee = Creature(Trainee, Orcs, isImmune ? GameDefines.UnitFlags.ImmuneToPc : 0);
        ICreatureTemplate[] others = [Creature(Dummy, Neutral), Creature(Enemy, Humans), Creature(OfUnknownFaction, 99)];
        var database = Substitute.For<ICachedDatabaseProvider>();
        foreach (var other in others)
        {
            var entry = other.Entry;
            database.GetCachedCreatureTemplate(entry).Returns(other);
        }
        Assert.That(new FightStarts(factions, database).NoteOf(trainee, opponents) != null, Is.EqualTo(isTold));
    }
}
