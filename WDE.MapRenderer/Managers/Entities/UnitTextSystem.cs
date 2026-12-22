using Hexa.NET.ImGui;
using TheEngine.Components;
using TheEngine.ECS;
using TheEngine.Interfaces;
using TheEngine.Managers;
using TheEngine.Utils;
using TheMaths;
using WDE.Common.Database;
using WDE.MapRenderer.Utils;

namespace WDE.MapRenderer.Managers.Entities;

/// <summary>Texts above the head of a unit.</summary>
public struct UnitText : IComponentData
{
    public Entity Name;
    /// <summary>empty when it says nothing</summary>
    public Entity Speech;
}

public sealed class UnitTextSystem
{
    private const int LineLength = 50;

    private readonly IGameContext gameContext;
    private readonly IEntityManager entityManager;
    private readonly IUIManager uiManager;

    public UnitTextSystem(IGameContext gameContext, IEntityManager entityManager, IUIManager uiManager, EntityInspector entityInspector)
    {
        this.gameContext = gameContext;
        this.entityManager = entityManager;
        this.uiManager = uiManager;
        entityInspector.RegisterInspectorDrawer(new UnitTextInspector(entityManager));
    }

    /// <summary>A text which goes along with the owner.</summary>
    /// <param name="height">in the space of the owner</param>
    public Entity Attach(Entity owner, string text, float height, Vector4? color = null, Vector4? background = null)
    {
        var entity = uiManager.DrawPersistentWorldText("calibri", new Vector2(0.5f, 0.5f), text, 0.25f, Matrix.Identity, 50, color, background);
        entityManager.SetParent(entity, owner);
        entityManager.AddComponent(entity, new CopyParentTransform { Parent = owner, Local = Matrix4x4.CreateTranslation(new Vector3(0, 0, height)) });
        entityManager.AddComponent(entity, new DirtyPosition(true));
        entityManager.GetComponent<RenderEnabledBit>(entity).Layer = entityManager.GetComponent<RenderEnabledBit>(owner).Layer;
        entity.SetDisabledObject(entityManager, !gameContext.ModelEntities.IsVisible(owner));
        return entity;
    }

    public void Say(Entity unit, CreatureTextType type, string text)
    {
        StopSaying(unit);
        var box = entityManager.GetManagedComponent<M2AnimationComponentData>(unit).Model.bounding_box;
        var speech = Attach(unit, SplitLongText(text), (box.max.Z - box.min.Z) / 2, type.GetTextColor(), new Vector4(0, 0, 0, 0.9f));
        entityManager.GetComponent<UnitText>(unit).Speech = speech;
    }

    public void StopSaying(Entity unit)
    {
        var speech = entityManager.GetComponent<UnitText>(unit).Speech;
        entityManager.GetComponent<UnitText>(unit).Speech = Entity.Empty;
        entityManager.DestroyEntity(speech);
    }

    /// <summary>Breaks the text at the first space after each <see cref="LineLength"/> characters.</summary>
    public static string SplitLongText(string text)
    {
        if (text.Length <= LineLength)
            return text;
        var result = new System.Text.StringBuilder(text.Length + 8);
        int start = 0;
        while (start < text.Length)
        {
            if (text[start] == ' ')
            {
                start++;
                continue;
            }
            int space = start + LineLength < text.Length ? text.IndexOf(' ', start + LineLength) : -1;
            int end = space == -1 ? text.Length : space;
            if (result.Length > 0)
                result.Append('\n');
            result.Append(text, start, end - start);
            start = end;
        }
        return result.ToString();
    }
}

public sealed class UnitTextInspector : IRefInspectorDrawer<UnitText>
{
    private readonly IEntityManager entityManager;

    public UnitTextInspector(IEntityManager entityManager)
    {
        this.entityManager = entityManager;
    }

    public void Draw(Entity entity, ref UnitText texts)
    {
        ImGui.TextWrapped(texts.Speech == Entity.Empty ? "Says nothing" : "Says: " + entityManager.GetComponent<UIManager.DrawTextData>(texts.Speech).text.ToString());
    }
}
