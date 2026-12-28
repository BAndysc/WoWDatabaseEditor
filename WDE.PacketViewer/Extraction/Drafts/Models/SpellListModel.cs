using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace WDE.PacketViewer.Extraction.Drafts.Models;

/// <summary>Who gets a spell of a list: rows of creature_spell_targeting which every database has.</summary>
[JsonConverter(typeof(JsonNumberEnumConverter<SpellListTarget>))]
public enum SpellListTarget
{
    None = 0,
    Victim = 1,
    Self = 2,
    /// <summary>A friend in range, or the creature itself, without the aura of the spell.</summary>
    FriendWithoutBuff = 5,
    FriendWithoutBuffNotSelf = 6,
    RandomPlayer = 100,
    RandomPlayerNotTop = 101,
    RandomPlayerNotTopWithoutAura = 120,
    RandomPlayerWithoutAura = 121,
    VictimWithoutAura = 130,
    VictimNotInMelee = 132,
    /// <summary>The friend, or the creature itself, which lost the most health, when it is at least so much.</summary>
    FriendLost10 = 200,
    FriendLost50 = 201,
    FriendLost90 = 202,
    FriendLost10NotSelf = 203,
    FriendLost50NotSelf = 204,
    FriendLost90NotSelf = 205,
    FriendLost25 = 206,
    FriendLost25NotSelf = 207,
    FriendLost75 = 208,
    FriendLost75NotSelf = 209
}

[Flags]
[JsonConverter(typeof(JsonNumberEnumConverter<SpellListFlags>))]
public enum SpellListFlags
{
    None = 0,
    /// <summary>It comes only with the chance for them in the header of the list.</summary>
    SupportAction = 0x1,
    /// <summary>What a caster does instead of melee, with the chance for it in the header of the list.</summary>
    RangedAction = 0x2
}

/// <summary>The header of a list.</summary>
public sealed record CreatureSpellListEntryRow
{
    public const string Table = "creature_spell_list_entry";

    [JsonPropertyName(nameof(Id))]
    public required long Id { get; init; }
    [JsonPropertyName(nameof(Name))]
    public required string Name { get; init; }
    [JsonPropertyName(nameof(ChanceSupportAction))]
    public int ChanceSupportAction { get; init; }
    [JsonPropertyName(nameof(ChanceRangedAttack))]
    public int ChanceRangedAttack { get; init; }
}

/// <summary>A spell which the server casts in fights on its own, without a script. Times in milliseconds.</summary>
public sealed record CreatureSpellListRow
{
    public const string Table = "creature_spell_list";
    public const int NoCondition = -1, Always = 100;

    [JsonPropertyName(nameof(Id))]
    public required long Id { get; init; }
    [JsonPropertyName(nameof(Position))]
    public required int Position { get; init; }
    [JsonPropertyName(nameof(SpellId))]
    public required uint SpellId { get; init; }
    [JsonPropertyName(nameof(Flags))]
    public SpellListFlags Flags { get; init; }
    [JsonPropertyName(nameof(CombatCondition))]
    public int CombatCondition { get; init; } = NoCondition;
    [JsonPropertyName(nameof(TargetId))]
    public required SpellListTarget TargetId { get; init; }
    [JsonPropertyName(nameof(ScriptId))]
    public long ScriptId { get; init; }
    /// <summary>In percent: the creature has the spell in a fight.</summary>
    [JsonPropertyName(nameof(Availability))]
    public int Availability { get; init; } = Always;
    /// <summary>The weight of the spell when several are ready. All 0 = the first position is cast.</summary>
    [JsonPropertyName(nameof(Probability))]
    public int Probability { get; init; }
    [JsonPropertyName(nameof(InitialMin))]
    public required int InitialMin { get; init; }
    [JsonPropertyName(nameof(InitialMax))]
    public required int InitialMax { get; init; }
    /// <summary>0 to 0 = the cooldown of the spell itself.</summary>
    [JsonPropertyName(nameof(RepeatMin))]
    public required int RepeatMin { get; init; }
    [JsonPropertyName(nameof(RepeatMax))]
    public required int RepeatMax { get; init; }
    [JsonPropertyName(nameof(Comments))]
    public string Comments { get; init; } = "";

    /// <summary>What is not the same in the other row, for an update.</summary>
    public IReadOnlyDictionary<string, long> ChangesTo(CreatureSpellListRow other)
    {
        var changes = new Dictionary<string, long>();
        void Compare(string column, long before, long after)
        {
            if (before != after)
                changes[column] = after;
        }
        Compare(nameof(Flags), (long)Flags, (long)other.Flags);
        Compare(nameof(TargetId), (long)TargetId, (long)other.TargetId);
        Compare(nameof(InitialMin), InitialMin, other.InitialMin);
        Compare(nameof(InitialMax), InitialMax, other.InitialMax);
        Compare(nameof(RepeatMin), RepeatMin, other.RepeatMin);
        Compare(nameof(RepeatMax), RepeatMax, other.RepeatMax);
        return changes;
    }

    /// <summary>The row after an update.</summary>
    public CreatureSpellListRow With(IReadOnlyDictionary<string, long> changes)
    {
        int Of(string column, int before) => changes.TryGetValue(column, out var after) ? (int)after : before;
        return this with
        {
            SpellId = (uint)Of(nameof(SpellId), (int)SpellId), Flags = (SpellListFlags)Of(nameof(Flags), (int)Flags), CombatCondition = Of(nameof(CombatCondition), CombatCondition),
            TargetId = (SpellListTarget)Of(nameof(TargetId), (int)TargetId), Availability = Of(nameof(Availability), Availability), Probability = Of(nameof(Probability), Probability),
            InitialMin = Of(nameof(InitialMin), InitialMin), InitialMax = Of(nameof(InitialMax), InitialMax), RepeatMin = Of(nameof(RepeatMin), RepeatMin), RepeatMax = Of(nameof(RepeatMax), RepeatMax)
        };
    }
}
