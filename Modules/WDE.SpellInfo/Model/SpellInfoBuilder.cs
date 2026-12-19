using System;
using System.Collections.Generic;
using System.Globalization;
using WDE.ClientData;
using WDE.ClientData.Spells;
using WDE.Common.Parameters;
using WDE.Common.Services;

namespace WDE.SpellInfo.Model;

/// <summary>
/// Builds the spell info document from <see cref="SpellSchema"/> - one code path for every build: a line is shown
/// when the build has the field and the spell has a value for it. Names come from the editor's parameters
/// (core-specific enum / flag names), the linked spells' names from the client data.
/// </summary>
internal sealed class SpellInfoBuilder
{
    private readonly SpellSchema schema;
    private readonly IParameterFactory parameters;
    private readonly int id;
    private List<SpellInfoLine> lines = new();
    private readonly List<SpellInfoSection> sections = new();
    private string sectionTitle = "";

    private SpellInfoBuilder(SpellSchema schema, IParameterFactory parameters, int id)
    {
        this.schema = schema;
        this.parameters = parameters;
        this.id = id;
    }

    public static SpellInfoDocument? Build(SpellSchema schema, IParameterFactory parameters, int id)
    {
        if (!schema.Exists(id))
            return null;
        return new SpellInfoBuilder(schema, parameters, id).Build();
    }

