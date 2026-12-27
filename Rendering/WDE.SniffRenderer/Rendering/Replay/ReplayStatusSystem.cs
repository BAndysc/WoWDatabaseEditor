using TheEngine.Components;
using TheEngine.ECS;
using TheEngine.Interfaces;
using TheMaths;
using WDE.Common.Services;
using WDE.MapRenderer.Managers;
using WDE.MapRenderer.Managers.Entities;
using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

/// <summary>Writes above a unit what it casts and, when it is hurt, how much of its health is left, so that a
/// fight can be followed without a click on each of those who fight. Texts of one frame: nothing is kept of them.</summary>
public sealed class ReplayStatusSystem
{
    private const float TextSize = 0.2f;
    private const float LineHeight = TextSize * 1.5f; // with the frame around the text
    private const int MaxSpellNameLength = 40;
    private const string UnknownSpell = "spell";
    private static readonly Vector4 FullColor = new(0.45f, 0.95f, 0.4f, 1);
    private static readonly Vector4 EmptyColor = new(1, 0.3f, 0.25f, 1);
    private static readonly Vector4 CastColor = new(1, 0.85f, 0.4f, 1);
    private static readonly Vector4 BackgroundColor = new(0.03f, 0.03f, 0.04f, 0.7f);

    private readonly ReplayScene scene;
    private readonly IEntityManager entityManager;
    private readonly IUIManager ui;
    private readonly ISpellService spellService;
    // the casts with a cast time of each object, in the order of their start
    private readonly Dictionary<int, List<SniffSpellCast>> casts = new();
    private readonly Dictionary<uint, string> spellNames = new();

    /// <summary>Off = no texts of health</summary>
    public bool ShowHealth = true;
    /// <summary>Off = no names of spells which are cast</summary>
    public bool ShowCasts = true;
    /// <summary>Off = no names of units which have nothing to draw (triggers): a script can have a crowd of them in one place</summary>
    public bool ShowNamesOfUnseen = true;

    public ReplayStatusSystem(ReplayScene scene, IGameContext gameContext, ISpellService spellService)
    {
        this.scene = scene;
        this.spellService = spellService;
        entityManager = gameContext.EntityManager;
        ui = gameContext.UiManager;

        foreach (var cast in scene.Replay.SpellCasts)
        {
            if (cast.CastEndTime <= cast.StartTime || scene.IndexOf(cast.Caster) is not (>= 0 and var index))
                continue;
            if (!casts.TryGetValue(index, out var ofCaster))
                casts[index] = ofCaster = new List<SniffSpellCast>();
            ofCaster.Add(cast);
        }
        foreach (var ofCaster in casts.Values)
            ofCaster.Sort(static (a, b) => a.StartTime.CompareTo(b.StartTime));
    }

    /// <summary>The cast which an object is in the middle of, null when there is none.</summary>
    public SniffSpellCast? GetCastAt(int index, long time) =>
        casts.TryGetValue(index, out var ofCaster) ? FindCastAt(ofCaster, time) : null;

    /// <summary>The cast which goes on at a time, among the casts of one caster in the order of their start.</summary>
    public static SniffSpellCast? FindCastAt(List<SniffSpellCast> ofCaster, long time)
    {
        // the last one which started not after the time
        int low = 0, high = ofCaster.Count - 1, found = -1;
        while (low <= high)
        {
            int middle = (low + high) / 2;
            if (ofCaster[middle].StartTime <= time)
            {
                found = middle;
                low = middle + 1;
            }
            else
                high = middle - 1;
        }
        return found >= 0 && ofCaster[found].IsCastingAt(time) ? ofCaster[found] : null;
    }

    private string GetSpellName(uint spell)
    {
        if (!spellNames.TryGetValue(spell, out var name))
            spellNames[spell] = name = (spellService.Exists(spell) ? spellService.GetName(spell) : null) ?? UnknownSpell;
        return name;
    }

    /// <summary>Has to be called every frame.</summary>
    public void Draw(long time)
    {
        if (!scene.IsOnMap)
            return;
        foreach (var index in scene.Units)
        {
            if (scene.GetShownUnit(index) is { DrawsNothing: true } unseen)
                unseen.SetNameHidden(!ShowNamesOfUnseen);
        }
        if (!ShowHealth && !ShowCasts)
            return;

        Span<char> text = stackalloc char[MaxSpellNameLength + 16];
        foreach (var index in scene.Units)
        {
            var obj = scene.GetObject(index);
            long maxHealth = ShowHealth ? obj.MaxHealth.GetValueAt(time) : 0;
            long health = maxHealth > 0 ? obj.Health.GetValueAt(time) : 0;
            // the dead and the unhurt have nothing to say
            bool hurt = health > 0 && health < maxHealth;
            var cast = ShowCasts ? GetCastAt(index, time) : null;
            uint channel = ShowCasts && cast == null ? obj.ChannelSpell.GetValueAt(time) : 0;
            if (!hurt && cast == null && channel == 0 || scene.GetShownUnit(index) is not { } unit)
                continue;

            var texts = entityManager.GetComponent<UnitText>(unit.WorldObjectEntity);
            if (texts.Name == Entity.Empty)
                continue;
            // above the name (and the title), where the unit is now - also on a mount
            var place = entityManager.GetComponent<LocalToWorld>(texts.Name).Position;
            float lift = UnitTextSystem.GetNamesHeight(in texts);

            if (hurt)
            {
                float left = (float)health / maxHealth;
                Math.Max(1, (int)(left * 100)).TryFormat(text, out int length);
                text[length++] = '%';
                ui.DrawWorldText(text[..length], place, new WorldTextStyle
                {
                    FontSize = TextSize,
                    Color = Vector4.Lerp(EmptyColor, FullColor, left),
                    BackgroundColor = BackgroundColor,
                    Lift = lift
                });
                lift += LineHeight;
            }

            if (cast != null || channel != 0)
            {
                var name = GetSpellName(cast?.Spell ?? channel).AsSpan();
                if (name.Length > MaxSpellNameLength)
                    name = name[..MaxSpellNameLength];
                name.CopyTo(text);
                int length = name.Length;
                if (cast != null)
                {
                    // how long the cast still takes
                    text[length++] = ' ';
                    ((cast.CastEndTime - time) / 1000f).TryFormat(text[length..], out int written, "0.0");
                    length += written;
                }
                ui.DrawWorldText(text[..length], place, new WorldTextStyle
                {
                    FontSize = TextSize,
                    Color = CastColor,
                    BackgroundColor = BackgroundColor,
                    Lift = lift
                });
            }
        }
    }
}
