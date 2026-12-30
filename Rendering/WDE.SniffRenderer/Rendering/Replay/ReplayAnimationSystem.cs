using TheEngine;
using Hexa.NET.ImGui;
using TheEngine.ECS;
using TheEngine.Utils;
using WDE.Common.Database;
using WDE.MapRenderer.Managers;
using WDE.MapRenderer.Managers.Entities;
using WDE.MpqReader.DBC;
using WDE.MpqReader.Structures;
using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

public struct ReplayAnimation : IComponentData
{
    /// <summary>What the unit loops</summary>
    public M2AnimationType Current;
    /// <summary>Animation of the spell being cast, -1 = none</summary>
    public int Cast;
    public bool WasDead;
    /// <summary>The last of the things which are played once, -1 = none was looked at yet</summary>
    public int LastSwing, LastHit, LastEmote, LastAnimKit;
    /// <summary>The last window of the npc which was looked at, and the last of its emotes</summary>
    public int LastWindow, LastWindowEmote;
    /// <summary>Whether the mount was high above the ground where that was looked at last: it is asked again only
    /// after it went on a bit, to look costs a ray through the world</summary>
    public bool Airborne, AirborneLooked;
    public Vector3 AirborneAt;
    /// <summary>Frames since a look which found no ground at all (it may not be loaded yet), -1 = it was found</summary>
    public int FramesWithoutGround;

    public static ReplayAnimation Create() => new() { Cast = -1, LastSwing = -1, LastHit = -1, LastEmote = -1, LastAnimKit = -1 };
}

/// <summary>Chooses what the units play from everything that is known about them.</summary>
public sealed unsafe class ReplayAnimationSystem
{
    // a swing or an emote which is older is not started, e.g. when the unit has just been loaded
    private const long MaxEventAgeMs = 1000;
    private const float MinRate = 0.4f, MaxRate = 2.5f;
    private const float MinSpeed = 0.1f;
    // faster than this nothing walks, whatever its flags say
    private const float WalkSpeedLimit = 4;

    private readonly ReplayScene scene;
    private readonly ReplayVehicleSystem vehicles;
    private readonly AnimationSystem animationSystem;
    private readonly EmoteStore emoteStore;
    private readonly AnimKitStore animKits;

    private readonly ChunkManager chunks;
    // a mount which is higher than this above the ground flies (a jump doesn't get that high)
    private const float FlightHeight = 3;
    // and it is looked at again only after the mount went this far
    private const float FlightStep = 0.75f;
    // where there was no ground (the tile may still load) one which stays in its place looks again after this many frames
    private const int FramesToLookForGroundAgain = 60;

    /// <summary>What a mount does in the air: the animations of flying which its model has, null when it has none
    /// (it then runs in the air as it does on the ground).</summary>
    private static M2AnimationType? GetFlight(CreatureInstance unit, bool moving, MoveDirection direction, M2AnimationType onGround)
    {
        if (moving && direction != MoveDirection.Forward)
        {
            var aside = ReplayMoveAnimation.GetFlight(direction);
            if (unit.MountHasAnimation(aside.OfMount))
                return aside.OfMount;
            if (unit.MountHasAnimation(aside.Any))
                return aside.Any;
        }
        // the mounts of the newer clients have animations of their own for it
        if (moving && onGround == M2AnimationType.Walk && unit.MountHasAnimation(M2AnimationType.MountFlightWalk))
            return M2AnimationType.MountFlightWalk;
        if (moving && unit.MountHasAnimation(M2AnimationType.MountFlightRun))
            return M2AnimationType.MountFlightRun;
        if (unit.MountHasAnimation(M2AnimationType.MountFlightIdle))
            return M2AnimationType.MountFlightIdle;
        if (moving && unit.MountHasAnimation(M2AnimationType.FlyRun))
            return M2AnimationType.FlyRun;
        if (unit.MountHasAnimation(M2AnimationType.FlyStand))
            return M2AnimationType.FlyStand;
        return unit.MountHasAnimation(M2AnimationType.Fly) ? M2AnimationType.Fly : null;
    }

