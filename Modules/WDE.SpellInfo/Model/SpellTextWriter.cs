using System;
using System.Collections.Generic;
using System.Globalization;
using WDE.ClientData;
using WDE.ClientData.Spells;
using WDE.Common.Parameters;
using WDE.Common.Services;
using static WDE.SpellInfo.Model.SpellNames;

namespace WDE.SpellInfo.Model;

/// <summary>
/// The spell info page text, laid out like SpellWork's spell info (same lines, separators and styles), from the
/// build-independent <see cref="SpellSchema"/>: a line whose field the build doesn't have is left out.
/// </summary>
internal sealed class SpellTextWriter
{
    private const string Separator = "=================================================";

    private readonly SpellSchema schema;
    private readonly SpellNames names;
    private readonly SpellTextBuilder rtb = new();
    private readonly SpellDescriptionRenderer descriptions;
    private readonly int id;

    private SpellTextWriter(SpellSchema schema, IParameterFactory parameters, int id)
    {
        this.schema = schema;
        names = new SpellNames(schema, parameters);
        descriptions = new SpellDescriptionRenderer(schema);
        this.id = id;
    }

    public static SpellText? Write(SpellSchema schema, IParameterFactory parameters, int id)
    {
        if (!schema.Exists(id))
            return null;
        var writer = new SpellTextWriter(schema, parameters, id);
        writer.Write();
        return writer.rtb.Result;
    }

    private long L(SpellField field, int element = 0) => schema.GetLong(id, field, element);
    private bool Has(SpellField field, int element = 0) => schema.Has(field, element);
    private static string I(long value) => value.ToString(CultureInfo.InvariantCulture);

