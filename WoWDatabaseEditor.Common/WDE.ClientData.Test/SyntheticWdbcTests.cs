using System.Text;
using NUnit.Framework;

namespace WDE.ClientData.Test;

/// <summary>A small WDBC file and its .dbd written by the test - always runs, no client data needed.</summary>
public class SyntheticWdbcTests
{
    private string folder = null!;

    private const string Dbd = @"COLUMNS
int ID
locstring Name_lang
float Speed
int Values
int Parent

BUILD 3.3.5.12340
$id$ID<32>
Name_lang
Speed
Values<32>[2]
Parent<32>
";

    [SetUp]
    public void SetUp()
    {
        folder = Path.Combine(Path.GetTempPath(), "wde-clientdata-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "Thing.dbd"), Dbd);

        // records: ID, Name_lang (16 locales + flags), Speed, Values[2], Parent
        var strings = new List<byte> { 0 };
        int AddString(string text)
        {
            int offset = strings.Count;
            strings.AddRange(Encoding.UTF8.GetBytes(text));
            strings.Add(0);
            return offset;
        }
        var rows = new (int id, string name, float speed, int a, int b, int parent)[]
        {
            (7, "Fireball", 1.5f, 10, -3, 0),
            (2, "Frostbolt", 2.25f, 20, 4, 7),
            (900, "Zażółć", -1f, 30, 5, 7),
        };
        int fields = 1 + 17 + 1 + 2 + 1;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        var nameOffsets = rows.Select(r => AddString(r.name)).ToArray();
        writer.Write(0x43424457); // WDBC
        writer.Write(rows.Length);
        writer.Write(fields);
        writer.Write(fields * 4);
        writer.Write(strings.Count);
        for (int i = 0; i < rows.Length; ++i)
        {
            writer.Write(rows[i].id);
            writer.Write(nameOffsets[i]);              // enUS
            for (int l = 1; l < 16; ++l) writer.Write(0); // other locales empty
            writer.Write(0);                            // flags
            writer.Write(rows[i].speed);
            writer.Write(rows[i].a);
            writer.Write(rows[i].b);
            writer.Write(rows[i].parent);
        }
        writer.Write(strings.ToArray());
        File.WriteAllBytes(Path.Combine(folder, "Thing.dbc"), stream.ToArray());
    }

    [TearDown]
    public void TearDown()
    {
        try { Directory.Delete(folder, true); } catch (IOException) { }
    }

    [Test]
    public void ReadsRowsByIdWithTypedColumns()
    {
        using var db = new ClientDatabase(folder, new FolderDbdSource(folder), "3.3.5.12340");
        var table = db["Thing"];
        Assert.That(table, Is.Not.Null, db.ErrorOf("Thing"));
        Assert.That(table!.Count, Is.EqualTo(3));

        var name = table.Column("Name_lang");
        var speed = table.Column("Speed");
        var values = table.Column("Values");
        Assert.That(values.ArrayLength, Is.EqualTo(2));

        Assert.That(table.TryGetRow(2, out var frostbolt));
        Assert.That(frostbolt.GetString(name), Is.EqualTo("Frostbolt"));
        Assert.That(frostbolt.GetFloat(speed), Is.EqualTo(2.25f));
        Assert.That(frostbolt.GetInt(values, 0), Is.EqualTo(20));
        Assert.That(frostbolt.GetInt(values, 1), Is.EqualTo(4));
        Assert.That(frostbolt.GetInt(values, 2), Is.EqualTo(0), "out of range element");

        Assert.That(table.TryGetRow(7, out var fireball));
        Assert.That(fireball.GetInt(values, 1), Is.EqualTo(-3));
        Assert.That(table.TryGetRow(900, out var unicode));
        Assert.That(unicode.GetString(name), Is.EqualTo("Zażółć"));
        Assert.That(Encoding.UTF8.GetString(unicode.GetUtf8(name)), Is.EqualTo("Zażółć"));
        Assert.That(unicode.StringContains(name, "ŻÓŁ"));
        Assert.That(table.TryGetRow(3, out _), Is.False);
    }

    [Test]
    public void IndexGroupsRowsByColumn()
    {
        using var db = new ClientDatabase(folder, new FolderDbdSource(folder), "3.3.5.12340");
        var table = db["Thing"]!;
        var children = table.Index(table.Column("Parent")).Get(7);
        Assert.That(children.Count, Is.EqualTo(2));
        var ids = new List<int>();
        foreach (var row in children)
            ids.Add(row.Id);
        Assert.That(ids, Is.EquivalentTo(new[] { 2, 900 }));
        Assert.That(table.Index(table.Column("Parent")).Get(12345).Count, Is.EqualTo(0));
    }

    [Test]
    public void LookupsDoNotAllocate()
    {
        using var db = new ClientDatabase(folder, new FolderDbdSource(folder), "3.3.5.12340");
        var table = db["Thing"]!;
        var name = table.Column("Name_lang");
        var values = table.Column("Values");
        var index = table.Index(table.Column("Parent"));
        long sum = 0;
        void Work()
        {
            for (int i = 0; i < 1000; ++i)
            {
                if (table.TryGetRow(900, out var row))
                    sum += row.GetUtf8(name).Length + row.GetInt(values, 1);
                foreach (var child in index.Get(7))
                    sum += child.Id;
                foreach (var any in table.Rows())
                    sum += any.Id;
            }
        }
        Work();
        var before = GC.GetAllocatedBytesForCurrentThread();
        Work();
        Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.EqualTo(0), $"({sum})");
    }

    [Test]
    public void MissingTableOrDefinitionReportsWhy()
    {
        using var db = new ClientDatabase(folder, new FolderDbdSource(folder), "3.3.5.12340");
        Assert.That(db["Nope"], Is.Null);
        Assert.That(db.ErrorOf("Nope"), Is.Not.Null);
    }
}