    public ReplayAnimationSystem(ReplayScene scene, ReplayVehicleSystem vehicles, AnimationSystem animationSystem, EmoteStore emoteStore, AnimKitStore animKits, ChunkManager chunks)
    {
        this.chunks = chunks;
        this.scene = scene;
        this.vehicles = vehicles;
        this.animationSystem = animationSystem;
        this.emoteStore = emoteStore;
        this.animKits = animKits;
    }

    public void Update(in ReplayClock clock)
    {
        foreach (var index in scene.Units)
        {
            var obj = scene.GetObject(index);
            var unit = scene.GetUnit(index);
            ref var animation = ref scene.Get<ReplayAnimation>(index);
            ref var ride = ref scene.Get<ReplayRide>(index);
            ref readonly var placement = ref scene.Get<ReplayPlacement>(index);
            var seat = vehicles.GetSeat(ride.Seat);

            bool dead = obj.LooksDeadAt(clock.Time);
            // one which is dead from the beginning is lying already
            if (dead && !animation.WasDead && clock.Steady && animation.LastSwing >= 0)
                unit.OneShotAnimation = M2AnimationType.Death;
            animation.WasDead = dead;

            var loop = GetRideAnimation(in ride, seat);
            // What is carried moves as what carries it does. And a seat can ask for an animation which only riders
            // have (a kodo harnessed to a wagon "sits" on a seat): one whose model has no such animation does what
            // it would do on the ground, so the kodo walks.
            bool moving = placement.Moving;
            float speed = placement.Speed;
            var direction = placement.Direction;
            if (ride.Riding && !ride.Changing && (MirrorsVehicle(seat) || HasNoAnimation(unit, loop)) &&
                FindCarrier(obj, clock.Time) is >= 0 and var carrier)
            {
                ref readonly var carried = ref scene.Get<ReplayPlacement>(carrier);
                moving = carried.Moving;
                speed = carried.Speed;
                direction = carried.Direction;
                loop = -1;
            }
            else if (ride.Riding && loop is (int)M2AnimationType.Run or (int)M2AnimationType.Walk && FindCarrier(obj, clock.Time) is >= 0 and var puller)
            {
                // wheels which a seat makes turn: as fast as the whole thing goes, and not at all when it stands
                ref readonly var carried = ref scene.Get<ReplayPlacement>(puller);
                moving = carried.Moving;
                speed = carried.Speed;
                if (!moving)
                    loop = (int)M2AnimationType.Stand;
            }
            if (loop < 0)
            {
                bool mounted = scene.Get<ReplayGear>(index).HasMount && unit.Mount != null; // not every mount can be shown by this client
                loop = (int)(mounted ? M2AnimationType.Mount : GetOwnAnimation(obj, unit, in animation, moving, speed, direction, dead, clock.Time));
            }
            if (loop == (int)M2AnimationType.Stand && ride.RiddenAnimation >= 0)
                loop = ride.RiddenAnimation;
            if (loop == (int)M2AnimationType.Stand)
            {
                ref readonly var auras = ref scene.Get<ReplayAuras>(index);
                if (auras.StateAnimKit != 0 && animKits.TryGetState(auras.StateAnimKit, out var ofAura) && ofAura.Body > 0)
                    loop = ofAura.Body;
                else if (auras.StateAnimation > 0)
                    loop = auras.StateAnimation;
                else if (placement.Turning != 0 && !obj.IsFlying.GetValueAt(clock.Time) && obj.AnimTier.GetValueAt(clock.Time) == 0)
                    loop = (int)ReplayMoveAnimation.GetTurn(placement.Turning);
            }

            if (ride.HasChange)
                PlayRideChange(obj, unit, ref ride, in clock);
            PlayEmote(obj, unit, ref animation, in clock);
            PlayWindowEmotes(obj, unit, ref animation, in clock);
            PlayMelee(obj, unit, ref animation, in clock, !dead && seat == null);

            var current = (M2AnimationType)loop;
            animation.Current = current;
            unit.Animation = current;
            // the legs run, the arms cast
            unit.UpperBodyAnimation =
                animation.Cast >= 0 && AnimationSplit.IsSplit(loop, animation.Cast) ? (M2AnimationType)animation.Cast
                : seat != null && !ride.Changing && seat->Flags.HasFlagFast(VehicleSeatFlags.HasRideUpperAnimation) && seat->RideUpperAnimationLoop >= 0 ? (M2AnimationType)seat->RideUpperAnimationLoop
                : dead ? null : GetUpperBodyOfKits(obj, index, clock.Time);

            // paused: idle animations go on, but nobody runs on the spot
            unit.AnimationSpeed = clock.Playing ? clock.Speed * GetRate(unit, current, moving, speed) : moving ? 0 : 1;

            // the rider sits, the mount is the one which runs
            if (current == M2AnimationType.Mount)
            {
                var tier = obj.IsSwimming.GetValueAt(clock.Time) ? AnimTier.Swim : obj.AnimTier.GetValueAt(clock.Time) is >= 0 and <= 4 and var known ? (AnimTier)known : AnimTier.Ground;
                // the mounts of the newer clients have animations of their own for the water
                var swims = placement.Moving ? ReplayMoveAnimation.GetMountSwim(direction) : M2AnimationType.MountSwimIdle;
                var ofMount = tier == AnimTier.Swim && unit.MountHasAnimation(swims) ? swims
                    : !placement.Moving ? placement.Turning != 0 && tier == AnimTier.Ground && unit.MountHasAnimation(ReplayMoveAnimation.GetTurn(placement.Turning))
                        ? ReplayMoveAnimation.GetTurn(placement.Turning) : M2AnimationType.Stand
                    : tier == AnimTier.Swim ? ReplayMoveAnimation.GetSwim(direction)
                    : direction.IsBackward() ? M2AnimationType.Walkbackwards
                    : obj.IsRunning.GetValueAt(clock.Time) || placement.Speed > WalkSpeedLimit ? M2AnimationType.Run : M2AnimationType.Walk;
                float rate = 1;
                // players don't tell that they fly: who is high above the ground on a mount with wings does
                var place = new Vector3(placement.Place.X, placement.Place.Y, placement.Place.Z);
                // only a mount which can fly is worth the look at the ground
                var flight = GetFlight(unit, placement.Moving, direction, ofMount);
                if (flight.HasValue && (!animation.AirborneLooked || Vector3.DistanceSquared(place, animation.AirborneAt) > FlightStep * FlightStep ||
                                        animation.FramesWithoutGround >= 0 && ++animation.FramesWithoutGround > FramesToLookForGroundAgain))
                {
                    animation.AirborneLooked = true;
                    animation.AirborneAt = place;
                    var ground = chunks.HeightAtPosition(place.X, place.Y, place.Z);
                    animation.FramesWithoutGround = ground.HasValue ? -1 : 0;
                    animation.Airborne = ground.HasValue && place.Z - ground.Value > FlightHeight;
                }
                // who says that it flies does, however low
                // (over deep water the ground is far below as well: who swims doesn't fly)
                if (flight.HasValue && (animation.Airborne && tier != AnimTier.Swim || obj.IsFlying.GetValueAt(clock.Time)))
                    ofMount = flight.Value;
                else if (placement.Moving && placement.Speed > MinSpeed && unit.GetMountMoveSpeed(ofMount) is > MinSpeed and var authored)
                    rate = Math.Clamp(placement.Speed / authored, MinRate, MaxRate);
                unit.SetMountAnimation(ofMount, clock.Playing ? clock.Speed * rate : placement.Moving ? 0 : 1);
            }
        }
    }

