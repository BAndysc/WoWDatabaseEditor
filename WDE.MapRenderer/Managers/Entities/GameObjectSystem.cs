using TheEngine;
using Hexa.NET.ImGui;
using TheEngine.ECS;
using TheEngine.Utils;
using WDE.MpqReader.DBC;
using WDE.MpqReader.Structures;

namespace WDE.MapRenderer.Managers.Entities;

/// <summary>Gameobject: which one it is and in what state.</summary>
public struct GameObject : IComponentData
{
    public uint DisplayId;
    /// <summary>0 = no template</summary>
    public uint Entry;
    /// <summary>As sent by the server, see <see cref="GameObjectStates"/></summary>
    public int State;
    /// <summary>Size of the model itself, the scale of the gameobject goes on top</summary>
    public float ModelScale;
}

/// <summary>What the server says about the state of a gameobject</summary>
public static class GameObjectStates
{
    /// <summary>Open, or in use</summary>
    public const int Active = 0;
    /// <summary>Closed</summary>
    public const int Ready = 1;
    public const int Destroyed = 2;
}

public sealed class GameObjectSystem
{
    private readonly IEntityManager entityManager;

    public GameObjectSystem(IEntityManager entityManager, EntityInspector entityInspector)
    {
        this.entityManager = entityManager;
        entityInspector.RegisterInspectorDrawer(new GameObjectInspector(this));
    }

    // how many animations of its own an object can have
    private const int CustomAnimations = 4;

    /// <summary>Plays once one of the animations which the object has for its own use, e.g. a lever being pulled.
    /// Nothing happens when the model doesn't have it.</summary>
    public void PlayCustomAnimation(Entity gameObject, int index)
    {
        if (index < 0 || index >= CustomAnimations || !entityManager.HasManagedComponent<M2AnimationComponentData>(gameObject))
            return;
        var animation = entityManager.GetManagedComponent<M2AnimationComponentData>(gameObject);
        int id = (int)M2AnimationType.Custom0 + index;
        if (animation.Model.GetAnimationIndexByAnimationId(id) != null)
            animation.SetNewOneShotAnimation = id;
    }

    /// <summary>Plays any animation once, or stays in it (when it doesn't loop, in its last frame). False when the
    /// model doesn't have it.</summary>
    public bool PlayAnimation(Entity gameObject, M2AnimationType type, bool stay)
    {
        if (!entityManager.HasManagedComponent<M2AnimationComponentData>(gameObject))
            return false;
        var animation = entityManager.GetManagedComponent<M2AnimationComponentData>(gameObject);
        if (animation.Model.GetAnimationIndexByAnimationId((int)type) == null)
            return false;
        if (stay)
        {
            animation.SetNewAnimation = (int)type;
            animation.Flags = AnimationDataFlags.FallbackHoldsLastFrame;
            animation.SetNewOneShotAnimation = 0;
        }
        else
            animation.SetNewOneShotAnimation = (int)type;
        return true;
    }

    /// <summary>The animation of an object which goes away: many have none for that but one of falling apart, e.g.
    /// a tent which burns down. False when the model has neither.</summary>
    public bool PlayDespawn(Entity gameObject) =>
        PlayAnimation(gameObject, M2AnimationType.Despawn, true) || PlayAnimation(gameObject, M2AnimationType.Destroy, true);

    /// <summary>How long the animation of going away takes in milliseconds, 0 = there is none</summary>
    public uint GetDespawnTime(Entity gameObject) =>
        GetTime(gameObject, M2AnimationType.Despawn) is > 0 and var despawn ? despawn : GetTime(gameObject, M2AnimationType.Destroy);

    /// <summary>How long it takes to get into the state in milliseconds, 0 = it is there at once</summary>
    public uint GetTransitionTime(Entity gameObject, int state) => GetTime(gameObject, AnimationsOf(gameObject, state).Transition);

    private uint GetTime(Entity gameObject, M2AnimationType type)
    {
        if (!entityManager.HasManagedComponent<M2AnimationComponentData>(gameObject))
            return 0;
        var model = entityManager.GetManagedComponent<M2AnimationComponentData>(gameObject).Model;
        return model.GetAnimationIndexByAnimationId((int)type) is { } index ? model.sequences[index].duration : 0;
    }

    private static bool Has(M2 model, M2AnimationType type) => model.GetAnimationIndexByAnimationId((int)type) != null;

    private (M2AnimationType Loop, M2AnimationType Transition) AnimationsOf(Entity gameObject, int state)
    {
        var broken = (M2AnimationType.Destroyed, M2AnimationType.Destroy);
        switch (state)
        {
            case GameObjectStates.Active:
                // what can't be opened falls apart when it is used
                var model = entityManager.HasManagedComponent<M2AnimationComponentData>(gameObject)
                    ? entityManager.GetManagedComponent<M2AnimationComponentData>(gameObject).Model
                    : null;
                return model == null || Has(model, M2AnimationType.Open) || Has(model, M2AnimationType.Opened) || Has(model, M2AnimationType.Close)
                    ? (M2AnimationType.Opened, M2AnimationType.Open)
                    : broken;
            case GameObjectStates.Destroyed:
                return broken;
            default:
                return (M2AnimationType.Closed, M2AnimationType.Close);
        }
    }

    /// <summary>Models without the matching animation keep their stand animation.</summary>
    public void SetState(Entity gameObject, int state, bool playTransition)
    {
        entityManager.GetComponent<GameObject>(gameObject).State = state;
        if (!entityManager.HasManagedComponent<M2AnimationComponentData>(gameObject))
            return; // a building
        var animation = entityManager.GetManagedComponent<M2AnimationComponentData>(gameObject);
        var model = animation.Model;
        var (loop, transition) = AnimationsOf(gameObject, state);
        bool hasLoop = Has(model, loop);
        bool hasTransition = Has(model, transition);
        // an "open" door without an Opened loop holds the last frame of Open; everything else falls back to Stand
        if (!hasLoop && state != GameObjectStates.Ready && hasTransition)
        {
            animation.SetNewAnimation = (int)transition;
            animation.Flags = AnimationDataFlags.FallbackHoldsLastFrame;
            animation.SetNewOneShotAnimation = 0;
            return;
        }
        animation.SetNewAnimation = hasLoop ? (int)loop : (int)M2AnimationType.Stand;
        animation.Flags = AnimationDataFlags.None;
        animation.SetNewOneShotAnimation = playTransition && hasLoop && hasTransition ? (int)transition : 0;
    }
}

public sealed class GameObjectInspector : IRefInspectorDrawer<GameObject>
{
    private static readonly string[] stateNames = { "Active (open)", "Ready (closed)", "Alternative (destroyed)" };
    private readonly GameObjectSystem system;

    public GameObjectInspector(GameObjectSystem system)
    {
        this.system = system;
    }

    public void Draw(Entity entity, ref GameObject gameObject)
    {
        ImGui.TextUnformatted(gameObject.Entry == 0 ? "No template" : $"Entry: {gameObject.Entry}");
        ImGuiEx.Text($"Display id: {gameObject.DisplayId}");
        int state = gameObject.State;
        if (ImGui.Combo("State", ref state, stateNames, stateNames.Length))
            system.SetState(entity, state, true);
    }
}
