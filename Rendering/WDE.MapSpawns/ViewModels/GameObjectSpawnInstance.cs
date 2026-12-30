using WDE.Common.Database;
using WDE.Common.Utils;
using WDE.MapRenderer.Managers.Entities;
using WDE.MapRenderer.StaticData;
using WDE.MapSpawns.Models;

namespace WDE.MapSpawns.ViewModels;

public class GameObjectSpawnInstance : SpawnInstance
{
    public IGameObjectTemplate GameObjectTemplate { get; }
    private readonly IGameObject data;
    public IGameObject Data => data;
    public override uint Guid => data.Guid;
    public override uint Entry => data.Entry;
    public override Vector3 Position => new Vector3(data.X, data.Y, data.Z);
    public float Orientation => data.Orientation;
    // Not a unit quaternion (cmangos tbc stores 0, 0, 0, 0 for many spawns): the cores then rotate by the orientation
    // around the up axis - taken as is, the model was squashed to a flat black shape.
    public Quaternion Rotation
    {
        get
        {
            var q = new Quaternion(data.Rotation0, data.Rotation1, data.Rotation2, data.Rotation3);
            if (Math.Abs(q.LengthSquared() - 1) < 0.01f)
                return q;
            var half = data.Orientation / 2;
            return new Quaternion(0, 0, MathF.Sin(half), MathF.Cos(half));
        }
    }
    public override (int, int) Chunk => new Vector3(data.X, data.Y, data.Z).WoWPositionToChunk();
    public sealed override string Header { get; protected set; }
    public override WorldObjectInstance? WorldObject => GameObject;
    public GameObjectInstance? GameObject { get; set; }
    /// <summary>See <see cref="GameObjectStates"/></summary>
    public int State { get; init; } = GameObjectStates.Ready;
    public List<IGameEventGameObject>? GameEvents { get; set; }

    public GameObjectSpawnInstance(IGameObject data, IGameObjectTemplate gameObjectTemplate)
    {
        GameObjectTemplate = gameObjectTemplate;
        this.data = data;
        Header = data.Guid.ToString();
        UpdatePhase();
    }

    protected override (uint? mask, SmallReadOnlyList<int>? ids, int? group) StoredPhase => (data.PhaseMask, data.PhaseId, data.PhaseGroup);

    public override bool IsVisibleInEvents(IGameEventService eventService)
    {
        if (GameEvents == null || GameEvents.Count == 0)
            return true;

        foreach (var @event in GameEvents)
        {
            if (@event.Mode == GameEventSpawnMode.SpawnOnEvent)
            {
                if (eventService.IsEventActive(@event.ActualEventEntry))
                    return true;
            }
            else if (@event.Mode == GameEventSpawnMode.RemoveOnEvent)
            {
                if (eventService.IsEventActive(@event.ActualEventEntry))
                    return false;
            }
        }

        return GameEvents[0].Mode != GameEventSpawnMode.SpawnOnEvent;
    }
    
    public override void Dispose()
    {
        WorldObject?.Dispose();
        GameObject = null;
    }
    
    public override string ToString() => Header;
}