    private SpellInfoDocument Build()
    {
        Section("General");
        Long("Spell family", SpellFields.SpellClassSet, "SpellFamilyNameParameter");
        ClassMask("Family flags", SpellFields.SpellClassMask);
        Long("School", SpellFields.SchoolMask, "SpellSchoolMaskParameter");
        Long("Damage class", SpellFields.DefenseType, "SpellDamageClassParameter");
        Long("Prevention", SpellFields.PreventionType, "SpellPreventionTypeParameter");
        Long("Category", SpellFields.Category, "SpellCategoryParameter");
        Long("Start recovery category", SpellFields.StartRecoveryCategory, "SpellCategoryParameter");
        Long("Dispel", SpellFields.DispelType, "SpellDispelParameter");
        Long("Mechanic", SpellFields.Mechanic, "SpellMechanicParameter");
        SpellLink("Modal next spell", SpellFields.ModalNextSpell);
        Long("Icon", SpellFields.SpellIconID);
        Long("Visual", SpellFields.SpellVisualID);
        Long("Description variables", SpellFields.DescriptionVariablesID);
        Long("Content tuning", SpellFields.ContentTuningID);
        Flush();

        Section("Attributes");
        Attributes();
        Flush();

        Section("Targets");
        Long("Target flags", SpellFields.Targets, null, v => Hex(v) + Join(((SpellTargetFlags)v).ToString()));
        Long("Target creature type", SpellFields.TargetCreatureType, "CreatureTypeMaskParameter");
        Long("Max targets", SpellFields.MaxTargets);
        Long("Max target level", SpellFields.MaxTargetLevel);
        Double("Cone", SpellFields.ConeDegrees, "°");
        Double("Width", SpellFields.Width, " yd");
        Long("Facing", SpellFields.FacingCasterFlags, "FacingCasterFlagsParameter");
        Long("Stances", SpellFields.ShapeshiftMask, "ShapeshiftFormMaskParameter");
        Long("Stances (excluded)", SpellFields.ShapeshiftExclude, "ShapeshiftFormMaskParameter");
        Long("Required area group", SpellFields.RequiredAreasID, "AreaGroupParameter", link: SpellInfoLinkKind.AreaGroup);
        Long("Spell focus", SpellFields.RequiresSpellFocus, "SpellFocusObjectParameter");
        Long("Min faction", SpellFields.MinFactionID, "FactionParameter", link: SpellInfoLinkKind.Faction);
        Long("Min reputation", SpellFields.MinReputation);
        Long("Required aura vision", SpellFields.RequiredAuraVision);
        Flush();

        Section("Aura restrictions");
        Long("Caster aura state", SpellFields.CasterAuraState, "AuraStateTypeParameter");
        Long("Target aura state", SpellFields.TargetAuraState, "AuraStateTypeParameter");
        Long("Caster aura state (excluded)", SpellFields.ExcludeCasterAuraState, "AuraStateTypeParameter");
        Long("Target aura state (excluded)", SpellFields.ExcludeTargetAuraState, "AuraStateTypeParameter");
        SpellLink("Caster aura spell", SpellFields.CasterAuraSpell);
        SpellLink("Target aura spell", SpellFields.TargetAuraSpell);
        SpellLink("Caster aura spell (excluded)", SpellFields.ExcludeCasterAuraSpell);
        SpellLink("Target aura spell (excluded)", SpellFields.ExcludeTargetAuraSpell);
        Long("Caster aura type", SpellFields.CasterAuraType, "AuraTypeParameter");
        Long("Target aura type", SpellFields.TargetAuraType, "AuraTypeParameter");
        Long("Caster aura type (excluded)", SpellFields.ExcludeCasterAuraType, "AuraTypeParameter");
        Long("Target aura type (excluded)", SpellFields.ExcludeTargetAuraType, "AuraTypeParameter");
        Flush();

        Section("Requirements");
        Long("Base level", SpellFields.BaseLevel);
        Long("Spell level", SpellFields.SpellLevel);
        Long("Max level", SpellFields.MaxLevel);
        Long("Max passive aura level", SpellFields.MaxPassiveAuraLevel);
        Long("Equipped item class", SpellFields.EquippedItemClass, "ItemClassParameter", skip: -1);
        Long("Equipped item subclass mask", SpellFields.EquippedItemSubclass, null, Hex, skip: -1);
        Long("Equipped item inventory types", SpellFields.EquippedItemInvTypes, null, Hex, skip: -1);
        Reagents();
        for (int i = 0; i < SpellFields.Totem.Count; ++i)
            Long("Totem", SpellFields.Totem, "ItemParameter", element: i, link: SpellInfoLinkKind.Item);
        for (int i = 0; i < SpellFields.RequiredTotemCategoryID.Count; ++i)
            Long("Totem category", SpellFields.RequiredTotemCategoryID, element: i);
        Flush();

        Section("Timing");
        CastTime();
        Duration();
        Range();
        Double("Speed", SpellFields.Speed, " yd/s");
        Double("Launch delay", SpellFields.LaunchDelay, " s");
        Long("Cooldown", SpellFields.RecoveryTime, null, Ms);
        Long("Category cooldown", SpellFields.CategoryRecoveryTime, null, Ms);
        Long("Global cooldown", SpellFields.StartRecoveryTime, null, Ms);
        Charges();
        Flush();

        Section("Power");
        Power();
        Flush();

        Section("Interrupts");
        Long("Interrupt flags", SpellFields.InterruptFlags, "SpellInterruptFlagParameter");
        Long("Aura interrupt flags", SpellFields.AuraInterruptFlags, "SpellAuraInterruptFlagParameter");
        Long("Aura interrupt flags 2", SpellFields.AuraInterruptFlags, null, Hex, element: 1);
        Long("Channel interrupt flags", SpellFields.ChannelInterruptFlags, "SpellChannelInterruptFlagParameter");
        Long("Channel interrupt flags 2", SpellFields.ChannelInterruptFlags, null, Hex, element: 1);
        Flush();

        Section("Aura");
        Long("Stack", SpellFields.CumulativeAura);
        Long("Proc flags", SpellFields.ProcTypeMask, "SpellProcFlagParameter");
        Long("Proc flags 2", SpellFields.ProcTypeMask, null, Hex, element: 1);
        Long("Proc chance", SpellFields.ProcChance, null, v => v + "%");
        Long("Proc charges", SpellFields.ProcCharges);
        Long("Proc cooldown", SpellFields.ProcCategoryRecovery, null, Ms);
        ProcsPerMinute();
        Flush();

        var effects = new List<SpellInfoEffect>();
        foreach (var effect in schema.Effects(id))
            effects.Add(Effect(effect, 0));
        effects.Sort((a, b) => a.Index.CompareTo(b.Index));

        List<SpellInfoEffect>? difficultyEffects = null;
        Span<long> difficulties = stackalloc long[32];
        int difficultyCount = schema.EffectDifficulties(id, difficulties);
        // the base effects are of the lowest difficulty the spell has; the others are listed apart
        for (int d = 1; d < difficultyCount; ++d)
        {
            foreach (var effect in schema.Effects(id, difficulties[d]))
                (difficultyEffects ??= new()).Add(Effect(effect, difficulties[d]));
        }

        return new SpellInfoDocument
        {
            Id = id,
            Name = schema.GetName(id),
            Subtext = Text(SpellFields.NameSubtext),
            Description = Text(SpellFields.Description),
            AuraDescription = Text(SpellFields.AuraDescription),
            DescriptionText = Rendered(Text(SpellFields.Description)),
            AuraDescriptionText = Rendered(Text(SpellFields.AuraDescription)),
            Sections = sections,
            Effects = effects,
            DifficultyEffects = difficultyEffects
        };
    }

