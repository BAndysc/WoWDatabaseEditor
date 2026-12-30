using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

// The map, the time of day, phases, sounds and scenes.
public partial class SniffReplayBuilder
{
    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketInitWorldStates packet)
    {
        // the world states come after the first objects of the new map
        SetMap((long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds, packet.MapId, NewMapObjectsMs);
        return base.Process(in basePacket, in packet);
    }

    // how long before the word of a new map its first objects can come
    private const long NewMapObjectsMs = 10000;
    // when the player was created the last time: on every map anew
    private long lastPlayerCreate = long.MinValue;

    // newObjectsMs: objects which are not older than this are of the new map already
    private void SetMap(long time, int mapId, long newObjectsMs = 0)
    {
        if (reply.HasMapInfo && reply.MapId.LastValue == mapId)
            return;
        // On another map nothing of the old one is left: the client drops all it knew, the server doesn't say it
        if (reply.HasMapInfo)
        {
            // the first object of a new map is the player: what is older than that is of the old one
            long newSince = time - newObjectsMs;
            if (lastPlayerCreate > newSince && lastPlayerCreate <= time)
                newSince = lastPlayerCreate;
            foreach (var (guid, obj) in reply.AllObjects)
            {
                if (guid != reply.PlayerGuid && obj.Exists.LastValue && obj.Exists.LastTimestamp < newSince)
                {
                    EndRounds(obj, time);
                    obj.Exists.Add(time, false);
                }
            }
        }
        // the weather stays behind on the old map, unless the one of the new map was told already
        if (reply.Weather.LastTimestamp < time - WeatherToldAheadMs)
            reply.Weather.Add(time, default);
        reply.MapId.Add(time, mapId);
    }

    private const long WeatherToldAheadMs = 5000;

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketWeather packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        reply.Weather.Add(time, ((uint)Math.Max(packet.State, 0), packet.Intensity, packet.Abrupt));
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketLoginSetTimeSpeed packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        if (packet.GameTime.Seconds != 0)
            // the parser read the clock of the game as a local time and stored it as a universal one
            reply.DayTime.Add(time, (int)packet.GameTime.ToDateTime().ToLocalTime().TimeOfDay.TotalMinutes);
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketPhaseShift packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        List<uint> phases = new();
        foreach (var phase in packet.Phases.AsSpan())
            phases.Add(phase);
        phases.Sort();
        reply.Phases.Add(time, phases);
        List<uint> terrainSwaps = new();
        foreach (var map in packet.VisibleMaps.AsSpan())
            terrainSwaps.Add(map);
        reply.TerrainSwaps.Add(time, terrainSwaps);
        return base.Process(in basePacket, in packet);
    }

    private void AddWorldEvent(ref readonly PacketBase basePacket, SniffWorldEventKind kind, uint id, int value = 0, UniversalGuid source = default, string? text = null)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        reply.WorldEvents.AddEvent(time, new SniffWorldEvent(basePacket.Number, kind, id, value, source, text));
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketPlaySound packet)
    {
        AddWorldEvent(in basePacket, SniffWorldEventKind.Sound, packet.Sound, source: packet.Source);
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketPlayObjectSound packet)
    {
        AddWorldEvent(in basePacket, SniffWorldEventKind.Sound, packet.Sound, source: packet.Source);
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketPlayMusic packet)
    {
        AddWorldEvent(in basePacket, SniffWorldEventKind.Music, packet.Music);
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketClientAreaTrigger packet)
    {
        AddWorldEvent(in basePacket, packet.Enter ? SniffWorldEventKind.AreaTriggerEntered : SniffWorldEventKind.AreaTriggerLeft, packet.AreaTrigger);
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketUpdateWorldState packet)
    {
        AddWorldEvent(in basePacket, SniffWorldEventKind.WorldState, (uint)packet.WorldState.Id, packet.WorldState.Value);
        return base.Process(in basePacket, in packet);
    }

    // the scenes which play, by their instance: what they tell later has only that
    private readonly Dictionary<uint, uint> sceneInstances = new();

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketScene packet)
    {
        if (packet.Event == SceneEvent.ScenePlay)
            sceneInstances[packet.InstanceId] = packet.SceneId;
        AddWorldEvent(in basePacket, packet.Event switch
        {
            SceneEvent.ScenePlay => SniffWorldEventKind.SceneStarted,
            SceneEvent.SceneTrigger => SniffWorldEventKind.SceneTrigger,
            _ => SniffWorldEventKind.SceneEnded
        }, sceneInstances.GetValueOrDefault(packet.InstanceId, packet.SceneId), (int)packet.ScriptPackageId, text: packet.Trigger.ToString());
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketTriggerMovie packet)
    {
        AddWorldEvent(in basePacket, packet.IsCinematic ? SniffWorldEventKind.Cinematic : SniffWorldEventKind.Movie, packet.Id);
        return base.Process(in basePacket, in packet);
    }
}
