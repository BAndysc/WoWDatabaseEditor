namespace WDE.Common.Services;

/// <summary>For whom a spell is</summary>
public enum SpellSide
{
    /// <summary>For itself, for a spot, or for whoever it says</summary>
    Anybody,
    Enemies,
    Friends
}

public static class SpellSides
{
    public static SpellSide GetSide(this SpellTarget target)
    {
        switch (target)
        {
            case SpellTarget.UnitNearbyEnemy:
            case SpellTarget.UnitTargetEnemy:
            case SpellTarget.UnitSrcAreaEnemy:
            case SpellTarget.UnitDestAreaEnemy:
            case SpellTarget.UnitConeEnemy24:
            case SpellTarget.DestDynobjEnemy:
            case SpellTarget.DestTargetEnemy:
            case SpellTarget.UnitConeEnemy54:
            case SpellTarget.CorpseSrcAreaEnemy:
            case SpellTarget.UnitConeEnemy104:
            case SpellTarget.UnitLineCasterToDestEnemy:
                return SpellSide.Enemies;
            case SpellTarget.UnitNearbyParty:
            case SpellTarget.UnitNearbyAlly:
            case SpellTarget.UnitCasterAreaParty:
            case SpellTarget.UnitTargetAlly:
            case SpellTarget.DestDynobjAlly:
            case SpellTarget.UnitSrcAreaAlly:
            case SpellTarget.UnitDestAreaAlly:
            case SpellTarget.UnitSrcAreaParty:
            case SpellTarget.UnitDestAreaParty:
            case SpellTarget.UnitTargetParty:
            case SpellTarget.UnitLasttargetAreaParty:
            case SpellTarget.UnitTargetChainhealAlly:
            case SpellTarget.UnitCasterAreaRaid:
            case SpellTarget.UnitTargetRaid:
            case SpellTarget.UnitNearbyRaid:
            case SpellTarget.UnitConeAlly:
            case SpellTarget.UnitTargetAreaRaidClass:
            case SpellTarget.UnitTargetAllyOrRaid:
            case SpellTarget.CorpseSrcAreaRaid:
            case SpellTarget.DestTargetAlly:
            case SpellTarget.UnitLineCasterToDestAlly:
                return SpellSide.Friends;
            default:
                return SpellSide.Anybody;
        }
    }

    /// <summary>What the first effect which is for a side is for</summary>
    public static SpellSide GetSide(this ISpellService spells, uint spell)
    {
        if (!spells.Exists(spell))
            return SpellSide.Anybody;
        var count = spells.GetSpellEffectsCount(spell);
        for (int i = 0; i < count; ++i)
        {
            var (a, b) = spells.GetSpellEffectTargetType(spell, i);
            if (a.GetSide() is var side && side != SpellSide.Anybody)
                return side;
            if (b.GetSide() is var second && second != SpellSide.Anybody)
                return second;
        }
        return SpellSide.Anybody;
    }
}