    // ---- effects -------------------------------------------------------------------------------------------

    private SpellInfoEffect Effect(in SpellSchema.SpellEffect effect, long difficulty)
    {
        lines = new List<SpellInfoLine>();
        var type = effect.GetLong(SpellFields.Effect);
        var aura = effect.GetLong(SpellFields.EffectAura);

        var basePoints = effect.GetDouble(SpellFields.EffectBasePoints);
        var dieSides = effect.GetLong(SpellFields.EffectDieSides);
        var pointsText = Number(basePoints) + (dieSides > 1 ? $" (+1..{dieSides})" : "");
        Add("Base points", pointsText);
        EffectDouble(effect, "Points per level", SpellFields.EffectRealPointsPerLevel);
        EffectDouble(effect, "Points per resource", SpellFields.EffectPointsPerResource);
        EffectDouble(effect, "Coefficient", SpellFields.Coefficient);
        EffectDouble(effect, "Variance", SpellFields.Variance);
        EffectDouble(effect, "Spell power coefficient", SpellFields.EffectBonusCoefficient);
        EffectDouble(effect, "Attack power coefficient", SpellFields.BonusCoefficientFromAP);
        EffectDouble(effect, "PvP multiplier", SpellFields.PvpMultiplier, skipValue: 1);

        for (int t = 0; t < SpellFields.ImplicitTarget.Count; ++t)
        {
            var target = effect.GetLong(SpellFields.ImplicitTarget, t);
            if (target != 0)
                Add(t == 0 ? "Target A" : "Target B", Enum("SpellTargetTypeParameter", target, v => ((SpellTarget)v).ToString()));
        }

        var miscLink = MiscValueLink(type, aura);
        for (int m = 0; m < SpellFields.EffectMiscValue.Count; ++m)
        {
            var misc = effect.GetLong(SpellFields.EffectMiscValue, m);
            if (misc == 0)
                continue;
            var label = m == 0 ? "Misc value" : "Misc value B";
            if (m == 0 && miscLink is { } kind)
                Add(label, LinkText(kind, misc), new SpellInfoLink { Kind = kind, Id = misc });
            else
                Add(label, misc.ToString(CultureInfo.InvariantCulture));
        }

        for (int r = 0; r < SpellFields.EffectRadiusIndex.Count; ++r)
        {
            var radius = effect.GetLong(SpellFields.EffectRadiusIndex, r);
            if (radius != 0)
                Add(r == 0 ? "Radius" : "Radius (max)", RadiusText(radius));
        }

        var period = effect.Has(SpellFields.EffectAuraPeriod) ? effect.GetLong(SpellFields.EffectAuraPeriod) : effect.GetLong(SpellFields.EffectAmplitude);
        if (period != 0 && aura != 0)
            Add("Period", Ms(period));
        EffectDouble(effect, "Amplitude", SpellFields.EffectAmplitude, skipValue: 0, onlyIf: aura == 0 || effect.Has(SpellFields.EffectAuraPeriod));

        var trigger = effect.GetLong(SpellFields.EffectTriggerSpell);
        if (trigger != 0)
            Add("Trigger spell", SpellText(trigger), new SpellInfoLink { Kind = SpellInfoLinkKind.Spell, Id = trigger });
        var chain = effect.GetLong(SpellFields.EffectChainTargets);
        if (chain != 0)
            Add("Chain targets", chain.ToString(CultureInfo.InvariantCulture));
        EffectDouble(effect, "Chain amplitude", SpellFields.EffectChainAmplitude, skipValue: 1);
        var item = effect.GetLong(SpellFields.EffectItemType);
        if (item != 0)
        {
            // an item for item creating effects, a spell family mask for the others (pre-Cata)
            if (type is 24 or 34 or 66 or 157)
                Add("Item", LinkText(SpellInfoLinkKind.Item, item), new SpellInfoLink { Kind = SpellInfoLinkKind.Item, Id = item });
            else
                Add("Item type", Hex(item));
        }
        var mechanic = effect.GetLong(SpellFields.EffectMechanic);
        if (mechanic != 0)
            Add("Mechanic", Enum("SpellMechanicParameter", mechanic));
        var classMask = new uint[SpellFields.EffectSpellClassMask.Count];
        bool anyMask = false;
        for (int c = 0; c < classMask.Length; ++c)
            anyMask |= (classMask[c] = (uint)effect.GetLong(SpellFields.EffectSpellClassMask, c)) != 0;
        if (anyMask)
            Add("Affects family flags", string.Join(" ", Array.ConvertAll(classMask, m => "0x" + m.ToString("X8"))));
        var attributes = effect.GetLong(SpellFields.EffectAttributes);
        if (attributes != 0)
            Add("Effect attributes", Hex(attributes));
        EffectDouble(effect, "Facing", SpellFields.EffectPosFacing);

        return new SpellInfoEffect
        {
            Index = effect.Index,
            Difficulty = difficulty,
            Effect = Enum("SpellEffectTypeParameter", type, v => ((SpellEffectType)v).ToString()),
            Aura = aura == 0 ? null : Enum("AuraTypeParameter", aura, v => ((SpellAuraType)v).ToString()),
            Lines = lines
        };
    }

