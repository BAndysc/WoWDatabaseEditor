using Microsoft.Win32.SafeHandles;

namespace WDE.Casc.Internal;

/// <summary>The ".build.info" file of a game folder: a table with a line for each installed product.</summary>
internal static class BuildInfo
{
    public const string FileName = ".build.info";

    public static List<CascProductInfo> Parse(string text)
    {
        var products = new List<CascProductInfo>();
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length < 2)
            return products;

        // the first line names the columns, each as "Name!TYPE:size"
        var columns = lines[0].Split('|');
        for (int i = 0; i < columns.Length; i++)
        {
            int mark = columns[i].IndexOf('!');
            if (mark >= 0)
                columns[i] = columns[i].Substring(0, mark);
        }

        for (int line = 1; line < lines.Length; line++)
        {
            var values = lines[line].Split('|');
            string Get(string name)
            {
                int index = Array.FindIndex(columns, c => c.Equals(name, StringComparison.OrdinalIgnoreCase));
                return index >= 0 && index < values.Length ? values[index] : "";
            }

            products.Add(new CascProductInfo
            {
                Product = Get("Product"),
                Branch = Get("Branch"),
                Active = Get("Active") == "1",
                Version = Get("Version"),
                BuildKey = Get("Build Key"),
                CdnKey = Get("CDN Key"),
                KeyRing = Get("KeyRing"),
                Tags = Get("Tags")
            });
        }
        return products;
    }

    /// <summary>The languages named in the tags of a product ("... enUS speech?:... enUS text?").</summary>
    public static CascLocale LocalesOfTags(string tags)
    {
        CascLocale result = CascLocale.None;
        foreach (var name in Enum.GetNames<CascLocale>())
        {
            if (name.Length == 4 && tags.Contains(name, StringComparison.OrdinalIgnoreCase))
                result |= Enum.Parse<CascLocale>(name);
        }
        return result;
    }
}

/// <summary>A configuration file of a storage (build configuration, CDN configuration): lines of "name = value".</summary>
internal sealed class ConfigFile
{
    private readonly Dictionary<string, string> values = new(StringComparer.OrdinalIgnoreCase);

    public static ConfigFile Parse(string text)
    {
        var config = new ConfigFile();
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.AsSpan().Trim();
            if (line.Length == 0 || line[0] == '#')
                continue;
            int equals = line.IndexOf('=');
            if (equals <= 0)
                continue;
            config.values[line.Slice(0, equals).Trim().ToString()] = line.Slice(equals + 1).Trim().ToString();
        }
        return config;
    }

    /// <summary>The path of a configuration file by its key: "config/ab/cd/abcd...".</summary>
    public static string PathOf(string dataFolder, string key)
    {
        return Path.Combine(dataFolder, "config", key.Substring(0, 2), key.Substring(2, 2), key);
    }

    public string? Get(string name) => values.GetValueOrDefault(name);

    /// <summary>One of the values of a line which has several, split by spaces.</summary>
    public string? Get(string name, int index)
    {
        if (!values.TryGetValue(name, out var value))
            return null;
        var parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return index < parts.Length ? parts[index] : null;
    }
}

/// <summary>The archives of a storage ("data.000", "data.001", ...). A file is opened when it is first needed and
/// then shared by all threads: reads say where to read, so nothing has to be locked.</summary>
internal sealed class DataArchives : IDisposable
{
    private readonly string dataFolder;
    private readonly SafeFileHandle?[] handles;
    private readonly object openLock = new();
    private bool disposed;

    public DataArchives(string dataFolder, int maxArchives)
    {
        this.dataFolder = dataFolder;
        handles = new SafeFileHandle?[maxArchives];
    }

    public SafeFileHandle Get(int archive)
    {
        if ((uint)archive >= (uint)handles.Length)
            throw new CascException($"The index points to an archive which cannot be ({archive})");
        return Volatile.Read(ref handles[archive]) ?? Open(archive);
    }

    private SafeFileHandle Open(int archive)
    {
        lock (openLock)
        {
            ObjectDisposedException.ThrowIf(disposed, typeof(CascStorage));
            var handle = handles[archive];
            if (handle != null)
                return handle;
            var path = Path.Combine(dataFolder, "data." + archive.ToString("D3"));
            try
            {
                handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.RandomAccess);
            }
            catch (IOException e)
            {
                throw new CascException($"Cannot open the archive {Path.GetFileName(path)} of the storage", e);
            }
            Volatile.Write(ref handles[archive], handle);
            return handle;
        }
    }

    public void Dispose()
    {
        lock (openLock)
        {
            disposed = true;
            for (int i = 0; i < handles.Length; i++)
            {
                handles[i]?.Dispose();
                handles[i] = null;
            }
        }
    }
}
