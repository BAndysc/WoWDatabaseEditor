using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using ProtoZeroSharp;
using TheMaths;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.PacketViewer.Processing.Processors.Utils;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;
using WowPacketParser.Proto.Processing;

namespace WDE.PacketViewer.Processing.Processors
{
    [UniqueProvider]
    public interface IWaypointProcessor : IPacketProcessor<bool>, IRandomMovementDetector
    {
        Dictionary<UniversalGuid, UnitMovementState> State { get; }
        int? GetOriginalSpline(int packetNumber);
        
        public class UnitMovementState
        {
            public bool JustSpawned { get; set; }
            public bool InCombat { get; set; }
            /// <summary>Players can't attack the unit.</summary>
            public bool IsSpared { get; set; }
            /// <summary>In the fight players could not attack the unit any more: a script ended it, and where the unit goes now is no part of the fight, though it still has the flag.</summary>
            public bool IsLetGo { get; set; }
            /// <summary>The unit fought since its last recorded path.</summary>
            public bool HadCombat { get; set; }
            public DateTime LastMovement { get; set; }
            public uint LastMoveTime { get; set; }
            public int LastDestroyed { get; set; }
            public int LastMovementNumber { get; set; }
            /// <summary>When the spell of another one hit the unit the last time.</summary>
            public DateTime LastHit { get; set; }

            public List<Path> Paths { get; } = new();
            public Segment? LastSegment { get; set; }
            /// <summary>The last fight, when it began on the way of the unit and the unit did not go on yet.</summary>
            public PathInterruption? Interruption { get; set; }
            /// <summary>Of the movement before the last one.</summary>
            public (DateTime Start, uint MoveTime, int Packet) BeforeLastMovement { get; set; }
        }

        public class Path
        {
            public DateTime PathStartTime;
            public int FirstPacketNumber;
            public List<Segment> Segments { get; } = new();

            public bool IsContinuationAfterPause;
            public bool DestroysAfterPath;
            public bool IsFirstPathAfterSpawn;
            public bool IsFirstPathAfterCombat;
            /// <summary>A spell sent the unit to something: it does not wander there.</summary>
            public bool IsAnswerToHit;
            /// <summary>Without the pauses on the way.</summary>
            public uint TotalMoveTime => (uint)Segments.Sum(s => s.MoveTime);
            /// <summary>So long the unit really moved: less than planned when something stopped it at last.</summary>
            public uint RealMoveTime => Segments is [.., { Stop: { } stop } last] ? TotalMoveTime - (uint)((1 - stop.Done) * last.MoveTime) : TotalMoveTime;
            /// <summary>When the unit is at the end, or where something stopped it: the pauses and fights on the way count.</summary>
            public DateTime EndTime => Segments switch
            {
                [.., { Stop: { } stop }] => stop.Time,
                [.., { StartTime: { } start } last] => start + TimeSpan.FromMilliseconds(last.MoveTime),
                _ => PathStartTime + TimeSpan.FromMilliseconds(TotalMoveTime)
            };
        }

        public class Segment
        {
            public Segment(uint moveTime, float originalDistance, Vec3 initialNpcPosition, float? finalOrientation)
            {
                MoveTime = moveTime;
                OriginalDistance = originalDistance;
                InitialNpcPosition = initialNpcPosition;
                FinalOrientation = finalOrientation;
            }

            public float? FinalOrientation { get; set; }
            /// <summary>Whom the unit faces at the end.</summary>
            public UniversalGuid? FinalTarget { get; set; }
            public uint MoveTime { get; set; }
            public DateTime? StartTime { get; set; }
            public int PacketNumber { get; set; }
            public Vec3 InitialNpcPosition { get; }
            public List<Vec3> Waypoints { get; } = new();
            /// <summary>Where the unit was sent, also when something else stopped it on the way. The waypoints end where it got.</summary>
            public Vec3? Destination { get; set; }
            public float OriginalDistance { get; }
            public float? JumpGravity { get; set; }
            public UniversalSplineFlag Flags { get; set; }
            public TimeSpan? Wait { get; set; }
            /// <summary>The unit was stopped before the end, and not by a fight. null = it was not. The waypoints are the planned ones.</summary>
            public SplineStop? Stop { get; set; }

