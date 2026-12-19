using System.Threading;

namespace WDE.ClientData.Spells;

/// <summary>
/// One alternative way a build stores a logical field: a single (array) column whose elements are the field's
/// elements, or one column per element (the old <c>Attributes, AttributesEx, AttributesExB...</c> style).
/// </summary>
public readonly struct SpellColumnChoice
{
    internal readonly string[] Columns;
    internal readonly bool PerElement;

    private SpellColumnChoice(string[] columns, bool perElement)
    {
        Columns = columns;
        PerElement = perElement;
    }

    /// <summary>Element n of the field is element n of the column.</summary>
    public static SpellColumnChoice Array(string column) => new(new[] { column }, false);

    /// <summary>Element n of the field is the n-th column.</summary>
    public static SpellColumnChoice Named(params string[] columns) => new(columns, true);

    public static implicit operator SpellColumnChoice(string column) => Array(column);
}

/// <summary>
/// A logical spell field, independent of the build: the column choices are tried in order, in every table holding
/// spell data (<see cref="SpellSchema"/>), and the first one a build has wins. A new build needs a new choice only
/// when it renames a column.
/// </summary>
public sealed class SpellField
{
    private static int nextId;

    internal readonly int Id;
    public readonly string Name;
    /// <summary>How many elements the field has at most (e.g. 16 attribute words).</summary>
    public readonly int Count;
    internal readonly SpellColumnChoice[] Choices;
    /// <summary>A per-effect field (SpellEffect rows, or the Effect*[3] arrays of the pre-Cata Spell.dbc).</summary>
    public readonly bool PerEffect;

    internal SpellField(string name, int count, bool perEffect, SpellColumnChoice[] choices)
    {
        Id = Interlocked.Increment(ref nextId) - 1;
        Name = name;
        Count = count;
        PerEffect = perEffect;
        Choices = choices;
    }

    internal static int Total => Volatile.Read(ref nextId);

    public override string ToString() => Name;
}

/// <summary>Every logical spell field. Names follow WoWDBDefs; alternatives only where builds differ.</summary>
public static class SpellFields
{
    private static SpellField F(string name, params SpellColumnChoice[] choices) => new(name, 1, false, choices.Length == 0 ? new SpellColumnChoice[] { name } : choices);
    private static SpellField F(string name, int count, params SpellColumnChoice[] choices) => new(name, count, false, choices.Length == 0 ? new SpellColumnChoice[] { name } : choices);
    private static SpellField E(string name, params SpellColumnChoice[] choices) => new(name, 1, true, choices.Length == 0 ? new SpellColumnChoice[] { name } : choices);
    private static SpellField E(string name, int count, params SpellColumnChoice[] choices) => new(name, count, true, choices.Length == 0 ? new SpellColumnChoice[] { name } : choices);

    // texts
    public static readonly SpellField Name = F("Name_lang");
    public static readonly SpellField NameSubtext = F("NameSubtext_lang");
    public static readonly SpellField Description = F("Description_lang");
    public static readonly SpellField AuraDescription = F("AuraDescription_lang");
    public static readonly SpellField DescriptionVariablesID = F("DescriptionVariablesID");

    // misc
    public static readonly SpellField Attributes = F("Attributes", 16,
        SpellColumnChoice.Array("Attributes"),
        SpellColumnChoice.Named("Attributes", "AttributesEx", "AttributesExB", "AttributesExC", "AttributesExD", "AttributesExE",
            "AttributesExF", "AttributesExG", "AttributesExH", "AttributesExI", "AttributesExJ", "AttributesExK", "AttributesExL", "AttributesExM", "AttributesExN", "AttributesExO"));
    public static readonly SpellField CastingTimeIndex = F("CastingTimeIndex");
    public static readonly SpellField DurationIndex = F("DurationIndex");
    public static readonly SpellField RangeIndex = F("RangeIndex");
    public static readonly SpellField Speed = F("Speed");
    public static readonly SpellField LaunchDelay = F("LaunchDelay");
    public static readonly SpellField SchoolMask = F("SchoolMask");
    public static readonly SpellField SpellIconID = F("SpellIconID", "SpellIconID", "SpellIconFileDataID");
    public static readonly SpellField ActiveIconID = F("ActiveIconID", "ActiveIconID", "ActiveIconFileDataID");
    public static readonly SpellField SpellVisualID = F("SpellVisualID", 2);
    public static readonly SpellField ContentTuningID = F("ContentTuningID");
    public static readonly SpellField MinDuration = F("MinDuration");

