using System.Numerics;
using WDE.Common.Database;

namespace WDE.QueryGenerators.Models;

/// <summary>Changes of a creature_addon (or creature_template_addon) row. Null = unchanged. Fields the core has no
/// column for are skipped, see <see cref="Base.ICreatureAddonSchemaInfoProvider"/>.</summary>
public sealed record CreatureAddonUpdate
{
    /// <summary>The spawn guid, or the creature entry when <see cref="IsTemplate"/>.</summary>
    public uint Key { get; init; }
    public bool IsTemplate { get; init; }

    /// <summary>False when the row has to be created first.</summary>
    public bool RowExists { get; init; }

    /// <summary>The values in effect now: the row itself, or for a new per-spawn row the template addon. A per-spawn row
    /// replaces the whole template addon, so its values are copied to the new row.</summary>
    public IBaseCreatureAddon? Current { get; init; }

    /// <summary>The waypoint path, for cores which have it here.</summary>
    public uint? PathId { get; init; }
    /// <summary>The path of <see cref="MovementType.SplinePath"/>, for cores which have it here.</summary>
    public uint? SplinePathId { get; init; }
    public uint? Mount { get; init; }
    public byte? StandState { get; init; }
    public byte? AnimTier { get; init; }
    public byte? VisFlags { get; init; }
    public byte? Sheath { get; init; }
    public byte? PvP { get; init; }
    public uint? Emote { get; init; }
    /// <summary>From how far the creature is seen: 0 normal, 1 tiny, 2 small, 3 large, 4 gigantic, 5 infinite</summary>
    public uint? VisibilityDistanceType { get; init; }
    public string? Auras { get; init; }
    public string? Comment { get; init; }
}

/// <summary>Default movement of a creature spawn.</summary>
public class CreatureMovementUpdate
{
    public uint Guid { get; init; }
    public MovementType MovementType { get; init; }
    public float WanderDistance { get; init; }
    /// <summary>The spawn moves there as well, null = it stays where it is.</summary>
    public Vector3? Position { get; init; }
    /// <summary>Where it looks, null = as before.</summary>
    public float? Orientation { get; init; }
    public string? Comment { get; init; }
}

/// <summary>A spell_area row in terms every core has: the aura is given while <see cref="QuestStart"/> is in one of its
/// states, until <see cref="QuestEnd"/> is rewarded.</summary>
public class SpellAreaUpdate
{
    public uint Spell { get; init; }
    public uint Area { get; init; }
    public uint QuestStart { get; init; }
    public PhaseQuestStates QuestStartStates { get; init; } = PhaseQuestStates.Rewarded;
    public uint QuestEnd { get; init; }
    public string? Comment { get; init; }
}