    private void Write()
    {
        var name = schema.GetName(id);
        var subtext = schema.GetString(id, SpellFields.NameSubtext);
        var description = schema.GetString(id, SpellFields.Description);
        var tooltip = schema.GetString(id, SpellFields.AuraDescription);

        rtb.SetBold();
        rtb.AppendLine($"ID - {id} {name}{(subtext.Length > 0 ? $" ({subtext})" : "")}");
        rtb.SetDefaultStyle();
        rtb.AppendLine(Separator);

        rtb.AppendLine(description);
        Rendered(id, description, "");
        if (tooltip.Length > 0)
        {
            rtb.AppendLine($"ToolTip: {tooltip}");
            Rendered(id, tooltip, "ToolTip: ");
        }
        var variables = L(SpellFields.DescriptionVariablesID);
        if (variables != 0 && names.TryRow("SpellDescriptionVariables", variables, out var variablesRow))
        {
            rtb.AppendLine("Description variables:");
            rtb.AppendLine(String(variablesRow, "Variables"));
        }
        var modalNext = L(SpellFields.ModalNextSpell);
        if (modalNext != 0)
        {
            rtb.Append("Modal Next Spell: ");
            rtb.AppendSpell((int)modalNext, I(modalNext));
            rtb.AppendLine();
        }
        if (description.Length > 0 && tooltip.Length > 0 && modalNext != 0)
            rtb.AppendLine(Separator);

        // triggered by
        var triggeredBy = schema.Reverse.TriggeredBy(id);
        if (triggeredBy.Length > 0)
        {
            rtb.Style = SpellTextStyle.BlueBold;
            foreach (var trigger in triggeredBy)
            {
                rtb.Append("Triggered by spell: ");
                rtb.AppendSpell(trigger, $"({trigger}) {SpellNameOrNotFound(trigger)}");
                rtb.AppendLine();
            }
            rtb.SetDefaultStyle();
            rtb.AppendLine(Separator);
        }

        rtb.AppendLine($"Category = {L(SpellFields.Category)}, {IconName(SpellFields.SpellIconID)} = {L(SpellFields.SpellIconID)}, " +
                       $"{IconName(SpellFields.ActiveIconID)} = {L(SpellFields.ActiveIconID)}, SpellVisualID = {L(SpellFields.SpellVisualID)}");

        var family = L(SpellFields.SpellClassSet);
        Span<uint> classMask = stackalloc uint[4];
        for (int i = 0; i < 4; ++i)
            classMask[i] = (uint)L(SpellFields.SpellClassMask, i);
        rtb.AppendLine($"Family {names.NameOrValue("SpellFamilyNameParameter", family)} ({family}), flag [0] 0x{classMask[0]:X8} [1] 0x{classMask[1]:X8} [2] 0x{classMask[2]:X8} [3] 0x{classMask[3]:X8}");

        ModifiedBy(family, classMask);

        rtb.AppendLine();
        var school = L(SpellFields.SchoolMask);
        rtb.AppendLine($"SpellSchoolMask = {names.NameOrValue("SpellSchoolMaskParameter", school)} ({school})");
        var damageClass = L(SpellFields.DefenseType);
        rtb.AppendLine($"DamageClass = {damageClass} ({names.NameOrValue("SpellDamageClassParameter", damageClass)})");
        var prevention = L(SpellFields.PreventionType);
        rtb.AppendLine($"PreventionType = {prevention} ({names.NameOrValue("SpellPreventionTypeParameter", prevention)})");

        Attributes();

        var targets = L(SpellFields.Targets);
        if (targets != 0)
            rtb.AppendLine($"Targets Mask = {Hex(targets)} ({Flags(((SpellTargetFlags)targets).ToString())})");
        var creatureType = L(SpellFields.TargetCreatureType);
        if (creatureType != 0)
            rtb.AppendLine($"Creature Type Mask = {Hex(creatureType)} ({names.NameOrValue("CreatureTypeMaskParameter", creatureType)})");
        IfNotZero("MaxTargets: {0}", L(SpellFields.MaxTargets));
        IfNotZero("ConeDegrees: {0}", schema.GetDouble(id, SpellFields.ConeDegrees));
        IfNotZero("Width (line): {0}", schema.GetDouble(id, SpellFields.Width));
        var stances = L(SpellFields.ShapeshiftMask);
        if (stances != 0)
            rtb.AppendLine($"Stances: {names.NameOrValue("ShapeshiftFormMaskParameter", stances)}");
        var stancesNot = L(SpellFields.ShapeshiftExclude);
        if (stancesNot != 0)
            rtb.AppendLine($"Stances Not: {names.NameOrValue("ShapeshiftFormMaskParameter", stancesNot)}");

        Skill();
        Reagents();

        rtb.AppendLine($"Spell Level = {L(SpellFields.SpellLevel)}, base {L(SpellFields.BaseLevel)}, max {L(SpellFields.MaxLevel)}, max passive aura level {L(SpellFields.MaxPassiveAuraLevel)}");

        var itemClass = L(SpellFields.EquippedItemClass);
        if (itemClass is not (0 or -1))
        {
            rtb.AppendLine($"EquippedItemClass = {itemClass} ({names.NameOrValue("ItemClassParameter", itemClass)})");
            var subclass = L(SpellFields.EquippedItemSubclass);
            if (subclass != 0)
                rtb.AppendLine($"    SubClass mask {Hex(subclass)}");
            var invTypes = L(SpellFields.EquippedItemInvTypes);
            if (invTypes != 0)
                rtb.AppendLine($"    InventoryType mask = {Hex(invTypes)}");
        }

        rtb.AppendLine();
        rtb.AppendLine($"Category = {L(SpellFields.Category)}");
        var dispel = L(SpellFields.DispelType);
        rtb.AppendLine($"DispelType = {dispel} ({names.NameOrValue("SpellDispelParameter", dispel)})");
        var mechanic = L(SpellFields.Mechanic);
        rtb.AppendLine($"Mechanic = {mechanic} ({names.NameOrValue("SpellMechanicParameter", mechanic)})");

        Range();
        if (Has(SpellFields.Speed))
            IfNotZero("Speed {0}", schema.GetDouble(id, SpellFields.Speed), true);
        IfNotZero("Stackable up to {0}", L(SpellFields.CumulativeAura));
        CastTime();
        Cooldowns();
        Duration();
        Power();
        Interrupts();
        AuraRestrictions();
        AllowedAreas();
        IfNotZero("Requires Spell Focus {0}", L(SpellFields.RequiresSpellFocus));
        Procs();

        rtb.AppendLine(Separator);
        foreach (var effect in Sorted(schema.Effects(id)))
            Effect(effect, 0);
        Span<long> difficulties = stackalloc long[32];
        int difficultyCount = schema.EffectDifficulties(id, difficulties);
        for (int d = 1; d < difficultyCount; ++d)
            foreach (var effect in Sorted(schema.Effects(id, difficulties[d])))
                Effect(effect, difficulties[d]);

        Items();
    }

    /// <summary>The description with its $ tokens substituted (purple, below SpellWork's raw line), when it has any.</summary>
    private void Rendered(int spell, string text, string prefix)
    {
        if (text.IndexOf('$') < 0 && text.IndexOf('|') < 0)
            return;
        var rendered = descriptions.Render(spell, text);
        if (rendered == text)
            return;
        var previous = rtb.Style;
        rtb.Style = SpellTextStyle.Purple;
        rtb.AppendLine(prefix + rendered);
        rtb.Style = previous;
    }

