using System.Collections.Generic;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.CoreVersion;
using WDE.Common.Database;
using WDE.QueryGenerators.Base;

namespace WDE.MapSpawns.Test;

public class CreaturePathIdsTests
{
    private static ICreaturePathAttachmentProvider Attachment(WaypointTables table, uint count)
    {
        var attachment = Substitute.For<ICreaturePathAttachmentProvider>();
        attachment.PathTable.Returns(table);
        attachment.PathIdsOf(80).Returns(new PathIdRange(800, count));
        return attachment;
    }

    private static IDatabaseProvider DatabaseWith(params uint[] paths)
    {
        IReadOnlyList<IWaypointData> points = [Substitute.For<IWaypointData>()];
        var database = Substitute.For<IDatabaseProvider>();
        database.GetWaypointData(Arg.Any<uint>()).Returns(Task.FromResult<IReadOnlyList<IWaypointData>?>(null));
        foreach (var path in paths)
            database.GetWaypointData(path).Returns(Task.FromResult<IReadOnlyList<IWaypointData>?>(points));
        return database;
    }

    [Test]
    public async Task TheUsualIdWhenItIsFree() => Assert.That(await Attachment(WaypointTables.WaypointData, 10).FindPathId(DatabaseWith(), 80), Is.EqualTo(800));

    [Test]
    public async Task ThePathOfAnotherCreatureIsLeftAlone() => Assert.That(await Attachment(WaypointTables.WaypointData, 10).FindPathId(DatabaseWith(800, 801), 80), Is.EqualTo(802));

    [Test]
    public async Task APathWhichHasTheGuidAsItsIdHasNoOther() => Assert.That(await Attachment(WaypointTables.MangosCreatureMovement, 1).FindPathId(DatabaseWith(800), 80), Is.EqualTo(800));

    [Test]
    public void AllIdsAreUsed() => Assert.That(() => Attachment(WaypointTables.WaypointData, 2).FindPathId(DatabaseWith(800, 801), 80), Throws.InvalidOperationException);
}
