using System;
using System.Collections.Generic;
using System.Linq;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>The difficulties of dungeons as the scripts of all cores for old clients know them, by their index, and the places without one.</summary>
[Flags]
public enum DungeonModes : byte
{
    None = 0,
    /// <summary>A normal dungeon, a raid of 10.</summary>
    Normal = 1,
    /// <summary>A heroic dungeon, a raid of 25.</summary>
    Heroic = 2,
    HeroicOf10 = 4,
    HeroicOf25 = 8,
    /// <summary>All difficulties of dungeons.</summary>
    Dungeons = Normal | Heroic | HeroicOf10 | HeroicOf25,
    Outside = 16
}

public static class DungeonModesExtensions
{
    private const int FirstEventFlag = 1;
    private static readonly DungeonModes[] Single = [DungeonModes.Normal, DungeonModes.Heroic, DungeonModes.HeroicOf10, DungeonModes.HeroicOf25, DungeonModes.Outside];

    /// <param name="index">what clients up to 4.x are told</param>
    /// <returns>null = not known. The first one is also what they are told outside of dungeons</returns>
    public static DungeonModes? OfIndex(uint index) => index switch { 0 => DungeonModes.Normal | DungeonModes.Outside, 1 => DungeonModes.Heroic,
        2 => DungeonModes.HeroicOf10, 3 => DungeonModes.HeroicOf25, _ => null };

    /// <param name="difficulty">of Difficulty.db2, what clients since 5.x are told</param>
    /// <returns>null = one which old clients do not have</returns>
    public static DungeonModes? OfDifficulty(uint difficulty) => difficulty switch
    {
        0 => DungeonModes.Outside,
        1 or 3 => DungeonModes.Normal,
        2 or 4 => DungeonModes.Heroic,
        5 => DungeonModes.HeroicOf10,
        6 => DungeonModes.HeroicOf25,
        _ => null
    };

    /// <summary>The flags of the events of EventAI and SmartAI are the same, after the first one.</summary>
    public static int ToEventFlags(this DungeonModes modes) => (int)(modes & DungeonModes.Dungeons) << FirstEventFlag;
    /// <returns>None = the event has no such flags, it runs everywhere</returns>
    public static DungeonModes FromEventFlags(int flags) => (DungeonModes)(flags >> FirstEventFlag) & DungeonModes.Dungeons;

    /// <summary>All places but the heroic raids: only these have more difficulties.</summary>
    public const DungeonModes Everywhere = DungeonModes.Outside | DungeonModes.Normal | DungeonModes.Heroic;

    public static bool Overlaps(this DungeonModes modes, DungeonModes others) => (modes & others) != 0;

    /// <summary>For the scripts which list the difficulties instead of flags: the ones of dungeons and of raids.</summary>
    public static IEnumerable<long> ToDifficulties(this DungeonModes modes)
    {
        if (modes.HasFlag(DungeonModes.Normal))
        {
            yield return 1;
            yield return 3;
        }
        if (modes.HasFlag(DungeonModes.Heroic))
        {
            yield return 2;
            yield return 4;
        }
        if (modes.HasFlag(DungeonModes.HeroicOf10))
            yield return 5;
        if (modes.HasFlag(DungeonModes.HeroicOf25))
            yield return 6;
    }

    public static DungeonModes FromDifficulties(IEnumerable<long> difficulties) => difficulties.Aggregate(DungeonModes.None, (all, id) => all | (OfDifficulty((uint)id) ?? DungeonModes.None));

    public static string Describe(this DungeonModes modes) => modes switch
    {
        DungeonModes.None => "other difficulties", DungeonModes.Normal => "normal dungeons", DungeonModes.Heroic => "heroic dungeons (raids: normal of 25)",
        DungeonModes.HeroicOf10 => "heroic raids of 10", DungeonModes.HeroicOf25 => "heroic raids of 25", DungeonModes.Outside => "places which are no dungeons",
        _ => string.Join(", ", Single.Where(mode => modes.HasFlag(mode)).Select(Describe))
    };
}
