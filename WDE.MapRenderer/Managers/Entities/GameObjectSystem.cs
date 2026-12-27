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
    /// <summary>As sent by the server: 0 = active (open/used), 1 = ready (closed), 2 = alternative (destroyed)</summary>
    public int State;
    /// <summary>Size of the model itself, the scale of the gameobject goes on top</summary>
    public float ModelScale;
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

    /// <summary>Models without the matching animation keep their stand animation.</summary>
    public void SetState(Entity gameObject, int state, bool playTransition)
    {
        entityManager.GetComponent<GameObject>(gameObject).State = state;
        if (!entityManager.HasManagedComponent<M2AnimationComponentData>(gameObject))
            return; // a building
        var animation = entityManager.GetManagedComponent<M2AnimationComponentData>(gameObject);
        var model = animation.Model;
        var (loop, transition) = state switch
        {
            0 => (M2AnimationType.Opened, M2AnimationType.Open),
            2 => (M2AnimationType.Destroyed, M2AnimationType.Destroy),
            _ => (M2AnimationType.Closed, M2AnimationType.Close)
        };
        bool hasLoop = model.GetAnimationIndexByAnimationId((int)loop) != null;
        bool hasTransition = model.GetAnimationIndexByAnimationId((int)transition) != null;
        // an "open" door without an Opened loop holds the last frame of Open; everything else falls back to Stand
        if (!hasLoop && state != 1 && hasTransition)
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
