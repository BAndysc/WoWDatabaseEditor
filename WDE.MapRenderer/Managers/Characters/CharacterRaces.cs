namespace WDE.MapRenderer.Managers;

public static class CharacterRaces
{
    public const byte Human = 1;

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
