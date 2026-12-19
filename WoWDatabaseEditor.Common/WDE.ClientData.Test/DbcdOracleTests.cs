using DBCD;
using DBCD.Providers;
using NUnit.Framework;

namespace WDE.ClientData.Test;

/// <summary>
/// Every table of real client data compared value by value with DBCD. Needs local data: set WDE_TEST_DBD to a
/// WoWDBDefs 'definitions' folder and WDE_TEST_CLIENT_DATA to "folder|build;folder|build" (build empty for WDC files);
/// skipped otherwise (CI).
/// </summary>
public class DbcdOracleTests
{
    public static IEnumerable<TestCaseData> Sets()
    {
        var sets = Environment.GetEnvironmentVariable("WDE_TEST_CLIENT_DATA");
        if (string.IsNullOrEmpty(sets))
        {
            yield return new TestCaseData("", "").SetName("NoClientData");
            yield break;
        }
        foreach (var set in sets.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = set.Split('|');
            yield return new TestCaseData(parts[0], parts.Length > 1 ? parts[1] : "").SetName(Path.GetFileName(parts[0].TrimEnd('/')));
        }
    }

    [TestCaseSource(nameof(Sets))]
    public void MatchesDbcd(string folder, string build)
    {
        var definitions = Environment.GetEnvironmentVariable("WDE_TEST_DBD");
        if (string.IsNullOrEmpty(folder) || string.IsNullOrEmpty(definitions) || !Directory.Exists(folder))
            Assert.Ignore("no client data / definitions configured");

        var buildOrNull = string.IsNullOrEmpty(build) ? null : build;
        using var db = new ClientDatabase(folder, new FolderDbdSource(definitions!), buildOrNull);
        var dbcd = new DBCD.DBCD(new FolderDbc(folder), new FilesystemDBDProvider(definitions));
        var failures = new List<string>();
        int compared = 0;
        foreach (var file in Directory.GetFiles(folder).Where(f => f.EndsWith(".dbc") || f.EndsWith(".db2")).OrderBy(f => f))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            IDBCDStorage storage;
            try
            {
                using var stream = File.OpenRead(file);
                storage = dbcd.Load(stream, name, buildOrNull, Locale.EnUS);
            }
            catch (Exception)
            {
                continue; // DBCD can't read it: nothing to compare with
            }
            var table = db[name];
            if (table == null)
            {
                failures.Add($"{name}: {db.ErrorOf(name)}");
                continue;
            }
            var problem = Compare(storage, table);
            if (problem != null)
                failures.Add($"{name}: {problem}");
            compared++;
        }
        Assert.That(failures, Is.Empty, $"{compared} tables compared");
    }

    private static string? Compare(IDBCDStorage storage, ClientTable table)
    {
        if (storage.Count != table.Count)
            return $"count dbcd {storage.Count} ours {table.Count}";
        var keys = storage.Keys.OrderBy(k => k).ToList();
        bool byOrder = table.File.Format is "WDBC" or "WDB2";
        var random = new Random(1);
        var positions = Enumerable.Range(0, keys.Count).OrderBy(_ => random.Next()).Take(2000);
        foreach (var position in positions)
        {
            var dbRow = storage[keys[position]];
            ClientRow row;
            if (byOrder)
                row = table.RowAt(position); // DBCD keys fixed-record rows by record index
            else if (!table.TryGetRow(keys[position], out row))
                return $"id {keys[position]} missing";
            foreach (var name in storage.AvailableColumns)
            {
                if (!table.TryGetColumn(name, out var column))
                    return $"no column {name}";
                var expected = dbRow[name];
                if (expected is Array array)
                {
                    int count = column.Type == ClientColumnType.LocString ? 1 : array.Length;
                    for (int i = 0; i < count; ++i)
                        if (!Same(array.GetValue(i)!, row, column, i))
                            return $"row {position} {name}[{i}] dbcd {array.GetValue(i)}";
                }
                else if (!Same(expected, row, column, 0))
                    return $"row {position} {name} dbcd {expected}";
            }
        }
        return null;
    }

    private static bool Same(object expected, ClientRow row, ClientColumn column, int element) => expected switch
    {
        string s => row.GetString(column, element) == s,
        float f => row.GetFloat(column, element).Equals(f),
        _ => row.GetLong(column, element) == Convert.ToInt64(expected is ulong u ? unchecked((long)u) : expected)
             || column.Type != ClientColumnType.Int && unchecked((uint)row.GetLong(column, element)) == unchecked((uint)Convert.ToInt64(expected))
    };

    private sealed class FolderDbc : IDBCProvider
    {
        private readonly string folder;
        public FolderDbc(string folder) => this.folder = folder;
        public Stream StreamForTableName(string tableName, string build) => File.OpenRead(Directory.GetFiles(folder, tableName + ".*")[0]);
    }
}
