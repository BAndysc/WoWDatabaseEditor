using Hexa.NET.ImGui;
using TheMaths;
using WDE.Common.Services;
using WDE.Common.Utils;
using WDE.MapRenderer.Managers;
using WDE.MapRenderer.Modules;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;
using Vector2 = System.Numerics.Vector2;
using Vector4 = System.Numerics.Vector4;

namespace WDE.SniffRenderer.Rendering;

/// <summary>What was clicked on the frames of the units</summary>
/// <param name="Unit">index of the object, -1 = none</param>
/// <param name="Spell">0 = none</param>
public readonly record struct UnitFrameClick(int Unit, uint Spell)
{
    public static readonly UnitFrameClick None = new(-1, 0);
}

/// <summary>The player, its target and the unit which the user selected at the corner of the view, as the game shows them: health, power, what they cast
/// and their auras. What is shown comes from the time of the replay alone.</summary>
public sealed class ReplayUnitFrames
{
    // in heights of the text
    private const float Width = 14;
    private const float Gap = 0.3f;
    private const float HealthHeight = 1.05f;
    private const float PowerHeight = 0.55f;
    private const float CastHeight = 1.05f;
    private const float AuraSize = 1.5f;
    private const float BelowToolbar = 3.6f;
    private const float FromEdge = 0.6f;
    // from the frames of one replay to the ones of the next, when several are open
    private const float NextReplay = 9;
    private const float SmallText = 0.85f;
    private const int MaxAuraRows = 2;
    private const float OutlineWidth = 0.12f;

    private static readonly Vector4 Background = new(0.04f, 0.04f, 0.05f, 0.72f);
    private static readonly Vector4 Empty = new(0, 0, 0, 0.6f);
    private static readonly Vector4 HealthColor = new(0.2f, 0.62f, 0.2f, 1);
    private static readonly Vector4 LowHealthColor = new(0.75f, 0.2f, 0.15f, 1);
    private static readonly Vector4 CastColor = new(0.8f, 0.58f, 0.12f, 1);
    /// <summary>Like the outline of the selected unit in the world.</summary>
    private static readonly Vector4 SelectedColor = new(0, 1, 1, 0.9f);
    private static readonly Vector4 TextColor = new(1, 1, 1, 1);
    private static readonly Vector4 FightColor = new(1, 0.5f, 0.4f, 1);
    private static readonly Vector4 DeadColor = new(0.65f, 0.65f, 0.68f, 1);
    private const float LowHealth = 0.25f;

    private readonly ReplayScene scene;
    private readonly ReplayNames names;
    private readonly ReplayStatusSystem status;
    private readonly ReplaySpellIcons icons;
    private readonly IDbcSpellService spells;
    private readonly IGameContext gameContext;
    private readonly int replayNumber;
    private readonly Dictionary<uint, bool> isShownAura = new();
    private readonly Dictionary<uint, string> spellNames = new();

    /// <summary>Off = they are not drawn</summary>
    public bool Enabled = true;

    /// <summary>The right bottom corner of all of them on the screen, zero = none was drawn the last time.</summary>
    public Vector2 End { get; private set; }

    public ReplayUnitFrames(ReplayScene scene, ReplayNames names, ReplayStatusSystem status, ReplaySpellIcons icons, IDbcSpellService spells, IGameContext gameContext, int replayNumber)
    {
        this.replayNumber = replayNumber;
        this.scene = scene;
        this.names = names;
        this.status = status;
        this.icons = icons;
        this.spells = spells;
        this.gameContext = gameContext;
    }