    private static List<SpellSchema.SpellEffect> Sorted(SpellSchema.EffectList list)
    {
        var effects = new List<SpellSchema.SpellEffect>();
        foreach (var effect in list)
            effects.Add(effect);
        effects.Sort((a, b) => a.Index.CompareTo(b.Index));
        return effects;
    }

    /// <summary>SpellWork's label of the icon fields: file data ids on Legion+, icon ids before.</summary>
    private string IconName(SpellField field)
    {
        bool fileData = schema.TableOf(field) is { } table && schema.Database[table] is { } t &&
                        t.TryGetColumn(field == SpellFields.SpellIconID ? "SpellIconFileDataID" : "ActiveIconFileDataID", out _);
        return field == SpellFields.SpellIconID
            ? fileData ? "SpellIconFileDataID" : "SpellIconID"
            : fileData ? "ActiveIconFileDataID" : "ActiveIconID";
    }

    private string SpellNameOrNotFound(int spell) => names.SpellName(spell) is { Length: > 0 } n ? n : "Spell Not Found";

    private void IfNotZero(string format, double value, bool fixedPoint = false)
    {
        if (value != 0)
            rtb.AppendLine(string.Format(CultureInfo.InvariantCulture, format, fixedPoint ? F(value) : Number(value)));
    }

    private static string Flags(string names) => names.Length == 0 || char.IsDigit(names[0]) ? "" : names;

    // ---- sections ------------------------------------------------------------------------------------------

    private void ModifiedBy(long family, ReadOnlySpan<uint> classMask)
    {
        if (family == 0 || (classMask[0] | classMask[1] | classMask[2] | classMask[3]) == 0)
            return;
        foreach (var other in schema.Reverse.SpellsOfFamily((int)family))
        {
            foreach (var effect in schema.Effects(other))
            {
                bool hit = false;
                for (int i = 0; i < 4 && !hit; ++i)
                    hit = (effect.GetLong(SpellFields.EffectSpellClassMask, i) & classMask[i]) != 0;
                if (!hit)
                    continue;
                rtb.Style = SpellTextStyle.BlueBold;
                rtb.Append("Modified by ");
                rtb.AppendSpell(other, $"{names.SpellName(other)} ({other})");
                rtb.AppendLine();
                rtb.SetDefaultStyle();
            }
        }
    }

    private void Attributes()
    {
        bool any = false;
        for (int i = 0; i < SpellFields.Attributes.Count; ++i)
            any |= Has(SpellFields.Attributes, i) && L(SpellFields.Attributes, i) != 0;
        if (any)
            rtb.AppendLine(Separator);
        for (int i = 0; i < SpellFields.Attributes.Count; ++i)
        {
            if (!Has(SpellFields.Attributes, i))
                continue;
            var value = (uint)L(SpellFields.Attributes, i);
            if (value == 0)
                continue;
            var label = i == 0 ? "Attributes" : $"AttributesEx{i}";
            rtb.AppendLine($"{label}: 0x{value:X8} ({Flags(AttributeNames(i, value))})");
        }
        rtb.AppendLine(Separator);
    }

    private void Skill()
    {
        var abilities = schema.Database["SkillLineAbility"];
        if (abilities == null || !abilities.TryGetColumn("Spell", out var spellColumn))
            return;
        var rows = abilities.Index(spellColumn).Get(id);
        if (rows.Count == 0)
            return;
        var skill = rows[0];
        var skillLine = Long(skill, "SkillLine");
        var skillName = names.TryRow("SkillLine", skillLine, out var line) ? String(line, "DisplayName_lang") : "";
        rtb.AppendLine($"Skill (Id {skillLine}) \"{skillName}\"");
        rtb.Append($"    MinSkillLineRank {Long(skill, "MinSkillLineRank")}");
        var supercedes = skill.Table.TryGetColumn("SupercedesSpell", out _) ? Long(skill, "SupercedesSpell") : Long(skill, "SupercededBySpell");
        rtb.Append($", SupercedesSpell = {supercedes}, MinMaxValue ({Long(skill, "TrivialSkillLineRankLow")}, {Long(skill, "TrivialSkillLineRankHigh")})");
        // SpellWork leaves this line open (the next one runs into it); ended here
        rtb.AppendLine($", NumSkillups ({Long(skill, "NumSkillUps")})");
    }

