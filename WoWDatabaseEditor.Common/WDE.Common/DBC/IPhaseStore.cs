using System.Collections.Generic;
using WDE.Common.DBC.Structs;
using WDE.Module.Attributes;

namespace WDE.Common.DBC;

[UniqueProvider]
public interface IPhaseStore
{
    IReadOnlyList<PhaseXPhaseGroup> PhaseXPhaseGroups { get; }
    PhaseXPhaseGroup? GetPhaseXPhaseGroupById(int id);
    /// <summary>Who has only such phases sees what is in no phase too. Null: the client data does not know the phase, e.g. it is older than the database.</summary>
    bool? IsCosmetic(uint phase);
}