    /// <summary>Has to be called in the GUI of the frame.</summary>
    /// <param name="isAlone">no other replay shows frames now</param>
    /// <param name="selected">the object which the user selected, -1 = none</param>
    public UnitFrameClick Draw(bool isAlone, int selected)
    {
        var time = scene.Clock.Time;
        var clicked = UnitFrameClick.None;
        End = Vector2.Zero;
        if (!Enabled || !scene.IsOnMap)
            return clicked;
        var player = FindShown(scene.Replay.PlayerGuid, time);
        var target = player >= 0 ? FindShown(scene.GetObject(player).Target.GetValueAt(time), time) : -1;
        if (selected >= 0)
            selected = FindShown(scene.GetGuid(selected), time);
        if (player < 0 && selected < 0)
            return clicked;
        if (ImGui.Begin("3D"u8))
        {
            var view = gameContext.Engine.GameView.ViewRect;
            var line = ImGui.GetFontSize();
            // (in a narrow view the toolbars have two rows)
            var toolbars = ViewSettingsToolbar.LastStripBottom;
            var top = toolbars > view.Y && toolbars < view.Y + view.Height / 2 ? Math.Max(view.Y + line * BelowToolbar, toolbars + line * Gap) : view.Y + line * BelowToolbar;
            var at = new Vector2(view.X + line * FromEdge, top + (isAlone ? 0 : line * replayNumber * NextReplay));
            float step = line * (Width + Gap * 2), height = 0;
            if (player >= 0)
                height = DrawFrame(player, time, at, line, player == selected, ref clicked);
            if (target >= 0 && target != player)
                height = Math.Max(height, DrawFrame(target, time, at + new Vector2(step, 0), line, target == selected, ref clicked));
            // always at the same place, also when the player has no target: it would jump with each change of that one
            if (selected >= 0 && selected != player && selected != target)
            {
                var own = player < 0 ? at : at.X + step * 3 <= view.X + view.Width ? at + new Vector2(step * 2, 0) : at + new Vector2(0, height + line * Gap * 2);
                DrawFrame(selected, time, own, line, true, ref clicked);
            }
        }
        ImGui.End();
        return clicked;
    }

    private int FindShown(UniversalGuid guid, long time) =>
        !guid.IsEmpty() && !ReplayScene.IsGameObject(guid) && scene.IndexOf(guid) is >= 0 and var index && scene.GetObject(index).ExistsAt(time) ? index : -1;

