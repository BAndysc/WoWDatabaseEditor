using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Extractors;

namespace WDE.PacketViewer.Extraction.Looks;

/// <summary>The row which has to change.</summary>
/// <param name="Key">entry or guid</param>
/// <param name="IsTemplate">true = of the entry</param>
/// <param name="Exists">false = it is a new row</param>
/// <param name="Current">what the units have now, from any row</param>
/// <param name="LeftOut">auras which it has now and must not have. null = none</param>
public readonly record struct AddonRow(uint Key, bool IsTemplate, bool Exists, IBaseCreatureAddon? Current, IReadOnlyList<uint>? LeftOut = null)
{
    /// <summary>All auras of the changed row, null = they stay as they are.</summary>
    public string? AurasWith(string added) => (added, LeftOut) switch
    {
        ({ Length: 0 }, not { Count: > 0 }) => null,
        (_, { Count: > 0 } leftOut) => string.Join(' ', Current.AuraSpells().Except(leftOut).Concat(CreatureAddonExtensions.AuraSpells(added))),
        _ => string.IsNullOrWhiteSpace(Current?.Auras) ? added : Current.Auras.Trim() + " " + added
    };
}
