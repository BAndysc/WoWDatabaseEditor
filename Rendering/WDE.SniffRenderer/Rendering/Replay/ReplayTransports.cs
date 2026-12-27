using TheMaths;
using WDE.Common.Database;
using WDE.MapRenderer.Managers;
using WDE.MapRenderer.Managers.Transports;
using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

/// <summary>Finds where the ships and the zeppelins of a sniff are. The server never says it: it tells how far on
/// its path a transport is, and the client knows the path.</summary>
public static class ReplayTransports
{
    // a transport goes straight between two of these
    private const long StepMs = 200;
    private const int DataPath = 0, DataSpeed = 1, DataAcceleration = 2;

    public static void Place(SniffReplay replay, DbcManager dbcManager, ICachedDatabaseProvider databaseProvider)
    {
        if (replay.TransportsPlaced)
            return;
        replay.TransportsPlaced = true;

        Dictionary<(int, float, float), TransportPath>? paths = null;
        foreach (var (guid, obj) in replay.AllObjects)
        {
            if (guid.Type != UniversalHighGuid.Transport || !obj.FollowsPath || obj.PathTimes.Count == 0)
                continue;
            uint entry = obj.Entry != 0 ? obj.Entry : guid.Entry;
            if (!TryGetPath(replay, databaseProvider, entry, out int pathId, out float speed, out float acceleration))
                continue;
            paths ??= new();
            if (!paths.TryGetValue((pathId, speed, acceleration), out var path))
                paths[(pathId, speed, acceleration)] = path = new TransportPath(dbcManager.TaxiPathNodeStore.GetPath(pathId), speed, acceleration);
            if (path.IsValid)
                Place(replay, obj, path);
        }
    }

    // what the database knows of the gameobject, or what the server told of it in the sniff
    private static bool TryGetPath(SniffReplay replay, ICachedDatabaseProvider databaseProvider, uint entry, out int pathId, out float speed, out float acceleration)
    {
        pathId = 0;
        speed = acceleration = 0;
        if (databaseProvider.GetCachedGameObjectTemplate(entry) is { Type: GameobjectType.MapObjTransport, DataCount: > DataAcceleration } template)
        {
            pathId = (int)template[DataPath];
            speed = template[DataSpeed];
            acceleration = template[DataAcceleration];
        }
        else if (replay.GameObjectData.TryGetValue(entry, out var told) && told.Type == (uint)GameobjectType.MapObjTransport && told.Data.Length > DataAcceleration)
        {
            pathId = told.Data[DataPath];
            speed = told.Data[DataSpeed];
            acceleration = told.Data[DataAcceleration];
        }
        return pathId > 0 && speed > 0;
    }

    private static void Place(SniffReplay replay, SniffObject obj, TransportPath path)
    {
        for (int i = 0; i < obj.Exists.Count; ++i)
        {
            var (from, exists) = obj.Exists.GetEntry(i);
            if (!exists)
                continue;
            long to = i + 1 < obj.Exists.Count ? obj.Exists.GetEntry(i + 1).Time : replay.MaxMilliseconds;
            // where it was the last time it was seen says nothing of where it shows up
            bool apart = true;
            for (long time = from; time < to; time += StepMs)
                apart = !PlaceAt(replay, obj, path, time, apart);
            PlaceAt(replay, obj, path, Math.Max(from, to - 1), apart);
        }
    }

    /// <returns>false when the transport is not on the map of the replay at the time</returns>
    private static bool PlaceAt(SniffReplay replay, SniffObject obj, TransportPath path, long time, bool apart)
    {
        // before the first word of the server its clock runs back
        var (since, told) = obj.PathTimes.GetEntry(Math.Max(0, obj.PathTimes.GetIndexAt(time)));
        if (told.Period == 0)
            return false;
        double pathTime = told.PathTime + (time - since);
        if (pathTime < 0)
            pathTime += told.Period * Math.Ceiling(-pathTime / told.Period);
        if (!path.TryGetPlace(pathTime, told.Period, out int map, out var position, out float orientation))
            return false;
        // it is on its way on another map: the server takes it out of sight soon
        if (replay.HasMapInfo && replay.MapId.GetValueAt(time) != map)
            return false;
        if (apart)
            obj.BreakPlacement(time);
        obj.Position.Add(time, position);
        // a transport is turned with its back to where it goes: its models are made that way
        obj.Orientation.Add(time, orientation + MathF.PI);
        return true;
    }
}
