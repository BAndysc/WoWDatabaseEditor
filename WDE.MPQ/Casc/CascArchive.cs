using WDE.Common.MPQ;

namespace WDE.MPQ.Casc;

public class CascArchive : IMpqArchive
{
    private readonly string path;
    private IntPtr handle;

    public CascArchive(string path)
    {
        this.path = path;
        if (!LibCasc.CascOpenStorage(path, 0, out handle))
            throw new Exception("Can't open CASC!");
    }
    
    public void Dispose()
    {
        LibCasc.CascCloseStorage(handle);
        handle = IntPtr.Zero;
    }

    // The newer clients have no names of files, only numbers. The tables are asked for by their names all over the
    // editor: which file a table is in is known (the list comes with the editor).
    private static readonly Lazy<Dictionary<string, uint>> TableFiles = new(() =>
    {
        var files = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        using var stream = typeof(CascArchive).Assembly.GetManifestResourceStream("WDE.MPQ.Casc.Db2FileIds.txt");
        if (stream == null)
            return files;
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            int space = line.IndexOf(' ');
            if (space > 0 && uint.TryParse(line.AsSpan(space + 1), out var id))
                files[line[..space]] = id;
        }
        return files;
    });

    private const string TablesFolder = "DBFilesClient";

    /// <summary>The file of a table which is asked for by its name ("DBFilesClient\Map.db2"), as the storage names
    /// a file by its number; null when the name is not one of a table.</summary>
    public static string? GetTableFile(string path)
    {
        if (path.Length <= TablesFolder.Length + 1 || !path.StartsWith(TablesFolder, StringComparison.OrdinalIgnoreCase) ||
            path[TablesFolder.Length] is not ('\\' or '/') || !path.EndsWith(".db2", StringComparison.OrdinalIgnoreCase))
            return null;
        var table = path[(TablesFolder.Length + 1)..^4];
        return TableFiles.Value.TryGetValue(table, out var id) ? $"File{id}.ext" : null;
    }

    private bool Open(string path, out IntPtr file)
    {
        if (LibCasc.CascOpenFile(handle, path, 0, 0, out file))
            return true;
        return GetTableFile(path) is { } byNumber && LibCasc.CascOpenFile(handle, byNumber, 0, 0, out file);
    }

    public int? ReadFile(byte[] buffer, int size, string path)
    {
        if (!Open(path, out var file))
            return null;
        if (!LibCasc.CascReadFile(file, buffer, (uint)size, out var bytesRead))
        {
            LibCasc.CascCloseFile(file);
            return null;
        }
        LibCasc.CascCloseFile(file);
        return (int)bytesRead;
    }

    public int? GetFileSize(string path)
    {
        if (!Open(path, out var file))
            return null;
        if (!LibCasc.CascGetFileSize64(file, out var fileSize))
        {
            LibCasc.CascCloseFile(file);
            return null;
        }
        LibCasc.CascCloseFile(file);
        return (int)fileSize;
    }

    public IMpqArchive Clone()
    {
        return new CascArchive(path);
    }

    public MpqLibrary Library => MpqLibrary.Casclib;
}