    private void Reagents()
    {
        bool printedHeader = false;
        for (int i = 0; i < SpellFields.Reagent.Count && Has(SpellFields.Reagent, i); ++i)
        {
            var item = L(SpellFields.Reagent, i);
            var count = L(SpellFields.ReagentCount, i);
            if (item == 0 || count == 0)
                continue;
            if (!printedHeader)
            {
                rtb.AppendLine();
                rtb.Append("Reagents:");
                printedHeader = true;
            }
            rtb.Append($"  {item} x{count}");
        }
        if (printedHeader)
            rtb.AppendLine();
    }

    private void Range()
    {
        var index = L(SpellFields.RangeIndex);
        if (!Has(SpellFields.RangeIndex) || !names.TryRow("SpellRange", index, out var range))
            return;
        rtb.AppendLine($"SpellRange: (Id {index}) \"{String(range, "DisplayName_lang")}\":");
        rtb.AppendLine($"    MinRangeNegative = {Number(Double(range, "RangeMin", 0))}, MinRangePositive = {Number(Double(range, "RangeMin", 1))}");
        rtb.AppendLine($"    MaxRangeNegative = {Number(Double(range, "RangeMax", 0))}, MaxRangePositive = {Number(Double(range, "RangeMax", 1))}");
    }

    private void CastTime()
    {
        var index = L(SpellFields.CastingTimeIndex);
        if (index == 0 || !names.TryRow("SpellCastTimes", index, out var castTimes))
            return;
        var castTime = Long(castTimes, "Base");
        var minimum = Long(castTimes, "Minimum");
        if (castTime < minimum)
            castTime = minimum;
        rtb.AppendLine($"Cast Time: (ID {index}): {castTime}");
    }

    private void Cooldowns()
    {
        var recovery = L(SpellFields.RecoveryTime);
        var categoryRecovery = L(SpellFields.CategoryRecoveryTime);
        var startCategory = L(SpellFields.StartRecoveryCategory);
        var chargeCategory = L(SpellFields.ChargeCategory);
        if (recovery == 0 && categoryRecovery == 0 && startCategory == 0 && chargeCategory == 0)
            return;
        rtb.AppendLine($"RecoveryTime: {recovery} ms, CategoryRecoveryTime: {categoryRecovery} ms");
        rtb.AppendLine($"StartRecoveryCategory = {startCategory}, StartRecoveryTime = {F(L(SpellFields.StartRecoveryTime))} ms");
        if (Has(SpellFields.ChargeCategory))
        {
            double chargeRecovery = 0;
            long maxCharges = 0;
            if (chargeCategory != 0 && names.TryRow("SpellCategory", chargeCategory, out var category))
            {
                chargeRecovery = Double(category, "ChargeRecoveryTime");
                maxCharges = Long(category, "MaxCharges");
            }
            rtb.AppendLine($"ChargeCategory = {chargeCategory}, ChargeRecoveryTime = {F(chargeRecovery)} ms, MaxCharges = {maxCharges}");
        }
    }

    private void Duration()
    {
        var index = L(SpellFields.DurationIndex);
        if (index == 0 || !names.TryRow("SpellDuration", index, out var duration))
            return;
        rtb.AppendLine($"Duration {Long(duration, "Duration")}, {Long(duration, "MaxDuration")}");
    }

    private void Power()
    {
        var rows = schema.Powers(id);
        if (rows.Count > 0)
        {
            var sorted = new List<ClientRow>();
            foreach (var row in rows)
                sorted.Add(row);
            sorted.Sort((a, b) => Long(a, "OrderIndex").CompareTo(Long(b, "OrderIndex")));
            foreach (var power in sorted)
            {
                rtb.Append($"Power {names.NameOrValue("PowerTypeParameter", Long(power, "PowerType"))}");
                AppendIfNotZero(", Base {0}", Long(power, "ManaCost"));
                AppendIfNotZero(", {0}%", Double(power, "PowerCostPct"));
                AppendIfNotZero(" + lvl * {0}", Long(power, "ManaCostPerLevel"));
                AppendIfNotZero(" + {0} Per Second", Long(power, "ManaPerSecond"));
                AppendIfNotZero(" + {0}% Per Second", Double(power, "PowerPctPerSecond"));
                AppendIfNotZero(" + Optional {0}", Long(power, "OptionalCost"));
                rtb.AppendLine();
            }
            return;
        }
        if (!Has(SpellFields.PowerType))
            return;
        rtb.Append($"Power {names.NameOrValue("PowerTypeParameter", L(SpellFields.PowerType))}");
        AppendIfNotZero(", Base {0}", L(SpellFields.ManaCost));
        var pct = schema.GetDouble(id, SpellFields.PowerCostPct);
        AppendIfNotZero(", {0}%", pct != 0 ? pct : L(SpellFields.PowerCost));
        AppendIfNotZero(" + lvl * {0}", L(SpellFields.ManaCostPerLevel));
        AppendIfNotZero(" + {0} Per Second", L(SpellFields.ManaPerSecond));
        rtb.AppendLine();
    }

