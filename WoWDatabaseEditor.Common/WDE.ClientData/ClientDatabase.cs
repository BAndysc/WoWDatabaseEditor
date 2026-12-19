using DBDefsLib;

namespace WDE.ClientData;

/// <summary>Where the .dbd definitions come from (the editor downloads + caches them; tests read a folder).</summary>
public interface IDbdSource
{
    Stream? Open(string tableName);
}

public sealed class FolderDbdSource : IDbdSource
{
    private readonly string folder;
    public FolderDbdSource(string folder) => this.folder = folder;
    public Stream? Open(string tableName)
    {
        var path = Path.Combine(folder, tableName + ".dbd");
        return System.IO.File.Exists(path) ? System.IO.File.OpenRead(path) : null;
    }
}

/// <summary>
/// The client data of one build in one folder: tables are opened (memory mapped + indexed) on first use and kept.
/// Thread safe.
/// </summary>
public sealed class ClientDatabase : IDisposable
{
    private readonly string folder;
    private readonly IDbdSource dbdSource;
    private readonly Build? build;
    private readonly int locStringSize;
    private readonly int locale;
    private readonly Dictionary<string, ClientTable?> tables = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> errors = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="folder">folder with the .dbc/.db2 files</param>
    /// <param name="dbdSource">the .dbd definitions</param>
    /// <param name="build">client build, e.g. "3.3.5.12340" - required for WDBC files (no layout hash)</param>
    /// <param name="locale">locale index for pre-Cataclysm localized strings (0 = enUS)</param>
    public ClientDatabase(string folder, IDbdSource dbdSource, string? build, int locale = 0)
    {
        this.folder = folder;
        this.dbdSource = dbdSource;
        this.locale = locale;
        if (build != null && Build.TryParse(build, out var parsed))
        {
            this.build = parsed;
            // post wotlk: 1 | tbc - wotlk: 16 | alpha - vanilla: 8 (same rule as DBCD)
            locStringSize = parsed.expansion >= 4 || parsed.build > 12340 ? 1 : parsed.build >= 6692 ? 16 : 8;
        }
        else
            locStringSize = 1;
    }

    public string Folder => folder;

    /// <summary>The table, or null when the build has no such file / no matching definition (see <see cref="ErrorOf"/>).</summary>
    public ClientTable? this[string name] => Get(name);

    public string? ErrorOf(string name)
    {
        lock (tables)
            return errors.TryGetValue(name, out var error) ? error : null;
    }

    public ClientTable? Get(string name)
    {
        lock (tables)
        {
            if (tables.TryGetValue(name, out var cached))
                return cached;
            ClientTable? table = null;
            try
            {
                table = Open(name);
            }
            catch (Exception e)
            {
                errors[name] = e.Message;
            }
            tables[name] = table;
            return table;
        }
    }

    private ClientTable? Open(string name)
    {
        var path = FindFile(name);
        if (path == null)
        {
            errors[name] = "no such file";
            return null;
        }

        var file = ClientDataFile.Open(path);
        try
        {
            using var dbd = dbdSource.Open(name);
            if (dbd == null)
                throw new FileNotFoundException($"no .dbd definition for {name}");
            var definition = new DBDReader().Read(dbd, false);

            Structs.VersionDefinitions? version = null;
            if (file.LayoutHash != 0)
                Utils.GetVersionDefinitionByLayoutHash(definition, file.LayoutHash.ToString("X8"), out version);
            if (version == null && build != null)
                Utils.GetVersionDefinitionByBuild(definition, build, out version);
            if (version != null)
                return new ClientTable(name, file, definition, version.Value, locStringSize, locale);

            // WoWDBDefs misses some builds (e.g. 5.4.8.18414 for a few tables): the definition of the nearest build
            // of the same version, then of any, as long as it describes the file's record layout
            if (file.LayoutHash == 0 && build is { } wanted)
            {
                var candidates = new List<(long distance, Structs.VersionDefinitions version)>();
                foreach (var candidate in definition.versionDefinitions)
                {
                    long best = long.MaxValue;
                    foreach (var b in candidate.builds ?? Array.Empty<DBDefsLib.Build>())
                        best = Math.Min(best, Distance(wanted, b));
                    foreach (var range in candidate.buildRanges ?? Array.Empty<DBDefsLib.BuildRange>())
                        best = Math.Min(best, Math.Min(Distance(wanted, range.minBuild), Distance(wanted, range.maxBuild)));
                    if (best != long.MaxValue)
                        candidates.Add((best, candidate));
                }
                candidates.Sort((a, b) => a.distance.CompareTo(b.distance));
                foreach (var (_, candidate) in candidates)
                {
                    try
                    {
                        return new ClientTable(name, file, definition, candidate, locStringSize, locale);
                    }
                    catch (InvalidDataException)
                    {
                        // another record layout
                    }
                }
            }
            throw new InvalidDataException($"no definition of {name} for layout {file.LayoutHash:X8} / build {build}");
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    private string? FindFile(string name)
    {
        foreach (var extension in new[] { ".db2", ".dbc" })
        {
            var path = Path.Combine(folder, name + extension);
            if (System.IO.File.Exists(path))
                return path;
        }
        // case-insensitive file systems are not guaranteed (Linux)
        try
        {
            return Directory.EnumerateFiles(folder)
                .FirstOrDefault(f => string.Equals(Path.GetFileNameWithoutExtension(f), name, StringComparison.OrdinalIgnoreCase) &&
                                     (f.EndsWith(".db2", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".dbc", StringComparison.OrdinalIgnoreCase)));
        }
        catch (IOException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        lock (tables)
        {
            foreach (var table in tables.Values)
                table?.Dispose();
            tables.Clear();
        }
    }

    /// <summary>How far a definition's build is from the wanted one: same version first, then by build number.</summary>
    private static long Distance(DBDefsLib.Build wanted, DBDefsLib.Build candidate)
    {
        long sameVersion = candidate.expansion == wanted.expansion && candidate.major == wanted.major && candidate.minor == wanted.minor ? 0 : 1L << 40;
        long sameExpansion = candidate.expansion == wanted.expansion ? 0 : 1L << 50;
        return sameExpansion + sameVersion + Math.Abs((long)candidate.build - wanted.build);
    }
}
