using System;
using System.Collections.Generic;
using WDE.Module.Attributes;

namespace WDE.QueryGenerators.Base;

/// <summary>What one bit of `groupAI` does.</summary>
/// <param name="Value">the bit</param>
/// <param name="Name">short</param>
/// <param name="Description">for a tooltip</param>
public readonly record struct FormationFlag(uint Value, string Name, string Description);

/// <summary>How a core reads its creature_formations. One implementation per core family ([RequiresCore]).</summary>
[NonUniqueProvider]
public interface ICreatureFormationConventions
{
    /// <summary>The angle for the table.</summary>
    /// <param name="fromFacing">where the member is, in radians counterclockwise from where the leader looks: 0 = in front of it</param>
    /// <returns>degrees from 0 to 360</returns>
    float ToTable(float fromFacing);

    /// <summary>The opposite of <see cref="ToTable"/>.</summary>
    /// <param name="angle">in degrees</param>
    /// <returns>radians counterclockwise from where the leader looks</returns>
    float FromTable(float angle);

    /// <summary>All bits which the core knows.</summary>
    IReadOnlyList<FormationFlag> Flags { get; }

    /// <summary>The bit of `groupAI` of members which walk with the leader.</summary>
    uint Follows { get; }

    /// <summary>The `groupAI` of creatures which walk together and help each other.</summary>
    uint WalksAndFightsTogether { get; }

    /// <summary>A point_1 or point_2 of a formation which never changes its sides.</summary>
    int NoPoint => 0;

    /// <summary>The point_1 or point_2 of members which change to the other side of the leader as soon as it leaves a point of its path.</summary>
    /// <param name="pointId">of the path</param>
    int InversionPoint(uint pointId) => (int)pointId;
}

internal static class FormationAngles
{
    private const float DegreesPerRadian = 180 / MathF.PI, FullCircle = 360;

    public static float ToDegrees(float radians)
    {
        var degrees = radians * DegreesPerRadian % FullCircle;
        return degrees < 0 ? degrees + FullCircle : degrees;
    }

    public static float ToRadians(float degrees) => degrees / DegreesPerRadian;
}