            public float FinalLength()
            {
                float dist = 0;
                Vec3 prev = InitialNpcPosition;
                for (int i = 0; i < Waypoints.Count; ++i)
                {
                    var cur = Waypoints[i];
                    dist += prev.Distance3D(cur);
                    prev = cur;
                }

                return dist;
            }
        }
    }

    [AutoRegister]
    public unsafe class WaypointsProcessor : PacketProcessor<bool>, IWaypointProcessor
    {
        private Dictionary<int, int> PacketToOriginalSplinePacket { get; } = new();
        public Dictionary<UniversalGuid, IWaypointProcessor.UnitMovementState> State { get; } = new();
        private HashSet<UniversalGuid> notRandom = new();
        // several readers can ask at the same time, when the sniff is processed
        private readonly ConcurrentDictionary<UniversalGuid, float> cachedRatios = new();

        private IWaypointProcessor.UnitMovementState Get(UniversalGuid guid)
        {
            if (State.TryGetValue(guid, out var unit))
                return unit;
            
            return State[guid] = new IWaypointProcessor.UnitMovementState();
        }
        
        private void ProcessUpdateMovement(PacketBase basePacket, IWaypointProcessor.UnitMovementState state, ref MovementUpdate movement)
        {
            if (state.InCombat)
                return;

            if (movement.SplineData == null || movement.SplineData->MoveData == null)
                return;

            CheckIfNotRandom(state, movement.Mover, movement.SplineData->MoveData->Flags, movement.SplineData->MoveData->Jump);

            if (movement.SplineData->MoveData->Points.Count == 0)
                return;
            
            var points = SplineHelpers.WithoutHelpers(movement.SplineData->MoveData->Points.AsSpan(), movement.SplineData->MoveData->Flags);

            state.LastDestroyed = 0;

            // the unit came in sight in the middle of this spline. MovementUpdate.MoveTime is a timestamp, not a duration
            var moveData = movement.SplineData->MoveData;
            var moveTime = (uint)(moveData->Duration * (moveData->DurationModifier > 0 ? moveData->DurationModifier : 1));
            var startTime = basePacket.Time.ToDateTime() - TimeSpan.FromMilliseconds(Math.Clamp(moveData->Elapsed, 0, moveTime));

            state.Paths.Add(new IWaypointProcessor.Path(){FirstPacketNumber = basePacket.Number,
                IsContinuationAfterPause = false,
                IsFirstPathAfterCombat = state.HadCombat,
                PathStartTime = startTime
            });
            state.HadCombat = false;
            state.Interruption = null;
            state.Paths[^1].IsFirstPathAfterSpawn = state.Paths.Count == 1 && state.JustSpawned;
            state.LastSegment = null;

            float distance = 0;
            for (int i = 1; i < points.Length; ++i)
                distance += points[i - 1].Distance3D(points[i]);

            float? finalOrientation = movement.SplineData->MoveData->FacingCase == MovementSplineMoveData.FacingOneofCase.LookOrientation
                ? movement.SplineData->MoveData->LookOrientation
                : null;
            state.Paths[^1].Segments.Add(new IWaypointProcessor.Segment(moveTime, distance, points[0], finalOrientation));
            state.LastSegment = state.Paths[^1].Segments[^1];
            state.LastSegment.Flags = moveData->Flags;
            state.LastSegment.StartTime = startTime;
            state.LastSegment.PacketNumber = basePacket.Number;

            foreach (ref readonly var point in points)
                state.LastSegment.Waypoints.Add(point);
            state.LastSegment.Destination = points[^1];

            if ((movement.SplineData->MoveData->Flags & UniversalSplineFlag.Parabolic) != 0 && movement.SplineData->MoveData->Jump != null)
            {
                state.Paths[^1].Segments[^1].JumpGravity = movement.SplineData->MoveData->Jump->Gravity;
            }

            state.LastMovement = startTime;
            state.LastMoveTime = moveTime;
            state.LastMovementNumber = basePacket.Number;
        }
        
        protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketMonsterMove packet)
        {
            var state = Get(packet.Mover);
            // (who faces somebody at the end goes to an enemy)
            if (state.IsLetGo && packet.FacingCase == PacketMonsterMove.FacingOneofCase.LookTarget)
                return true;
            if (state.InCombat)
            {
                if (packet.Points.Count == 0 && packet.FacingCase == PacketMonsterMove.FacingOneofCase.None && IsOnWay(state, basePacket.Time.ToDateTime()))
                    state.Interruption?.StopsAt(packet.Position, basePacket.Time.ToDateTime());
                else
                    state.Interruption?.LeavesWayAt(packet.Position);
                return true;
            }

            CheckIfNotRandom(state, packet.Mover, packet.Flags, packet.Jump);
            
            if (packet.Points.Count == 0)
            {
                Stop(state, basePacket.Time.ToDateTime(), packet.Position);
                if (packet.FacingCase == PacketMonsterMove.FacingOneofCase.LookOrientation)
                    TurnAtEnd(state, basePacket.Time.ToDateTime(), packet.LookOrientation);
                else if (packet.FacingCase == PacketMonsterMove.FacingOneofCase.LookTarget && !packet.LookTarget.Target.IsEmpty())
                    PartAnswerToHit(state, basePacket.Time.ToDateTime());
                return true;
            }

            // it gets on a vehicle: the point is the offset of the seat, and no place in the world
            if (packet.Flags.HasFlagFast(UniversalSplineFlag.TransportEnter) && !packet.TransportGuid.IsEmpty())
                return true;

            //if (packet.PackedPoints.Count == 0 && packet.Points.Count == 1 &&
            //    packet.FacingCase != PacketMonsterMove.FacingOneofCase.None)
            //{
            //    Console.WriteLine("Post in combat fix");
            //    return true;
            //}

            var time = basePacket.Time.ToDateTime();
            if (state.Interruption?.IsReturn(packet.Position, packet.Points[^1], time) == true)
                return true;
            var goesOnAfterFight = state.Interruption?.IsResumedAt(packet.Position, time) == true;
            var stop = goesOnAfterFight ? null : state.LastSegment?.Stop;
            var goesOnAfterStop = stop != null && IsResumed(state, stop.Value, in packet, time);
            // the time of the fight is none of the way
            var timeSinceLastMovement = (goesOnAfterFight ? state.Interruption!.Since : goesOnAfterStop ? stop!.Value.Time : time) - state.LastMovement;
            state.Interruption = null;
            // if > 0, then it has finished, if < 0 it hasn't finished yet
            var timeAfterLastMovementShallFinish = timeSinceLastMovement.TotalMilliseconds - state.LastMoveTime;

            // if wait is longer than arbitrary chosen pause time, then we treat it as separate paths
            const int PAUSE_MIN_TIME = 800;
            
            TimeSpan? waitAfterTheLast = timeAfterLastMovementShallFinish > 0 && timeAfterLastMovementShallFinish < PAUSE_MIN_TIME ? TimeSpan.FromMilliseconds(timeAfterLastMovementShallFinish) : null;
            bool resumeAfterPause = timeAfterLastMovementShallFinish >= PAUSE_MIN_TIME;
            if (goesOnAfterFight && !resumeAfterPause)
                state.HadCombat = false;
            bool firstMovementAfterSpawn = state.LastDestroyed > 0;
            state.LastDestroyed = 0;
            
            if (state.LastMoveTime == 0 || resumeAfterPause)
            {
                state.Paths.Add(new IWaypointProcessor.Path(){FirstPacketNumber = basePacket.Number,
                    IsContinuationAfterPause = !firstMovementAfterSpawn && resumeAfterPause,
                    IsFirstPathAfterCombat = state.HadCombat,
                    PathStartTime = basePacket.Time.ToDateTime()
                });
                state.Paths[^1].IsFirstPathAfterSpawn = state.Paths.Count == 1 && state.JustSpawned;
                state.LastSegment = null;
                state.HadCombat = false;
            }
            else if (state.Paths.Count > 0 && !resumeAfterPause && !waitAfterTheLast.HasValue)
            {
                PacketToOriginalSplinePacket[basePacket.Number] = state.Paths[^1].FirstPacketNumber;
                CutLastSegment(state, packet.Position, stop is { } last ? last.Time - state.LastMovement : timeSinceLastMovement);
            }
            if (goesOnAfterStop)
                waitAfterTheLast = time - stop!.Value.Time;

            float distance = 0;
            if (packet.PackedPoints.Count > 0)
                distance = packet.Position.TotalDistance(packet.PackedPoints, packet.Points[0]);
            else
                distance = packet.Position.TotalDistance(packet.Points);

            float? finalOrientation = packet.FacingCase == PacketMonsterMove.FacingOneofCase.LookOrientation
                ? packet.LookOrientation
                : null;
            state.Paths[^1].Segments.Add(new IWaypointProcessor.Segment(packet.MoveTime, distance, packet.Position, finalOrientation));
            state.LastSegment = state.Paths[^1].Segments[^1];
            state.LastSegment.Wait = waitAfterTheLast;
            state.LastSegment.StartTime = time;
            state.LastSegment.PacketNumber = basePacket.Number;
            state.LastSegment.Flags = packet.Flags;
            if (packet.FacingCase == PacketMonsterMove.FacingOneofCase.LookTarget && !packet.LookTarget.Target.IsEmpty())
                state.LastSegment.FinalTarget = packet.LookTarget.Target;

            if (packet.PackedPoints.Length > 0)
            {
                foreach (ref readonly var point in packet.PackedPoints.AsSpan())
                { 
                    state.Paths[^1].Segments[^1].Waypoints.Add(point);
                }

                Debug.Assert(packet.Points.Length == 1);
                state.Paths[^1].Segments[^1].Waypoints.Add(packet.Points[0]);
            }
            else if (packet.Points.Length >= 1)
            {
                state.Paths[^1].Segments[^1].Waypoints.AddRange(packet.Points);
            }
            state.LastSegment.Destination = state.LastSegment.Waypoints[^1];

            if ((packet.Flags & UniversalSplineFlag.Parabolic) != 0 && packet.Jump != null)
            {
                state.Paths[^1].Segments[^1].JumpGravity = packet.Jump->Gravity;
            }

            state.BeforeLastMovement = (state.LastMovement, state.LastMoveTime, state.LastMovementNumber);
            state.LastMovement = time;
            state.LastMoveTime = packet.MoveTime;
            state.LastMovementNumber = basePacket.Number;
            
            return true;
        }

