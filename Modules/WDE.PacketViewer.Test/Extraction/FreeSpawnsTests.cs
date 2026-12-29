using NUnit.Framework;
using System.Numerics;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Pools;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class FreeSpawnsTests
{
    private const uint Near = 7, Far = 8;

    private static SniffedObject Unit(float x, int first, int last) => new()
    {
        Guid = default, GuidString = $"{x}:{first}", Map = 0,
        Sightings = { new Sighting(0, new SniffObjectInfo { FirstPacket = first, LastPacket = last, FirstPosition = [x, 0, 0] }) }
    };

    private static FreeSpawns With(PlacedSpawn[] spawns, params SniffedObject[] units)
    {
        var free = new FreeSpawns(_ => spawns, 60);
        free.Add(units);
        return free;
    }

    private static uint? Of(FreeSpawns free, SniffedObject unit) => free.Of(new SeenPlace(default, [unit]))?.Guid;

    private readonly PlacedSpawn[] one = [new(Near, 0, Vector3.Zero)];

    [Test]
    public void TwoAtOnceAreNotTheSameSpawn()
    {
        SniffedObject close = Unit(5, 0, 50), other = Unit(30, 10, 60);
        var free = With(one, other, close);
        Assert.That((Of(free, close), Of(free, other)), Is.EqualTo(((uint?)Near, (uint?)null)));
    }

    [Test]
    public void OneAfterTheOtherCanBe()
    {
        SniffedObject close = Unit(5, 0, 50), later = Unit(30, 60, 90);
        var free = With(one, close, later);
        Assert.That((Of(free, close), Of(free, later)), Is.EqualTo(((uint?)Near, (uint?)Near)));
    }

    [Test]
    public void TheOtherOneGetsTheNextSpawn()
    {
        SniffedObject close = Unit(5, 0, 50), other = Unit(10, 10, 60);
        var free = With([.. one, new PlacedSpawn(Far, 0, new Vector3(40, 0, 0))], other, close);
        Assert.That((Of(free, close), Of(free, other)), Is.EqualTo(((uint?)Near, (uint?)Far)));
    }

    [Test]
    public void FarAwayIsAnother()
    {
        var unit = Unit(70, 0, 50);
        Assert.That(Of(With(one, unit), unit), Is.Null);
    }
}
