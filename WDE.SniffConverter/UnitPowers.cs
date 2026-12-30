using System.Runtime.CompilerServices;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

/// <summary>The kinds of power which can be told apart in the replay, others are drawn like mana</summary>
public enum UnitPowerKind : byte
{
    Mana = 0,
    Rage = 1,
    Focus = 2,
    Energy = 3,
    RunicPower = 6,
    LunarPower = 8,
    Maelstrom = 11,
    Insanity = 13,
    Fury = 17,
    Pain = 18
}

/// <summary>Follows the power which a unit shows. Until 3.x each kind of power has its own field and the unit tells which
/// one it uses, later the first field belongs to the kind which its class uses.</summary>
internal struct UnitPowers
{
    private const ulong FirstBuildByClass = 13164; // 4.0.1
    private const ulong FirstBuildWithDisplayPower = 19033; // 6.0.2, before that it is a part of UNIT_FIELD_BYTES_0
    private const int FieldCount = 7;
    private const byte Monk = 10;
    private const byte Druid = 11;

    // of clients before 5.0, numbered from 1
    private static readonly string[] powerFields = NumberedFields(UpdateFields.UnitPower);
    private static readonly string[] maxPowerFields = NumberedFields(UpdateFields.UnitMaxPower);

    [InlineArray(FieldCount)]
    private struct Amounts
    {
        private long first;
    }

    private Amounts powers;
    private Amounts maxPowers;
    private byte shown;
    private byte unitClass;

    /// <summary>Those who can change their form have mana first, whatever they show.</summary>
    public readonly UnitPowerKind Kind => (UnitPowerKind)(unitClass is Druid or Monk && isByClass ? 0 : shown);
    public readonly long Power => powers[Field];
    public readonly long MaxPower => maxPowers[Field];

    private bool isByClass;
    private readonly int Field => isByClass || shown >= FieldCount ? 0 : shown;

    /// <returns>did anything about it change?</returns>
    public bool Update(UpdateValues values, ulong gameBuild)
    {
        isByClass = gameBuild >= FirstBuildByClass;
        var changed = false;
        if (values.TryGetInt(UpdateFields.UnitBytes0, out var bytes))
        {
            unitClass = (byte)(bytes >> 8);
            if (gameBuild < FirstBuildWithDisplayPower)
                shown = (byte)(bytes >> 24);
            changed = true;
        }
        if (values.TryGetInt(UpdateFields.UnitDisplayPower, out var displayed))
        {
            shown = (byte)displayed;
            changed = true;
        }
        for (int i = 0; i < (isByClass ? 1 : FieldCount); ++i)
        {
            changed |= Read(values, i == 0 ? UpdateFields.UnitPower : null, powerFields[i], ref powers[i]);
            changed |= Read(values, i == 0 ? UpdateFields.UnitMaxPower : null, maxPowerFields[i], ref maxPowers[i]);
        }
        return changed;
    }

    /// <returns>did it change what is shown?</returns>
    public bool Update(int kind, int amount)
    {
        if (isByClass)
        {
            if (kind != (int)Kind)
                return false;
            powers[0] = amount;
            return true;
        }
        if (kind is < 0 or >= FieldCount)
            return false;
        powers[kind] = amount;
        return kind == Field;
    }

    private static bool Read(UpdateValues values, string? field, string numberedField, ref long amount)
    {
        if ((field == null || !values.TryGetInt(field, out var value)) && !values.TryGetInt(numberedField, out value))
            return false;
        amount = value;
        return true;
    }

    private static string[] NumberedFields(string field)
    {
        var fields = new string[FieldCount];
        for (int i = 0; i < fields.Length; ++i)
            fields[i] = field + (i + 1);
        return fields;
    }
}
