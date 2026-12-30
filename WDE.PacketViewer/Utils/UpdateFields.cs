namespace WDE.PacketViewer.Utils;

/// <summary>The names of the update fields, as the parser writes them. The later values of a field have the name with " + 1", " + 2"...</summary>
public static class UpdateFields
{
    // of every object
    public const string ObjectCreatedBy = "OBJECT_FIELD_CREATED_BY";
    public const string ObjectDynamicFlags = "OBJECT_DYNAMIC_FLAGS";
    public const string ObjectEntry = "OBJECT_FIELD_ENTRY";
    public const string ObjectScale = "OBJECT_FIELD_SCALE_X";

    // of creatures and players
    public const string UnitBaseAttackTime = "UNIT_FIELD_BASEATTACKTIME";
    public const string UnitBaseHealth = "UNIT_FIELD_BASE_HEALTH";
    public const string UnitBaseMana = "UNIT_FIELD_BASE_MANA";
    public const string UnitBoundingRadius = "UNIT_FIELD_BOUNDINGRADIUS";
    public const string UnitBytes0 = "UNIT_FIELD_BYTES_0";
    public const string UnitBytes1 = "UNIT_FIELD_BYTES_1";
    public const string UnitBytes2 = "UNIT_FIELD_BYTES_2";
    public const string UnitChannelData = "UNIT_FIELD_CHANNEL_DATA";
    public const string UnitChannelObject = "UNIT_FIELD_CHANNEL_OBJECT";
    public const string UnitChannelObjects = "UNIT_DYNAMIC_FIELD_CHANNEL_OBJECTS";
    public const string UnitChannelSpell = "UNIT_FIELD_CHANNEL_SPELL";
    public const string UnitChannelSpellOld = "UNIT_CHANNEL_SPELL";
    public const string UnitCharm = "UNIT_FIELD_CHARM";
    public const string UnitCharmedBy = "UNIT_FIELD_CHARMEDBY";
    public const string UnitCombatReach = "UNIT_FIELD_COMBATREACH";
    public const string UnitCreatedBy = "UNIT_FIELD_CREATEDBY";
    public const string UnitCreatedBySpell = "UNIT_CREATED_BY_SPELL";
    public const string UnitCritter = "UNIT_FIELD_CRITTER";
    public const string UnitDemonCreator = "UNIT_FIELD_DEMON_CREATOR";
    public const string UnitDynamicFlags = "UNIT_DYNAMIC_FLAGS";
    public const string UnitDisplayId = "UNIT_FIELD_DISPLAYID";
    public const string UnitDisplayPower = "UNIT_FIELD_DISPLAY_POWER";
    public const string UnitDisplayScale = "UNIT_FIELD_DISPLAY_SCALE";
    public const string UnitFaction = "UNIT_FIELD_FACTIONTEMPLATE";
    public const string UnitFlags = "UNIT_FIELD_FLAGS";
    public const string UnitFlags2 = "UNIT_FIELD_FLAGS_2";
    public const string UnitFlags3 = "UNIT_FIELD_FLAGS_3";
    public const string UnitHealth = "UNIT_FIELD_HEALTH";
    public const string UnitInteractSpellId = "UNIT_FIELD_INTERACT_SPELLID";
    public const string UnitLevel = "UNIT_FIELD_LEVEL";
    public const string UnitMaxHealth = "UNIT_FIELD_MAXHEALTH";
    public const string UnitMaxPower = "UNIT_FIELD_MAXPOWER";
    public const string UnitMountDisplayId = "UNIT_FIELD_MOUNTDISPLAYID";
    public const string UnitNativeDisplayId = "UNIT_FIELD_NATIVEDISPLAYID";
    public const string UnitNpcEmoteState = "UNIT_NPC_EMOTESTATE";
    public const string UnitNpcFlags = "UNIT_NPC_FLAGS";
    public const string UnitPower = "UNIT_FIELD_POWER";
    public const string UnitRangedAttackTime = "UNIT_FIELD_RANGEDATTACKTIME";
    public const string UnitStateAnimId = "UNIT_FIELD_STATE_ANIM_ID";
    public const string UnitStateAnimKitId = "UNIT_FIELD_STATE_ANIM_KIT_ID";
    public const string UnitStateSpellVisualId = "UNIT_FIELD_STATE_SPELL_VISUAL_ID";
    public const string UnitSummon = "UNIT_FIELD_SUMMON";
    public const string UnitSummonedBy = "UNIT_FIELD_SUMMONEDBY";
    public const string UnitTarget = "UNIT_FIELD_TARGET";
    public const string UnitVirtualItem = "UNIT_VIRTUAL_ITEM_SLOT_ID";

    // of players
    public const string PlayerBytes = "PLAYER_BYTES";
    public const string PlayerBytes2 = "PLAYER_BYTES_2";
    public const string PlayerFlags = "PLAYER_FLAGS";
    public const string PlayerVisibleItem = "PLAYER_VISIBLE_ITEM";

    // of gameobjects
    public const string GameObjectBytes1 = "GAMEOBJECT_BYTES_1";
    public const string GameObjectCreatedBy = "GAMEOBJECT_FIELD_CREATED_BY";
    public const string GameObjectDisplayId = "GAMEOBJECT_DISPLAYID";
    public const string GameObjectDynamic = "GAMEOBJECT_DYNAMIC";
    public const string GameObjectFaction = "GAMEOBJECT_FACTION";
    public const string GameObjectFlags = "GAMEOBJECT_FLAGS";
    public const string GameObjectLevel = "GAMEOBJECT_LEVEL";

    // of the areas of spells
    public const string DynamicObjectRadius = "DYNAMICOBJECT_RADIUS";
    public const string DynamicObjectSpellId = "DYNAMICOBJECT_SPELLID";
}