    /// <summary>What the arms do because of an aura or of the server, whatever the legs do, e.g. hold something</summary>
    private M2AnimationType? GetUpperBodyOfKits(SniffObject obj, int index, long time)
    {
        if (scene.Get<ReplayAuras>(index).StateAnimKit is var ofAura and not 0 && animKits.TryGetState(ofAura, out var state) && state.UpperBody > 0)
            return (M2AnimationType)state.UpperBody;
        if (obj.AiAnimKit.GetValueAt(time) is var kit and not 0 && animKits.TryGetState(kit, out state) && state.UpperBody > 0)
            return (M2AnimationType)state.UpperBody;
        if (obj.StateAnimKit.GetValueAt(time) is var standing and not 0 && animKits.TryGetState(standing, out state) && state.UpperBody > 0)
            return (M2AnimationType)state.UpperBody;
        return null;
    }

    /// <summary>Movement animations play at the rate the unit really moves, so the feet don't slide.</summary>
    private static float GetRate(CreatureInstance unit, M2AnimationType animation, bool moving, float speed)
    {
        if (!moving || speed <= MinSpeed || !ReplayMoveAnimation.GoesWithSpeed(animation))
            return 1;
        var authored = unit.GetAnimationMoveSpeed(animation);
        return authored > MinSpeed ? Math.Clamp(speed / authored, MinRate, MaxRate) : 1;
    }

