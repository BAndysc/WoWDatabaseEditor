using WDE.PacketViewer.Extraction.Combat;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <summary>What the client was told of the difficulty of the map.</summary>
/// <param name="Value">the number</param>
/// <param name="IsIndex">clients up to 4.x: 0 is the easiest one of the map. Newer ones: an id of Difficulty.db2</param>
public readonly record struct SeenDifficulty(uint Value, bool IsIndex)
{
    /// <summary>The first ids of dungeons and raids, the harder ones follow.</summary>
    private const uint FirstOfDungeons = 1, FirstOfRaids = 3;

    /// <returns>null = one which old clients do not have</returns>
    public DungeonModes? Mode => IsIndex ? DungeonModesExtensions.OfIndex(Value) : DungeonModesExtensions.OfDifficulty(Value);

    /// <summary>The bit of it in a mask of difficulties, 0 = old cores don't have it.</summary>
    public uint Mask => Mode is { } mode ? (uint)(mode & DungeonModes.Dungeons) : 0;

    /// <param name="isRaid">the map is one</param>
    /// <returns>the id of Difficulty.db2</returns>
    public uint IdOn(bool isRaid) => !IsIndex ? Value : Value + (isRaid ? FirstOfRaids : FirstOfDungeons);
}
