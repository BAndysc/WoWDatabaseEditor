using TheEngine.ECS;
using TheMaths;

namespace WDE.SniffRenderer.Rendering;

/// <summary>What the gameobject was given last: doing it again would cost for nothing</summary>
public struct ReplayGameObject : IComponentData
{
    public Vector3 Position; // NaN = not placed yet
    public Quaternion Rotation;
    public float Scale;
    public int State; // -1 = none yet
    public int Animation; // which of the recorded animations was looked at last, -1 = none yet

    public static ReplayGameObject Create(float scale) => new() { Position = new Vector3(float.NaN), Scale = scale, State = -1, Animation = -1 };
}

/// <summary>Places the gameobjects, opens and closes them.</summary>
public sealed class ReplayGameObjectSystem
{
    // a change of the state is animated when it is seen, not after a jump
    private const long MaxAnimatedStepMs = 1000;

    private readonly ReplayScene scene;

    public ReplayGameObjectSystem(ReplayScene scene)
    {
        this.scene = scene;
    }

    public void Update(in ReplayClock clock)
    {
        bool animate = clock.Playing && Math.Abs(clock.Time - clock.ShownTime) < MaxAnimatedStepMs;
        foreach (var index in scene.GameObjects)
        {
            var obj = scene.GetObject(index);
            var gameObject = scene.GetGameObject(index);
            ref var shown = ref scene.Get<ReplayGameObject>(index);

            var position = obj.Position.GetValueAt(clock.Time);
            var rotation = obj.Rotation.GetValueAt(clock.Time) ?? Quaternion.CreateFromAxisAngle(Vectors.Up, obj.Orientation.GetValueAt(clock.Time));
            if (position != shown.Position || rotation != shown.Rotation)
            {
                gameObject.Position = position;
                gameObject.Rotation = rotation;
                shown.Position = position;
                shown.Rotation = rotation;
            }

            var scale = obj.Scale.GetValueAt(clock.Time);
            if (scale > 0 && scale != shown.Scale)
            {
                gameObject.Scale = scale;
                shown.Scale = scale;
            }

            var state = obj.GameObjectState.GetValueAt(clock.Time);
            if (state != shown.State)
            {
                gameObject.SetState(state, animate && shown.State >= 0);
                shown.State = state;
            }

            int animation = Math.Max(0, obj.GameObjectAnimations.GetIndexAt(clock.Time));
            if (animation != shown.Animation)
            {
                shown.Animation = animation;
                var played = obj.GameObjectAnimations.GetEntry(animation).Value;
                if (animate && !played.IsEmpty)
                    gameObject.PlayCustomAnimation(played.Animation);
            }
            scene.Show(index, true);
        }
    }
}