    // categories
    public static readonly SpellField Category = F("Category");
    public static readonly SpellField StartRecoveryCategory = F("StartRecoveryCategory");
    public static readonly SpellField ChargeCategory = F("ChargeCategory");
    public static readonly SpellField DefenseType = F("DefenseType");
    public static readonly SpellField DispelType = F("DispelType");
    public static readonly SpellField Mechanic = F("Mechanic");
    public static readonly SpellField PreventionType = F("PreventionType");

    // class options
    public static readonly SpellField SpellClassSet = F("SpellClassSet");
    public static readonly SpellField SpellClassMask = F("SpellClassMask", 4);
    public static readonly SpellField ModalNextSpell = F("ModalNextSpell");

    // cooldowns
    public static readonly SpellField RecoveryTime = F("RecoveryTime");
    public static readonly SpellField CategoryRecoveryTime = F("CategoryRecoveryTime");
    public static readonly SpellField StartRecoveryTime = F("StartRecoveryTime");

    // levels
    public static readonly SpellField BaseLevel = F("BaseLevel");
    public static readonly SpellField SpellLevel = F("SpellLevel");
    public static readonly SpellField MaxLevel = F("MaxLevel");
    public static readonly SpellField MaxPassiveAuraLevel = F("MaxPassiveAuraLevel");

    // aura options
    public static readonly SpellField CumulativeAura = F("CumulativeAura");
    public static readonly SpellField ProcChance = F("ProcChance");
    public static readonly SpellField ProcCharges = F("ProcCharges");
    public static readonly SpellField ProcTypeMask = F("ProcTypeMask", 2);
    public static readonly SpellField ProcCategoryRecovery = F("ProcCategoryRecovery");
    public static readonly SpellField SpellProcsPerMinuteID = F("SpellProcsPerMinuteID");

    // aura restrictions
    public static readonly SpellField CasterAuraState = F("CasterAuraState");
    public static readonly SpellField TargetAuraState = F("TargetAuraState");
    public static readonly SpellField ExcludeCasterAuraState = F("ExcludeCasterAuraState");
    public static readonly SpellField ExcludeTargetAuraState = F("ExcludeTargetAuraState");
    public static readonly SpellField CasterAuraSpell = F("CasterAuraSpell");
    public static readonly SpellField TargetAuraSpell = F("TargetAuraSpell");
    public static readonly SpellField ExcludeCasterAuraSpell = F("ExcludeCasterAuraSpell");
    public static readonly SpellField ExcludeTargetAuraSpell = F("ExcludeTargetAuraSpell");
    public static readonly SpellField CasterAuraType = F("CasterAuraType");
    public static readonly SpellField TargetAuraType = F("TargetAuraType");
    public static readonly SpellField ExcludeCasterAuraType = F("ExcludeCasterAuraType");
    public static readonly SpellField ExcludeTargetAuraType = F("ExcludeTargetAuraType");

    // casting requirements
    public static readonly SpellField FacingCasterFlags = F("FacingCasterFlags");
    public static readonly SpellField MinFactionID = F("MinFactionID");
    public static readonly SpellField MinReputation = F("MinReputation");
    public static readonly SpellField RequiredAreasID = F("RequiredAreasID");
    public static readonly SpellField RequiredAuraVision = F("RequiredAuraVision");
    public static readonly SpellField RequiresSpellFocus = F("RequiresSpellFocus");

    // equipped items
    public static readonly SpellField EquippedItemClass = F("EquippedItemClass");
    public static readonly SpellField EquippedItemSubclass = F("EquippedItemSubclass");
    public static readonly SpellField EquippedItemInvTypes = F("EquippedItemInvTypes");

    // interrupts
    public static readonly SpellField InterruptFlags = F("InterruptFlags");
    public static readonly SpellField AuraInterruptFlags = F("AuraInterruptFlags", 2);
    public static readonly SpellField ChannelInterruptFlags = F("ChannelInterruptFlags", 2);

    // reagents / totems
    public static readonly SpellField Reagent = F("Reagent", 8);
    public static readonly SpellField ReagentCount = F("ReagentCount", 8);
    public static readonly SpellField Totem = F("Totem", 2);
    public static readonly SpellField RequiredTotemCategoryID = F("RequiredTotemCategoryID", 2);

