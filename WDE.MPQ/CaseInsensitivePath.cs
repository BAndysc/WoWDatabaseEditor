using System.IO;

namespace WDE.MPQ
{
    /// <summary>Game files copied from Windows keep their names (Wow.exe, Data/Common.MPQ, ...),
    /// which on a case-sensitive file system don't match the names we look for. These helpers
    /// find an entry by name ignoring case, as long as the name isn't ambiguous.</summary>
    public static class CaseInsensitivePath
    {
        /// <summary>Joins <paramref name="segments"/> to <paramref name="root"/>, matching each one
        /// ignoring case. Returns null when a segment doesn't exist, or when several entries
        /// differ only by case and none matches exactly.</summary>
        public static string? Find(string root, params string[] segments)
        {
            var current = root;
            foreach (var segment in segments)
            {
                var next = FindEntry(current, segment);
                if (next == null)
                    return null;
                current = next;
            }
            return current;
        }

        public static bool FileExists(string root, params string[] segments)
            => Find(root, segments) is { } path && File.Exists(path);

        public static bool DirectoryExists(string root, params string[] segments)
            => Find(root, segments) is { } path && Directory.Exists(path);

        private static string? FindEntry(string directory, string name)
        {
            var exact = Path.Join(directory, name);
            if (File.Exists(exact) || Directory.Exists(exact))
                return exact;

            // Windows and macOS file systems already ignore case, only Linux needs to look around
            if (!OperatingSystem.IsLinux() || !Directory.Exists(directory))
                return null;

            string? found = null;
            try
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
                {
                    if (!string.Equals(Path.GetFileName(entry), name, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (found != null)
                        return null; // two entries with the same name ignoring case: don't guess
                    found = entry;
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            return found;
        }
    }
}
