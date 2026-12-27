using TheEngine.Components;
using TheEngine.ECS;
using TheEngine.Interfaces;
using TheMaths;
using WDE.MapRenderer.Managers;
using WDE.MapRenderer.Managers.Entities;

namespace WDE.SniffRenderer.Rendering;

/// <summary>Writes above a unit which is hurt how much of its health is left, so that a fight can be followed
/// without a click on each of those who fight. A text of one frame: nothing is kept of it.</summary>
public sealed class ReplayHealthSystem
{
    private const float TextSize = 0.2f;
    private static readonly Vector4 FullColor = new(0.45f, 0.95f, 0.4f, 1);
    private static readonly Vector4 EmptyColor = new(1, 0.3f, 0.25f, 1);
    private static readonly Vector4 BackgroundColor = new(0.03f, 0.03f, 0.04f, 0.7f);

    private readonly ReplayScene scene;
    private readonly IEntityManager entityManager;
    private readonly IUIManager ui;

    /// <summary>Off = no texts of health</summary>
    public bool Enabled = true;

    public ReplayHealthSystem(ReplayScene scene, IGameContext gameContext)
    {
        this.scene = scene;
        entityManager = gameContext.EntityManager;
        ui = gameContext.UiManager;
    }

    /// <summary>Has to be called every frame.</summary>
    public void Draw(long time)
    {
        if (!Enabled || !scene.IsOnMap)
            return;

        Span<char> text = stackalloc char[8];
        foreach (var index in scene.Units)
        {
            var obj = scene.GetObject(index);
            long maxHealth = obj.MaxHealth.GetValueAt(time);
            if (maxHealth <= 0)
                continue;
            long health = obj.Health.GetValueAt(time);
            // the dead and the unhurt have nothing to say
            if (health <= 0 || health >= maxHealth || scene.GetShownUnit(index) is not { } unit)
                continue;

            var texts = entityManager.GetComponent<UnitText>(unit.WorldObjectEntity);
            if (texts.Name == Entity.Empty)
                continue;

            float left = (float)health / maxHealth;
            int percent = Math.Max(1, (int)(left * 100));
            percent.TryFormat(text, out int length);
            text[length++] = '%';
            // above the name (and the title), where the unit is now - also on a mount
            ui.DrawWorldText(text[..length], entityManager.GetComponent<LocalToWorld>(texts.Name).Position, new WorldTextStyle
            {
                FontSize = TextSize,
                Color = Vector4.Lerp(EmptyColor, FullColor, left),
                BackgroundColor = BackgroundColor,
                Lift = UnitTextSystem.GetNamesHeight(in texts)
            });
        }
    }
}