        private static bool IsOnWay(IWaypointProcessor.UnitMovementState state, DateTime time) => state.LastSegment != null && (time - state.LastMovement).TotalMilliseconds < state.LastMoveTime;

        /// <summary>Who waits longer on its way does something else there.</summary>
        private static readonly TimeSpan LongestStop = TimeSpan.FromMinutes(1);
        /// <summary>In yards. The end is told exactly, and who wanders in a small area goes to other places close to it.</summary>
        private const float SamePlace = 1, SameEnd = 0.1f;

        /// <summary>The unit only paused: it goes on to where it was sent before.</summary>
        private static bool IsResumed(IWaypointProcessor.UnitMovementState state, SplineStop stop, ref readonly PacketMonsterMove packet, DateTime time) =>
            state is { LastDestroyed: 0, LastSegment.Destination: { } planned } && time - stop.Time <= LongestStop && stop.Position.Distance3D(packet.Position) <= SamePlace &&
            planned.Distance3D(packet.Points[^1]) <= SameEnd && IsAsFast(state.LastSegment, in packet);

        /// <summary>Who walked before and runs now got another order.</summary>
        private static bool IsAsFast(IWaypointProcessor.Segment before, ref readonly PacketMonsterMove packet)
        {
            const float slack = 0.15f;
            if (before.MoveTime == 0 || packet.MoveTime == 0)
                return false;
            var length = packet.PackedPoints.Count > 0 ? packet.Position.TotalDistance(packet.PackedPoints, packet.Points[0]) : packet.Position.TotalDistance(packet.Points);
            var (then, now) = (before.OriginalDistance / before.MoveTime, length / packet.MoveTime);
            return MathF.Abs(then - now) <= MathF.Max(then, now) * slack;
        }

