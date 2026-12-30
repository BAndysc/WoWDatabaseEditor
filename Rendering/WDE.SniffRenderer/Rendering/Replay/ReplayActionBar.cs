using Hexa.NET.ImGui;
using TheEngine.Interfaces;
using TheEngine.Managers;
using TheMaths;
using WDE.Common.Services;
using WDE.Common.Utils;
using WDE.MapRenderer.Managers;
using WDE.MapSpawns.Rendering;
using WDE.MpqReader.Structures;
using Vector2 = System.Numerics.Vector2;
using Vector4 = System.Numerics.Vector4;

namespace WDE.SniffRenderer.Rendering;

/// <summary>The action bar of the vehicle which the player steers (of a pet, of somebody controlled) at the bottom of
/// the view, as the game shows it: which spells there are, which one is cast and when the others are ready again.</summary>
public sealed class ReplayActionBar : IDisposable
{
    // in heights of the text
    private const float ButtonSize = 2.7f;
    private const float Gap = 0.3f;
    private const float BarHeight = 0.55f;
    private const float KeyScale = 0.75f;
    private const float CountScale = 1.15f;
    private const float AboveHint = 10;
    // a cast is one moment, this is for how long it is seen
    private const long PressedMs = 450;
    // shorter ones are only the global cooldown: a number would flicker
    private const long ShortestCounted = 1600;
    private static readonly string[] KeyTexts = ["1", "2", "3", "4", "5", "6", "7", "8", "9", "0"];

    private static readonly Vector4 Background = new(0.04f, 0.04f, 0.05f, 0.78f);
    private static readonly Vector4 Frame = new(0.45f, 0.4f, 0.3f, 1);
    private static readonly Vector4 PressedFrame = new(1, 0.9f, 0.35f, 1);
    private static readonly Vector4 Shade = new(0, 0, 0, 0.68f);
    private static readonly Vector4 HealthColor = new(0.2f, 0.7f, 0.2f, 1);
    private static readonly Vector4 PowerColor = new(0.85f, 0.7f, 0.15f, 1);
    private static readonly Vector4 TextColor = new(1, 1, 1, 1);
    private static readonly Vector4 KeyColor = new(0.85f, 0.85f, 0.85f, 1);

    private readonly ReplayScene scene;
    private readonly ReplayNames names;
    private readonly IGameContext gameContext;
    private readonly ISpellButtonService spellButtons;
    private readonly Dictionary<uint, SpellButton> spells = new();
    private readonly Dictionary<uint, ITexture> icons = new();
    private ActionBarCooldowns cooldowns;
    private bool disposed;

    /// <summary>Off = it is not drawn</summary>
    public bool Enabled = true;

    public ReplayActionBar(ReplayScene scene, ReplayNames names, IGameContext gameContext, ISpellButtonService spellButtons)
    {
        this.scene = scene;
        this.names = names;
        this.gameContext = gameContext;
        this.spellButtons = spellButtons;
        cooldowns = new ActionBarCooldowns(scene.Replay, spells);
        LoadSpells().ListenErrors();
    }

    private async Task LoadSpells()
    {
        var wanted = new HashSet<uint>();
        var bars = scene.Replay.ActionBars;
        for (int i = 0; i < bars.Count; ++i)
            if (bars.GetEntry(i).Value is { } bar)
                foreach (var button in bar.Buttons)
                    wanted.Add(button.Spell);
        if (wanted.Count == 0)
            return;

        // the tables of the client are opened for it
        var found = await Task.Run(() => wanted.Select(spell => (Spell: spell, Button: spellButtons.Find(spell))).ToArray());
        await gameContext.Engine.EnterGameLoop;
        if (disposed)
            return;
        foreach (var (spell, button) in found)
            if (button is { } known)
                spells[spell] = known;
        cooldowns = new ActionBarCooldowns(scene.Replay, spells);

        foreach (var (spell, button) in found)
        {
            FileId? file = button switch
            {
                { IconFile: { } path } => new FileId(path),
                { IconFileId: > 0 and var id } => new FileId(id),
                _ => (FileId?)null
            };
            if (file == null)
                continue;
            var icon = await gameContext.TextureManager.GetTexture(file, optional: true);
            if (disposed)
                return;
            if (icon != gameContext.TextureManager.EmptyTexture)
                icons[spell] = icon;
        }
    }

