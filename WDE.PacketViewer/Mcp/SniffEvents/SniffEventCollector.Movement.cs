using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Processing.Processors;
using WDE.PacketViewer.Processing.Processors.Utils;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <content>The moves of the creatures.</content>
public unsafe partial class SniffEventCollector
{
    private const float MinRandomRatio = 0.65f;
    /// <summary>Fewer moves don't tell on their own that they are random.</summary>
    private const int MovesToTellRandom = 6;
    /// <summary>In yards per second, a walk is 2.5.</summary>
    private const float FastestWalk = 4.5f;

    /// <summary>Who wanders walks, and never comes back to exactly the same place: a creature which ran, or came back in one of its few moves, was sent there.</summary>
    public static bool CanWander(IReadOnlyList<IWaypointProcessor.Path> paths) => paths.Count >= MovesToTellRandom || !paths.Any(IsRun) && !ComesBack(paths);

    /// <summary>What a script does after the hit of a spell comes that soon.</summary>
    private const int SentAfterHitMs = 3000;

    /// <summary>A spell of a player has just hit it: a script sends it.</summary>
    private bool IsAnswerToPlayer(string guid, long now)
    {
        for (int i = Events.Count - 1; i >= 0 && now - Events[i].TimeMs <= SentAfterHitMs; --i)
            if (Events[i] is { Type: SniffEventType.SpellCast, ObjectType: UniversalHighGuid.Player } cast && cast.IsOn(guid))
                return true;
        return false;
    }

    private const float SamePlaceYards = 0.1f;

    private static bool ComesBack(IReadOnlyList<IWaypointProcessor.Path> paths)
    {
        for (int i = 1; i < paths.Count; ++i)
            if (paths[i].Segments is [.., { Waypoints: [.., var end] }])
                for (int j = 0; j < i; ++j)
                    if (paths[j].Segments is [var first, ..] && Vector3.Distance(ToVector(first.InitialNpcPosition), ToVector(end)) <= SamePlaceYards)
                        return true;
        return false;

        static Vector3 ToVector(Vec3 v) => new(v.X, v.Y, v.Z);
    }

    private static bool IsRun(IWaypointProcessor.Path path) => path.TotalMoveTime is > 0 and var time && path.Segments.Sum(s => s.OriginalDistance) * 1000 / time > FastestWalk;

    /// <summary>A jump can have a short run before it.</summary>
    private const int MinPartInTheAir = 3;