    // shapeshift
    public static readonly SpellField ShapeshiftMask = F("ShapeshiftMask", 2);
    public static readonly SpellField ShapeshiftExclude = F("ShapeshiftExclude", 2);
    public static readonly SpellField StanceBarOrder = F("StanceBarOrder");

    // target restrictions
    public static readonly SpellField Targets = F("Targets");
    public static readonly SpellField TargetCreatureType = F("TargetCreatureType");
    public static readonly SpellField MaxTargets = F("MaxTargets");
    public static readonly SpellField MaxTargetLevel = F("MaxTargetLevel");
    public static readonly SpellField ConeDegrees = F("ConeDegrees", "ConeDegrees", "ConeAngle");
    public static readonly SpellField Width = F("Width");

    // power: single row builds (pre-Legion); Legion+ has SpellPower rows - see SpellSchema.Powers
    public static readonly SpellField PowerType = F("PowerType");
    public static readonly SpellField ManaCost = F("ManaCost");
    public static readonly SpellField ManaCostPerLevel = F("ManaCostPerLevel");
    public static readonly SpellField ManaPerSecond = F("ManaPerSecond");
    public static readonly SpellField PowerCostPct = F("PowerCostPct", "PowerCostPct", "ManaCostPct");
    public static readonly SpellField RuneCostID = F("RuneCostID");
    /// <summary>Cata SpellPower: mana cost in % of base mana (int; PowerCostPct is its float twin).</summary>
    public static readonly SpellField PowerCost = F("PowerCost");

    // scaling
    public static readonly SpellField ScalingClass = F("Class");
    public static readonly SpellField MinScalingLevel = F("MinScalingLevel");
    public static readonly SpellField MaxScalingLevel = F("MaxScalingLevel");

    // effects
    public static readonly SpellField Effect = E("Effect");
    public static readonly SpellField EffectAura = E("EffectAura");
    public static readonly SpellField EffectBasePoints = E("EffectBasePoints", "EffectBasePoints", "EffectBasePointsF");
    public static readonly SpellField EffectDieSides = E("EffectDieSides");
    public static readonly SpellField EffectRealPointsPerLevel = E("EffectRealPointsPerLevel");
    public static readonly SpellField EffectPointsPerResource = E("EffectPointsPerResource", "EffectPointsPerResource", "EffectPointsPerCombo");
    public static readonly SpellField EffectAmplitude = E("EffectAmplitude");
    public static readonly SpellField EffectAuraPeriod = E("EffectAuraPeriod");
    public static readonly SpellField EffectBonusCoefficient = E("EffectBonusCoefficient");
    public static readonly SpellField BonusCoefficientFromAP = E("BonusCoefficientFromAP");
    public static readonly SpellField EffectChainAmplitude = E("EffectChainAmplitude");
    public static readonly SpellField EffectChainTargets = E("EffectChainTargets");
    public static readonly SpellField EffectItemType = E("EffectItemType");
    public static readonly SpellField EffectMechanic = E("EffectMechanic");
    public static readonly SpellField EffectTriggerSpell = E("EffectTriggerSpell");
    public static readonly SpellField EffectAttributes = E("EffectAttributes");
    public static readonly SpellField EffectPosFacing = E("EffectPos_facing");
    public static readonly SpellField Coefficient = E("Coefficient");
    public static readonly SpellField Variance = E("Variance");
    public static readonly SpellField PvpMultiplier = E("PvpMultiplier");
    public static readonly SpellField ImplicitTarget = E("ImplicitTarget", 2,
        SpellColumnChoice.Named("ImplicitTargetA", "ImplicitTargetB"), "ImplicitTarget");
    public static readonly SpellField EffectMiscValue = E("EffectMiscValue", 2,
        SpellColumnChoice.Named("EffectMiscValue", "EffectMiscValueB"), "EffectMiscValue");
    public static readonly SpellField EffectRadiusIndex = E("EffectRadiusIndex", 2,
        SpellColumnChoice.Named("EffectRadiusIndex"), "EffectRadiusIndex");
    public static readonly SpellField EffectSpellClassMask = E("EffectSpellClassMask", 4,
        SpellColumnChoice.Named("EffectSpellClassMaskA", "EffectSpellClassMaskB", "EffectSpellClassMaskC"), "EffectSpellClassMask");
}