    /// <summary>Draws the bar which the player has at the time of the replay.</summary>
    /// <returns>the spell whose button was clicked, else 0</returns>
    public uint Draw()
    {
        var time = scene.Clock.Time;
        if (!Enabled || !scene.IsOnMap || scene.Replay.ActionBars.GetValueAt(time) is not { } bar)
            return 0;
        uint clicked = 0;
        if (ImGui.Begin("3D"u8))
            clicked = Draw(bar, time);
        ImGui.End();
        return clicked;
    }

    private uint Draw(SniffActionBar bar, long time)
    {
        var view = gameContext.Engine.GameView.ViewRect;
        var line = ImGui.GetFontSize();
        float size = line * ButtonSize, gap = line * Gap;
        int slots = 0;
        foreach (var button in bar.Buttons)
            slots = Math.Max(slots, button.Position + 1);
        var width = slots * size + (slots + 1) * gap;
        var hint = GameViewInspector.LastHintRect;
        var bottom = (hint.Height > 0 ? hint.Y : view.Bottom) - AboveHint;
        var unit = scene.Replay.AllObjects.GetValueOrDefault(bar.Unit);
        int amounts = (unit?.MaxHealth.GetValueAt(time) > 0 ? 1 : 0) + (unit?.MaxPower.GetValueAt(time) > 0 ? 1 : 0);
        var status = gap + line + amounts * (line * BarHeight + gap / 2);
        var min = new Vector2(view.X + (view.Width - width) / 2, bottom - size - gap * 2 - status);
        var max = new Vector2(min.X + width, bottom);

        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(min, max, Pack(Background), gap);
        DrawStatus(draw, names.Of(bar.Unit), unit, time, min + new Vector2(gap), width - gap * 2, line);

        bool onView = ImGui.IsWindowHovered();
        uint clicked = 0;
        foreach (var button in bar.Buttons)
        {
            var from = new Vector2(min.X + gap + button.Position * (size + gap), min.Y + status + gap);
            var to = from + new Vector2(size);
            var wait = cooldowns.Find(bar.Unit, button.Spell, time);
            DrawButton(draw, button, wait, cooldowns.IsPressed(bar.Unit, button.Spell, time, PressedMs), time, from, to, line);
            if (!onView || !ImGui.IsMouseHoveringRect(from, to, false))
                continue;
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            ImGui.SetTooltip(Describe(button.Spell));
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                clicked = button.Spell;
        }
        // the clicks are for the bar, not for what is behind it
        gameContext.Engine.GameView.BlockClicksOver(new RectangleF(min.X, min.Y, max.X - min.X, max.Y - min.Y));
        return clicked;
    }

    private string Describe(uint spell)
    {
        var text = $"{names.OfSpell(spell)} ({spell})";
        if (spells.TryGetValue(spell, out var button))
        {
            var cooldown = button.Cooldown > button.CategoryCooldown ? button.Cooldown : button.CategoryCooldown;
            if (cooldown > TimeSpan.Zero)
                text += $"\nCooldown: {cooldown.TotalSeconds:0.#} s";
        }
        return text + "\nClick: open the spell";
    }

    private static void DrawStatus(ImDrawListPtr draw, string name, SniffObject? unit, long time, Vector2 at, float width, float line)
    {
        DrawCentered(draw, name, at + new Vector2(width / 2, line / 2), line, TextColor);
        if (unit == null)
            return;
        at.Y += line + line * Gap / 2;
        var size = new Vector2(width, line * BarHeight);
        if (DrawAmount(draw, unit.Health.GetValueAt(time), unit.MaxHealth.GetValueAt(time), HealthColor, at, size))
            at.Y += size.Y + line * Gap / 2;
        DrawAmount(draw, unit.Power.GetValueAt(time), unit.MaxPower.GetValueAt(time), PowerColor, at, size);
    }