    private static bool IsMostlyInTheAir(ref readonly PacketMonsterMove packet) =>
        packet.Jump != null && packet.Jump->StartTime < packet.MoveTime && (packet.MoveTime - packet.Jump->StartTime) * MinPartInTheAir >= packet.MoveTime;

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketTeleport packet)
    {
        // (the end of a ride is an event of its own, and on a ship the place is the one on it)
        if (packet.LeavesVehicle || !packet.Transport.IsEmpty() || !packet.Mover.IsEmpty() && packet.Mover.Type != UniversalHighGuid.Player)
            return base.Process(in basePacket, in packet);
        var e = Add(basePacket, SniffEventType.PlayerTeleported, null);
        e.Position = Vec(packet.Position);
        e.Orientation = packet.Orientation;
        if (packet.IsOtherMap)
            e.Map = (int)packet.Map;
        return base.Process(in basePacket, in packet);
    }

    /// <summary>In yards. The server also tells creatures this way where they are.</summary>
    private const float LeastTeleport = 2;

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketUnitMove packet)
    {
        if (!packet.Teleported || !packet.TransportGuid.IsEmpty() || packet.Mover.Type is not (UniversalHighGuid.Creature or UniversalHighGuid.Vehicle) || Guid(packet.Mover) is not { } guid)
            return base.Process(in basePacket, in packet);
        var to = new Vec3 { X = packet.Position.X, Y = packet.Position.Y, Z = packet.Position.Z };
        var now = TimeOf(basePacket.Time.ToDateTime());
        // (not before it appears, nor when it gets out of a vehicle)
        if (LastPlaceOf(guid, now) is not { } from || Vector3.Distance(from, new Vector3(to.X, to.Y, to.Z)) < LeastTeleport || LeavesVehicle(packet.Mover, guid, now))
            return base.Process(in basePacket, in packet);
        var e = Add(basePacket, SniffEventType.Teleported, packet.Mover);
        e.Position = Vec(to);
        e.Orientation = packet.Position.O;
        e.From = [from.X, from.Y, from.Z];
        return base.Process(in basePacket, in packet);
    }

    /// <summary>In the same moment, in milliseconds.</summary>
    private const int LeavingMs = 1000;

    private bool LeavesVehicle(UniversalGuid mover, string guid, long now)
    {
        // (some clients don't tell the end of the ride)
        if (Objects.TryGetValue(mover, out var info) && info.RidesOn != null)
            return true;
        for (int i = Events.Count - 1; i >= 0 && now - Events[i].TimeMs <= LeavingMs; --i)
            if (Events[i].Guid == guid && Events[i].Type == SniffEventType.VehicleExit)
                return true;
        return false;
    }

    /// <summary>null = nothing told where it is</summary>
    private Vector3? LastPlaceOf(string guid, long now)
    {
        for (int i = Events.Count - 1; i >= 0; --i)
            if (Events[i].Guid == guid && ActorWay.Of(Events[i]) is { } way)
            {
                var place = way.PlaceAt(now);
                return new Vector3(place.X, place.Y, place.Z);
            }
        return null;
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketMonsterMove packet)
    {
        if (packet.Flags.HasFlagFast(UniversalSplineFlag.TransportEnter))
        {
            var e = Add(basePacket, packet.TransportGuid.IsEmpty() ? SniffEventType.VehicleExit : SniffEventType.VehicleEnter, packet.Mover);
            e.Target = Guid(packet.TransportGuid);
            e.Id = (uint)packet.VehicleSeat;
            if (packet.Mover.Type == UniversalHighGuid.Player)
                vehiclesOfPlayers[packet.Mover] = e.Target;
            return base.Process(in basePacket, in packet);
        }
        if (packet.Flags.HasFlagFast(UniversalSplineFlag.Parabolic) && packet.Points.Count == 1 && (packet.PackedPoints.Count == 0 || IsMostlyInTheAir(in packet)))
        {
            var jump = Add(basePacket, SniffEventType.Jump, packet.Mover);
            jump.Position = Vec(packet.Points[0]);
            jump.Points = new List<float[]> { Vec(packet.Position), jump.Position };
            jump.DurationMs = packet.MoveTime;
            if (packet.Jump != null)
                jump.Value = packet.Jump->Gravity;
            return base.Process(in basePacket, in packet);
        }
        if (packet.Points.Count == 0)
        {
            // it only turns; in combat it turns to its victim all the time
            if (packet.FacingCase is PacketMonsterMove.FacingOneofCase.LookOrientation or PacketMonsterMove.FacingOneofCase.LookTarget && IsInCombat(packet.Mover) != true)
            {
                var turn = Add(basePacket, SniffEventType.Turn, packet.Mover);
                if (packet.FacingCase == PacketMonsterMove.FacingOneofCase.LookOrientation)
                    turn.Orientation = packet.LookOrientation;
                else
                {
                    turn.Orientation = packet.LookTarget.Orientation;
                    turn.Target = packet.LookTarget.Target.IsEmpty() ? null : Guid(packet.LookTarget.Target);
                    if (turn.Target is { } faced && !Objects.ContainsKey(packet.LookTarget.Target))
                        FacedOutOfSight.TryAdd(faced, packet.LookTarget.Target);
                }
            }
            return base.Process(in basePacket, in packet);
        }

        AddMove(basePacket, packet.Mover, packet.TransportGuid.IsEmpty() ? null : Guid(packet.TransportGuid));
        return base.Process(in basePacket, in packet);
    }

    /// <summary>Guids of the vehicles by the guid of the player who got on last.</summary>
    private readonly Dictionary<UniversalGuid, string?> vehiclesOfPlayers = new();

    private const float MinRise = 2;

    /// <summary>It rises or lands: nobody wanders like that.</summary>
    private static bool IsMostlyVertical(IWaypointProcessor.Path path)
    {
        if (path.Segments is not [{ InitialNpcPosition: var from }, ..] || path.Segments[^1].Waypoints is not [.., var to])
            return false;
        var (x, y, z) = (to.X - from.X, to.Y - from.Y, MathF.Abs(to.Z - from.Z));
        return z >= MinRise && z * z > x * x + y * y;
    }

    /// <summary>The way which the unit really went.</summary>
    private static List<Vec3> WayOf(IWaypointProcessor.Segment segment)
    {
        if (segment.Stop is not { } stop)
            return segment.Waypoints;
        List<Vec3> way = [.. segment.Waypoints];
        InterruptedSpline.Cut(segment.InitialNpcPosition, way, stop.Position, stop.Done);
        return way;
    }

    /// <summary>The path which begins with the packet.</summary>
    private void AddMove(PacketBase basePacket, UniversalGuid mover, string? transport = null)
    {
        if (!waypointProcessor.State.TryGetValue(mover, out var state))
            return;
        bool random = randomMovementDetector.RandomMovementPacketRatio(mover) > MinRandomRatio && CanWander(state.Paths) && !vehiclesOfPlayers.ContainsValue(Guid(mover));
        var number = basePacket.Number;
        var path = state.Paths.FirstOrDefault(p => p.FirstPacketNumber == number);
        if (path == null)
            return;
        // (nobody who wanders gets a facing for the end of the way)
        random = random && !path.IsAnswerToHit && path.Segments is not [.., { FinalOrientation: not null } or { FinalTarget: not null }] && !IsMostlyVertical(path) && !(state.Paths.Count < MovesToTellRandom && Guid(mover) is { } walker && IsAnswerToPlayer(walker, TimeOf(basePacket.Time.ToDateTime())));

        var move = Add(basePacket, random ? SniffEventType.MoveRandom : SniffEventType.Move, mover);
        move.Transport = transport;
        move.DurationMs = (uint)Math.Max(0, (path.EndTime - path.PathStartTime).TotalMilliseconds);
        move.PausesMs = path.Segments.Count > 1 && move.DurationMs > path.RealMoveTime ? move.DurationMs - path.RealMoveTime : null;
        if (path.Segments.Count > 0)
        {
            // the facing at the end
            move.Orientation = path.Segments[^1].FinalOrientation;
            move.From = Vec(path.Segments[0].InitialNpcPosition);
            move.Smooth = path.Segments.Any(s => (s.Flags & (UniversalSplineFlag.Flying | UniversalSplineFlag.CatmullRom)) != 0) ? true : null;
            move.Falls = path.Segments.All(s => (s.Flags & UniversalSplineFlag.Falling) != 0) ? true : null;
            move.Target = path.Segments[^1].FinalTarget is { } facing ? Guid(facing) : null;
        }
        var points = new List<float[]>();
        foreach (var segment in path.Segments)
            foreach (var p in WayOf(segment))
                points.Add(Vec(p));
        if (points.Count > 0)
        {
            move.Position = points[^1];
            if (move.Falls == true && path == state.Paths[0] && Objects.GetValueOrDefault(mover) is { } info)
                info.LandedAt = points[^1];
            if (!random)
                move.Points = points;
        }
        move.Waits = path.Segments.Where(s => s.Wait.HasValue).Select(s => (uint)s.Wait!.Value.TotalMilliseconds).ToList() is { Count: > 0 } waits ? waits : null;
    }

    /// <summary>After the last packet: what only the whole sniff tells.</summary>
    public void Finish()
    {
        FinishMoves();
        FightsWithoutEnemy.Mark(Events, Melee, guid => ObjectsOfGuid.TryGetValue(guid, out var info) && info.IsCreature, Recount);
    }

    private void Recount(SniffEvent e, SniffEventType old)
    {
        if (e.Guid == null || !ObjectsOfGuid.TryGetValue(e.Guid, out var info))
            return;
        info.EventCounts.Increase(e.Type);
        if (--info.EventCounts[old] == 0)
            info.EventCounts.Remove(old);
    }

    private IReadOnlyDictionary<string, SniffObjectInfo> ObjectsOfGuid => field ??= ObjectsByGuid();

    /// <summary>Who goes from thing to thing, or home again without a fight, looks like one who wanders at first, but a script sends it. Nobody wanders with a player on its back, too.</summary>
    public void FinishMoves()
    {
        var sent = waypointProcessor.State.Where(s => WanderShape.TurnsAtPlaces(s.Value.Paths)).Select(s => Guid(s.Key)).ToHashSet();
        // (who gets on tells it after the first way)
        var boarded = Events.Where(e => e is { Type: SniffEventType.VehicleEnter, ObjectType: UniversalHighGuid.Player, Target: not null }).ToLookup(e => e.Target!, e => e.TimeMs);
        foreach (var move in Events)
            if (move is { Type: SniffEventType.MoveRandom, Entry: { } entry, Guid: { } mover } && (boarded[mover].Any(at => Math.Abs(at - move.TimeMs) <= SceneBuilder.SameMomentMs) || sent.Contains(mover) || Visits.Of(entry) is { AreItsWay: true }))
            {
                move.Type = SniffEventType.Move;
                Recount(move, SniffEventType.MoveRandom);
            }
    }

}
