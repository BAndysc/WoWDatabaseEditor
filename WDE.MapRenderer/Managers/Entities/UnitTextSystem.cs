using System.Text;
using Hexa.NET.ImGui;
using TheEngine.Components;
using TheEngine.ECS;
using TheEngine.Interfaces;
using TheEngine.Managers;
using TheEngine.Utils;
using TheMaths;
using WDE.Common.Database;
using WDE.MpqReader.DBC;
using WDE.MpqReader.Structures;

namespace WDE.MapRenderer.Managers.Entities;

/// <summary>Texts above the head of a unit, from the bottom: its title, its name and what it says.</summary>
public struct UnitText : IComponentData
{
    public Entity Name;
    /// <summary>empty for most units</summary>
    public Entity Title;
    /// <summary>empty when it says nothing</summary>
    public Entity Speech;
    /// <summary>Where the texts are when the unit is not mounted, in its space</summary>
    public float Height;
}

public sealed class UnitTextSystem
{
    private const int MaxLineLength = 42;
    private const float NameSize = 0.25f;
    private const float TitleSize = 0.22f;
    private const float LineHeight = 1.18f; // of the size of the font
    private const float Gap = 0.05f;
    public const float GameObjectNameSize = 0.22f;
    /// <summary>The same as <see cref="GetNamesHeight"/>, of a gameobject</summary>
    public const float GameObjectNameHeight = GameObjectNameSize * LineHeight + Gap;

    public static readonly Vector4 PlayerColor = new(0.55f, 0.75f, 1, 1);
    private static readonly Vector4 FriendlyColor = new(0.4f, 0.95f, 0.4f, 1);
    private static readonly Vector4 NeutralColor = new(1, 0.92f, 0.35f, 1);
    private static readonly Vector4 HostileColor = new(1, 0.4f, 0.35f, 1);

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
    /// <param name="owner">what the text goes with</param>
    /// <param name="text">what it says</param>
    /// <param name="style">size and color</param>
    public Entity Attach(Entity owner, string text, float height, in WorldTextStyle style)
    {
        var entity = uiManager.CreateWorldText(text, in style);
        entityManager.SetParent(entity, owner);
        entityManager.AddComponent(entity, new CopyParentTransform { Parent = owner, Local = Matrix4x4.CreateTranslation(new Vector3(0, 0, height)) });
        entityManager.AddComponent(entity, new DirtyPosition(true));
        entityManager.GetComponent<RenderEnabledBit>(entity).Layer = entityManager.GetComponent<RenderEnabledBit>(owner).Layer;
        entity.SetDisabledObject(entityManager, !gameContext.ModelEntities.IsVisible(owner));
        return entity;
    }

    public void SetName(Entity unit, string name, string? title, Vector4 color, MdxManager.MdxInstance model)
    {
        var texts = new UnitText { Height = GetHeight(model) };
        if (!string.IsNullOrWhiteSpace(title))
        {
            texts.Title = Attach(unit, $"<{title}>", texts.Height,
                new WorldTextStyle { FontSize = TitleSize, Color = Vector4.Lerp(color, Vector4.One, 0.5f) });
        }
        texts.Name = Attach(unit, name, texts.Height,
            new WorldTextStyle { FontSize = NameSize, Color = color, Lift = texts.Title == Entity.Empty ? 0 : TitleSize * LineHeight });
        entityManager.GetComponent<UnitText>(unit) = texts;
    }

    /// <summary>Hides the name and the title of a unit, or shows them again when the unit itself is shown.</summary>
    public void SetNameHidden(Entity unit, bool hidden)
    {
        var texts = entityManager.GetComponent<UnitText>(unit);
        hidden |= !gameContext.ModelEntities.IsVisible(unit);
        if (texts.Name != Entity.Empty)
            texts.Name.SetDisabledObject(entityManager, hidden);
        if (texts.Title != Entity.Empty)
            texts.Title.SetDisabledObject(entityManager, hidden);
    }

    /// <summary>How much space the name and the title take over the place where the texts begin, in the space of labels</summary>
    public static float GetNamesHeight(in UnitText texts) =>
        NameSize * LineHeight + (texts.Title == Entity.Empty ? 0 : TitleSize * LineHeight) + Gap;

