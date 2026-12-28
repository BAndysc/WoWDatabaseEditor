using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.PacketViewer.Extraction.GameEvents;

/// <summary>Puts new spawns into the game events.</summary>
[AutoRegister]
[SingleInstance]
public class SpawnEventWriter(IQueryGenerator<IGameEventCreature> creatures, IQueryGenerator<IGameEventGameObject> gameObjects)
{
    public void Write(IMultiQuery query, IReadOnlyList<short> events, uint guid, bool isGameObject)
    {
        if (events.Count == 0)
            return;
        query.Add(isGameObject
            ? gameObjects.TryBulkReplace(events.Select(id => (IGameEventGameObject)new AbstractGameEventGameObject { Event = id, Guid = guid }).ToList())
            : creatures.TryBulkReplace(events.Select(id => (IGameEventCreature)new AbstractGameEventCreature { Event = id, Guid = guid }).ToList()));
    }
}