    private void AppendIfNotZero(string format, double value)
    {
        if (value != 0)
            rtb.Append(string.Format(CultureInfo.InvariantCulture, format, Number(value)));
    }

    private void Interrupts()
    {
        if (!Has(SpellFields.InterruptFlags))
            return;
        var interrupt = L(SpellFields.InterruptFlags);
        rtb.AppendLine($"Interrupt Flags: {Hex(interrupt)} ({names.NameOrValue("SpellInterruptFlagParameter", interrupt)})");
        var aura0 = L(SpellFields.AuraInterruptFlags, 0);
        var aura1 = L(SpellFields.AuraInterruptFlags, 1);
        rtb.AppendLine($"AuraInterrupt Flags: {Hex(aura0)} ({names.NameOrValue("SpellAuraInterruptFlagParameter", aura0)}), {Hex(aura1)}");
        var channel0 = L(SpellFields.ChannelInterruptFlags, 0);
        var channel1 = L(SpellFields.ChannelInterruptFlags, 1);
        rtb.AppendLine($"ChannelInterrupt Flags: {Hex(channel0)} ({names.NameOrValue("SpellChannelInterruptFlagParameter", channel0)}), {Hex(channel1)}");
    }

    private void AuraRestrictions()
    {
        void State(string label, SpellField field)
        {
            var value = L(field);
            if (value != 0)
                rtb.AppendLine($"{label} = {value} ({names.NameOrValue("AuraStateTypeParameter", value)})");
        }
        State("CasterAuraState", SpellFields.CasterAuraState);
        State("TargetAuraState", SpellFields.TargetAuraState);
        State("CasterAuraStateNot", SpellFields.ExcludeCasterAuraState);
        State("TargetAuraStateNot", SpellFields.ExcludeTargetAuraState);

        void Spell(string label, SpellField field)
        {
            var spell = L(field);
            if (spell == 0)
                return;
            rtb.Append($"  {label} ");
            var spellName = names.SpellName(spell);
            rtb.AppendSpell((int)spell, $"({spell}) {(spellName.Length > 0 ? spellName : "?????")}");
            rtb.AppendLine();
        }
        Spell("Caster Aura Spell", SpellFields.CasterAuraSpell);
        Spell("Target Aura Spell", SpellFields.TargetAuraSpell);
        Spell("Ex Caster Aura Spell", SpellFields.ExcludeCasterAuraSpell);
        Spell("Ex Target Aura Spell", SpellFields.ExcludeTargetAuraSpell);

        void Type(string label, SpellField field)
        {
            var value = L(field);
            if (value != 0)
                rtb.AppendLine($"{label} = {value} ({names.NameOrValue("AuraTypeParameter", value, v => ((SpellAuraType)v).ToString())})");
        }
        Type("CasterAuraType", SpellFields.CasterAuraType);
        Type("TargetAuraType", SpellFields.TargetAuraType);
        Type("ExcludeCasterAuraType", SpellFields.ExcludeCasterAuraType);
        Type("ExcludeTargetAuraType", SpellFields.ExcludeTargetAuraType);
    }

    private void AllowedAreas()
    {
        var group = L(SpellFields.RequiredAreasID);
        if (group <= 0)
            return;
        var areas = new List<long>();
        if (schema.Database["AreaGroupMember"] is { } members && members.TryGetColumn("AreaGroupID", out var groupColumn))
        {
            foreach (var member in members.Index(groupColumn).Get(group))
                areas.Add(Long(member, "AreaID"));
        }
        else
        {
            // pre-Legion AreaGroup: up to 6 areas + the next group of the chain
            var next = group;
            for (int guard = 0; next != 0 && guard < 32 && names.TryRow("AreaGroup", next, out var areaGroup); ++guard)
            {
                for (int i = 0; i < 6; ++i)
                {
                    var area = Long(areaGroup, "AreaID", i);
                    if (area != 0)
                        areas.Add(area);
                }
                next = Long(areaGroup, "NextAreaID");
            }
        }
        if (areas.Count == 0)
        {
            rtb.AppendLine($"Cannot find area group id {group} in AreaGroupMember.db2!");
            return;
        }
        rtb.AppendLine();
        rtb.SetBold();
        rtb.AppendLine("Allowed areas:");
        foreach (var area in areas)
        {
            names.TryRow("AreaTable", area, out var areaRow);
            var areaName = areaRow.IsValid ? String(areaRow, "AreaName_lang") : "";
            var map = areaRow.IsValid ? Long(areaRow, "ContinentID") : 0;
            rtb.AppendLine($"{area} - {areaName} (Map: {map})");
        }
        rtb.AppendLine();
        rtb.SetDefaultStyle();
    }

