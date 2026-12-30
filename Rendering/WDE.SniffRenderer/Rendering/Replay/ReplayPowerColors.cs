using System.Numerics;

namespace WDE.SniffRenderer.Rendering;

/// <summary>Colours of the bars of power, close to those which players know</summary>
internal static class ReplayPowerColors
{
    private static readonly Vector4 mana = new(0.25f, 0.45f, 0.85f, 1);
    private static readonly Vector4 rage = new(0.78f, 0.16f, 0.14f, 1);
    private static readonly Vector4 focus = new(0.8f, 0.46f, 0.24f, 1);
    private static readonly Vector4 energy = new(0.85f, 0.7f, 0.15f, 1);
    private static readonly Vector4 runicPower = new(0.1f, 0.65f, 0.8f, 1);
    private static readonly Vector4 lunarPower = new(0.3f, 0.5f, 0.75f, 1);
    private static readonly Vector4 maelstrom = new(0.1f, 0.4f, 0.8f, 1);
    private static readonly Vector4 insanity = new(0.45f, 0.15f, 0.75f, 1);
    private static readonly Vector4 fury = new(0.65f, 0.25f, 0.8f, 1);
    private static readonly Vector4 pain = new(0.85f, 0.5f, 0.1f, 1);

    public static Vector4 Of(UnitPowerKind kind) => kind switch
    {
        UnitPowerKind.Rage => rage,
        UnitPowerKind.Focus => focus,
        UnitPowerKind.Energy => energy,
        UnitPowerKind.RunicPower => runicPower,
        UnitPowerKind.LunarPower => lunarPower,
        UnitPowerKind.Maelstrom => maelstrom,
        UnitPowerKind.Insanity => insanity,
        UnitPowerKind.Fury => fury,
        UnitPowerKind.Pain => pain,
        _ => mana
    };
}