    /// <summary>The one at the bottom of the vehicles which carry an object, -1 when it can't be found.</summary>
    private int FindCarrier(SniffObject obj, long time)
    {
        int found = -1;
        for (int depth = 0; depth < 5; ++depth)
        {
            var vehicle = obj.Vehicle.GetValueAt(time).Vehicle;
            int index = scene.IndexOf(vehicle);
            if (index < 0 || !scene.Has(index))
                break;
            found = index;
            obj = scene.GetObject(index);
        }
        return found;
    }

    private static bool MirrorsVehicle(VehicleSeat* seat) =>
        seat != null && seat->FlagsB.HasFlagFast(VehicleSeatFlagsB.MirrorsVehicleAnimation);

    private bool HasNoAnimation(CreatureInstance unit, int animation) =>
        animation >= 0 && unit.Model is { } model &&
        model.GetAnimationIndexByAnimationId(animationSystem.Resolve(model, (M2AnimationType)animation).animId) == null;

    /// <returns>-1 when it does what it would do on the ground</returns>
    private int GetRideAnimation(in ReplayRide ride, VehicleSeat* seat)
    {
        if (ride.Changing)
        {
            ref readonly var changing = ref *vehicles.GetSeat(ride.ChangingSeat);
            int animation = -1;
            if (ride.Phase == VehicleSeatTransition.Phase.Waiting)
            {
                if (!ride.Riding && changing.Flags.HasFlagFast(VehicleSeatFlags.HasRideAnimation))
                    animation = changing.RideAnimationLoop;
            }
            else if (ride.Riding)
            {
                if (changing.Flags.HasFlagFast(VehicleSeatFlags.HasEnterAnimation))
                    animation = changing.EnterAnimationLoop;
            }
            else if (changing.Flags.HasFlagFast(VehicleSeatFlags.HasExitAnimation))
                animation = changing.ExitAnimationLoop;

            if (animation >= 0 || ride.Phase == VehicleSeatTransition.Phase.Waiting)
                return animation;
        }
        return seat != null && seat->Flags.HasFlagFast(VehicleSeatFlags.HasRideAnimation) ? seat->RideAnimationLoop : -1;
    }

