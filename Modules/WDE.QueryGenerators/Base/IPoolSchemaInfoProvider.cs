using WDE.Common.Database;
using WDE.Module.Attributes;

namespace WDE.QueryGenerators.Base;

/// <summary>
/// Per-core semantic knowledge about the pool tables that isn't expressible through the query
/// providers alone. One implementation per core family ([RequiresCore]), so editor code stays free
/// of core/schema conditionals. Table-level capabilities (nesting via pool_pool, entry-wide
/// pooling via pool_*_template) are detected via the corresponding IQueryGenerator&lt;T&gt;.TableName.
/// </summary>
[NonUniqueProvider]
public interface IPoolSchemaInfoProvider
{
    /// <summary>True when the core only honors explicit member chances at pool_template.max_limit
    /// == 1 and rolls members with equal probability otherwise (all known cores).</summary>
    bool ExplicitChanceRequiresMaxLimitOne { get; }

    /// <summary>Where a table with one type of members has them. null = not such a table (Trinity has all in one,
    /// it has a table editor).</summary>
    PoolMemberColumns? MemberColumnsOf(string table);
}

/// <param name="Type">What its members are.</param>
/// <param name="Pool">The pool the row is in.</param>
/// <param name="Member">The spawn or the pool which is in it.</param>
public readonly record struct PoolMemberColumns(PoolMemberType Type, string Pool, string Member);

[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-WoTLK", "CMaNGOS-TBC", "CMaNGOS-Classic", "Azeroth", "TrinityWrath", "TrinityCata", "TrinityMaster")]
internal class PoolSchemaInfoProvider : IPoolSchemaInfoProvider
{
    public bool ExplicitChanceRequiresMaxLimitOne => true;

    public PoolMemberColumns? MemberColumnsOf(string table) => table switch
    {
        "pool_creature" => new PoolMemberColumns(PoolMemberType.Creature, "pool_entry", "guid"),
        "pool_gameobject" => new PoolMemberColumns(PoolMemberType.GameObject, "pool_entry", "guid"),
        "pool_pool" => new PoolMemberColumns(PoolMemberType.Pool, "mother_pool", "pool_id"),
        _ => null
    };
}
