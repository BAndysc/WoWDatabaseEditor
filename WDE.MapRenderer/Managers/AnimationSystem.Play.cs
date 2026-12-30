using WDE.MpqReader.DBC;
using WDE.MpqReader.Structures;

namespace WDE.MapRenderer.Managers;

public partial class AnimationSystem
{
    /// <summary>The animation the model has for the wanted one: itself or the closest of its fallbacks.</summary>
    public unsafe (int animId, AnimationDataFlags flags) Resolve(M2 model, M2AnimationType type)
    {
        var flags = AnimationDataFlags.None;
        int animId = (int)type;
        if (model.GetAnimationIndexByAnimationId(animId) != null)
            return (animId, flags);

        Span<bool> visited = stackalloc bool[(int)animationDataStore.MaxId + 1];
        while (animationDataStore.TryGetValue((uint)animId, out var animationData) &&
               model.GetAnimationIndexByAnimationId(animId) == null &&
               !visited[animId])
        {
            visited[animId] = true;
            if (animationData->Fallback == 0)
                break;
            animId = (int)animationData->Fallback;
            flags = animationData->Flags;
        }
        return (animId, flags);
    }

    /// <summary>Loops the animation until told otherwise.</summary>
    public void Play(M2AnimationComponentData animation, M2AnimationType type)
    {
        (animation.SetNewAnimation, animation.Flags) = Resolve(animation.Model, type);
    }

    /// <summary>Plays the animation once, then the looped one goes on.</summary>
    public void PlayOnce(M2AnimationComponentData animation, M2AnimationType type)
    {
        (animation.SetNewOneShotAnimation, animation.OneShotFlags) = Resolve(animation.Model, type);
    }

    /// <summary>What the arms do while the legs go on with the looped animation, null = the same.</summary>
    public void PlayOnUpperBody(M2AnimationComponentData animation, M2AnimationType? type)
    {
        animation.UpperBodyAnimation = type.HasValue ? Resolve(animation.Model, type.Value).animId : -1;
    }

    /// <summary>In milliseconds, 0 = the model has nothing like it.</summary>
    public float GetDuration(M2 model, M2AnimationType type) =>
        model.GetAnimationIndexByAnimationId(Resolve(model, type).animId) is { } index ? model.sequences[index].duration : 0;

    /// <summary>World speed (yards per second) the given movement animation is made for; 0 = unknown.
    /// Movement speed divided by this is the playback rate at which the feet don't slide.</summary>
    public float GetMoveSpeed(M2 model, M2AnimationType type)
    {
        return model.GetAnimationIndexByAnimationId(Resolve(model, type).animId) is { } index ? model.sequences[index].movespeed : 0;
    }
}
