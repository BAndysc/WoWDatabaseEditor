using System;
using System.Globalization;
using WDE.ClientData;
using WDE.ClientData.Spells;
using WDE.Common.Parameters;
using WDE.Common.Services;

namespace WDE.SpellInfo.Model;

/// <summary>Names of spell values (editor parameters first - they are core specific -, the common enums as the
/// fallback) and lookups in the related client tables. Shared by the MCP document and the page text.</summary>
internal sealed class SpellNames
{
    private readonly SpellSchema schema;
    private readonly IParameterFactory parameters;

    public SpellNames(SpellSchema schema, IParameterFactory parameters)
    {
        this.schema = schema;
        this.parameters = parameters;
    }

    /// <summary>The name of the value, null when there's none.</summary>
    public string? Name(string parameter, long value, Func<long, string>? fallback = null)
    {
        var number = value.ToString(CultureInfo.InvariantCulture);
        if (parameters.IsRegisteredLong(parameter))
        {
            var text = parameters.Factory(parameter).ToString(value);
            if (!string.IsNullOrEmpty(text) && text != number)
                return text;
        }
        if (fallback != null)
        {
            var text = fallback(value);
            if (text.Length > 0 && text != number && !char.IsDigit(text[0]) && text[0] != '-')
                return text;
        }
        return null;
    }

    /// <summary>"value (name)" - database parameters already name the id ("Imp (416)"), those are kept as they are.</summary>
    public string ValueAndName(string parameter, long value, Func<long, string>? fallback = null)
    {
        var name = Name(parameter, value, fallback);
        var number = value.ToString(CultureInfo.InvariantCulture);
        if (name == null)
            return number;
        return name.Contains(number, StringComparison.Ordinal) ? name : $"{number} ({name})";
    }

    /// <summary>The name, or the number when there's no name.</summary>
    public string NameOrValue(string parameter, long value, Func<long, string>? fallback = null) =>
        Name(parameter, value, fallback) ?? value.ToString(CultureInfo.InvariantCulture);

    public string SpellName(long spell) => spell is > 0 and < int.MaxValue ? schema.GetName((int)spell) : "";

    public string SpellText(long spell)
    {
        var name = SpellName(spell);
        return name.Length > 0 ? $"{spell} {name}" : spell.ToString(CultureInfo.InvariantCulture);
    }

    public string LinkText(SpellInfoLinkKind kind, long value) => kind switch
    {
        SpellInfoLinkKind.Spell => SpellText(value),
        SpellInfoLinkKind.Item => ValueAndName("ItemParameter", value),
        SpellInfoLinkKind.Creature => ValueAndName("CreatureParameter", value),
        SpellInfoLinkKind.GameObject => ValueAndName("GameobjectParameter", value),
        SpellInfoLinkKind.Quest => ValueAndName("QuestParameter", value),
        SpellInfoLinkKind.Faction => ValueAndName("FactionParameter", value),
        SpellInfoLinkKind.Skill => ValueAndName("SkillParameter", value),
        SpellInfoLinkKind.AreaGroup => ValueAndName("AreaGroupParameter", value),
        _ => value.ToString(CultureInfo.InvariantCulture)
    };

    public bool TryRow(string table, long rowId, out ClientRow row)
    {
        row = default;
        var t = schema.Database[table];
        return t != null && rowId is > int.MinValue and < int.MaxValue && t.TryGetRow((int)rowId, out row);
    }

    public static long Long(in ClientRow row, string column, int element = 0) =>
        row.Table.TryGetColumn(column, out var c) ? row.GetLong(c, element) : 0;

    public static double Double(in ClientRow row, string column, int element = 0) =>
        row.Table.TryGetColumn(column, out var c) ? (c.Type == ClientColumnType.Float ? row.GetFloat(c, element) : row.GetLong(c, element)) : 0;

    public static string String(in ClientRow row, string column) =>
        row.Table.TryGetColumn(column, out var c) ? row.GetString(c) : "";

    /// <summary>What MiscValue A means for an effect / aura type, when it is a reference.</summary>
    public static SpellInfoLinkKind? MiscValueLink(long effect, long aura)
    {
        switch (effect)
        {
            case 28 or 56 or 90 or 134: // summon, summon pet, kill credit (personal / group)
                return SpellInfoLinkKind.Creature;
            case 50 or 76 or 104 or 105 or 106 or 107: // trans door, summon object (wild / slots)
                return SpellInfoLinkKind.GameObject;
            case 16: // quest complete
                return SpellInfoLinkKind.Quest;
            case 103: // reputation
                return SpellInfoLinkKind.Faction;
            case 44 or 118: // skill step, skill
                return SpellInfoLinkKind.Skill;
        }
        return aura switch
        {
            56 or 78 => SpellInfoLinkKind.Creature, // transform, mounted (display creature)
            _ => null
        };
    }

    public static string AttributeNames(int index, uint value) => index switch
    {
        0 => ((SpellAttr0)value).ToString(),
        1 => ((SpellAttr1)value).ToString(),
        2 => ((SpellAttr2)value).ToString(),
        3 => ((SpellAttr3)value).ToString(),
        4 => ((SpellAttr4)value).ToString(),
        5 => ((SpellAttr5)value).ToString(),
        6 => ((SpellAttr6)value).ToString(),
        7 => ((SpellAttr7)value).ToString(),
        8 => ((SpellAttr8)value).ToString(),
        9 => ((SpellAttr9)value).ToString(),
        10 => ((SpellAttr10)value).ToString(),
        11 => ((SpellAttr11)value).ToString(),
        12 => ((SpellAttr12)value).ToString(),
        13 => ((SpellAttr13)value).ToString(),
        14 => ((SpellAttr14)value).ToString(),
        _ => ""
    };

    public static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
    public static string F(double value) => value.ToString("F", CultureInfo.InvariantCulture);
    public static string Hex(long value) => "0x" + ((ulong)value & 0xFFFFFFFF).ToString("X8");
}
