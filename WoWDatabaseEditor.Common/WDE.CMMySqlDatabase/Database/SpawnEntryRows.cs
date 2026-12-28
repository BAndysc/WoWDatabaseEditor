using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;

namespace WDE.CMMySqlDatabase.Database;

/// <param name="Guid">of the spawn</param>
/// <param name="Entry">which can appear there</param>
internal readonly record struct SpawnEntryRow(uint Guid, uint Entry);

/// <summary>What can appear at the spawns without a fixed entry.</summary>
internal sealed class SpawnEntryRows
{
    private readonly ILookup<uint, uint> own, ofGroup;

    /// <param name="own">of the spawns themselves: they go first</param>
    /// <param name="ofGroup">of the groups of the spawns</param>
    public SpawnEntryRows(IReadOnlyCollection<SpawnEntryRow> own, IReadOnlyCollection<SpawnEntryRow> ofGroup)
    {
        this.own = own.Where(r => r.Entry != 0).ToLookup(r => r.Guid, r => r.Entry);
        this.ofGroup = ofGroup.Where(r => r.Entry != 0).ToLookup(r => r.Guid, r => r.Entry);
        Guids = [.. own.Concat(ofGroup).Select(r => r.Guid).Distinct()];
    }

    public IReadOnlyCollection<uint> Guids { get; }

    public IReadOnlyList<SpawnChoice<T>> Of<T>(IReadOnlyList<T> spawns, Func<T, uint> guidOf, Func<T, uint> entryOf)
    {
        var result = new List<SpawnChoice<T>>();
        foreach (var spawn in spawns)
        {
            var guid = guidOf(spawn);
            var entries = own.Contains(guid) ? own[guid] : entryOf(spawn) == 0 ? ofGroup[guid] : [];
            result.AddRange(entries.Select(entry => new SpawnChoice<T>(spawn, entry)));
        }
        return result;
    }
}
