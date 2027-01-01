using System.Text;
using Hexa.NET.ImGui;
using TheEngine.Components;
using TheEngine.ECS;
using TheEngine.Interfaces;
using TheMaths;
using WDE.Common.Services;
using WDE.MapRenderer.Managers;
using WDE.MapRenderer.Managers.Entities;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;
using WDE.Common.Utils;

namespace WDE.SniffRenderer.Rendering;

/// <summary>Writes above a unit what it casts, when it is hurt how much of its health is left, and for a moment each
/// hit which it takes, so that a fight can be followed without a click on each of those who fight. Texts of one
/// frame: nothing is kept of them, what is shown comes from the time of the replay alone.</summary>
public sealed class ReplayStatusSystem
{
    private const float TextSize = 0.2f;
    private const float LineHeight = TextSize * 1.5f; // with the frame around the text
    private const int MaxSpellNameLength = 40;
    // of the bar of health over the name, and how much room it takes with the frame around it
    private const float BarGap = 0.08f;
    private const float BarHeight = 0.2f;
    /// <summary>For how long the name of a spell which was cast goes up above its caster</summary>
    public const long CastTextMs = 1800;
    private const float CastRise = 1.0f;
    private const int MaxCastsShown = 4;
    private const long SameCastMs = 100;
    private static readonly Vector4 FullColor = new(0.45f, 0.95f, 0.4f, 1);
    private static readonly Vector4 EmptyColor = new(1, 0.3f, 0.25f, 1);
    private static readonly Vector4 CastColor = new(1, 0.85f, 0.4f, 1);
    private static readonly Vector4 BackgroundColor = new(0.03f, 0.03f, 0.04f, 0.7f);
    private static readonly Vector4 HitColor = new(1, 1, 1, 1);
    private static readonly Vector4 CriticalHitColor = new(1, 0.45f, 0.3f, 1);
    private static readonly Vector4 SpellHitColor = new(1, 0.82f, 0.25f, 1);
    private static readonly Vector4 HealColor = new(0.35f, 1, 0.35f, 1);
    private static readonly Vector4 NoHitColor = new(0.75f, 0.75f, 0.78f, 1);
    /// <summary>For how long a hit is written above the one who took it</summary>
    public const long HitTextMs = 1300;
    // how far up the text of a hit goes in that time
    private const float HitRise = 1.1f;
    // a hit is there for a moment only: bigger than the texts which stay, to be caught
    private const float HitSize = TextSize * 1.4f;
    private const float CriticalHitSize = TextSize * 2;
    // more hits than this at once are a blur anyway
    private const int MaxHitsShown = 5;
    private const int MaxHitTextLength = 12;

    private readonly ReplayScene scene;
    private readonly IEntityManager entityManager;
    private readonly IUIManager ui;
    private readonly ReplayNames names;
    private readonly ReplayCastFilter filter;
    // the casts with a cast time of each object, in the order of their start
    private readonly Dictionary<int, List<SniffSpellCast>> casts = new();
    // all the casts of each object which went off, in the order of their going
    private readonly Dictionary<int, List<SniffSpellCast>> went = new();
    private readonly Dictionary<uint, string> spellNames = new();

    /// <summary>Off = no texts of health</summary>
    public bool ShowHealth = true;
    /// <summary>Off = no names of spells which are cast</summary>
    public bool ShowCasts = true;
    /// <summary>Off = no numbers of the hits which units take</summary>
    public bool ShowHits = true;
    /// <summary>Off = no names of units which have nothing to draw (triggers): a script can have a crowd of them in one place</summary>
    public bool ShowNamesOfUnseen = true;

    public ReplayStatusSystem(ReplayScene scene, IGameContext gameContext, ReplayNames names, ReplayCastFilter filter)
    {
        this.scene = scene;
        this.names = names;
        this.filter = filter;
        entityManager = gameContext.EntityManager;
        ui = gameContext.UiManager;
        gameView = gameContext.Engine.GameView;

        foreach (var cast in scene.Replay.SpellCasts)
        {
            if (cast.Went && scene.IndexOf(cast.Caster) is >= 0 and var caster)
            {
                if (!went.TryGetValue(caster, out var ofThis))
                    went[caster] = ofThis = new List<SniffSpellCast>();
                ofThis.Add(cast);
            }
            if (cast.CastEndTime <= cast.StartTime || scene.IndexOf(cast.Caster) is not (>= 0 and var index))
                continue;
            if (!casts.TryGetValue(index, out var ofCaster))
                casts[index] = ofCaster = new List<SniffSpellCast>();
            ofCaster.Add(cast);
        }
        foreach (var ofCaster in casts.Values)
            ofCaster.Sort(static (a, b) => a.StartTime.CompareTo(b.StartTime));
        foreach (var ofCaster in went.Values)
            ofCaster.Sort(static (a, b) => a.GoTime.CompareTo(b.GoTime));
    }

