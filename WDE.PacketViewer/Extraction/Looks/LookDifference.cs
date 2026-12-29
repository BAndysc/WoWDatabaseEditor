using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Combat;

namespace WDE.PacketViewer.Extraction.Looks;

/// <summary>What creatures have which the database does not give them.</summary>
public sealed record LookDifference(uint? Mount, byte? StandState, byte? AnimTier, byte? VisFlags, byte? Sheath, uint? Emote, string Auras)
{
    public LookDifference WithAuras(IReadOnlyList<SpawnSpell> added) => added.Count == 0 ? this
        : this with { Auras = string.Join(' ', AuraSpells.Concat(added.Select(a => a.Spell)).Order()) };

    public IEnumerable<uint> AuraSpells => Auras.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(uint.Parse);
    public bool Any => Mount.HasValue || StandState.HasValue || AnimTier.HasValue || VisFlags.HasValue || Sheath.HasValue || Emote.HasValue || Auras.Length > 0;

    public static readonly LookDifference None = new(null, null, null, null, null, null, "");

    public static LookDifference Common(LookDifference a, LookDifference b)
    {
        T? Same<T>(T? x, T? y) where T : struct, IEquatable<T> => x.HasValue && y.HasValue && x.Value.Equals(y.Value) ? x : null;

        return new LookDifference(Same(a.Mount, b.Mount), Same(a.StandState, b.StandState), Same(a.AnimTier, b.AnimTier), Same(a.VisFlags, b.VisFlags),
            Same(a.Sheath, b.Sheath), Same(a.Emote, b.Emote), string.Join(' ', a.Auras.Split(' ').Intersect(b.Auras.Split(' '))));
    }

    /// <summary>With fewer it can be a coincidence.</summary>
    private const int MinSharing = 3;

    /// <summary>What all have though they look different: the row of the entry can hold it for all which have no row of their own.</summary>
    /// <returns>null = nothing</returns>
    public static LookDifference? SharedBy(IReadOnlyCollection<LookDifference> looks) => looks.Count >= MinSharing && looks.Aggregate(Common) is { Any: true } shared ? shared : null;

    /// <summary>The same creature can be seen several times.</summary>
    public static LookDifference? SharedBy(IReadOnlyCollection<CreatureLook> looks) =>
        looks.DistinctBy(l => l.Unit.DatabaseGuid).Count() >= MinSharing ? SharedBy([.. looks.Select(l => l.Difference)]) : null;
}