    private static SpellInfoLinkKind? MiscValueLink(long effect, long aura) => SpellNames.MiscValueLink(effect, aura);

    private void EffectDouble(in SpellSchema.SpellEffect effect, string label, SpellField field, double skipValue = 0, bool onlyIf = true)
    {
        if (!onlyIf || !effect.Has(field))
            return;
        var value = effect.GetDouble(field);
        if (value != skipValue && value != 0)
            Add(label, Number(value));
    }

    // ---- spell sections ------------------------------------------------------------------------------------

    private void Attributes()
    {
        for (int i = 0; i < SpellFields.Attributes.Count; ++i)
        {
            if (!schema.Has(SpellFields.Attributes, i))
                continue;
            var value = (uint)schema.GetLong(id, SpellFields.Attributes, i);
            if (value == 0)
                continue;
            Add("Attributes" + i, Hex(value) + Join(AttributeNames(i, value)));
        }
    }

    private static string AttributeNames(int index, uint value) => SpellNames.AttributeNames(index, value);

    private void Reagents()
    {
        for (int i = 0; i < SpellFields.Reagent.Count; ++i)
        {
            if (!schema.Has(SpellFields.Reagent, i))
                break;
            var item = schema.GetLong(id, SpellFields.Reagent, i);
            if (item <= 0)
                continue;
            var count = schema.GetLong(id, SpellFields.ReagentCount, i);
            Add("Reagent", $"{count} x {LinkText(SpellInfoLinkKind.Item, item)}", new SpellInfoLink { Kind = SpellInfoLinkKind.Item, Id = item });
        }
    }

