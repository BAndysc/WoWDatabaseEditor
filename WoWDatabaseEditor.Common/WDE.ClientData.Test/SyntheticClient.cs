using System.Text;

namespace WDE.ClientData.Test;

internal enum ColumnType { Int, Float, String, LocString }

/// <summary>A column of a synthetic table: name, type, array length (1 = scalar), optional foreign table.</summary>
internal readonly record struct Column(string Name, ColumnType Type, int Count = 1, string? ForeignTable = null);

/// <summary>
/// Writes small WDBC tables + their .dbd definitions to a temporary folder, laid out like a real client of the build
/// (WotLK: 16 locale slots + flags per locstring, Cata+: one) - client data for tests without the client.
/// Row values: int / float / string per column, arrays for array columns; the first column is the id.
/// </summary>
internal sealed class SyntheticClient : IDisposable
{
    public string Folder { get; }
    public string Build { get; }
    private readonly int locStringSize;

    public SyntheticClient(string build)
    {
        Build = build;
        var parts = build.Split('.').Select(int.Parse).ToArray();
        locStringSize = parts[0] >= 4 || parts[3] > 12340 ? 1 : 16;
        Folder = Path.Combine(Path.GetTempPath(), "wde-clientdata-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Folder);
    }

    public ClientDatabase Open() => new(Folder, new FolderDbdSource(Folder), Build);

    public void Table(string name, Column[] columns, params object[][] rows)
    {
        WriteDefinition(name, columns);

        var strings = new List<byte> { 0 };
        var stringOffsets = new Dictionary<string, int> { [""] = 0 };
        int StringOffset(string text)
        {
            if (stringOffsets.TryGetValue(text, out var offset))
                return offset;
            offset = strings.Count;
            strings.AddRange(Encoding.UTF8.GetBytes(text));
            strings.Add(0);
            return stringOffsets[text] = offset;
        }

        int fields = columns.Sum(c => c.Type == ColumnType.LocString && locStringSize > 1 ? (locStringSize + 1) * c.Count : c.Count);
        using var records = new MemoryStream();
        using var writer = new BinaryWriter(records);
        foreach (var row in rows)
        {
            if (row.Length != columns.Length)
                throw new ArgumentException($"{name}: a row has {row.Length} values for {columns.Length} columns");
            for (int c = 0; c < columns.Length; ++c)
            {
                var column = columns[c];
                var values = column.Count > 1 ? ((Array)row[c]).Cast<object>().ToArray() : new[] { row[c] };
                if (values.Length != column.Count)
                    throw new ArgumentException($"{name}.{column.Name}: {values.Length} values for {column.Count} elements");
                foreach (var value in values)
                {
                    switch (column.Type)
                    {
                        case ColumnType.Int:
                            writer.Write(Convert.ToInt32(value));
                            break;
                        case ColumnType.Float:
                            writer.Write(Convert.ToSingle(value));
                            break;
                        case ColumnType.String:
                            writer.Write(StringOffset((string)value));
                            break;
                        case ColumnType.LocString:
                            writer.Write(StringOffset((string)value)); // enUS
                            if (locStringSize > 1)
                            {
                                for (int l = 1; l < locStringSize; ++l)
                                    writer.Write(0);
                                writer.Write(0); // flags
                            }
                            break;
                    }
                }
            }
        }

        using var file = new FileStream(Path.Combine(Folder, name + ".dbc"), FileMode.Create);
        using var header = new BinaryWriter(file);
        header.Write(0x43424457); // WDBC
        header.Write(rows.Length);
        header.Write(fields);
        header.Write(fields * 4);
        header.Write(strings.Count);
        header.Write(records.ToArray());
        header.Write(strings.ToArray());
    }

    private void WriteDefinition(string name, Column[] columns)
    {
        var dbd = new StringBuilder("COLUMNS\n");
        foreach (var column in columns)
        {
            var type = column.Type switch
            {
                ColumnType.Int => "int",
                ColumnType.Float => "float",
                ColumnType.String => "string",
                _ => "locstring"
            };
            dbd.Append(type);
            if (column.ForeignTable != null)
                dbd.Append('<').Append(column.ForeignTable).Append("::ID>");
            dbd.Append(' ').Append(column.Name).Append('\n');
        }
        dbd.Append("\nBUILD ").Append(Build).Append('\n');
        for (int i = 0; i < columns.Length; ++i)
        {
            var column = columns[i];
            if (i == 0)
                dbd.Append("$id$");
            dbd.Append(column.Name);
            if (column.Type == ColumnType.Int)
                dbd.Append("<32>");
            if (column.Count > 1)
                dbd.Append('[').Append(column.Count).Append(']');
            dbd.Append('\n');
        }
        File.WriteAllText(Path.Combine(Folder, name + ".dbd"), dbd.ToString());
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Folder, true);
        }
        catch (IOException)
        {
        }
    }
}
