using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

// Where everybody is, and how they get there.
public partial class SniffReplayBuilder
{
    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketClientMove packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        // what the client moves is the player, or something the player steers (a siege engine, a charmed unit):
        // that one goes where the client says, the player stays who it is
        bool steersAnother = packet.Mover.Type is not UniversalHighGuid.Player && !reply.PlayerGuid.IsEmpty();
        if (!steersAnother)
            reply.PlayerGuid = packet.Mover;
        // where in the world the player is now (on a ship and on what it steers too), for how far it is from
        // what it comes to see
        playerSeenAt = new Vector3(packet.Position.X, packet.Position.Y, packet.Position.Z);
        playerSeenTime = time;
        // on a ship or a zeppelin the place which counts is the one on it: the world goes by
        bool onTransport = packet.TransportGuid.Type is UniversalHighGuid.Transport;
        var place = onTransport ? packet.TransportPosition : packet.Position;
        var newPos = new Vector3(place.X, place.Y, place.Z);
        if (!SniffObject.IsPlace(newPos))
            return base.Process(in basePacket, in packet); // a packet which was read wrongly: the player stays where they were
        if (!TryGetObject(packet.Mover, out var obj))
        {
            if (steersAnother)
                return base.Process(in basePacket, in packet); // never shown: there is nothing to move
            obj = AddSeenBefore(reply.PlayerGuid, time);
            obj.Model.Add(obj.Exists.FirstTimestamp!.Value, UnknownPlayerModel);
            playerLookIsUnknown = true;
        }
        if (onTransport)
            AddTransportPlace(time, packet.TransportGuid, new Vector3(packet.Position.X, packet.Position.Y, packet.Position.Z), packet.Position.O, packet.TransportPosition);
        var transport = onTransport ? packet.TransportGuid : default;
        bool changedTransport = obj.Transport.LastValue != transport;
        obj.SetTransport(time, transport);
        if (changedTransport || !obj.IsOnItsWayAt(time, newPos))
            obj.AddMove(time, newPos, GetFacing(place), !changedTransport);
        // (the parsers of some clients don't tell the flags: then what was known stays)
        if (packet.Flying.HasValue)
            obj.IsFlying.Add(time, packet.Flying.Value);
        if (packet.Swimming.HasValue)
            obj.IsSwimming.Add(time, packet.Swimming.Value);

        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketTeleport packet)
    {
        var place = new Vector3(packet.Position.X, packet.Position.Y, packet.Position.Z);
        // on a ship the place is the one on it
        if (!packet.Transport.IsEmpty() || !SniffObject.IsPlace(place) || !packet.Mover.IsEmpty() && packet.Mover.Type is not UniversalHighGuid.Player)
            return base.Process(in basePacket, in packet);
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        // (from the seat of a vehicle everybody gets to the ground this way)
        if (!packet.LeavesVehicle)
            reply.PlayerUpdates.AddEvent(time, PlayerUpdate.Teleported(basePacket.Number, place, packet.IsOtherMap ? packet.Map : null));
        if (!packet.IsOtherMap && TryGetObject(reply.PlayerGuid, out var player))
            player.Teleport(time, place, packet.Orientation);
        return base.Process(in basePacket, in packet);
    }

    // The server tells where somebody else is while they move: another player, or what a player steers. (Creatures
    // of the server go along the ways it tells of them.)
    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketUnitMove packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        // of the player the client says it itself, and more often
        if (packet.Mover == reply.PlayerGuid)
            return base.Process(in basePacket, in packet);
        bool onTransport = packet.TransportGuid.Type is UniversalHighGuid.Transport;
        var place = onTransport ? packet.TransportPosition : packet.Position;
        var newPos = new Vector3(place.X, place.Y, place.Z);
        if (!SniffObject.IsPlace(newPos))
            return base.Process(in basePacket, in packet);
        if (!TryGetObject(packet.Mover, out var obj))
        {
            if (packet.Mover.Type is not UniversalHighGuid.Player && !IsCreature(packet.Mover.Type))
                return base.Process(in basePacket, in packet);
            obj = AddSeenBefore(packet.Mover, time);
            if (packet.Mover.Type is UniversalHighGuid.Player)
                obj.Model.Add(obj.Exists.FirstTimestamp!.Value, UnknownPlayerModel);
        }
        EndRounds(obj, time);
        if (onTransport)
            AddTransportPlace(time, packet.TransportGuid, new Vector3(packet.Position.X, packet.Position.Y, packet.Position.Z), packet.Position.O, packet.TransportPosition);
        var transport = onTransport ? packet.TransportGuid : default;
        bool changedTransport = obj.Transport.LastValue != transport;
        obj.SetTransport(time, transport);
        // long without a word of them: they didn't go straight from there to here all that time
        bool silent = obj.Position.LastTimestamp is { } last && time - last > MaxUnitMoveGapMs;
        if (silent)
            obj.BreakPlacement(time);
        if (packet.Teleported && !silent)
            obj.Teleport(time, newPos, GetFacing(place));
        else
            obj.AddMove(time, newPos, GetFacing(place), !changedTransport && !silent);
        if (packet.Flying.HasValue)
            obj.IsFlying.Add(time, packet.Flying.Value);
        if (packet.Swimming.HasValue)
            obj.IsSwimming.Add(time, packet.Swimming.Value);
        return base.Process(in basePacket, in packet);
    }

    // some clients are read without where the mover looks, that is a zero
    private static float? GetFacing(in Vec4 place) => place.O != 0 ? place.O : null;

    // while somebody moves the server tells of them twice a second
    private const long MaxUnitMoveGapMs = 2000;

    private const long MaxTransportGapMs = 60000;
    private const long MaxLiftGapMs = 2000;
    private const float MaxStepOnTransport = 80;

    /// <summary>Somebody on a ship says where in the world they are and where on the ship: that tells where the ship
    /// is. Its path tells it better, but the path of a ship is not always known. A lift is told where it was made
    /// and goes up and down from there: who rides it tells where it is now (without that the rider stayed at the
    /// bottom, its place is told from the lift).</summary>
    private void AddTransportPlace(long time, UniversalGuid transport, Vector3 inWorld, float facingInWorld, Vec4 onTransport)
    {
        if (!TryGetObject(transport, out var obj) || !SniffObject.IsPlace(inWorld) || inWorld == default)
            return;
        // nobody said where it was for long: it didn't go straight from there to here. (A lift is back and forth in
        // seconds, and where it was made is not where it was just before.)
        if (obj.Position.LastTimestamp is { } last && time - last > (obj.FollowsPath ? MaxTransportGapMs : MaxLiftGapMs))
            obj.BreakPlacement(time);
        // a lift doesn't turn: the way it was made is the way it is, and the one its riders are shown with
        float facing = obj.FollowsPath || obj.Orientation.Count == 0 ? facingInWorld - onTransport.O : obj.Orientation.LastValue;
        var (sin, cos) = MathF.SinCos(facing);
        obj.AddPosition(time, new Vector3(
            inWorld.X - (onTransport.X * cos - onTransport.Y * sin),
            inWorld.Y - (onTransport.X * sin + onTransport.Y * cos),
            inWorld.Z - onTransport.Z));
        // (a lift doesn't turn: it keeps the way it was made)
        if (obj.FollowsPath)
            obj.Orientation.Add(time, facing);
    }

    protected override unsafe bool Process(ref readonly PacketBase basePacket, ref readonly PacketMonsterMove packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;

        if (!TryGetObject(packet.Mover, out var obj))
        {
            bool isPlayer = packet.Mover.Type is UniversalHighGuid.Player;
            if (!isPlayer && !IsCreature(packet.Mover.Type))
                return false;
            // on a vehicle the place is not told in the world: they are where it is
            Vector3 seenAt;
            if (packet.TransportGuid.Type is not UniversalHighGuid.Vehicle)
                seenAt = packet.Position.ToVector3();
            else if (TryGetObject(packet.TransportGuid, out var vehicle) && vehicle.Position.Count > 0)
                seenAt = vehicle.Position.GetValueAt(time);
            else
                return false;
            if (!SniffObject.IsPlace(seenAt))
                return false;
            obj = AddSeenBefore(packet.Mover, time);
            if (isPlayer)
                obj.Model.Add(obj.Exists.FirstTimestamp!.Value, UnknownPlayerModel);
            obj.AddPosition(time, seenAt);
        }
        EndRounds(obj, time);

        // relative to the vehicle when it gets on one: the place to remember is where it got on
        // (getting off can have the flag of getting on, but then there is no transport)
        bool changesVehicle = packet.Flags.HasFlagFast(UniversalSplineFlag.TransportEnter);
        bool entersVehicle = changesVehicle && !packet.TransportGuid.IsEmpty();
        bool exitsVehicle = changesVehicle && !entersVehicle || packet.Flags.HasFlagFast(UniversalSplineFlag.TransportExit);
        // who walks on a ship or a zeppelin has all the places of its way told from that
        if (packet.TransportGuid.Type is UniversalHighGuid.Transport)
            obj.SetTransport(time, packet.TransportGuid);
        else if (!obj.Transport.LastValue.IsEmpty() &&
                 (obj.Position.Count == 0 || Vector3.Distance(packet.Position.ToVector3(), obj.Position.LastValue) > MaxStepOnTransport))
        {
            // Off it: a place far from where it stood on the ship is a place of the world. (The packets of some
            // clients are read without what the mover stands on: nearby is still on the ship.)
            obj.SetTransport(time, default);
        }
        obj.AddPosition(time, entersVehicle && obj.Position.FirstTimestamp.HasValue ? obj.Position.GetValueAt(time) : packet.Position.ToVector3());

        var points = packet.PackedPoints.Count > 0 ? packet.PackedPoints : packet.Points;
        if (entersVehicle)
        {
            if (packet.TransportGuid.Type is UniversalHighGuid.Vehicle)
            {
                obj.Vehicle.Add(time, (packet.TransportGuid, packet.VehicleSeat, packet.Points.Count > 0 ? new Vector4(packet.Points[0].ToVector3(), 0) : default));
            }
        }
        else if (exitsVehicle)
        {
            obj.Vehicle.Add(time, default);
            if (packet.Points.Count > 0) // where it lands
            {
                var (from, to) = (packet.Position.ToVector3(), packet.Points[^1].ToVector3());
                var (vehicle, seat, _) = obj.Vehicle.GetValueAt(time - 1);
                if (!vehicle.IsEmpty() && SniffObject.IsPlace(from) && SniffObject.IsPlace(to))
                    obj.Jumps.Add(new SniffJump(time, from, to, 0, 0) { Vehicle = vehicle, Seat = seat });
                obj.AddPosition(time, to);
            }
        }
        else if (points.Count > 0 && packet.MoveTime > 0)
        {
            float totalDistance = packet.Position.TotalDistance(points, packet.Points[^1]);
            float moveTime = packet.MoveTime;
            var yardPerSecond = totalDistance / (moveTime / 1000.0f);
            // walk is 2.5 yd/s, run 7 (creatures often 8): anything clearly above a walk plays the run animation
            obj.IsRunning.Add(time, yardPerSecond > 4.5f);
            // a way which is gone round and round ends when the next one begins
            bool goesRound = packet.PackedPoints.Count == 0 && points.Count > 1 && totalDistance > 0 &&
                             packet.Flags.HasFlagFast(UniversalSplineFlag.CatmullRom) && packet.Flags.HasFlagFast(UniversalSplineFlag.Cyclic);
            obj.MoveSpeed.Add(time, yardPerSecond);
            if (!goesRound)
            {
                obj.MoveSpeed.Add(time + packet.MoveTime, 0);
                GoesOnUntil(time + packet.MoveTime);
            }
            obj.IsFlying.Add(time, packet.Flags.HasFlagFast(UniversalSplineFlag.Flying));

            if (packet.Jump != null && packet.Jump->Gravity != 0 && packet.Flags.HasFlagFast(UniversalSplineFlag.Parabolic))
            {
                AddJump(obj, SniffJump.WithGravity(time, packet.Position.ToVector3(), packet.Points[^1].ToVector3(), moveTime,
                    Math.Max(packet.Jump->StartTime, packet.Jump->Duration), packet.Jump->Gravity));
            }
            else if (totalDistance > 0 && packet.PackedPoints.Count == 0 && points.Count > 1 &&
                     packet.Flags.HasFlagFast(UniversalSplineFlag.CatmullRom))
            {
                AddCurve(time, obj, packet.Position.ToVector3(), points.AsSpan(), moveTime, goesRound);
            }
            else if (totalDistance > 0)
            {
                float distance = 0;
                Vector3 previous = packet.Position.ToVector3();
                foreach (var point in points.AsSpan())
                {
                    var dirVector = (point.ToVector3() - previous);
                    var distanceFromPrevious = dirVector.Length();
                    var t = distance / totalDistance;
                    obj.Orientation.Add((long)(time + t * moveTime), (float)Math.Atan2(dirVector.Y, dirVector.X));
                    distance += distanceFromPrevious;
                    t = distance / totalDistance;
                    obj.AddPosition((long)(time + t * moveTime), point.ToVector3());
                    previous = point.ToVector3();
                }

                if (packet.PackedPoints.Count > 0)
                {
                    // packet.Points[^1] is the final position
                    obj.AddPosition((long)(time + moveTime), packet.Points[^1].ToVector3());
                }
            }
        }

        if (packet.FacingCase == PacketMonsterMove.FacingOneofCase.LookOrientation)
        {
            obj.Orientation.Add(time + packet.MoveTime, packet.LookOrientation);
        }
        else if (packet.FacingCase == PacketMonsterMove.FacingOneofCase.LookPosition ||
                 packet.FacingCase == PacketMonsterMove.FacingOneofCase.LookTarget)
        {
            Vector3? lookPosition = null;
            if (packet.FacingCase == PacketMonsterMove.FacingOneofCase.LookTarget)
            {
                if (TryGetObject(packet.LookTarget.Target, out var target))
                {
                    lookPosition = target.Position.GetValueAt(time);
                }
            }
            else
            {
                lookPosition = packet.LookPosition.ToVector3();
            }
            if (lookPosition.HasValue)
            {
                var dirVector = lookPosition.Value - packet.Position.ToVector3();
                dirVector /= dirVector.Length();
                obj.Orientation.Add(time + packet.MoveTime, (float)Math.Atan2(dirVector.Y, dirVector.X));
            }
        }

        return base.Process(in basePacket, in packet);
    }

    /// <summary>Somebody who comes into sight on their way: the server tells the way they are on and how much of it
    /// is done. Without it they stood where they were seen first, until they began another way - and who goes round
    /// and round (a drake over a camp) never does.</summary>
    private unsafe void AddWayOfCreated(long time, SniffObject obj, MovementSplineMoveData* way)
    {
        var points = SplineHelpers.WithoutHelpers(way->Points.AsSpan(), way->Flags);
        bool smooth = way->Flags.HasFlagFast(UniversalSplineFlag.CatmullRom);
        if (points.Length < 2 || way->Duration == 0 || way->Flags.HasFlagFast(UniversalSplineFlag.Parabolic))
            return;
        bool goesRound = smooth && way->Flags.HasFlagFast(UniversalSplineFlag.Cyclic);
        long began = time - Math.Max(0, way->Elapsed);
        if (!goesRound && began + way->Duration <= time)
            return;
        float distance = 0;
        for (int i = 1; i < points.Length; ++i)
            distance += Vector3.Distance(points[i - 1].ToVector3(), points[i].ToVector3());
        if (distance <= 0)
            return;
        float speed = distance / (way->Duration / 1000f);
        obj.IsRunning.Add(time, speed > 4.5f);
        obj.MoveSpeed.Add(time, speed);
        if (!goesRound)
            obj.MoveSpeed.Add(began + way->Duration, 0);
        obj.IsFlying.Add(time, way->Flags.HasFlagFast(UniversalSplineFlag.Flying));
        AddCurve(began, obj, points[0].ToVector3(), points.Slice(1), way->Duration, goesRound, smooth, time);
    }

    private const int CurveSteps = 6;
    private readonly List<Vector3> curve = new();

    /// <summary>A way which is flown is a curve through its places, not straight lines with corners between them:
    /// who goes it turns all the time.</summary>
    /// <param name="time">when the way began</param>
    /// <param name="obj">who goes it</param>
    /// <param name="from">where it begins</param>
    /// <param name="points">the places it goes through</param>
    /// <param name="moveTime">how long it takes, in milliseconds</param>
    /// <param name="goesRound">it is gone again and again</param>
    /// <param name="smooth">a curve; else straight from place to place</param>
    /// <param name="since">what was before this time is not recorded: the object was not seen then</param>
    private void AddCurve(long time, SniffObject obj, Vector3 from, ReadOnlySpan<Vec3> points, float moveTime, bool goesRound,
        bool smooth = true, long since = long.MinValue)
    {
        curve.Clear();
        curve.Add(from);
        for (int i = 0; i < points.Length; ++i)
        {
            if (!smooth)
            {
                curve.Add(points[i].ToVector3());
                continue;
            }
            // the places next to the two between which it is, at an end the end itself
            var before = i == 0 ? from : i == 1 ? from : points[i - 2].ToVector3();
            var start = i == 0 ? from : points[i - 1].ToVector3();
            var end = points[i].ToVector3();
            var after = i + 1 < points.Length ? points[i + 1].ToVector3() : end;
            for (int step = 1; step <= CurveSteps; ++step)
            {
                float t = step / (float)CurveSteps;
                float t2 = t * t, t3 = t2 * t;
                curve.Add(0.5f * (2 * start + t * (end - before) + t2 * (2 * before - 5 * start + 4 * end - after) +
                                  t3 * (3 * start - before - 3 * end + after)));
            }
        }

        float total = 0;
        for (int i = 1; i < curve.Count; ++i)
            total += Vector3.Distance(curve[i - 1], curve[i]);
        if (total <= 0)
            return;
        var round = goesRound ? new SniffRound { Start = time, Lap = moveTime, Since = since } : null;
        float distance = 0;
        for (int i = 1; i < curve.Count; ++i)
        {
            var step = curve[i] - curve[i - 1];
            float facing = step.X != 0 || step.Y != 0 ? MathF.Atan2(step.Y, step.X) : float.NaN;
            long turned = (long)(time + distance / total * moveTime);
            if (!float.IsNaN(facing) && turned > since)
                obj.Orientation.Add(turned, facing);
            round?.Steps.Add((distance / total, curve[i - 1], facing));
            distance += step.Length();
            long arrived = (long)(time + distance / total * moveTime);
            if (arrived > since)
                obj.AddPosition(arrived, curve[i]);
        }
        if (round != null && moveTime >= MinLapMs)
            rounds[obj] = round;
    }

    private const float MinLapMs = 500;
    private readonly Dictionary<SniffObject, SniffRound> rounds = new();

    /// <summary>The object stops going round: something else is said of where it is, or it is gone. The laps it made
    /// since the first one are recorded now, they are all before what comes.</summary>
    private void EndRounds(SniffObject obj, long until)
    {
        if (rounds.Remove(obj, out var round))
            round.AddLaps(obj, until);
    }

    private const int JumpSteps = 12;

    private static void AddJump(SniffObject obj, in SniffJump jump)
    {
        if (!SniffObject.IsPlace(jump.From) || !SniffObject.IsPlace(jump.To))
            return;
        obj.Jumps.Add(jump);
        var direction = jump.To - jump.From;
        if (direction.X != 0 || direction.Y != 0)
            obj.Orientation.Add(jump.Start, MathF.Atan2(direction.Y, direction.X));
        for (int step = 1; step <= JumpSteps; ++step)
        {
            float part = step / (float)JumpSteps;
            obj.AddPosition((long)(jump.Start + part * jump.Seconds * 1000), jump.PlaceAt(part));
        }
    }
}
