namespace WDE.ClientData.Test;

/// <summary>Spell tables of a synthetic WotLK client (one Spell.dbc, effect arrays) and a synthetic Cata+ client
/// (split tables: foreign keys from Spell, SpellEffect rows, a Legion-style part table with difficulties).</summary>
internal static class SyntheticSpells
{
    private static Column I(string name, int count = 1) => new(name, ColumnType.Int, count);
    private static Column L(string name) => new(name, ColumnType.LocString);

    private static int[] A(params int[] values) => values;

    public static SyntheticClient Wotlk()
    {
        var client = new SyntheticClient("3.3.5.12340");
        client.Table("Spell", new[]
        {
            I("ID"), L("Name_lang"), L("NameSubtext_lang"), L("Description_lang"), L("AuraDescription_lang"),
            I("Attributes"), I("AttributesEx"), I("SchoolMask"), I("SpellClassSet"), I("SpellClassMask", 3),
            I("DurationIndex"), I("CastingTimeIndex"), I("StartRecoveryTime"), I("ProcChance"), I("CumulativeAura"),
            I("DescriptionVariablesID"),
            I("Effect", 3), I("EffectBasePoints", 3), I("EffectDieSides", 3), I("ImplicitTargetA", 3), I("ImplicitTargetB", 3),
            I("EffectMiscValue", 3), I("EffectMiscValueB", 3), I("EffectAura", 3), I("EffectAuraPeriod", 3),
            I("EffectTriggerSpell", 3), I("EffectSpellClassMaskA", 3)
        },
        new object[]
        {
            133, "Fireball", "Rank 1",
            "Hurls a fiery ball that causes $s1 Fire damage and an additional $o2 Fire damage over $d.",
            "$s2 Fire damage every $t2 seconds.",
            0x10000, 0, 4, 3, A(1, 0, 8), 1, 16, 1500, 101, 0, 0,
            A(2, 6, 0), A(13, 0, 0), A(9, 1, 0), A(6, 6, 0), A(0, 0, 0),
            A(0, 0, 0), A(0, 0, 0), A(0, 3, 0), A(0, 2000, 0), A(0, 0, 0), A(0, 0, 0)
        },
        new object[]
        {
            688, "Summon Imp", "Summon", "Summons an Imp under the command of the Warlock.", "",
            0x10000, 0x20001, 32, 5, A(0, 0, 0), 0, 7, 1500, 0, 0, 0,
            A(56, 0, 0), A(-1, 0, 0), A(1, 0, 0), A(32, 0, 0), A(0, 0, 0),
            A(416, 0, 0), A(0, 0, 0), A(0, 0, 0), A(0, 0, 0), A(0, 0, 0), A(0, 0, 0)
        },
        new object[]
        {
            139, "Renew", "Rank 1", "Heals the target for $<total> over $d.", "Healing $s1 damage every $t1 seconds.",
            0, 0, 2, 6, A(0, 0, 0), 2, 0, 1500, 0, 0, 1,
            A(6, 0, 0), A(8, 0, 0), A(1, 0, 0), A(21, 0, 0), A(0, 0, 0),
            A(0, 0, 0), A(0, 0, 0), A(8, 0, 0), A(3000, 0, 0), A(0, 0, 0), A(0, 0, 0)
        },
        new object[]
        {
            774, "Rejuvenation", "", "Heals for $<heal> over $d.$?a157642[ Extra.][]", "",
            0, 0, 8, 7, A(0, 0, 0), 2, 0, 1500, 0, 0, 2,
            A(6, 0, 0), A(7, 0, 0), A(1, 0, 0), A(21, 0, 0), A(0, 0, 0),
            A(0, 0, 0), A(0, 0, 0), A(8, 0, 0), A(3000, 0, 0), A(0, 0, 0), A(0, 0, 0)
        },
        new object[]
        {
            // triggers Fireball, modifies the family's spells with flag 0x1 (Fireball)
            200, "Fireball Trigger", "", "Lasts as long as Fireball: $133d.", "",
            0, 0, 4, 3, A(0, 0, 0), 0, 0, 0, 0, 0, 0,
            A(64, 0, 0), A(0, 0, 0), A(0, 0, 0), A(1, 0, 0), A(0, 0, 0),
            A(0, 0, 0), A(0, 0, 0), A(0, 0, 0), A(0, 0, 0), A(133, 0, 0), A(1, 0, 0)
        });
        client.Table("SpellDuration", new[] { I("ID"), I("Duration"), I("DurationPerLevel"), I("MaxDuration") },
            new object[] { 1, 4000, 0, 4000 },
            new object[] { 2, 15000, 0, 15000 });
        client.Table("SpellDescriptionVariables", new[] { I("ID"), new Column("Variables", ColumnType.String) },
            new object[] { 1, "$total=${$m1*5}" },
            // a talent condition inside a value: the base branch (no talent) counts
            new object[] { 2, "$mult=$?s99999[${1.1}][${1}]\n$heal=${$m1*5*$<mult>}" });
        return client;
    }

    public static SyntheticClient Cata()
    {
        var client = new SyntheticClient("4.3.4.15595");
        client.Table("Spell", new[]
        {
            I("ID"), L("Name_lang"), L("NameSubtext_lang"), L("Description_lang"), L("AuraDescription_lang"),
            I("Attributes"), I("AttributesEx"), I("SchoolMask"), I("DurationIndex"),
            new Column("AuraOptionsID", ColumnType.Int, 1, "SpellAuraOptions")
        },
        new object[] { 133, "Fireball", "", "Hurls a fiery ball that causes $s1 Fire damage.", "", 0x10000, 0x40, 4, 0, 7 },
        new object[] { 300, "No Options", "", "", "", 0, 0, 1, 0, 0 });
        client.Table("SpellAuraOptions", new[] { I("ID"), I("CumulativeAura"), I("ProcChance") },
            new object[] { 7, 3, 101 });
        client.Table("SpellEffect", new[]
        {
            I("ID"), I("Effect"), I("EffectBasePoints"), I("EffectDieSides"), I("ImplicitTarget", 2), I("EffectMiscValue", 2),
            I("EffectAuraPeriod"), I("EffectTriggerSpell"), I("SpellID"), I("EffectIndex")
        },
            // file order: effect 1 before effect 0
            new object[] { 11, 6, 0, 1, A(6, 15), A(0, 7), 2000, 0, 133, 1 },
            new object[] { 10, 2, 13, 9, A(6, 0), A(0, 0), 0, 0, 133, 0 });
        // Legion-style part table: rows by SpellID, one per difficulty
        client.Table("SpellCooldowns", new[] { I("ID"), I("SpellID"), I("DifficultyID"), I("RecoveryTime") },
            new object[] { 1, 133, 1, 8000 },
            new object[] { 2, 133, 0, 5000 });
        return client;
    }
}