    private void Procs()
    {
        var ppm = L(SpellFields.SpellProcsPerMinuteID);
        if (ppm != 0 && names.TryRow("SpellProcsPerMinute", ppm, out var ppmRow) && Math.Abs(Double(ppmRow, "BaseProcRate")) > 1.0E-5)
        {
            rtb.SetBold();
            rtb.AppendLine($"PPM flag 0x{Long(ppmRow, "Flags"):X2} BaseRate {Number(Double(ppmRow, "BaseProcRate"))}");
            rtb.SetDefaultStyle();
        }

        var procFlags = L(SpellFields.ProcTypeMask, 0);
        var procFlags2 = Has(SpellFields.ProcTypeMask, 1) ? L(SpellFields.ProcTypeMask, 1) : 0;
        var chance = L(SpellFields.ProcChance);
        var charges = L(SpellFields.ProcCharges);
        if (procFlags != 0 || procFlags2 != 0)
        {
            rtb.SetBold();
            rtb.AppendLine($"Proc flag {Hex(procFlags)}, flagEx {Hex(procFlags2)}, chance: {chance}%, charges: {charges}, cooldown: {L(SpellFields.ProcCategoryRecovery)}");
            rtb.SetDefaultStyle();
            rtb.AppendLine(Separator);
            var procNames = names.Name("SpellProcFlagParameter", procFlags);
            if (procNames != null)
                foreach (var flag in procNames.Split(", ", StringSplitOptions.RemoveEmptyEntries))
                    rtb.AppendLine($"  {flag}");
        }
        else
            rtb.AppendLine($"Chance = {chance}, charges - {charges}");
    }

    // ---- effects -------------------------------------------------------------------------------------------