    private M2AnimationType GetOwnAnimation(SniffObject obj, CreatureInstance unit, in ReplayAnimation animation, bool moving, float speed, MoveDirection direction, bool dead, long time)
    {
        if (dead)
            return M2AnimationType.Dead;

        var tier = obj.IsSwimming.GetValueAt(time) ? AnimTier.Swim : obj.AnimTier.GetValueAt(time) is >= 0 and <= 4 and var known ? (AnimTier)known : AnimTier.Ground;
        if (moving)
        {
            // who flies on their own moves as in the water, when the model can do that (birds only fly)
            if (tier == AnimTier.Ground && obj.IsFlying.GetValueAt(time) && obj.MoveDirection.Count > 0)
            {
                var (flies, swims) = (ReplayMoveAnimation.GetOwnFlight(direction), ReplayMoveAnimation.GetSwim(direction));
                if (unit.HasAnimation(flies))
                    return flies;
                if (unit.HasAnimation(swims))
                    return swims;
            }
            // a player doesn't tell whether it walks: one which is as fast as a run runs
            bool runs = obj.IsRunning.GetValueAt(time) || speed > WalkSpeedLimit;
            return tier == AnimTier.Swim ? ReplayMoveAnimation.GetSwim(direction)
                : direction.IsBackward() ? M2AnimationType.Walkbackwards
                : runs ? M2AnimationType.Run : M2AnimationType.Walk;
        }

        var idle = M2AnimationType.Stand;
        if (animation.Cast >= 0)
            idle = (M2AnimationType)animation.Cast;
        else if (obj.IsCastingSpell.GetValueAt(time))
            idle = M2AnimationType.ReadySpellOmni;
        else if (obj.IsInCombat.GetValueAt(time))
            idle = unit.ReadyAnimation;
        else if (tier == AnimTier.Swim)
            idle = M2AnimationType.SwimIdle;
        else if (tier != AnimTier.Ground)
            idle = animationSystem.GetAnimationType(unit.Model, null, null, tier) ?? M2AnimationType.Stand;
        if (idle != M2AnimationType.Stand)
            return idle;

        if (obj.EmoteState.GetValueAt(time) is var emoteState && emoteState != 0)
            return emoteStore.TryGetValue((uint)emoteState, out var emote) ? (M2AnimationType)emote->AnimId : M2AnimationType.Stand;

        // what the server made it do, e.g. in a scripted scene
        if (obj.AiAnimKit.GetValueAt(time) is var kit && kit != 0 && animKits.TryGetState(kit, out var ofKit) && ofKit.Body > 0)
            return (M2AnimationType)ofKit.Body;
        if (obj.StateAnimKit.GetValueAt(time) is var standing && standing != 0 && animKits.TryGetState(standing, out ofKit) && ofKit.Body > 0)
            return (M2AnimationType)ofKit.Body;
        if (obj.StateAnimation.GetValueAt(time) is var animationId && animationId != 0)
            return (M2AnimationType)animationId;

        return obj.StandState.GetValueAt(time) switch
        {
            1 => M2AnimationType.SitGround,
            2 => M2AnimationType.SitChairMed,
            3 => M2AnimationType.Sleep,
            4 => M2AnimationType.SitChairLow,
            5 => M2AnimationType.SitChairMed,
            6 => M2AnimationType.SitChairHigh,
            7 => M2AnimationType.Dead,
            8 => M2AnimationType.KneelLoop,
            9 => M2AnimationType.Submerged,
            _ => M2AnimationType.Stand
        };
    }

    /// <summary>Animations which are played once at the turning points of the way to or off a seat.</summary>
    private void PlayRideChange(SniffObject obj, CreatureInstance unit, ref ReplayRide ride, in ReplayClock clock)
    {
        ref readonly var seat = ref *vehicles.GetSeat(ride.ChangingSeat);
        if (clock.Steady && ride.Riding && clock.ShownTime < ride.ChangeTime && clock.Time >= ride.ChangeTime &&
            seat.Flags.HasFlagFast(VehicleSeatFlags.HasVehicleEnterAnimation) && seat.VehicleEnterAnimation > 0 &&
            scene.GetShownUnit(obj.Vehicle.GetValueAt(clock.Time).Vehicle) is { } vehicle)
            vehicle.OneShotAnimation = (M2AnimationType)seat.VehicleEnterAnimation;

        if (ride.AnimatedPhase == ride.Phase)
            return;
        ride.AnimatedPhase = ride.Phase;
        if (!clock.Steady)
            return;
        bool moving = ride.Phase == VehicleSeatTransition.Phase.Moving;
        int once = -1;
        if (ride.Riding && moving && seat.Flags.HasFlagFast(VehicleSeatFlags.HasEnterAnimation))
            once = seat.EnterAnimationStart;
        else if (ride.Riding && !moving && seat.Flags.HasFlagFast(VehicleSeatFlags.HasRideAnimation))
            once = seat.RideAnimationStart;
        else if (!ride.Riding && seat.Flags.HasFlagFast(VehicleSeatFlags.HasExitAnimation))
            once = moving ? seat.ExitAnimationStart : seat.ExitAnimationEnd;
        if (once > 0)
            unit.OneShotAnimation = (M2AnimationType)once;
    }

