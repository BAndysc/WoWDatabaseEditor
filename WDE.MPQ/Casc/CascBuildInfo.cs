namespace WDE.MPQ.Casc;

/// <summary>What the launcher writes next to the data of a client which it installed: which version of the game it is.</summary>
public static class CascBuildInfo
{
    private const string FileName = ".build.info";

    /// <summary>The version of the game in the folder ("11.1.0.60257"), null when the folder is not such a client.</summary>
    public static string? GetVersion(string folder)
    {
        var path = Path.Join(folder, FileName);
        if (!File.Exists(path))
            return null;
        try
        {
            var lines = File.ReadAllLines(path);
            if (lines.Length < 2)
                return null;
            // a table: the names of the columns ("Version!STRING:0") in the first line, a line for each product
            var columns = lines[0].Split('|');
            int version = Array.FindIndex(columns, c => c.StartsWith("Version!", StringComparison.OrdinalIgnoreCase));
            int active = Array.FindIndex(columns, c => c.StartsWith("Active!", StringComparison.OrdinalIgnoreCase));
            if (version < 0)
                return null;
            string? found = null;
            for (int i = 1; i < lines.Length; ++i)
            {
                var cells = lines[i].Split('|');
                if (cells.Length <= version || cells[version].Length == 0)
                    continue;
                found ??= cells[version];
                if (active >= 0 && cells.Length > active && cells[active] == "1")
                    return cells[version];
            }
            return found;
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>The first number of the version (11 of "11.1.0.60257"), 0 when it is not known.</summary>
    public static int GetMajorVersion(string folder)
    {
        var version = GetVersion(folder);
        if (version == null)
            return 0;
        int dot = version.IndexOf('.');
        return int.TryParse(dot < 0 ? version : version[..dot], out var major) ? major : 0;
    }
}