    private void Effect(in SpellSchema.SpellEffect effect, long difficulty)
    {
        var type = effect.GetLong(SpellFields.Effect);
        var aura = effect.GetLong(SpellFields.EffectAura);

        rtb.SetBold();
        rtb.AppendLine($"Effect {effect.Index}: Id {type} ({names.NameOrValue("SpellEffectTypeParameter", type, v => ((SpellEffectType)v).ToString())})");
        if (schema.Database["SpellEffect"]?.TryGetColumn("DifficultyID", out _) == true)
        {
            var difficultyName = names.TryRow("Difficulty", difficulty, out var difficultyRow) ? String(difficultyRow, "Name_lang") : "None";
            rtb.AppendLine($"Difficulty: Id {difficulty} ({(difficultyName.Length > 0 ? difficultyName : "None")})");
        }
        rtb.SetDefaultStyle();

        var basePoints = effect.GetDouble(SpellFields.EffectBasePoints);
        var dieSides = effect.GetLong(SpellFields.EffectDieSides);
        var variance = effect.GetDouble(SpellFields.Variance);
        if (Math.Abs(variance) > 1.0E-5)
        {
            var delta = Math.Abs(basePoints * variance * 0.5);
            rtb.Append($"BasePoints = {F(basePoints - delta)} to {F(basePoints + delta)}");
        }
        else if (dieSides > 1)
            rtb.Append($"BasePoints = {F(basePoints + 1)} to {F(basePoints + dieSides)}");
        else
            rtb.Append($"BasePoints = {F(basePoints + (dieSides == 1 ? 1 : 0))}");
        var coefficient = effect.GetDouble(SpellFields.Coefficient);
        if (Math.Abs(coefficient) > 1.0E-5)
            rtb.Append($" (scaling coefficient {Number(coefficient)})");
        var perLevel = effect.GetDouble(SpellFields.EffectRealPointsPerLevel);
        if (Math.Abs(perLevel) > 1.0E-5)
            rtb.Append($" + Level * {F(perLevel)}");
        var perResource = effect.GetDouble(SpellFields.EffectPointsPerResource);
        if (perResource != 0)
            rtb.Append($" + resource * {F(perResource)}");
        var spellPower = effect.GetDouble(SpellFields.EffectBonusCoefficient);
        if (spellPower > 1.0E-5)
            rtb.Append($" + spellPower * {Number(spellPower)}");
        var attackPower = effect.GetDouble(SpellFields.BonusCoefficientFromAP);
        if (attackPower > 1.0E-5)
            rtb.Append($" + AP * {Number(attackPower)}");
        rtb.AppendLine();

        var targetA = effect.GetLong(SpellFields.ImplicitTarget, 0);
        var targetB = effect.GetLong(SpellFields.ImplicitTarget, 1);
        rtb.AppendLine($"Targets ({targetA}, {targetB}) ({TargetName(targetA)}, {TargetName(targetB)})");

        var miscA = effect.GetLong(SpellFields.EffectMiscValue, 0);
        var miscB = effect.GetLong(SpellFields.EffectMiscValue, 1);
        var amplitude = effect.GetDouble(SpellFields.EffectAmplitude);
        var link = MiscValueLink(type, aura);
        if (aura == 0)
        {
            if (miscA != 0)
                rtb.AppendLine($"EffectMiscValueA = {miscA}{(link is { } kind ? $" ({LinkName(kind, miscA)})" : "")}");
            if (miscB != 0)
                rtb.AppendLine($"EffectMiscValueB = {miscB}");
            if (amplitude != 0)
                rtb.AppendLine($"EffectAmplitude = {Number(amplitude)}");
        }
        else
        {
            var period = effect.GetLong(SpellFields.EffectAuraPeriod);
            rtb.Append($"Aura Id {aura} ({names.NameOrValue("AuraTypeParameter", aura, v => ((SpellAuraType)v).ToString())})");
            rtb.Append($", value = {Number(basePoints)}");
            rtb.Append($", misc = {miscA} ({(link is { } kind ? LinkName(kind, miscA) : I(miscA))})");
            rtb.Append($", miscB = {miscB}");
            rtb.AppendLine($", amplitude = {Number(amplitude)}, periodic = {period}");
        }

        AffectedSpells(effect);

        Radius("TargetA", effect.GetLong(SpellFields.EffectRadiusIndex, 0));
        Radius("TargetB", effect.GetLong(SpellFields.EffectRadiusIndex, 1));

        var trigger = effect.GetLong(SpellFields.EffectTriggerSpell);
        if (trigger != 0)
        {
            var chance = L(SpellFields.ProcChance);
            if (schema.Exists((int)trigger))
            {
                rtb.Style = SpellTextStyle.BlueBold;
                rtb.Append("   Trigger spell ");
                rtb.AppendSpell((int)trigger, $"({trigger}) {names.SpellName(trigger)}");
                rtb.AppendLine($". Chance = {chance}");
                var triggerDescription = schema.GetString((int)trigger, SpellFields.Description);
                if (triggerDescription.Length > 0)
                    rtb.AppendLine($"   Description: {triggerDescription}");
                var triggerTooltip = schema.GetString((int)trigger, SpellFields.AuraDescription);
                if (triggerTooltip.Length > 0)
                    rtb.AppendLine($"   ToolTip: {triggerTooltip}");
                rtb.SetDefaultStyle();
                Rendered((int)trigger, triggerDescription, "   Description: ");
                Rendered((int)trigger, triggerTooltip, "   ToolTip: ");
            }
            else
                rtb.AppendLine($"Trigger spell ({trigger}) Not found, Chance = {chance}");
        }

        var chainTargets = effect.GetLong(SpellFields.EffectChainTargets);
        if (chainTargets != 0)
            rtb.AppendLine($"EffectChainTargets = {chainTargets}");
        var itemType = effect.GetLong(SpellFields.EffectItemType);
        if (itemType != 0)
            rtb.AppendLine($"EffectItemType = {itemType}{(type is 24 or 34 or 66 or 157 ? $" ({LinkName(SpellInfoLinkKind.Item, itemType)})" : "")}");
        var mechanic = effect.GetLong(SpellFields.EffectMechanic);
        if (mechanic != 0)
            rtb.AppendLine($"Effect Mechanic = {mechanic} ({names.NameOrValue("SpellMechanicParameter", mechanic)})");
        var attributes = effect.GetLong(SpellFields.EffectAttributes);
        if (attributes != 0)
            rtb.AppendLine($"Attributes: {Hex(attributes)}");
        rtb.AppendLine();
    }

