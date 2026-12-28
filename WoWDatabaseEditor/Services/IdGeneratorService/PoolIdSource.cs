using System;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services.IdGenerator;
using WDE.Module.Attributes;

namespace WoWDatabaseEditorCore.Services.IdGeneratorService;

[AutoRegister]
[SingleInstance]
public class PoolIdSource(IDatabaseProvider databaseProvider) : IdSource<PoolIdType>
{
    public override string Name => "Max pool in the database + 1";

    protected override async Task<long> GetNext(PoolIdType request, int count, IdGenerationContext context)
    {
        var pools = await databaseProvider.GetPoolTemplatesAsync();
        var highest = pools is { Count: > 0 } ? pools.Max(p => p.Entry) : 0;
        return Math.Max(highest, context.MaxUsedId ?? 0) + 1;
    }
}
