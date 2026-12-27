namespace WDE.MapRenderer.Managers;

public static class CharacterRaces
{
    public const byte Human = 1;

    /// <summary>The display which the race had in the older clients (0 = it is not that old). The servers and the
    /// sniffs of those clients tell a player by it, and the newer clients have it no more in their tables.</summary>
    public static int GetOldDisplayId(int race, int sex) => (race, sex) switch
    {
        (1, 0) => 49, (1, _) => 50,
        (2, 0) => 51, (2, _) => 52,
        (3, 0) => 53, (3, _) => 54,
        (4, 0) => 55, (4, _) => 56,
        (5, 0) => 57, (5, _) => 58,
        (6, 0) => 59, (6, _) => 60,
        (7, 0) => 1563, (7, _) => 1564,
        (8, 0) => 1478, (8, _) => 1479,
        (9, 0) => 6894, (9, _) => 6895,
        (10, 0) => 15476, (10, _) => 15475,
        (11, 0) => 16125, (11, _) => 16126,
        (22, 0) => 29422, (22, _) => 29423,
        _ => 0
    };

    /// <summary>The older race an allied race shares its body with (0 = none). Used when the client data
    /// is older than the race.</summary>
    public static byte GetRelatedRace(byte race) => race switch
    {
        27 => 4,  // Nightborne -> Night Elf
        28 => 6,  // Highmountain Tauren -> Tauren
        29 => 10, // Void Elf -> Blood Elf
        30 => 11, // Lightforged Draenei -> Draenei
        31 => 8,  // Zandalari Troll -> Troll
        32 => 1,  // Kul Tiran -> Human
        34 => 3,  // Dark Iron Dwarf -> Dwarf
        35 => 9,  // Vulpera -> Goblin
        36 => 2,  // Mag'har Orc -> Orc
        37 => 7,  // Mechagnome -> Gnome
        _ => 0
    };
}