    private void PlayEmote(SniffObject obj, CreatureInstance unit, ref ReplayAnimation animation, in ReplayClock clock)
    {
        if (TryGetNew(obj.OneShotEmotes, ref animation.LastEmote, in clock, out var emote) && !emote.IsEmpty &&
            emoteStore.TryGetValue((uint)emote.EmoteId, out var definition))
            unit.OneShotAnimation = (M2AnimationType)definition->AnimId;

        if (TryGetNew(obj.OneShotAnimKits, ref animation.LastAnimKit, in clock, out var kit) && !kit.IsEmpty &&
            animKits.TryGetAnimation(kit.AnimKit, out var kitAnimation) && kitAnimation > 0)
            unit.OneShotAnimation = (M2AnimationType)kitAnimation;
    }

    // the client leaves a moment between them
    private const long WindowEmotePauseMs = 500;

    /// <summary>One after another, each when the one before it is over.</summary>
    private void PlayWindowEmotes(SniffObject obj, CreatureInstance unit, ref ReplayAnimation animation, in ReplayClock clock)
    {
        int window = obj.WindowEmotes.GetIndexAt(clock.Time), due = -1;
        if (window < 0 || obj.WindowEmotes.GetEntry(window) is not (var next, { } shown))
            return;
        M2AnimationType dueAnimation = default;
        long dueAt = next;
        for (int i = 0; i < shown.Emotes.Count; ++i)
        {
            next += shown.Emotes[i].DelayMs;
            if (clock.Time < next)
                break;
            (due, dueAt) = (i, next);
            dueAnimation = emoteStore.TryGetValue((uint)shown.Emotes[i].Emote, out var definition) ? (M2AnimationType)definition->AnimId : M2AnimationType.Stand;
            next += (long)unit.GetDuration(dueAnimation) + WindowEmotePauseMs;
        }
        if (animation.LastWindow == window && animation.LastWindowEmote == due)
            return;
        (animation.LastWindow, animation.LastWindowEmote) = (window, due);
        if (due >= 0 && dueAnimation != M2AnimationType.Stand && clock.Steady && clock.Time - dueAt <= MaxEventAgeMs)
            unit.OneShotAnimation = dueAnimation;
    }

    private static void PlayMelee(SniffObject obj, CreatureInstance unit, ref ReplayAnimation animation, in ReplayClock clock, bool canFight)
    {
        bool swings = TryGetNew(obj.Swings, ref animation.LastSwing, in clock, out var swing) && !swing.IsEmpty;
        bool isHit = TryGetNew(obj.HitsTaken, ref animation.LastHit, in clock, out var hit) && !hit.IsEmpty;
        if (!canFight)
            return;

        if (swings && !swing.NoAnimation)
            unit.Attack(swing.OffHand);
        if (!isHit)
            return;
        MeleeDefense? defense = hit.VictimState switch
        {
            MeleeVictimState.MeleeVictimDodge => MeleeDefense.Dodge,
            MeleeVictimState.MeleeVictimParry => MeleeDefense.Parry,
            MeleeVictimState.MeleeVictimBlock => MeleeDefense.Block,
            _ when hit.Damage > 0 => hit.Critical ? MeleeDefense.CriticallyWounded : MeleeDefense.Wounded,
            _ => null
        };
        if (defense.HasValue)
            unit.Defend(defense.Value);
    }

    /// <summary>true when something happened since the last time and it is to be played. After a jump in time it is only remembered.</summary>
    private static bool TryGetNew<T>(TimedValue<T> events, ref int last, in ReplayClock clock, out T value)
    {
        value = default!;
        int index = Math.Max(0, events.GetIndexAt(clock.Time));
        if (index == last)
            return false;
        last = index;
        if (!clock.Steady || events.Count == 0)
            return false;
        (var time, value) = events.GetEntry(index);
        return clock.Time - time <= MaxEventAgeMs;
    }
}

public sealed class ReplayAnimationInspector : IRefInspectorDrawer<ReplayAnimation>
{
    public void Draw(Entity entity, ref ReplayAnimation component)
    {
        ImGuiEx.Text($"Animation: {component.Current}");
        if (component.Cast >= 0)
            ImGuiEx.Text($"Casting: {(M2AnimationType)component.Cast}");
        if (component.WasDead)
            ImGui.TextUnformatted("Dead"u8);
    }
}
