using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.MapRenderer.Managers.Entities;
using WDE.MapSpawns.Models;
using WDE.QueryGenerators.Base;

namespace WDE.MapSpawns.Test;

public class SpawnStatesTests
{
    private static readonly IGameObjectTemplate Door = new AbstractGameObjectTemplate { Entry = 200 };

    private static IGameObject Spawn(uint guid) => new PendingGameObjectData { Guid = guid, Entry = 200 };

    [Test]
    public async Task TheStateOfTheSpawnGoesBeforeTheOneOfTheTemplate()
    {
        var provider = Substitute.For<IGameObjectStateProvider>();
        provider.GetDefaultState(Door).Returns(GameObjectStates.Active);
        provider.GetStates().Returns([new GameObjectSpawnState(1, GameObjectStates.Destroyed)]);
        var states = await SpawnStates.Load(provider);
        Assert.That(states.Of(Spawn(1), Door), Is.EqualTo(GameObjectStates.Destroyed));
        Assert.That(states.Of(Spawn(2), Door), Is.EqualTo(GameObjectStates.Active));
    }

    [Test]
    public async Task WithoutAProviderAllAreClosed()
    {
        Assert.That((await SpawnStates.Load(null)).Of(Spawn(1), Door), Is.EqualTo(GameObjectStates.Ready));
    }
}