        /// <summary>Remembers where the unit stopped, when its last spline was still going on. The path stays as it was planned.</summary>
        private static void Stop(IWaypointProcessor.UnitMovementState state, DateTime time, Vec3 position)
        {
            var since = time - state.LastMovement;
            if (state.LastSegment is { Stop: null } last && since.TotalMilliseconds < state.LastMoveTime)
                last.Stop = new SplineStop(position, since.TotalMilliseconds / state.LastMoveTime, time);
        }

        /// <summary>A turn so soon after the way belongs to its end, a later one is something the unit does there.</summary>
        private static readonly TimeSpan TurnsAtEnd = TimeSpan.FromSeconds(1);

        private static void TurnAtEnd(IWaypointProcessor.UnitMovementState state, DateTime time, float orientation)
        {
            var sinceEnd = time - state.LastMovement - TimeSpan.FromMilliseconds(state.LastMoveTime);
            if (state.LastSegment is { FinalOrientation: null, FinalTarget: null, Stop: null } last && sinceEnd >= TimeSpan.Zero && sinceEnd <= TurnsAtEnd)
                last.FinalOrientation = orientation;
        }

        /// <summary>So soon after a hit a movement answers it.</summary>
        private static readonly TimeSpan AnswersHit = TimeSpan.FromMilliseconds(600);

        /// <summary>A spell sent the unit to the one it faces now. Who wandered until then did that without a pause, but it is a path of its own.</summary>
        private void PartAnswerToHit(IWaypointProcessor.UnitMovementState state, DateTime time)
        {
            var sinceEnd = time - state.LastMovement - TimeSpan.FromMilliseconds(state.LastMoveTime);
            var sinceHit = state.LastMovement - state.LastHit;
            if (state is not { LastSegment: { Stop: null } answer, Paths: [.., var path] } || sinceEnd < TimeSpan.Zero || sinceEnd > TurnsAtEnd || sinceHit < TimeSpan.Zero || sinceHit > AnswersHit)
                return;
            if (path.Segments.Count > 1)
            {
                path.Segments.Remove(answer);
                PacketToOriginalSplinePacket.Remove(answer.PacketNumber);
                answer.Wait = null;
                state.Paths.Add(path = new IWaypointProcessor.Path { FirstPacketNumber = answer.PacketNumber, PathStartTime = state.LastMovement });
                path.Segments.Add(answer);
            }
            path.IsAnswerToHit = true;
        }

        protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketSpellGo packet)
        {
            if (packet.Data == null)
                return true;
            foreach (ref readonly var target in packet.Data->HitTargets.AsSpan())
                if (!target.Equals(packet.Data->Caster) && State.TryGetValue(target, out var state))
                    state.LastHit = basePacket.Time.ToDateTime();
            return true;
        }

        /// <summary>The client is told that a unit fights a bit after it stopped.</summary>
        private static readonly TimeSpan StopsForFight = TimeSpan.FromSeconds(1);

        /// <summary>A player can't attack a unit with one of them.</summary>
        internal const GameDefines.UnitFlags SparingFlags = GameDefines.UnitFlags.NonAttackable | GameDefines.UnitFlags.ImmuneToPc;

        private void SetInCombat(IWaypointProcessor.UnitMovementState state, uint unitFlags, DateTime time)
        {
            var wasInCombat = state.InCombat;
            var (hasFlag, isSpared) = ((unitFlags & (uint)GameDefines.UnitFlags.InCombat) != 0, (unitFlags & (uint)SparingFlags) != 0);
            state.IsLetGo = hasFlag && isSpared && (state.IsLetGo || wasInCombat && !state.IsSpared);
            state.IsSpared = isSpared;
            if (state.IsLetGo)
            {
                state.InCombat = false;
                state.Interruption = null;
                return;
            }
            state.InCombat = hasFlag;
            if (!state.InCombat)
            {
                state.Interruption?.End(time);
                return;
            }
            Vec3? leavesAt = null;
            if (state.LastSegment is { Stop: { } stop } last && time - stop.Time <= StopsForFight)
            {
                last.Stop = null;
                leavesAt = stop.Position;
                time = stop.Time;
            }
            if (wasInCombat || state.Interruption?.Reopen(time) == true)
                return;
            if (TakeBackWayToEnemy(state, time) is { } way)
                (leavesAt, time) = (way.InitialNpcPosition, state.LastMovement + TimeSpan.FromMilliseconds(state.LastMoveTime));
            state.Interruption = new PathInterruption(time, leavesAt);
        }

        /// <summary>The client can be told that a unit goes to its enemy before it is told that it fights.</summary>
        /// <returns>null = the last movement is no such one</returns>
        private IWaypointProcessor.Segment? TakeBackWayToEnemy(IWaypointProcessor.UnitMovementState state, DateTime time)
        {
            if (state.LastSegment is not { FinalTarget: not null } way || time - state.LastMovement > PathInterruption.OpeningTime || state.Paths is not [.., { } path])
                return null;
            path.Segments.Remove(way);
            PacketToOriginalSplinePacket.Remove(state.LastMovementNumber);
            if (path.Segments.Count == 0)
                state.Paths.Remove(path);
            state.LastSegment = state.Paths is [.., { Segments: [.., var before] }] ? before : null;
            var (start, moveTime, packet) = state.BeforeLastMovement;
            // the movement before it was cut where this one began
            var untilThen = (uint)Math.Clamp(Math.Ceiling((state.LastMovement - start).TotalMilliseconds), 0, moveTime);
            (state.LastMovement, state.LastMoveTime, state.LastMovementNumber) = (start, untilThen, packet);
            return way;
        }

        private static void CutLastSegment(IWaypointProcessor.UnitMovementState state, Vec3 position, TimeSpan since)
        {
            if (state.LastSegment is not { } last)
                return;
            last.Stop = null;
            var done = since.TotalMilliseconds / state.LastMoveTime;
            if (InterruptedSpline.Cut(last.InitialNpcPosition, last.Waypoints, position, done))
                last.MoveTime = (uint)(done * last.MoveTime);
        }

        private void CheckIfNotRandom(IWaypointProcessor.UnitMovementState state, UniversalGuid mover, UniversalSplineFlag flags, SplineJump* jump)
        {
            if ((flags & UniversalSplineFlag.Parabolic) != 0  ||
                (jump != null && jump->Gravity > 0) ||
                (flags & UniversalSplineFlag.TransportEnter) != 0)
            {
                notRandom.Add(mover);
            }
        }

        protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketUpdateObject packet)
        {
            for (int i = 0; i < packet.Created.Length; ++i)
            {
                ref var create = ref packet.Created[i];

                var state = Get(create.Guid);
                state.JustSpawned = create.CreateType == CreateObjectType.Spawn;
                if (create.Values.TryGetInt(UpdateFields.UnitFlags, out var flags))
                    SetInCombat(state, (uint)flags, basePacket.Time.ToDateTime());

                if (create.Movement != null && create.Movement->SplineData != null && create.Movement->SplineData->MoveData != null)
                    ProcessUpdateMovement(basePacket, state, ref *create.Movement);
            }
            
            for (int i = 0; i < packet.Updated.Length; ++i)
            {
                ref var update = ref packet.Updated[i];
                if (update.Values.TryGetInt(UpdateFields.UnitFlags, out var flags))
                {
                    var state = Get(update.Guid);
                    SetInCombat(state, (uint)flags, basePacket.Time.ToDateTime());
                    state.HadCombat |= state.InCombat;
                }
            }

            for (int i = 0; i < packet.Destroyed.Length; ++i)
            {
                ref var destroyed = ref packet.Destroyed[i];
                var state = Get(destroyed.Guid);
                if (state.Paths.Count > 0)
                    state.Paths[^1].DestroysAfterPath = true;
                state.Interruption = null;
                state.LastDestroyed = basePacket.Number;
            }

            for (int i = 0; i < packet.OutOfRange.Length; ++i)
            {
                ref var outOfRange = ref packet.OutOfRange[i];

                var state = Get(outOfRange.Guid);
                state.Interruption = null;
                state.LastDestroyed = basePacket.Number;
            }

            return true;
        }
        
        public int? GetOriginalSpline(int packetNumber)
        {
            if (PacketToOriginalSplinePacket.TryGetValue(packetNumber, out var original))
                return original;
            return null;
        }

        /// <summary>A unit which stops only in a few places walks a path with pauses. Who wanders hardly ever comes back
        /// to exactly the same place.</summary>
        public static bool ReturnsToTheSamePlaces(IReadOnlyList<Vector2> stops)
        {
            const int minStops = 5;
            const float mostYards = 0.1f;
            // who wanders within a yard comes that close to its other places by chance
            const float partOfArea = 0.02f;
            // and the more often it stops there
            const float partOfUsualGap = 0.1f;
            if (stops.Count < minStops)
                return false;
            var (min, max) = (stops[0], stops[0]);
            foreach (var stop in stops)
                (min, max) = (Vector2.Min(min, stop), Vector2.Max(max, stop));
            var samePlace = MathF.Min(mostYards, Vector2.Distance(min, max) * MathF.Min(partOfArea, partOfUsualGap / MathF.Sqrt(stops.Count)));
            var places = new List<Vector2>();
            foreach (var stop in stops)
                if (!places.Exists(p => Vector2.DistanceSquared(p, stop) < samePlace * samePlace))
                {
                    places.Add(stop);
                    if (places.Count * 2 > stops.Count)
                        return false;
                }
            return true;
        }

        /// <summary>Who turns less goes on in one direction, 0.5 is any direction.</summary>
        private const float MinTurning = 0.35f;
        private const float StaysAroundRatio = 0.8f;

        public float RandomMovementPacketRatio(UniversalGuid guid)
        {
            if (notRandom.Contains(guid))
                return 0;
            
            if (!State.TryGetValue(guid, out var state))
                return -1;

            float CalculateRatio()
            {
                if (ReturnsToTheSamePlaces(state.Paths.Where(p => p.Segments.Count > 0 && p.Segments[^1].Waypoints.Count > 0)
                        .Select(p => p.Segments[^1].Waypoints[^1]).Select(p => new Vector2(p.X, p.Y)).ToList()))
                    return 0;
                if (WanderShape.TurnsAtPlaces(state.Paths))
                    return 0;

                Vector2 prevPoint = Vector2.Zero;
                Vector2 thisPoint = Vector2.Zero;
                Vector2 prevForward = Vector2.Zero;
                float anglesSum = 0;
                int anglesCount = 0;

                int i = 0;
                foreach (var path in state.Paths)
                {
                    bool pathAfterDespawn = !path.IsContinuationAfterPause;
                    if (path.IsContinuationAfterPause)
                    {
                        anglesSum += -1; // each pause means higher chance of random movement
                        anglesCount += 1;
                    }
                    foreach (var s in path.Segments)
                    {
                        for (var index = 0; index < s.Waypoints.Count; index++)
                        {
                            var w = s.Waypoints[index];
                            thisPoint = new Vector2(w.X, w.Y);
                            var thisForward = Vector2.Normalize(thisPoint - prevPoint);
                            var dotProduct = Vector2.Dot(prevForward, thisForward);

                            if (float.IsNaN(dotProduct))
                                continue; // it can happen if two points have the same x and y, i.e. the creature is flying

                            if (index != s.Waypoints.Count - 1 && // if this is the last point, then we want to check its angle
                                Math.Abs(dotProduct) > 0.90f) // going almost straight, let's ignore the point, as it is most likely a Z correction waypoint
                            {
                                continue;
                            }

                            if (i >= 2 && !pathAfterDespawn)
                            {
                                anglesSum += dotProduct;
                                anglesCount += 1;
                            }

                            prevPoint = thisPoint;
                            prevForward = thisForward;
                            i++;
                            pathAfterDespawn = false;
                        }
                    }
                }

                if (anglesCount == 0)
                    return 0.5f;
                var turning = 1 - ((anglesSum / anglesCount) / 2 + 0.5f);
                return turning >= MinTurning && WanderShape.StaysAround(state.Paths) || WanderShape.NeverReturns(state.Paths) ? Math.Max(turning, StaysAroundRatio) : turning;
            }

            if (!cachedRatios.TryGetValue(guid, out var ratio))
                cachedRatios[guid] = ratio = CalculateRatio();
            return ratio;
        }
    }
}