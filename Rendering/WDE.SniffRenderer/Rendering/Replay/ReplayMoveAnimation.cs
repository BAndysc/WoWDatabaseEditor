using WDE.MpqReader.Structures;

namespace WDE.SniffRenderer.Rendering;

/// <summary>Animations of going another way than ahead. On the ground there are none for sideways: the body is turned
/// (see <see cref="MoveDirections.GetBodyTurn"/>) and runs as always.</summary>
public static class ReplayMoveAnimation
{
    public static M2AnimationType GetSwim(MoveDirection direction) => direction.GetSide() switch
    {
        > 0 => M2AnimationType.SwimLeft,
        < 0 => M2AnimationType.SwimRight,
        _ => direction.IsBackward() ? M2AnimationType.SwimBackwards : M2AnimationType.Swim
    };

    public static M2AnimationType GetMountSwim(MoveDirection direction) => direction.GetSide() switch
    {
        > 0 => M2AnimationType.MountSwimLeft,
        < 0 => M2AnimationType.MountSwimRight,
        _ => direction.IsBackward() ? M2AnimationType.MountSwimBackwards : M2AnimationType.MountSwimRun
    };

    /// <summary>Flying without a mount</summary>
    public static M2AnimationType GetOwnFlight(MoveDirection direction) => direction.GetSide() switch
    {
        > 0 => M2AnimationType.FlySwimLeft,
        < 0 => M2AnimationType.FlySwimRight,
        _ => direction.IsBackward() ? M2AnimationType.FlySwimBackwards : M2AnimationType.FlySwim
    };

    /// <summary>Flying on a mount another way than ahead: the animation of the mounts of the newer clients, and of the older ones</summary>
    public static (M2AnimationType OfMount, M2AnimationType Any) GetFlight(MoveDirection direction) => direction.GetSide() switch
    {
        > 0 => (M2AnimationType.MountFlightLeft, GetOwnFlight(direction)),
        < 0 => (M2AnimationType.MountFlightRight, GetOwnFlight(direction)),
        _ => (M2AnimationType.MountFlightBackwards, GetOwnFlight(direction))
    };

    /// <summary>The feet of somebody who turns in place, to the left when positive</summary>
    public static M2AnimationType GetTurn(int side) => side > 0 ? M2AnimationType.ShuffleLeft : M2AnimationType.ShuffleRight;

    /// <summary>Is it played as fast as the unit goes, so that the feet don't slide?</summary>
    public static bool GoesWithSpeed(M2AnimationType animation) => animation is
        M2AnimationType.Walk or M2AnimationType.Run or M2AnimationType.Walkbackwards or
        M2AnimationType.Swim or M2AnimationType.SwimLeft or M2AnimationType.SwimRight or M2AnimationType.SwimBackwards;
}
