using System.Collections.Generic;
using WDE.Module.Attributes;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Base;

/// <summary>Lets one spawn be one of several creatures, by chance. Registered only for the cores which have a table for it: the others need a pool of several spawns.</summary>
[NonUniqueProvider]
public interface ISharedSpawnProvider
{
    /// <summary>So many creatures can share one spawn. null = any number</summary>
    int? MostEntries { get; }

    /// <param name="guid">of the spawn</param>
    /// <param name="entries">all which can be there, first the one which the spawn has now</param>
    /// <param name="comment">for the reader</param>
    IQuery Share(uint guid, IReadOnlyList<uint> entries, string? comment);
}
