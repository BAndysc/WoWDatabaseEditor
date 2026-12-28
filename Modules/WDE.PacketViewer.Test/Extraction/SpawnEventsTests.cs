using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.GameEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class SpawnEventsTests
{
    private const short Midsummer = 1, WinterVeil = 2;

    private static SpawnEvents Create(params (uint guid, short id)[] creatures)
    {
        var midsummer = Substitute.For<IGameEvent>();
        midsummer.Entry.Returns((ushort)Midsummer);
        midsummer.Description.Returns("Midsummer");
        return new SpawnEvents(System.Array.ConvertAll(creatures, c => new AbstractGameEventCreature { Guid = c.guid, Event = c.id }), [], [midsummer]);
    }

    [Test]
    public void MostOfThemDecide()
    {
        var events = Create((1, Midsummer), (2, Midsummer), (3, WinterVeil));
        Assert.That(events.UsualOf(false, [1, 2, 3]), Is.EqualTo(new[] { Midsummer }));
        Assert.That(events.UsualOf(false, [1, 2, 4, 5]), Is.Empty, "the half is not most of them");
        Assert.That(events.UsualOf(true, [1, 2, 3]), Is.Empty, "the guids of objects are others");
        Assert.That(events.UsualOf(false, []), Is.Empty);
    }

    [Test]
    public void OneCanBeThereInSeveral() =>
        Assert.That(Create((1, WinterVeil), (1, Midsummer), (2, Midsummer), (2, WinterVeil)).UsualOf(false, [1, 2]), Is.EqualTo(new[] { Midsummer, WinterVeil }));

    [Test]
    public void TheNoteNamesTheEvents()
    {
        var events = Create();
        Assert.That(events.Describe([Midsummer]), Is.EqualTo("Like most other spawns of the entry it is only there during Midsummer (1)"));
        Assert.That(events.Describe([-WinterVeil, Midsummer]),
            Is.EqualTo("Like most other spawns of the entry it is away during the event 2 and only there during Midsummer (1)"));
    }
}
