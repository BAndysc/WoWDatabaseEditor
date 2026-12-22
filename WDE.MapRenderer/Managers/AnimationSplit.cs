using WDE.MpqReader.Structures;

namespace WDE.MapRenderer.Managers;

/// <summary>When the upper body can do something else than the legs.</summary>
public static class AnimationSplit
{
    /// <summary>Whether <paramref name="action"/> is played by the upper body only, while the rest keeps playing <paramref name="body"/>.</summary>
    public static bool IsSplit(int body, int action) => KeepsLegsBusy((M2AnimationType)body) && !NeedsWholeBody((M2AnimationType)action);

    /// <summary>Moving, riding and sitting animations: interrupting them would make the feet slide or the rider stand up</summary>
    public static bool KeepsLegsBusy(M2AnimationType animation) => animation is
        M2AnimationType.Walk or M2AnimationType.Run or M2AnimationType.Sprint or M2AnimationType.StealthWalk or
        M2AnimationType.ShuffleLeft or M2AnimationType.ShuffleRight or M2AnimationType.Walkbackwards or
        M2AnimationType.RunLeft or M2AnimationType.RunRight or
        M2AnimationType.Swim or M2AnimationType.SwimIdle or M2AnimationType.SwimLeft or M2AnimationType.SwimRight or M2AnimationType.SwimBackwards or
        M2AnimationType.Mount or
        M2AnimationType.SitGround or M2AnimationType.SitChairLow or M2AnimationType.SitChairMed or M2AnimationType.SitChairHigh or
        M2AnimationType.KneelLoop;

    private static bool NeedsWholeBody(M2AnimationType animation) => animation is
        M2AnimationType.Stand or M2AnimationType.Death or M2AnimationType.Dead or M2AnimationType.Rise or
        M2AnimationType.JumpStart or M2AnimationType.Jump or M2AnimationType.JumpEnd or M2AnimationType.JumpLandRun or M2AnimationType.Fall or
        M2AnimationType.Knockdown or M2AnimationType.Drown or M2AnimationType.Drowned or M2AnimationType.Whirlwind or
        M2AnimationType.Birth or M2AnimationType.Spawn or M2AnimationType.Despawn or M2AnimationType.Submerge or M2AnimationType.Submerged or
        M2AnimationType.LiftOff or M2AnimationType.Land or M2AnimationType.MountSpecial or
        M2AnimationType.SitGroundDown or M2AnimationType.SitGroundUp or M2AnimationType.SleepDown or M2AnimationType.SleepUp or
        M2AnimationType.Sleep or M2AnimationType.KneelStart or M2AnimationType.KneelEnd or
        M2AnimationType.EmoteDance or M2AnimationType.EmoteDanceOnce or M2AnimationType.EmoteDanceSpecial ||
        KeepsLegsBusy(animation);
}