    /// <summary>The cast which an object is in the middle of, null when there is none.</summary>
    public SniffSpellCast? GetCastAt(int index, long time) =>
        casts.TryGetValue(index, out var ofCaster) ? FindCastAt(ofCaster, time) : null;

    /// <summary>Index of the last cast which went off not after the time, -1 when there is none.</summary>
    public static int FindLastWent(List<SniffSpellCast> ofCaster, long time) => ofCaster.LastUntil(time, static cast => cast.GoTime);

    /// <summary>The cast which goes on at a time, among the casts of one caster in the order of their start.</summary>
    public static SniffSpellCast? FindCastAt(List<SniffSpellCast> ofCaster, long time)
    {
        var found = ofCaster.LastUntil(time, static cast => cast.StartTime);
        return found >= 0 && ofCaster[found].IsCastingAt(time) ? ofCaster[found] : null;
    }

    private string GetSpellName(uint spell)
    {
        if (!spellNames.TryGetValue(spell, out var name))
            spellNames[spell] = name = names.OfSpell(spell);
        return name;
    }

    /// <summary>Has to be called every frame.</summary>
    private readonly TheEngine.Managers.IEngineView gameView;
    // where the names of spells are in the view this frame: a click on one opens the page of the spell
    private readonly List<(Vector2 Min, Vector2 Max, uint Spell, SniffSpellCast? Cast)> spellTexts = new();

    private void DrawSpellText(ReadOnlySpan<char> text, Vector3 place, in WorldTextStyle style, uint spell, SniffSpellCast? cast)
    {
        ui.DrawWorldText(text, place, in style);
        if (ui.TryGetWorldTextRect(text, place, in style, out var min, out var max))
            spellTexts.Add((min, max, spell, cast));
    }

    /// <summary>Makes the names of spells in the world links, in the GUI of the frame. Gives the spell whose name was clicked, else 0.</summary>
    public uint DrawSpellLinks()
    {
        if (spellTexts.Count == 0)
            return 0;
        // only when the pointer is on the view itself, not on a panel which lies over it
        bool onView = ImGui.Begin("3D"u8) && ImGui.IsWindowHovered();
        ImGui.End();
        if (!onView)
            return 0;
        var view = gameView.ViewRect;
        uint clicked = 0;
        foreach (var (min, max, spell, cast) in spellTexts)
        {
            var from = new System.Numerics.Vector2(view.X + min.X * view.Width, view.Y + min.Y * view.Height);
            var to = new System.Numerics.Vector2(view.X + max.X * view.Width, view.Y + max.Y * view.Height);
            if (!ImGui.IsMouseHoveringRect(from, to, false))
                continue;
            // the click is for the name, not for what is behind it
            gameView.BlockClicksOver(new RectangleF(from.X, from.Y, to.X - from.X, to.Y - from.Y));
            ImGui.GetForegroundDrawList().AddLine(new System.Numerics.Vector2(from.X, to.Y), to, 0xFFFFFFFF, 1);
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            ImGui.SetTooltip(DescribeCast(spell, cast));
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                clicked = spell;
            break;
        }
        return clicked;
    }

    private const int MaxTargetsTold = 8;

    /// <summary>The spell and whom it was for</summary>
    private string DescribeCast(uint spell, SniffSpellCast? cast)
    {
        var text = new StringBuilder(GetSpellName(spell)).Append(" (").Append(spell).Append(')');
        if (cast == null)
            return text.ToString();
        if (!cast.Target.IsEmpty())
            text.Append("\nTarget: ").Append(cast.Target == cast.Caster ? "itself" : names.WithEntry(cast.Target, cast.StartTime));
        if (cast.TargetPosition is { } spot)
            text.Append($"\nAt {spot.X:0.#}, {spot.Y:0.#}, {spot.Z:0.#}");
        // what is only at its target was told already
        if (cast.HitTargets.Length != 1 || cast.HitTargets[0] != cast.Target)
            Append("\nHits: ", cast.HitTargets);
        Append("\nMisses: ", cast.MissedTargets);
        return text.ToString();

        void Append(string title, UniversalGuid[] targets)
        {
            if (targets.Length == 0)
                return;
            text.Append(title);
            for (int i = 0; i < targets.Length && i < MaxTargetsTold; ++i)
                text.Append(i == 0 ? "" : ", ").Append(targets[i] == cast.Caster ? "itself" : names.WithEntry(targets[i], cast.StartTime));
            if (targets.Length > MaxTargetsTold)
                text.Append(" and ").Append(targets.Length - MaxTargetsTold).Append(" more");
        }
    }

