using System.Linq;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;

namespace WDE.PacketViewer.Test.Extraction;

public class SpawnChoiceTests
{
    private const uint Adept = 8546, Shadowmage = 8550;

    private static ICreature Spawn(uint guid, uint entry)
    {
        var spawn = Substitute.For<ICreature>();
        spawn.Guid.Returns(guid);
        spawn.Entry.Returns(entry);
        return spawn;
    }

    [Test]
    public async Task ASpawnBelongsToEachOfItsCreatures()
    {
        var both = Spawn(1, 0);
        var onlyAdept = Spawn(2, Adept);
        var database = Substitute.For<IDatabaseProvider>();
        database.GetCreaturesByEntryAsync(Adept).Returns([onlyAdept]);
        database.GetCreaturesByEntryAsync(Shadowmage).Returns([]);
        database.GetCreatureSpawnChoicesAsync().Returns([new SpawnChoice<ICreature>(both, Adept), new SpawnChoice<ICreature>(both, Shadowmage)]);

        Assert.That((await database.GetSpawnsOfCreatureAsync(Adept)).Select(s => (s.Guid, s.Entry)), Is.EqualTo(new[] { (2u, Adept), (1u, Adept) }));
        Assert.That((await database.GetSpawnsOfCreatureAsync(Shadowmage)).Select(s => (s.Guid, s.Entry)), Is.EqualTo(new[] { (1u, Shadowmage) }));
    }

    [Test]
    public void ASpawnWithAnEntryAndAChoiceIsThereOnce()
    {
        var spawn = Spawn(1, Adept);
        Assert.That(SpawnChoiceExtensions.WithChoices(Adept, [spawn], [new SpawnChoice<ICreature>(spawn, Adept)]), Has.Count.EqualTo(1));
    }
}
