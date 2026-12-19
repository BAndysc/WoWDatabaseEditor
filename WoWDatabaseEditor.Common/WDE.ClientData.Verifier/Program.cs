using System.Diagnostics;
using DBCD;
using DBCD.Providers;
using WDE.ClientData;
using WDE.ClientData.Spells;

// Checks WDE.ClientData against real client files (which can't be in the repository): every table compared value by
// value with DBCD, plus known spells read through the spell schema. Run it after changing a decoder:
//
//   dotnet run --project WoWDatabaseEditor.Common/WDE.ClientData.Verifier -- <WoWDBDefs definitions folder> <client folder>[@build] ...
//
// build (e.g. 3.3.5.12340) is required for WDBC / WDB2 clients (up to MoP), WDC clients carry a layout hash.

if (args.Length < 2)
{
    Console.WriteLine("usage: WDE.ClientData.Verifier <definitions folder> <client folder>[@build] [<client folder>[@build] ...]");
    return 2;
}

var definitions = args[0];
int failures = 0;
foreach (var arg in args.Skip(1))
{
    var at = arg.LastIndexOf('@');
    var folder = at > 0 ? arg[..at] : arg;
    var build = at > 0 ? arg[(at + 1)..] : null;
    Console.WriteLine($"=== {folder} ({build ?? "layout hash"})");
    failures += CompareWithDbcd(folder, build, definitions);
    failures += CheckKnownSpells(folder, build, definitions);
}
Console.WriteLine(failures == 0 ? "OK" : $"{failures} problem(s)");
return failures == 0 ? 0 : 1;

static int CompareWithDbcd(string folder, string? build, string definitions)
{
    using var db = new ClientDatabase(folder, new FolderDbdSource(definitions), build);
    var dbcd = new DBCD.DBCD(new FolderDbc(folder), new FilesystemDBDProvider(definitions));
    int compared = 0, dbcdFailed = 0, failures = 0;
    var watch = Stopwatch.StartNew();
    foreach (var file in Directory.GetFiles(folder).Where(f => f.EndsWith(".dbc") || f.EndsWith(".db2")).OrderBy(f => f))
    {
        var name = Path.GetFileNameWithoutExtension(file);
        IDBCDStorage storage;
        try
        {
            using var stream = File.OpenRead(file);
            storage = dbcd.Load(stream, name, build, Locale.EnUS);
        }
        catch (Exception)
        {
            dbcdFailed++; // nothing to compare with
            continue;
        }
        var table = db[name];
        var problem = table == null ? $"not opened: {db.ErrorOf(name)}" : Compare(storage, table);
        if (problem != null)
        {
            Console.WriteLine($"  MISMATCH {name}: {problem}");
            failures++;
        }
        compared++;
    }
    Console.WriteLine($"  DBCD: {compared} tables compared, {failures} mismatches ({dbcdFailed} DBCD can't read) in {watch.ElapsedMilliseconds} ms");
    return failures;
}

static string? Compare(IDBCDStorage storage, ClientTable table)
{
    if (storage.Count != table.Count)
        return $"count dbcd {storage.Count} ours {table.Count}";
    var keys = storage.Keys.OrderBy(k => k).ToList();
    bool byOrder = table.File.Format is "WDBC" or "WDB2"; // DBCD keys fixed-record rows by record index
    var random = new Random(1);
    foreach (var position in Enumerable.Range(0, keys.Count).OrderBy(_ => random.Next()).Take(2000))
    {
        var dbRow = storage[keys[position]];
        ClientRow row;
        if (byOrder)
            row = table.RowAt(position);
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
                        return $"row {position} {name}[{i}]: dbcd {array.GetValue(i)}, ours {row.GetValue(column, i)}";
            }
            else if (!Same(expected, row, column, 0))
                return $"row {position} {name}: dbcd {expected}, ours {row.GetValue(column)}";
        }
    }
    return null;
}

static bool Same(object expected, ClientRow row, ClientColumn column, int element) => expected switch
{
    string s => row.GetString(column, element) == s,
    float f => row.GetFloat(column, element).Equals(f),
    _ => row.GetLong(column, element) == Convert.ToInt64(expected is ulong u ? unchecked((long)u) : expected)
         || column.Type != ClientColumnType.Int && unchecked((uint)row.GetLong(column, element)) == unchecked((uint)Convert.ToInt64(expected))
};

// spells every client has: Fireball (mage, fire, school damage on the enemy) and Summon Imp (summon pet 416)
static int CheckKnownSpells(string folder, string? build, string definitions)
{
    using var db = new ClientDatabase(folder, new FolderDbdSource(definitions), build);
    if (SpellSchema.TryCreate(db) is not { } schema)
        return 0; // no spell tables in this folder
    var problems = new List<string>();
    void Expect(bool condition, string what)
    {
        if (!condition)
            problems.Add(what);
    }
    Expect(schema.GetName(133) == "Fireball", "133 is Fireball");
    Expect(schema.GetLong(133, SpellFields.SpellClassSet) == 3, "Fireball is a mage spell");
    Expect(schema.GetLong(133, SpellFields.SchoolMask) == 4, "Fireball is fire");
    Expect((schema.GetLong(133, SpellFields.Attributes, 0) & 0x10000) != 0, "Fireball attribute 0x10000");
    Expect(schema.GetLong(133, SpellFields.StartRecoveryTime) == 1500, "Fireball triggers the GCD");
    bool damage = false;
    foreach (var effect in schema.Effects(133))
        damage |= effect.GetLong(SpellFields.Effect) == 2 && effect.GetLong(SpellFields.ImplicitTarget, 0) == 6;
    Expect(damage, "Fireball deals school damage to the enemy target");
    Expect(schema.GetName(688) == "Summon Imp", "688 is Summon Imp");
    int effects = 0;
    foreach (var effect in schema.Effects(688))
    {
        effects++;
        Expect(effect.GetLong(SpellFields.Effect) == 56 && effect.GetLong(SpellFields.EffectMiscValue, 0) == 416, "Summon Imp summons pet 416");
    }
    Expect(effects == 1, "Summon Imp has one effect");
    foreach (var problem in problems)
        Console.WriteLine($"  SPELL CHECK FAILED: {problem}");
    Console.WriteLine($"  spells: {(problems.Count == 0 ? "known spells OK" : $"{problems.Count} failed")}");
    return problems.Count;
}

sealed class FolderDbc : IDBCProvider
{
    private readonly string folder;
    public FolderDbc(string folder) => this.folder = folder;
    public Stream StreamForTableName(string tableName, string build) => File.OpenRead(Directory.GetFiles(folder, tableName + ".*")[0]);
}