    public void Say(Entity unit, CreatureTextType type, string text)
    {
        StopSaying(unit);
        var texts = entityManager.GetComponent<UnitText>(unit);
        bool isSay = type == CreatureTextType.Say;
        var color = isSay ? Vector4.One : type.GetTextColor();
        var speech = Attach(unit, SplitLongText(text), entityManager.GetComponent<CopyParentTransform>(texts.Name).Local!.Value.M43, new WorldTextStyle
        {
            FontSize = NameSize,
            Color = color,
            BackgroundColor = new Vector4(0.03f, 0.03f, 0.04f, 0.82f),
            BorderColor = isSay ? new Vector4(0.62f, 0.62f, 0.62f, 1) : color with { W = 0.8f },
            HasTail = true,
            Lift = GetNamesHeight(in texts),
            VisibilityDistance = 80 // seen from farther than names
        });
        entityManager.GetComponent<UnitText>(unit).Speech = speech;
    }

    public void StopSaying(Entity unit)
    {
        var speech = entityManager.GetComponent<UnitText>(unit).Speech;
        entityManager.GetComponent<UnitText>(unit).Speech = Entity.Empty;
        entityManager.DestroyEntity(speech);
    }

    /// <summary>Puts the texts over the unit sitting on the mount.</summary>
    /// <param name="mount">null = it is on the ground again</param>
    /// <param name="unit">whose texts</param>
    public void SetMount(Entity unit, M2? mount)
    {
        var texts = entityManager.GetComponent<UnitText>(unit);
        var height = texts.Height;
        if (mount != null && TryGetAttachment(mount, M2AttachmentType.MountMain, out var saddle))
            height = saddle.Z + height * 0.6f; // the legs are below the saddle
        SetHeight(texts.Name, height);
        SetHeight(texts.Title, height);
        SetHeight(texts.Speech, height);
    }

    private void SetHeight(Entity text, float height)
    {
        if (text == Entity.Empty)
            return;
        entityManager.GetComponent<CopyParentTransform>(text).Local = Matrix4x4.CreateTranslation(new Vector3(0, 0, height));
        text.SetDirtyPosition(entityManager);
    }

    /// <summary>Top of the model, there is a place for the name in most of them.</summary>
    public static float GetHeight(MdxManager.MdxInstance model) =>
        TryGetAttachment(model.model, M2AttachmentType.PlayerName, out var place) ? place.Z : model.mesh.Bounds.Maximum.Z + Gap;

    private static bool TryGetAttachment(M2 model, M2AttachmentType type, out Vector3 position)
    {
        var attachments = model.attachments;
        for (int i = 0; i < attachments.Length; ++i)
        {
            if (attachments[i].id == type)
            {
                position = attachments[i].position;
                return true;
            }
        }
        position = default;
        return false;
    }

    /// <summary>Green for units of one of the sides or friendly to it, red for enemies of players, yellow for the rest.</summary>
    public unsafe Vector4 GetNameColor(uint factionTemplate)
    {
        if (!gameContext.DbcManager.FactionTemplateStore.TryGetValue(factionTemplate, out var faction))
            return Vector4.One;
        return GetNameColor(faction->Groups, faction->Friends, faction->Enemies);
    }

    public static Vector4 GetNameColor(FactionGroups groups, FactionGroups friends, FactionGroups enemies)
    {
        const FactionGroups sides = FactionGroups.Alliance | FactionGroups.Horde;
        const FactionGroups players = FactionGroups.Player | sides;
        // some factions of a side have no friends set
        if ((friends & players) != 0 || (groups & sides) != 0)
            return FriendlyColor;
        return (enemies & players) != 0 ? HostileColor : NeutralColor;
    }

    /// <summary>Breaks the text at spaces into lines of a similar length.</summary>
    public static string SplitLongText(string text)
    {
        if (text.Length <= MaxLineLength)
            return text;
        var result = new StringBuilder(text.Length + 8);
        foreach (var paragraph in text.Split('\n'))
        {
            if (result.Length > 0)
                result.Append('\n');
            int lines = (paragraph.Length + MaxLineLength - 1) / MaxLineLength;
            int lineLength = lines <= 1 ? MaxLineLength : Math.Min(MaxLineLength, paragraph.Length / lines + 6);
            int inLine = 0;
            foreach (var word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (inLine > 0 && inLine + 1 + word.Length > lineLength)
                {
                    result.Append('\n');
                    inLine = 0;
                }
                else if (inLine > 0)
                {
                    result.Append(' ');
                    inLine++;
                }
                result.Append(word);
                inLine += word.Length;
            }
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
        DrawText("Name", texts.Name);
        DrawText("Title", texts.Title);
        DrawText("Says", texts.Speech);
    }

    private void DrawText(string label, Entity text)
    {
        ImGui.PushTextWrapPos(0);
        ImGui.TextUnformatted(text == Entity.Empty ? $"{label}: nothing" : $"{label}: {entityManager.GetComponent<UIManager.DrawTextData>(text).text}");
        ImGui.PopTextWrapPos();
    }
}
