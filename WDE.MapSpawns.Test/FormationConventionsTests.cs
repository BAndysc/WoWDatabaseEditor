using System;
using System.Collections.Generic;
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using Prism.Events;
using WDE.Common.Database;
using WDE.Common.Tasks;
using WDE.Common.Utils;
using WDE.MapSpawns.Models;
using WDE.MapSpawns.Models.Formations;
using WDE.MapSpawns.ViewModels;
using WDE.QueryGenerators.Base;
using WDE.QueryGenerators.Generators;
using WDE.SqlQueryGenerator;

namespace WDE.MapSpawns.Test;

public class FormationConventionsTests
{
    private static ICreatureFormationConventions Of(bool isTrinity) => isTrinity ? new TrinityFormationConventions() : new AzerothFormationConventions();

    [TestCase(true, 0)]
    [TestCase(false, 180)]
    public void BehindTheLeader(bool isTrinity, float angle) => Assert.That(Of(isTrinity).ToTable(MathF.PI), Is.EqualTo(angle).Within(0.01f));

    [TestCase(true)]
    [TestCase(false)]
    public void TheSameAngleComesBack(bool isTrinity)
    {
        var conventions = Of(isTrinity);
        Assert.That(MathF.Cos(conventions.FromTable(conventions.ToTable(1.2f))), Is.EqualTo(MathF.Cos(1.2f)).Within(0.001f));
    }

    [Test]
    public void TheLeaderHasARowToo()
    {
        IReadOnlyCollection<ICreatureFormation>? saved = null;
        var sql = Substitute.For<IQueryGenerator<ICreatureFormation>>();
        sql.TryDelete(Arg.Any<ICreatureFormation>()).Returns(Queries.Raw(DataDatabaseType.World, "-"));
        sql.TryBulkInsert(Arg.Do<IReadOnlyCollection<ICreatureFormation>>(rows => saved = rows)).Returns((IQuery?)null);
        var container = Substitute.For<ISpawnsContainer>();
        container.Spawns.Returns(new FlatTreeList<SpawnEntry, SpawnInstance>(new List<SpawnEntry>()));
        var service = new FormationEditorService(container, Substitute.For<ISpawnSelectionService>(), Substitute.For<IDatabaseProvider>(), Substitute.For<IMySqlExecutor>(),
            Substitute.For<IMainThread>(), Substitute.For<IEventAggregator>(), sql, [new TrinityFormationConventions()]);
        service.LoadedFormations.Add(new EditableFormation(1, 2, 3, 0, 515, 0, 0, dirty: true));

        service.BuildSaveQuery();
        Assert.That(saved!.Select(r => (r.LeaderGuid, r.MemberGuid, r.GroupAi)), Is.EqualTo(new[] { (1u, 1u, 515u), (1u, 2u, 515u) }));
    }
}