    /// <returns>its height</returns>
    private float DrawFrame(int index, long time, Vector2 min, float line, bool isSelected, ref UnitFrameClick clicked)
    {
        var unit = scene.GetObject(index);
        float gap = line * Gap, width = line * Width, inner = width - gap * 2;
        var auras = unit.Auras.GetValueAt(time);
        int perRow = Math.Max(1, (int)((inner + gap / 2) / (line * AuraSize + gap / 2))), shown = 0;
        for (int i = 0; i < auras.Count && shown < perRow * MaxAuraRows; ++i)
            if (IsShown(auras[i]))
                ++shown;
        var rows = (shown + perRow - 1) / perRow;

        long maxHealth = unit.MaxHealth.GetValueAt(time), health = unit.Health.GetValueAt(time), maxPower = unit.MaxPower.GetValueAt(time);
        bool isDead = unit.IsDead.GetValueAt(time) || unit.FeignsDeath.GetValueAt(time);
        var cast = isDead ? null : status.GetCastAt(index, time);
        var channel = isDead || cast != null ? 0 : unit.ChannelSpell.GetValueAt(time);
        var isCasting = cast != null || channel != 0;

        var height = gap * 2 + line + (maxHealth > 0 ? line * HealthHeight + gap / 2 : 0) + (maxPower > 0 ? line * PowerHeight + gap / 2 : 0)
                     + (isCasting ? line * CastHeight + gap / 2 : 0) + rows * (line * AuraSize + gap / 2);
        var max = min + new Vector2(width, height);
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(min, max, Pack(Background), gap);
        if (isSelected)
            draw.AddRect(min, max, Pack(SelectedColor), gap, line * OutlineWidth);
        bool onView = ImGui.IsWindowHovered();
        if (onView && ImGui.IsMouseHoveringRect(min, max, false) && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            clicked = new UnitFrameClick(index, 0);

        var at = min + new Vector2(gap);
        draw.PushClipRect(min, max, true);
        DrawText(draw, names.Of(scene.GetGuid(index), time), at, line, isDead ? DeadColor : unit.IsInCombat.GetValueAt(time) ? FightColor : TextColor);
        at.Y += line + gap / 2;
        Span<char> text = stackalloc char[48];
        if (maxHealth > 0)
        {
            // (what only looks dead can have all of its health)
            var part = isDead ? 0 : Math.Clamp(health / (float)maxHealth, 0, 1);
            text.TryWrite($"{health} / {maxHealth}", out var length);
            DrawBar(draw, at, new Vector2(inner, line * HealthHeight), part, part <= LowHealth ? LowHealthColor : HealthColor, isDead ? "Dead" : text[..length], line);
            at.Y += line * HealthHeight + gap / 2;
        }
        if (maxPower > 0)
        {
            DrawBar(draw, at, new Vector2(inner, line * PowerHeight), Math.Clamp(unit.Power.GetValueAt(time) / (float)maxPower, 0, 1), ReplayPowerColors.Of(unit.PowerKind.GetValueAt(time)), default, line);
            at.Y += line * PowerHeight + gap / 2;
        }
        if (isCasting)
        {
            var spell = cast?.Spell ?? channel;
            var size = new Vector2(inner, line * CastHeight);
            var part = cast != null ? Math.Clamp((time - cast.StartTime) / (float)(cast.CastEndTime - cast.StartTime), 0, 1) : 1;
            DrawBar(draw, at, size, part, CastColor, NameOfSpell(spell), line);
            CheckSpell(spell, at, at + size, onView, ref clicked);
            at.Y += line * CastHeight + gap / 2;
        }
        DrawAuras(draw, in auras, at, perRow, line, onView, ref clicked);
        draw.PopClipRect();
        // the clicks are for the frame, not for what is behind it
        gameContext.Engine.GameView.BlockClicksOver(new RectangleF(min.X, min.Y, width, height));
        End = Vector2.Max(End, max);
        return height;
    }

    private unsafe void DrawAuras(ImDrawListPtr draw, in SmallList<uint> auras, Vector2 at, int perRow, float line, bool onView, ref UnitFrameClick clicked)
    {
        float size = line * AuraSize, step = size + line * Gap / 2;
        for (int i = 0, slot = 0; i < auras.Count && slot < perRow * MaxAuraRows; ++i)
        {
            if (!IsShown(auras[i]))
                continue;
            var from = at + new Vector2(slot % perRow, slot / perRow) * step;
            var to = from + new Vector2(size);
            if (icons.Find(auras[i]) is { } icon)
                draw.AddImage(new ImTextureRef(null, icon.Handle.ToRawIntPtr()), from, to);
            else
                draw.AddRectFilled(from, to, Pack(Empty));
            CheckSpell(auras[i], from, to, onView, ref clicked);
            ++slot;
        }
    }

    private void CheckSpell(uint spell, Vector2 from, Vector2 to, bool onView, ref UnitFrameClick clicked)
    {
        if (!onView || !ImGui.IsMouseHoveringRect(from, to, false))
            return;
        ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        ImGui.SetTooltip($"{NameOfSpell(spell)} ({spell})\nClick: open the spell");
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            clicked = new UnitFrameClick(-1, spell);
    }

    /// <summary>The game hides those which are always there and can't know those which its data doesn't have.</summary>
    private bool IsShown(uint aura)
    {
        if (!isShownAura.TryGetValue(aura, out var shown))
            isShownAura[aura] = shown = spells.Exists(aura)
                                        && (spells.GetAttributes<SpellAttr0>(aura) & (SpellAttr0.Passive | SpellAttr0.DoNotDisplaySpellBookAuraIconCombatLog)) == 0
                                        && (spells.GetAttributes<SpellAttr1>(aura) & SpellAttr1.NoAuraIcon) == 0;
        return shown;
    }

    private string NameOfSpell(uint spell)
    {
        if (!spellNames.TryGetValue(spell, out var name))
            spellNames[spell] = name = names.OfSpell(spell);
        return name;
    }

    private static void DrawBar(ImDrawListPtr draw, Vector2 at, Vector2 size, float part, Vector4 color, ReadOnlySpan<char> text, float line)
    {
        draw.AddRectFilled(at, at + size, Pack(Empty));
        draw.AddRectFilled(at, at + size with { X = size.X * part }, Pack(color));
        if (text.Length > 0)
            DrawText(draw, text, at + new Vector2(line * Gap, (size.Y - line * SmallText) / 2), line * SmallText, TextColor);
    }

    private static unsafe void DrawText(ImDrawListPtr draw, ReadOnlySpan<char> text, Vector2 at, float size, Vector4 color)
    {
        Span<byte> utf8 = stackalloc byte[128];
        System.Text.Encoding.UTF8.TryGetBytes(text.Length > 40 ? text[..40] : text, utf8[..^1], out var length);
        utf8[length] = 0;
        draw.AddText(ImGui.GetFont(), size, at + Vector2.One, Pack(Empty with { W = 1 }), utf8);
        draw.AddText(ImGui.GetFont(), size, at, Pack(color), utf8);
    }

    private static uint Pack(Vector4 color) => ImGui.ColorConvertFloat4ToU32(color);
}
