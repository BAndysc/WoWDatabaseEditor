using System.Collections.Generic;
using WDE.Module.Attributes;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Base;

/// <summary>Lets one spawn be one of several creatures or objects, by chance. Registered only for the cores which have a table for it: the others need a pool of several spawns.</summary>
[NonUniqueProvider]
public interface ISharedSpawnProvider
{
    /// <param name="isGameObject">or a creature</param>
    /// <param name="entries">how many different ones</param>
    bool CanShare(bool isGameObject, int entries);

    /// <param name="isGameObject">or a creature</param>
    /// <param name="guid">of the spawn</param>
    /// <param name="entries">all which can be there, first the one which the spawn has now</param>
    /// <param name="comment">for the reader</param>
    IQuery Share(bool isGameObject, uint guid, IReadOnlyList<uint> entries, string? comment);
}
