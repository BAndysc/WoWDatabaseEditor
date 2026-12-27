using WDE.Module.Attributes;

namespace WDE.QueryGenerators.Base;

/// <summary>Which optional creature addon values the core can store.</summary>
[Flags]
public enum CreatureAddonColumns
{
    None = 0,
    AnimTier = 1,
    VisFlags = 2,
    PvP = 4,
    VisibilityDistance = 8
}

[NonUniqueProvider]
public interface ICreatureAddonSchemaInfoProvider
{
    CreatureAddonColumns Columns { get; }
}
