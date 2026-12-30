using System;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Utils;

/// <summary>What the flags tell which each player gets on their own. Their bits moved twice, as the clients got new ones below them.</summary>
public static class DynamicFlagsExtensions
{
    /// <summary>Of a creature, before the flags had a field for all objects.</summary>
    [Flags]
    private enum UnitFlags
    {
        Lootable = 0x1
    }

    /// <summary>Of a gameobject, before the flags had a field for all objects.</summary>
    [Flags]
    private enum GameObjectFlags
    {
        Activate = 0x1,
        Sparkle = 0x8,
        /// <summary>The player can take something of it, or use it, for a quest</summary>
        ForQuest = Activate | Sparkle
    }

    private const ulong FirstLegionBuild = 22248;

    /// <summary>The client lets it sparkle: a corpse which the player can loot, or an object for a quest of the player.</summary>
    /// <returns>false = the update doesn't tell it</returns>
    public static bool TryGetSparkles(this UpdateValues values, UniversalHighGuid type, ulong build, out bool sparkles)
    {
        sparkles = false;
        bool isGameObject = type is UniversalHighGuid.GameObject;
        int moved = 0;
        if (values.TryGetInt(UpdateFields.ObjectDynamicFlags, out var flags))
            moved = build < FirstLegionBuild ? 1 : 2;
        else if (!values.TryGetInt(isGameObject ? UpdateFields.GameObjectDynamic : UpdateFields.UnitDynamicFlags, out flags))
            return false;
        long wanted = isGameObject ? (long)GameObjectFlags.ForQuest : (long)UnitFlags.Lootable;
        sparkles = ((flags >> moved) & wanted) == wanted;
        return true;
    }
}
