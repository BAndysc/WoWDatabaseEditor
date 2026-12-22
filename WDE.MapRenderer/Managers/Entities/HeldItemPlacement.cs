using WDE.MpqReader.Structures;

namespace WDE.MapRenderer.Managers.Entities;

/// <summary>UNIT_FIELD_BYTES_2 sheath state: which weapons a unit has in hands.</summary>
public enum SheathState
{
    Unarmed = 0,
    Melee = 1,
    Ranged = 2
}

public enum WeaponGrip
{
    OneHand,
    TwoHand,
    /// <summary>polearms and staves</summary>
    Long,
    Dagger
}

/// <summary>Where a unit has the item of a weapon slot.</summary>
public static class HeldItemPlacement
{
    public const int MainHand = 0;
    public const int OffHand = 1;
    public const int Ranged = 2;
    public const int SlotCount = 3;

    public const uint InventoryTypeShield = 14;
    private const uint InventoryTypeBow = 15;
    private const uint InventoryTypeTwoHand = 17;
    private const uint InventoryTypeThrown = 25;
    private const uint InventoryTypeRangedRight = 26;

    public static bool IsInHand(int slot, SheathState state) => state switch
    {
        SheathState.Melee => slot is MainHand or OffHand,
        SheathState.Ranged => slot == Ranged,
        _ => false
    };

    public static M2AttachmentType GetHand(int slot, uint inventoryType)
    {
        if (inventoryType == InventoryTypeShield)
            return M2AttachmentType.Shield;
        return slot switch
        {
            MainHand => M2AttachmentType.HandRight,
            OffHand => M2AttachmentType.HandLeft,
            // guns, crossbows and wands are in the right hand, bows in the left one
            _ => inventoryType is InventoryTypeRangedRight or InventoryTypeThrown ? M2AttachmentType.HandRight : M2AttachmentType.HandLeft
        };
    }

    /// <summary>Place of an item which is put away, null = it is not shown.</summary>
    public static M2AttachmentType? GetSheath(int slot, uint sheatheType)
    {
        if (slot == Ranged)
            return null;
        bool main = slot == MainHand;
        return sheatheType switch
        {
            1 => main ? M2AttachmentType.SheathMainHand : M2AttachmentType.SheathOffHand,
            2 => main ? M2AttachmentType.LargeWeaponLeft : M2AttachmentType.LargeWeaponRight,
            3 => main ? M2AttachmentType.HipWeaponLeft : M2AttachmentType.HipWeaponRight,
            4 => M2AttachmentType.SheathShield,
            _ => null
        };
    }

    public static M2AttachmentType? Get(int slot, SheathState state, uint inventoryType, uint sheatheType)
        => IsInHand(slot, state) ? GetHand(slot, inventoryType) : GetSheath(slot, sheatheType);

    /// <summary>The hand closed around the item, a shield is on the forearm.</summary>
    public static M2Hands GetClosedHand(M2AttachmentType place) => place switch
    {
        M2AttachmentType.HandRight => M2Hands.Right,
        M2AttachmentType.HandLeft => M2Hands.Left,
        _ => M2Hands.None
    };

    /// <summary>Movement of the arms which puts such an item away or takes it out.</summary>
    public static M2AnimationType GetSheathAnimation(uint sheatheType)
        => sheatheType == 3 ? M2AnimationType.HipSheath : M2AnimationType.Sheath;

    /// <summary>How a weapon is held and swung.</summary>
    public static WeaponGrip GetGrip(uint itemClass, uint itemSubclass, uint inventoryType)
    {
        const uint classWeapon = 2, polearm = 6, staff = 10, dagger = 15;
        if (itemClass == classWeapon && itemSubclass is polearm or staff)
            return WeaponGrip.Long;
        if (itemClass == classWeapon && itemSubclass == dagger)
            return WeaponGrip.Dagger;
        return inventoryType == InventoryTypeTwoHand ? WeaponGrip.TwoHand : WeaponGrip.OneHand;
    }

    public static M2AnimationType GetAttackAnimation(WeaponGrip grip, bool offHand) => grip switch
    {
        WeaponGrip.Dagger => offHand ? M2AnimationType.AttackOffPierce : M2AnimationType.Attack1HPierce,
        _ when offHand => M2AnimationType.AttackOff,
        WeaponGrip.TwoHand => M2AnimationType.Attack2H,
        WeaponGrip.Long => M2AnimationType.Attack2HL,
        _ => M2AnimationType.Attack1H
    };

    public static M2AnimationType GetParryAnimation(WeaponGrip grip) => grip switch
    {
        WeaponGrip.TwoHand => M2AnimationType.Parry2H,
        WeaponGrip.Long => M2AnimationType.Parry2HL,
        _ => M2AnimationType.Parry1H
    };

    public static M2AnimationType GetReadyAnimation(uint inventoryType, WeaponGrip grip) => inventoryType switch
    {
        _ when grip == WeaponGrip.Long => M2AnimationType.Ready2HL,
        InventoryTypeTwoHand => M2AnimationType.Ready2H,
        InventoryTypeBow => M2AnimationType.ReadyBow,
        InventoryTypeRangedRight => M2AnimationType.ReadyRifle,
        InventoryTypeThrown => M2AnimationType.ReadyThrown,
        _ => M2AnimationType.Ready1H
    };
}