    public void Draw(long time)
    {
        spellTexts.Clear();
        if (!scene.IsOnMap)
            return;
        foreach (var index in scene.Units)
        {
            if (scene.GetShownUnit(index) is { DrawsNothing: true } unseen)
                unseen.SetNameHidden(!ShowNamesOfUnseen);
        }
        if (!ShowHealth && !ShowCasts && !ShowHits)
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
            var guid = scene.GetGuid(index);
            if (cast != null && filter.Hides(guid, cast.Spell))
                cast = null;
            if (channel != 0 && filter.Hides(guid, channel))
                channel = 0;
            int lastHit = ShowHits && obj.HitsTaken.Count > 0 ? obj.HitsTaken.GetIndexAt(time) : -1;
            if (lastHit >= 0 && time - obj.HitsTaken.GetEntry(lastHit).Time >= HitTextMs)
                lastHit = -1;
            int lastSpellHit = ShowHits && obj.SpellHitsTaken.Count > 0 ? obj.SpellHitsTaken.GetIndexAt(time) : -1;
            if (lastSpellHit >= 0 && time - obj.SpellHitsTaken.GetEntry(lastSpellHit).Time >= HitTextMs)
                lastSpellHit = -1;
            List<SniffSpellCast>? wentOff = null;
            int lastWent = -1;
            if (ShowCasts && went.TryGetValue(index, out wentOff))
            {
                lastWent = FindLastWent(wentOff, time);
                if (lastWent >= 0 && time - wentOff[lastWent].GoTime >= CastTextMs)
                    lastWent = -1;
            }
            if (!hurt && cast == null && channel == 0 && lastHit < 0 && lastSpellHit < 0 && lastWent < 0 || scene.GetShownUnit(index) is not { } unit)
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
                ui.DrawWorldBar(place, left, new WorldBarStyle
                {
                    Color = Vector4.Lerp(EmptyColor, FullColor, left),
                    BackgroundColor = BackgroundColor,
                    Lift = lift + BarGap
                });
                lift += BarGap + BarHeight;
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
                DrawSpellText(text[..length], place, new WorldTextStyle
                {
                    FontSize = TextSize,
                    Color = CastColor,
                    BackgroundColor = BackgroundColor,
                    Lift = lift
                }, cast?.Spell ?? channel, cast);
                lift += LineHeight;
            }

            // what was just cast goes up and fades, as the hits do; the newest is the lowest
            float rise = 0;
            int newer = -1;
            for (int i = lastWent, shown = 0; i >= 0 && shown < MaxCastsShown; --i)
            {
                long age = time - wentOff![i].GoTime;
                if (age >= CastTextMs)
                    break;
                if (filter.Hides(guid, wentOff[i].Spell))
                    continue;
                // the parts of one spell go off at once and have its name
                if (newer >= 0 && wentOff[newer].GoTime - wentOff[i].GoTime <= SameCastMs && GetSpellName(wentOff[newer].Spell) == GetSpellName(wentOff[i].Spell))
                    continue;
                rise = newer < 0 ? GetCastRise(age) : GetCastRiseAbove(rise, time - wentOff[newer].GoTime, age);
                newer = i;
                ++shown;
                var name = GetSpellName(wentOff[i].Spell).AsSpan();
                if (name.Length > MaxSpellNameLength)
                    name = name[..MaxSpellNameLength];
                var color = CastColor;
                color.W = CastOpacity(age);
                DrawSpellText(name, place, new WorldTextStyle
                {
                    FontSize = TextSize,
                    Color = color,
                    BorderColor = new Vector4(0, 0, 0, color.W),
                    Lift = lift + rise
                }, wentOff[i].Spell, wentOff[i]);
            }

