using System.Collections.Generic;
using System.Threading.Tasks;
using WDE.Module.Attributes;

namespace WDE.QueryGenerators.Base;

/// <summary>How the phase of a creature or gameobject spawn is stored. Registered only for the cores which have phases.</summary>
[NonUniqueProvider]
public interface ISpawnPhaseProvider
{
    /// <summary>Bit mask column, null: the core has phase ids.</summary>
    string? MaskColumn { get; }

    string? PhaseIdColumn { get; }

    string? PhaseGroupColumn { get; }

    /// <summary>What a spawn which everybody sees has in the phase id or the mask column.</summary>
    uint DefaultPhase { get; }

    /// <summary>The areas of a phase can be edited in the phase_area table.</summary>
    bool HasPhaseAreas { get; }

    /// <summary>Names of the phases in the database, they are better than the ones of the client.</summary>
    Task<IReadOnlyDictionary<uint, string>> GetNames();
}
