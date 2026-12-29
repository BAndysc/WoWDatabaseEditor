namespace WDE.Common.Services;

/// <summary>Whose spell it is, SpellClassSet of the client data.</summary>
public enum SpellFamily
{
    /// <summary>Of nobody special, or not known.</summary>
    Generic = 0,
    Mage = 3,
    Warrior = 4,
    Warlock = 5,
    Priest = 6,
    Druid = 7,
    Rogue = 8,
    Hunter = 9,
    Paladin = 10,
    Shaman = 11,
    Potion = 13,
    DeathKnight = 15,
    Pet = 17,
    Monk = 53,
    DemonHunter = 107,
    Evoker = 224
}

public static class SpellFamilyExtensions
{
    /// <summary>The spell belongs to a class of players.</summary>
    public static bool IsOfClass(this SpellFamily family) => family is SpellFamily.Mage or SpellFamily.Warrior or SpellFamily.Warlock or SpellFamily.Priest
        or SpellFamily.Druid or SpellFamily.Rogue or SpellFamily.Hunter or SpellFamily.Paladin or SpellFamily.Shaman or SpellFamily.DeathKnight
        or SpellFamily.Monk or SpellFamily.DemonHunter or SpellFamily.Evoker;
}