    private void CastTime()
    {
        var index = schema.GetLong(id, SpellFields.CastingTimeIndex);
        if (index == 0 || !TryRow("SpellCastTimes", index, out var row))
            return;
        var baseTime = row.Table.TryGetColumn("Base", out var b) ? row.GetLong(b) : 0;
        var text = Ms(baseTime);
        if (row.Table.TryGetColumn("PerLevel", out var perLevel) && row.GetLong(perLevel) != 0)
            text += $", {row.GetLong(perLevel)} ms per level";
        if (row.Table.TryGetColumn("Minimum", out var min) && row.GetLong(min) != 0 && row.GetLong(min) != baseTime)
            text += $", min {Ms(row.GetLong(min))}";
        Add("Cast time", text + $" (index {index})");
    }

    private void Duration()
    {
        var index = schema.GetLong(id, SpellFields.DurationIndex);
        if (index == 0 || !TryRow("SpellDuration", index, out var row))
            return;
        var duration = row.Table.TryGetColumn("Duration", out var d) ? row.GetLong(d) : 0;
        var text = duration < 0 ? "infinite" : Ms(duration);
        if (row.Table.TryGetColumn("DurationPerLevel", out var perLevel) && row.GetLong(perLevel) != 0)
            text += $", {row.GetLong(perLevel)} ms per level";
        if (row.Table.TryGetColumn("MaxDuration", out var max) && row.GetLong(max) != 0 && row.GetLong(max) != duration)
            text += $", max {(row.GetLong(max) < 0 ? "infinite" : Ms(row.GetLong(max)))}";
        Add("Duration", text + $" (index {index})");
    }

    private void Range()
    {
        var index = schema.GetLong(id, SpellFields.RangeIndex);
        if (!TryRow("SpellRange", index, out var row))
            return;
        var table = row.Table;
        string text;
        if (table.TryGetColumn("RangeMin", out var min) && table.TryGetColumn("RangeMax", out var max))
        {
            text = $"{Number(row.GetFloat(min, 0))} - {Number(row.GetFloat(max, 0))} yd";
            if (max.ArrayLength > 1 && row.GetFloat(max, 1) != row.GetFloat(max, 0))
                text += $" (friendly {Number(row.GetFloat(min, 1))} - {Number(row.GetFloat(max, 1))} yd)";
        }
        else
            text = "";
        if (table.TryGetColumn("DisplayName_lang", out var name) && row.GetString(name) is { Length: > 0 } displayName)
            text += $" {displayName}";
        Add("Range", text.Trim() + $" (index {index})");
    }

    private void Charges()
    {
        var category = schema.GetLong(id, SpellFields.ChargeCategory);
        if (category == 0 || !TryRow("SpellCategory", category, out var row))
            return;
        var table = row.Table;
        var charges = table.TryGetColumn("MaxCharges", out var c) ? row.GetLong(c) : 0;
        var recovery = table.TryGetColumn("ChargeRecoveryTime", out var r) ? row.GetLong(r) : 0;
        var name = table.TryGetColumn("Name_lang", out var n) ? row.GetString(n) : "";
        Add("Charges", $"{charges}, recharge {Ms(recovery)} (category {category}{(name.Length > 0 ? " " + name : "")})");
    }

