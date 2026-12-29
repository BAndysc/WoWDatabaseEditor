using System;
using System.Collections.Generic;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;

namespace WDE.QueryGenerators.Generators;

internal static class FormationFlags
{
    public static readonly FormationFlag MembersAssistLeader = new(0x1, "Members assist the leader", "The members attack who fights the leader");
    public static readonly FormationFlag LeaderAssistsMembers = new(0x2, "Leader assists members", "The leader attacks who fights a member");
    public static readonly FormationFlag Follow = new(0x200, "Follow the leader", "The members walk with the leader. Without it they stay where they are");

    public static readonly uint WalksAndFightsTogether = MembersAssistLeader.Value | LeaderAssistsMembers.Value | Follow.Value;
}

// the core turns the angle by half a circle before it uses it: 0 is behind the leader
[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityWrath", "TrinityMaster")]
public class TrinityFormationConventions : ICreatureFormationConventions
{
    public float ToTable(float fromFacing) => FormationAngles.ToDegrees(fromFacing + MathF.PI);
    public float FromTable(float angle) => FormationAngles.ToRadians(angle) + MathF.PI;
    public IReadOnlyList<FormationFlag> Flags { get; } = [FormationFlags.MembersAssistLeader, FormationFlags.LeaderAssistsMembers, FormationFlags.Follow];
    public uint Follows => FormationFlags.Follow.Value;
    public uint WalksAndFightsTogether => FormationFlags.WalksAndFightsTogether;
    public virtual int NoPoint => 0;
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityCata")]
public class CataFormationConventions : TrinityFormationConventions
{
    // points count from 0 there
    public override int NoPoint => -1;
}

// 0 is in front of the leader
[AutoRegister]
[SingleInstance]
[RequiresCore("Azeroth")]
public class AzerothFormationConventions : ICreatureFormationConventions
{
    public float ToTable(float fromFacing) => FormationAngles.ToDegrees(fromFacing);
    public float FromTable(float angle) => FormationAngles.ToRadians(angle);
    public IReadOnlyList<FormationFlag> Flags { get; } =
    [
        FormationFlags.MembersAssistLeader, FormationFlags.LeaderAssistsMembers,
        new(0x4, "Evade together", "When one of them evades, all of them do"),
        new(0x8, "Respawn on evade", "The dead ones respawn when the others evade"),
        new(0x10, "Leader stays dead on evade", "The leader does not respawn when the others evade"),
        new(0x20, "New target on evade", "They look for another target before they evade"),
        FormationFlags.Follow
    ];
    public uint Follows => FormationFlags.Follow.Value;
    public uint WalksAndFightsTogether => FormationFlags.WalksAndFightsTogether;
    /// <summary>The core compares it with the next point.</summary>
    public int InversionPoint(uint pointId) => (int)pointId + 1;
}
