using System.Collections.Generic;
using System.ComponentModel;

namespace WDE.SpellInfo.Model;

/// <summary>What a value points at - the page makes it clickable, MCP callers can look it up.</summary>
public enum SpellInfoLinkKind
{
    Spell,
    Item,
    Creature,
    GameObject,
    Quest,
    Faction,
    Skill,
    AreaGroup,
}

public sealed class SpellInfoLink
{
    public SpellInfoLinkKind Kind { get; init; }
    public long Id { get; init; }
}

public sealed class SpellInfoLine
{
    public required string Label { get; init; }
    [Description("The value, decoded (enum / flag names, units, linked names)")]
    public required string Value { get; init; }
    public SpellInfoLink? Link { get; init; }
}

public sealed class SpellInfoSection
{
    public required string Title { get; init; }
    public required List<SpellInfoLine> Lines { get; init; }
}

public sealed class SpellInfoEffect
{
    public int Index { get; init; }
    public long Difficulty { get; init; }
    public required string Effect { get; init; }
    public string? Aura { get; init; }
    public required List<SpellInfoLine> Lines { get; init; }
}

/// <summary>Everything the client data says about a spell, sectioned like SpellWork's spell info.</summary>
public sealed class SpellInfoDocument
{
    public int Id { get; init; }
    public required string Name { get; init; }
    public string? Subtext { get; init; }
    public string? Description { get; init; }
    public string? AuraDescription { get; init; }
    [Description("The description with its $ tokens substituted by the spell's values ($s1 -> 14 to 22, $d -> 4 sec, ...); conditions on talents/auras are kept as ‹if ...› ‹else› ‹end›, run time values as [x% of Spell Power]")]
    public string? DescriptionText { get; init; }
    [Description("The aura description (tooltip) with its $ tokens substituted")]
    public string? AuraDescriptionText { get; init; }
    public required List<SpellInfoSection> Sections { get; init; }
    public required List<SpellInfoEffect> Effects { get; init; }
    [Description("Effects of other difficulties (dungeon / raid modes), when the spell has any")]
    public List<SpellInfoEffect>? DifficultyEffects { get; init; }
}