    private static bool DrawAmount(ImDrawListPtr draw, long amount, long of, Vector4 color, Vector2 at, Vector2 size)
    {
        if (of <= 0)
            return false;
        draw.AddRectFilled(at, at + size, Pack(Shade));
        draw.AddRectFilled(at, at + size with { X = size.X * Math.Clamp(amount / (float)of, 0, 1) }, Pack(color));
        return true;
    }

    private unsafe void DrawButton(ImDrawListPtr draw, SniffActionButton button, SpellWait wait, bool pressed, long time, Vector2 from, Vector2 to, float line)
    {
        if (icons.TryGetValue(button.Spell, out var icon))
            draw.AddImage(new ImTextureRef(null, icon.Handle.ToRawIntPtr()), from, to);
        else
        {
            // without an icon the name has to do
            draw.AddRectFilled(from, to, Pack(Shade));
            draw.PushClipRect(from, to, true);
            draw.AddText(ImGui.GetFont(), line * KeyScale, from + new Vector2(2, line * KeyScale), Pack(TextColor), names.OfSpell(button.Spell), to.X - from.X - 4);
            draw.PopClipRect();
        }

        if (wait.LeftAt(time) is > 0 and var left)
        {
            DrawSweep(draw, from, to, left);
            if (wait.End - wait.Start >= ShortestCounted)
            {
                var seconds = (wait.End - time) / 1000f;
                DrawCentered(draw, seconds < 60 ? $"{MathF.Ceiling(seconds):0}" : $"{MathF.Ceiling(seconds / 60):0}m", (from + to) / 2, line * CountScale, PressedFrame);
            }
        }

        draw.AddRect(from, to, Pack(pressed ? PressedFrame : Frame), 0f, pressed ? 3f : 1f);
        if (button.Position < KeyTexts.Length)
        {
            var key = KeyTexts[button.Position];
            var keySize = line * KeyScale;
            var at = new Vector2(to.X - keySize * 0.75f, from.Y + 1);
            draw.AddText(ImGui.GetFont(), keySize, at + Vector2.One, Pack(Shade with { W = 1 }), key);
            draw.AddText(ImGui.GetFont(), keySize, at, Pack(KeyColor), key);
        }
    }

    /// <summary>The part of the time which is left lies in the shade, like the hand of a clock</summary>
    private static void DrawSweep(ImDrawListPtr draw, Vector2 from, Vector2 to, float left)
    {
        const int Steps = 32;
        var center = (from + to) / 2;
        var radius = (to.X - from.X) * 0.75f; // to the corners
        var color = Pack(Shade);
        draw.PushClipRect(from, to, true);
        var before = PointAt(1 - left);
        var steps = Math.Max(1, (int)MathF.Ceiling(Steps * left));
        for (int i = 1; i <= steps; ++i)
        {
            var next = PointAt(1 - left + left * i / steps);
            draw.AddTriangleFilled(center, before, next, color);
            before = next;
        }
        draw.PopClipRect();

        Vector2 PointAt(float turn)
        {
            var (sin, cos) = MathF.SinCos(turn * MathF.Tau);
            return center + new Vector2(sin, -cos) * radius;
        }
    }

    private static unsafe void DrawCentered(ImDrawListPtr draw, string text, Vector2 center, float size, Vector4 color)
    {
        var at = center - ImGui.CalcTextSize(text) * (size / ImGui.GetFontSize()) / 2;
        draw.AddText(ImGui.GetFont(), size, at + Vector2.One, Pack(Shade with { W = 1 }), text);
        draw.AddText(ImGui.GetFont(), size, at, Pack(color), text);
    }

    private static uint Pack(Vector4 color) => ImGui.ColorConvertFloat4ToU32(color);

    public void Dispose()
    {
        disposed = true;
        icons.Clear();
    }
}
