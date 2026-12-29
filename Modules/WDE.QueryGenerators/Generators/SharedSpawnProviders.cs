using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Generators;

/// <summary>The spawn has no entry of its own, the table has all of them.</summary>
[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-WoTLK", "CMaNGOS-TBC", "CMaNGOS-Classic")]
internal class MangosSharedSpawnProvider : ISharedSpawnProvider
{
    private const uint AnyOfTheTable = 0;

    public bool CanShare(bool isGameObject, int entries) => true;

    public IQuery Share(bool isGameObject, uint guid, IReadOnlyList<uint> entries, string? comment)
    {
        var transaction = Queries.BeginTransaction(DataDatabaseType.World);
        var table = DatabaseTable.WorldTable(isGameObject ? "gameobject_spawn_entry" : "creature_spawn_entry");
        transaction.Table(table).Where(row => row.Column<uint>("guid") == guid).WhereIn("entry", entries).Delete();
        transaction.Table(table).BulkInsert(entries.Select(entry => new { guid, entry, __comment = comment }));
        transaction.Table(DatabaseTable.WorldTable(isGameObject ? "gameobject" : "creature")).Where(row => row.Column<uint>("guid") == guid).Set("id", AnyOfTheTable).Update(comment);
        return transaction.Close();
    }
}

/// <summary>The table has only the additional ones, and there is none for objects.</summary>
[AutoRegister]
[SingleInstance]
[RequiresCore("Azeroth")]
internal class AzerothSharedSpawnProvider : ISharedSpawnProvider
{
    /// <summary>The core reads two rows of a spawn.</summary>
    private const int MostEntries = 3;

    public bool CanShare(bool isGameObject, int entries) => !isGameObject && entries <= MostEntries;

    public IQuery Share(bool isGameObject, uint guid, IReadOnlyList<uint> entries, string? comment)
    {
        var transaction = Queries.BeginTransaction(DataDatabaseType.World);
        var table = DatabaseTable.WorldTable("creature_multispawn");
        var others = entries.Skip(1).ToList();
        transaction.Table(table).Where(row => row.Column<uint>("spawnId") == guid).WhereIn("entry", others).Delete();
        transaction.Table(table).BulkInsert(others.Select(entry => new { spawnId = guid, entry, __comment = comment }));
        return transaction.Close();
    }
}
