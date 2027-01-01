using System.Collections.Generic;
using System.Threading.Tasks;
using WDE.Module.Attributes;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Base;

public enum SpellTargetKind
{
    Creature,
    GameObject,
    /// <summary>Any player, without an entry.</summary>
    Player
}

/// <summary>Somebody whom a spell can hit.</summary>
public readonly record struct SpellTargetEntry(SpellTargetKind Kind, uint Entry);

/// <summary>A new target of a spell.</summary>
/// <param name="Target">the entry</param>
/// <param name="Spawn">the only spawn of the entry which is meant, null = any of them</param>
public readonly record struct NewSpellTarget(SpellTargetEntry Target, uint? Spawn = null);

/// <summary>What the database says about the targets of one spell.</summary>
/// <param name="Targets">the entries which it can hit</param>
/// <param name="HasOther">there are rows which choose the targets in another way, e.g. by an aura</param>
public sealed record KnownSpellTargets(IReadOnlyCollection<SpellTargetEntry> Targets, bool HasOther)
{
    public bool IsEmpty => Targets.Count == 0 && !HasOther;
}

/// <summary>Some spells look for "a creature of an entry" near the caster: which entry is not in the client, only in the database.</summary>
[NonUniqueProvider]
public interface ISpellTargetProvider
{
    bool Supports(SpellTargetKind kind);
    /// <summary>A row can mean one spawn of the entry.</summary>
    bool SupportsSpawns { get; }
    /// <summary>A spell which needs an object nearby and has no rows takes that object as its target.</summary>
    bool TakesFocusObjects { get; }
    Task<KnownSpellTargets> GetTargets(uint spell);
    /// <summary>Adds the targets to the ones which the spell has.</summary>
    /// <param name="spell">the spell</param>
    /// <param name="effectMask">the effects which look for the targets, 1 = the first one</param>
    /// <param name="targets">the new ones</param>
    /// <param name="comment">for the reader of the query</param>
    Task<IQuery> Add(uint spell, uint effectMask, IReadOnlyList<NewSpellTarget> targets, string? comment);
}