    private void Power()
    {
        bool any = false;
        foreach (var power in schema.Powers(id))
        {
            any = true;
            var table = power.Table;
            long L(string column) => table.TryGetColumn(column, out var col) ? power.GetLong(col) : 0;
            double F(string column) => table.TryGetColumn(column, out var col) ? (col.Type == ClientColumnType.Float ? power.GetFloat(col) : power.GetLong(col)) : 0;
            var text = $"{Enum("PowerTypeParameter", L("PowerType"))}: {L("ManaCost")}";
            if (F("PowerCostPct") != 0)
                text += $", {Number(F("PowerCostPct"))}% of base";
            if (F("PowerCostMaxPct") != 0)
                text += $", up to {Number(F("PowerCostMaxPct"))}%";
            if (L("ManaCostPerLevel") != 0)
                text += $", {L("ManaCostPerLevel")} per level";
            if (L("ManaPerSecond") != 0)
                text += $", {L("ManaPerSecond")} per second";
            if (F("PowerPctPerSecond") != 0)
                text += $", {Number(F("PowerPctPerSecond"))}% per second";
            if (L("OptionalCost") != 0)
                text += $", optional {L("OptionalCost")}";
            var aura = L("RequiredAuraSpellID");
            Add("Power", text, aura != 0 ? new SpellInfoLink { Kind = SpellInfoLinkKind.Spell, Id = aura } : null);
            if (aura != 0)
                Add("Power (only with aura)", SpellText(aura), new SpellInfoLink { Kind = SpellInfoLinkKind.Spell, Id = aura });
        }
        if (any)
            return;

        if (!schema.Has(SpellFields.PowerType))
            return;
        var type = schema.GetLong(id, SpellFields.PowerType);
        var cost = schema.GetLong(id, SpellFields.ManaCost);
        var pct = schema.GetDouble(id, SpellFields.PowerCostPct);
        if (pct == 0)
            pct = schema.GetLong(id, SpellFields.PowerCost);
        var perLevel = schema.GetLong(id, SpellFields.ManaCostPerLevel);
        var perSecond = schema.GetLong(id, SpellFields.ManaPerSecond);
        if (cost == 0 && pct == 0 && perSecond == 0)
            return;
        var single = $"{Enum("PowerTypeParameter", type)}: {cost}";
        if (pct != 0)
            single += $", {Number(pct)}% of base";
        if (perLevel != 0)
            single += $", {perLevel} per level";
        if (perSecond != 0)
            single += $", {perSecond} per second";
        Add("Power", single);
    }

    private void ProcsPerMinute()
    {
        var ppm = schema.GetLong(id, SpellFields.SpellProcsPerMinuteID);
        if (ppm == 0 || !TryRow("SpellProcsPerMinute", ppm, out var row))
            return;
        var rate = row.Table.TryGetColumn("BaseProcRate", out var r) ? row.GetFloat(r) : 0;
        Add("Procs per minute", $"{Number(rate)} (id {ppm})");
    }

    private string RadiusText(long index)
    {
        if (!TryRow("SpellRadius", index, out var row))
            return $"index {index}";
        var radius = row.Table.TryGetColumn("Radius", out var r) ? row.GetFloat(r) : 0;
        var text = $"{Number(radius)} yd";
        if (row.Table.TryGetColumn("RadiusMax", out var max) && row.GetFloat(max) != 0 && row.GetFloat(max) != radius)
            text += $" (max {Number(row.GetFloat(max))} yd)";
        return text + $" (index {index})";
    }

    private void ClassMask(string label, SpellField field)
    {
        var masks = new List<string>();
        bool any = false;
        for (int i = 0; i < field.Count; ++i)
        {
            if (!schema.Has(field, i))
                break;
            var mask = (uint)schema.GetLong(id, field, i);
            any |= mask != 0;
            masks.Add("0x" + mask.ToString("X8"));
        }
        if (any)
            Add(label, string.Join(" ", masks));
    }

    // ---- helpers -------------------------------------------------------------------------------------------

    private bool TryRow(string table, long rowId, out ClientRow row)
    {
        row = default;
        var t = schema.Database[table];
        return t != null && rowId is > int.MinValue and < int.MaxValue && t.TryGetRow((int)rowId, out row);
    }

    private void Section(string title)
    {
        sectionTitle = title;
        lines = new List<SpellInfoLine>();
    }

