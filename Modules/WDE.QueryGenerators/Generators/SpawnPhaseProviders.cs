using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;

namespace WDE.QueryGenerators.Generators;

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityWrath", "Azeroth", "CMaNGOS-WoTLK")]
internal class PhaseMaskSpawnPhaseProvider : ISpawnPhaseProvider
{
    public string? MaskColumn => "phaseMask";
    public string? PhaseIdColumn => null;
    public string? PhaseGroupColumn => null;
    public uint DefaultPhase => 1;
    public bool HasPhaseAreas => false;

    public Task<IReadOnlyDictionary<uint, string>> GetNames() =>
        Task.FromResult<IReadOnlyDictionary<uint, string>>(new Dictionary<uint, string>());
}

internal abstract class PhaseIdSpawnPhaseProvider : ISpawnPhaseProvider
{
    public string? MaskColumn => null;
    public string? PhaseIdColumn => "PhaseId";
    public string? PhaseGroupColumn => "PhaseGroup";
    public abstract uint DefaultPhase { get; }
    public bool HasPhaseAreas => true;
    public abstract Task<IReadOnlyDictionary<uint, string>> GetNames();
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityCata")]
internal class TrinityCataSpawnPhaseProvider : PhaseIdSpawnPhaseProvider
{
    public override uint DefaultPhase => 169;

    public override Task<IReadOnlyDictionary<uint, string>> GetNames() =>
        Task.FromResult<IReadOnlyDictionary<uint, string>>(new Dictionary<uint, string>());
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityMaster")]
internal class TrinityMasterSpawnPhaseProvider : PhaseIdSpawnPhaseProvider
{
    private readonly IMySqlExecutor executor;

    public TrinityMasterSpawnPhaseProvider(IMySqlExecutor executor)
    {
        this.executor = executor;
    }

    public override uint DefaultPhase => 0;

    public override async Task<IReadOnlyDictionary<uint, string>> GetNames()
    {
        var rows = await executor.ExecuteSelectSql("SELECT `ID`, `Name` FROM `phase_name`");
        return rows.ToDictionary(row => Convert.ToUInt32(rows.Value(row, 0)), row => rows.Value(row, 1)?.ToString() ?? "");
    }
}
