using System;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>What the cores with SmartScript do in their own way.</summary>
[UniqueProvider]
public interface ISmartScriptDialect
{
    /// <summary>The parameters of the event for a hurt friend.</summary>
    ScriptParameters FriendlyHealth(CombatSpell spell);
    /// <summary>The same parameters, read back.</summary>
    FriendlyHealthEvent ReadFriendlyHealth(ScriptParameters e);
    SmartAction JumpTo(float[] to, JumpSpeed speed);
}

public readonly record struct FriendlyHealthEvent(int HealthPct, int RepeatMin, int RepeatMax);

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityWrath")]
public class WrathSmartScriptDialect : ISmartScriptDialect
{
    protected const int FriendDistance = 40;

    public virtual ScriptParameters FriendlyHealth(CombatSpell spell) => [0, spell.HealthPct, spell.RepeatMin, spell.RepeatMax, FriendDistance];

    public virtual FriendlyHealthEvent ReadFriendlyHealth(ScriptParameters e) => new((int)e[1], (int)e[2], (int)e[3]);

    /// <summary>The target jumps, to its own coordinates.</summary>
    public virtual SmartAction JumpTo(float[] to, JumpSpeed speed) => new(SmartActionType.Jump, [Yards(speed.Horizontal), Yards(speed.Vertical)])
    {
        Source = new SmartTarget(SmartTargetType.Self) { X = to[0], Y = to[1], Z = to[2] }
    };

    protected static long Yards(float value) => Math.Max(1, (long)MathF.Round(value));
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityMaster")]
public class MasterSmartScriptDialect : WrathSmartScriptDialect
{
    public override SmartAction JumpTo(float[] to, JumpSpeed speed) => new(SmartActionType.Jump, [Yards(speed.Horizontal), Yards(speed.Height), Yards(speed.Height)])
    {
        Source = new SmartTarget(SmartTargetType.Self), Target = SmartTarget.At(to[0], to[1], to[2], 0)
    };
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityCata")]
public class CataSmartScriptDialect : WrathSmartScriptDialect
{
    public override ScriptParameters FriendlyHealth(CombatSpell spell) => [0, spell.HealthPct, FriendDistance, spell.RepeatMin, spell.RepeatMax];
    public override FriendlyHealthEvent ReadFriendlyHealth(ScriptParameters e) => new((int)e[1], (int)e[3], (int)e[4]);
}

[AutoRegister]
[SingleInstance]
[RequiresCore("Azeroth")]
public class AzerothSmartScriptDialect : WrathSmartScriptDialect
{
    public override ScriptParameters FriendlyHealth(CombatSpell spell) => [0, 0, spell.RepeatMin, spell.RepeatMax, spell.HealthPct, FriendDistance];
    public override FriendlyHealthEvent ReadFriendlyHealth(ScriptParameters e) => new((int)e[4], (int)e[2], (int)e[3]);
}