    /// <summary>Ends the section; an empty one (nothing the spell uses) is left out.</summary>
    private void Flush()
    {
        if (lines.Count > 0)
            sections.Add(new SpellInfoSection { Title = sectionTitle, Lines = lines });
    }

    private void Add(string label, string value, SpellInfoLink? link = null) => lines.Add(new SpellInfoLine { Label = label, Value = value, Link = link });

    private void Long(string label, SpellField field, string? parameter = null, Func<long, string>? format = null,
        int element = 0, SpellInfoLinkKind? link = null, long skip = 0)
    {
        if (!schema.TryGetLong(id, field, element, out var value) || value == 0 || value == skip)
            return;
        string text = format != null ? format(value) : parameter != null ? Enum(parameter, value) : value.ToString(CultureInfo.InvariantCulture);
        Add(label, text, link is { } kind ? new SpellInfoLink { Kind = kind, Id = value } : null);
    }

    private void Double(string label, SpellField field, string unit)
    {
        if (!schema.Has(field))
            return;
        var value = schema.GetDouble(id, field);
        if (value != 0)
            Add(label, Number(value) + unit);
    }

    private void SpellLink(string label, SpellField field)
    {
        if (!schema.TryGetLong(id, field, 0, out var spell) || spell == 0)
            return;
        Add(label, SpellText(spell), new SpellInfoLink { Kind = SpellInfoLinkKind.Spell, Id = spell });
    }

    private string? Rendered(string? text)
    {
        if (text == null)
            return null;
        var rendered = new SpellDescriptionRenderer(schema).Render(id, text);
        return rendered == text ? null : rendered;
    }

    private string? Text(SpellField field)
    {
        var text = schema.GetString(id, field);
        return text.Length == 0 ? null : text;
    }

    private string SpellText(long spell)
    {
        var name = spell is > 0 and < int.MaxValue ? schema.GetName((int)spell) : "";
        return name.Length > 0 ? $"{spell} {name}" : spell.ToString(CultureInfo.InvariantCulture);
    }

    private string LinkText(SpellInfoLinkKind kind, long value) => kind switch
    {
        SpellInfoLinkKind.Spell => SpellText(value),
        SpellInfoLinkKind.Item => Enum("ItemParameter", value),
        SpellInfoLinkKind.Creature => Enum("CreatureParameter", value),
        SpellInfoLinkKind.GameObject => Enum("GameobjectParameter", value),
        SpellInfoLinkKind.Quest => Enum("QuestParameter", value),
        SpellInfoLinkKind.Faction => Enum("FactionParameter", value),
        SpellInfoLinkKind.Skill => Enum("SkillParameter", value),
        SpellInfoLinkKind.AreaGroup => Enum("AreaGroupParameter", value),
        _ => value.ToString(CultureInfo.InvariantCulture)
    };

    /// <summary>"value (name)" by a parameter of the editor, the fallback when it isn't registered.</summary>
    private string Enum(string parameter, long value, Func<long, string>? fallback = null)
    {
        string? name = null;
        if (parameters.IsRegisteredLong(parameter))
        {
            var text = parameters.Factory(parameter).ToString(value);
            if (!string.IsNullOrEmpty(text) && text != value.ToString(CultureInfo.InvariantCulture))
                name = text;
        }
        if (name == null && fallback != null)
        {
            var text = fallback(value);
            if (text != value.ToString(CultureInfo.InvariantCulture))
                name = text;
        }
        if (name == null)
            return value.ToString(CultureInfo.InvariantCulture);
        // database parameters already name the id ("Imp (416)")
        return name.Contains(value.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal) ? name : $"{value} ({name})";
    }

    private static string Join(string names) => names.Length == 0 || char.IsDigit(names[0]) || names[0] == '-' ? "" : $" ({names})";
    private static string Hex(long value) => "0x" + ((ulong)value & 0xFFFFFFFF).ToString("X8");
    private static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
    private static string Ms(long ms) => ms % 1000 == 0 ? $"{ms / 1000} s" : $"{Number(ms / 1000.0)} s";
}
