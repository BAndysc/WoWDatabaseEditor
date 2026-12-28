using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services.IdGenerator;
using WDE.Module.Attributes;

namespace WoWDatabaseEditorCore.Services.IdGeneratorService;

/// <summary>The groups of a map have ids which begin with the map: 6040007 is a group of the map 604.</summary>
[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-WoTLK", "CMaNGOS-TBC", "CMaNGOS-Classic")]
public class MangosSpawnGroupIdSource(IDatabaseProvider databaseProvider) : IdSource<MangosSpawnGroupIdType>
{
    private const long IdsOfMap = 10000;

    /// <summary>The last id given for each map: they are not in the database yet.</summary>
    private readonly Dictionary<int, long> given = new();

    public override string Name => "After the last group of the map";

    protected override async Task<long> GetNext(MangosSpawnGroupIdType request, int count, IdGenerationContext context)
    {
        var first = request.Map * IdsOfMap;
        var last = (await databaseProvider.GetSpawnGroupTemplatesAsync()).Select(g => (long)g.Id).Where(id => id >= first && id < first + IdsOfMap)
            .Append(first).Append(given.GetValueOrDefault(request.Map)).Max();
        for (var next = last + 1; next + count <= first + IdsOfMap; ++next)
        {
            if (!await ArePathsFree(next, count))
                continue;
            given[request.Map] = next + count - 1;
            return next;
        }
        throw new NoMoreIdsException(typeof(MangosSpawnGroupIdType));
    }

    private async Task<bool> ArePathsFree(long first, int count)
    {
        for (int i = 0; i < count; ++i)
            if (await databaseProvider.GetMangosWaypoints((uint)(first + i)) is { Count: > 0 })
                return false;
        return true;
    }
}