    private string TargetName(long target) => names.NameOrValue("SpellTargetTypeParameter", target, v => ((SpellTarget)v).ToString());

    /// <summary>Just the name of a referenced value (the line already shows the id).</summary>
    private string LinkName(SpellInfoLinkKind kind, long value)
    {
        var text = names.LinkText(kind, value);
        var number = I(value);
        // "Imp (416)" -> "Imp", "416 (Imp)" -> "Imp", "416" stays
        if (text.EndsWith($" ({number})", StringComparison.Ordinal))
            return text[..^(number.Length + 3)];
        if (text.StartsWith(number + " (", StringComparison.Ordinal) && text.EndsWith(')'))
            return text[(number.Length + 2)..^1];
        if (text.StartsWith(number + " ", StringComparison.Ordinal))
            return text[(number.Length + 1)..];
        return text;
    }

    private void AffectedSpells(in SpellSchema.SpellEffect effect)
    {
        Span<uint> mask = stackalloc uint[4];
        bool any = false;
        for (int i = 0; i < 4; ++i)
            any |= (mask[i] = (uint)effect.GetLong(SpellFields.EffectSpellClassMask, i)) != 0;
        if (!any)
            return;
        rtb.AppendLine($"SpellClassMask = {mask[0]:X8} {mask[1]:X8} {mask[2]:X8} {mask[3]:X8}");
        var family = L(SpellFields.SpellClassSet);
        if (family == 0)
            return;
        var abilities = schema.Database["SkillLineAbility"];
        ClientIndex? bySpell = abilities != null && abilities.TryGetColumn("Spell", out var spellColumn) ? abilities.Index(spellColumn) : null;
        foreach (var other in schema.Reverse.SpellsOfFamily((int)family))
        {
            bool hit = false;
            for (int i = 0; i < 4 && !hit; ++i)
                hit = ((uint)schema.GetLong(other, SpellFields.SpellClassMask, i) & mask[i]) != 0;
            if (!hit)
                continue;
            bool hasSkill = bySpell != null && bySpell.Get(other).Count > 0;
            rtb.Style = hasSkill ? SpellTextStyle.Blue : SpellTextStyle.Red;
            rtb.Append(hasSkill ? "\t+ " : "\t- ");
            var subtext = schema.GetString(other, SpellFields.NameSubtext);
            rtb.AppendSpell(other, $"{other} - {names.SpellName(other)}{(subtext.Length > 0 ? $" ({subtext})" : "")}");
            rtb.AppendLine();
            rtb.SetDefaultStyle();
        }
    }

    private void Radius(string name, long index)
    {
        if (index == 0 || !names.TryRow("SpellRadius", index, out var radius))
            return;
        rtb.AppendLine($"{name}Radius (Id {index}) {F(Double(radius, "Radius"))} (Min: {F(Double(radius, "RadiusMin"))} Max: {F(Double(radius, "RadiusMax"))})");
    }

    private void Items()
    {
        var effects = schema.Database["ItemEffect"];
        if (effects == null || !effects.TryGetColumn("SpellID", out var spellColumn))
            return;
        var rows = effects.Index(spellColumn).Get(id);
        if (rows.Count == 0)
            return;
        var links = schema.Database["ItemXItemEffect"];
        ClientIndex? byEffect = links != null && links.TryGetColumn("ItemEffectID", out var effectColumn) ? links.Index(effectColumn) : null;
        var items = new List<long>();
        foreach (var row in rows)
        {
            if (row.Table.TryGetColumn("ParentItemID", out _))
                items.Add(Long(row, "ParentItemID"));
            else if (byEffect != null)
                foreach (var link in byEffect.Get(row.Id))
                    items.Add(Long(link, "ItemID"));
        }
        if (items.Count == 0)
            return;
        rtb.AppendLine(Separator);
        rtb.Style = SpellTextStyle.BlueBold;
        rtb.AppendLine("Items using this spell:");
        rtb.SetDefaultStyle();
        foreach (var item in items)
        {
            if (!names.TryRow("ItemSparse", item, out var itemRow) && !names.TryRow("Item-sparse", item, out itemRow))
            {
                rtb.AppendLine($"   Non-existing Item-sparse.db2 entry {item}");
                continue;
            }
            var description = String(itemRow, "Description_lang");
            rtb.AppendLine($"   {item}: {String(itemRow, "Display_lang")} {(description.Length > 0 ? $" - \"{description}\"" : "")}");
        }
    }
}