            for (int i = lastHit; i >= 0 && i > lastHit - MaxHitsShown; --i)
            {
                var (hitTime, hit) = obj.HitsTaken.GetEntry(i);
                long age = time - hitTime;
                if (age >= HitTextMs)
                    break;
                if (hit.IsEmpty)
                    continue;
                int length = WriteHitText(in hit, text);
                bool harmed = hit.Damage > 0;
                var color = !harmed ? NoHitColor : hit.Critical ? CriticalHitColor : HitColor;
                color.W = HitOpacity(age);
                ui.DrawWorldText(text[..length], place, new WorldTextStyle
                {
                    FontSize = harmed && hit.Critical ? CriticalHitSize : harmed ? HitSize : TextSize,
                    Color = color,
                    BorderColor = new Vector4(0, 0, 0, color.W),
                    // one to the left, the next one to the right: two hits at a time don't cover each other
                    Pivot = new Vector2((i & 1) == 0 ? 1.15f : -0.15f, 1),
                    Lift = lift + HitRise * age / HitTextMs
                });
            }

            for (int i = lastSpellHit; i >= 0 && i > lastSpellHit - MaxHitsShown; --i)
            {
                var (hitTime, hit) = obj.SpellHitsTaken.GetEntry(i);
                long age = time - hitTime;
                if (age >= HitTextMs)
                    break;
                if (hit.IsEmpty)
                    continue;
                int length = WriteSpellHitText(in hit, text);
                bool counts = hit.Amount > 0;
                var color = !counts ? NoHitColor : hit.Heal ? HealColor : SpellHitColor;
                color.W = HitOpacity(age);
                ui.DrawWorldText(text[..length], place, new WorldTextStyle
                {
                    FontSize = counts && hit.Critical ? CriticalHitSize : counts && !hit.Periodic ? HitSize : TextSize,
                    Color = color,
                    BorderColor = new Vector4(0, 0, 0, color.W),
                    // further from the middle than what weapons do, many often come at once
                    Pivot = new Vector2((i & 3) switch { 0 => -0.15f, 1 => 1.15f, 2 => -1.4f, _ => 2.4f }, 1),
                    Lift = lift + HitRise * age / HitTextMs
                });
            }
        }
    }

    /// <summary>What is written for a hit: how much it took, or why it took nothing.</summary>
    public static int WriteHitText(in MeleeHit hit, Span<char> text)
    {
        if (hit.Damage > 0)
        {
            hit.Damage.TryFormat(text, out int length);
            return length;
        }
        var word = hit.VictimState switch
        {
            MeleeVictimState.MeleeVictimDodge => "Dodge",
            MeleeVictimState.MeleeVictimParry => "Parry",
            MeleeVictimState.MeleeVictimBlock => "Block",
            MeleeVictimState.MeleeVictimEvade => "Evade",
            MeleeVictimState.MeleeVictimImmune => "Immune",
            MeleeVictimState.MeleeVictimDeflect => "Deflect",
            MeleeVictimState.MeleeVictimHit or MeleeVictimState.MeleeVictimInterrupt => "0", // hit, but nothing taken
            _ => "Miss"
        };
        word.CopyTo(text);
        return word.Length;
    }

    /// <summary>What is written for a hit of a spell: how much it took, how much it gave (+), or that it was absorbed.</summary>
    public static int WriteSpellHitText(in SpellHit hit, Span<char> text)
    {
        if (hit.Amount <= 0)
        {
            "Absorb".CopyTo(text);
            return "Absorb".Length;
        }
        int sign = 0;
        if (hit.Heal)
            text[sign++] = '+';
        hit.Amount.TryFormat(text[sign..], out int length);
        return sign + length;
    }

    public static float GetCastRise(long age) => CastRise * age / CastTextMs;

    /// <summary>How far up the name of a cast is when there is the name of a newer one under it: names of one moment
    /// are a line apart from the start, a later one makes itself the room.</summary>
    public static float GetCastRiseAbove(float riseOfNewer, long ageOfNewer, long age)
    {
        const long MakesRoomMs = 150;
        float room = age == ageOfNewer ? 1 : Math.Min(1, ageOfNewer / (float)MakesRoomMs);
        return Math.Max(GetCastRise(age), riseOfNewer + LineHeight * room);
    }

    public static float CastOpacity(long age)
    {
        float part = Math.Clamp(age / (float)CastTextMs, 0, 1);
        return 1 - part * part * part;
    }

    /// <summary>How much of the text of a hit is seen: all of it at first, gone at the end.</summary>
    public static float HitOpacity(long age)
    {
        float part = Math.Clamp(age / (float)HitTextMs, 0, 1);
        return 1 - part * part * part;
    }
}
