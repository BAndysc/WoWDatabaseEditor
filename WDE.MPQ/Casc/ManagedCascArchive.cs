using WDE.Casc;
using WDE.Common.MPQ;

namespace WDE.MPQ.Casc;

/// <summary>
/// The files of the clients which keep them in a CASC storage, read by the reader of the editor itself. One open
/// storage serves every thread: a clone is the same storage once more, not a second one.
/// </summary>
public sealed class ManagedCascArchive : IMpqArchive
{
    /// <summary>The storage and how many archives use it: it is closed with the last of them</summary>
    private sealed class Shared
    {
        public readonly CascStorage Storage;
        public int Users = 1;

        public Shared(CascStorage storage) => Storage = storage;
    }

    private Shared? shared;

    public ManagedCascArchive(string path)
    {
        shared = new Shared(CascStorage.Open(path));
    }

    private ManagedCascArchive(Shared shared)
    {
        this.shared = shared;
    }

    public void Dispose()
    {
        var mine = Interlocked.Exchange(ref shared, null);
        if (mine != null && Interlocked.Decrement(ref mine.Users) == 0)
            mine.Storage.Dispose();
    }

    public IMpqArchive Clone()
    {
        var mine = shared ?? throw new ObjectDisposedException(nameof(ManagedCascArchive));
        Interlocked.Increment(ref mine.Users);
        return new ManagedCascArchive(mine);
    }

    // a file which is asked for by its number comes as "File123.ext"
    private const string NumberPrefix = "File";
    private const string NumberSuffix = ".ext";

    private static bool TryParseNumber(ReadOnlySpan<char> path, out uint id)
    {
        id = 0;
        if (path.Length <= NumberPrefix.Length + NumberSuffix.Length ||
            !path.StartsWith(NumberPrefix, StringComparison.Ordinal) || !path.EndsWith(NumberSuffix, StringComparison.Ordinal))
            return false;
        return uint.TryParse(path[NumberPrefix.Length..^NumberSuffix.Length], out id);
    }

    private bool TryFind(CascStorage storage, string path, out uint id)
    {
        if (TryParseNumber(path, out id) || storage.TryGetFileDataId(path, out id))
            return true;
        // the newer clients have no names of files: which file a table is in comes with the editor
        return CascArchive.GetTableFile(path) is { } table && TryParseNumber(table, out id);
    }

    public int? GetFileSize(string path)
    {
        var storage = shared?.Storage;
        if (storage == null || !TryFind(storage, path, out var id) || !storage.TryGetSize(id, out var size))
            return null;
        return (int)size;
    }

    public int? ReadFile(byte[] buffer, int size, string path)
    {
        var storage = shared?.Storage;
        if (storage == null || !TryFind(storage, path, out var id))
            return null;
        int read = storage.Read(id, buffer.AsSpan(0, Math.Min(size, buffer.Length)));
        if (read < 0)
            return null;
        // A file whose key nobody has comes as zeros. No file of the game starts with zeros: such a file is as good
        // as missing, and saying so keeps the readers of the formats from reading nothing as something.
        if (read >= sizeof(uint) && BitConverter.ToUInt32(buffer, 0) == 0)
            return null;
        return read;
    }

    // as the reader of the old archives: any number of threads, each with its "own" archive at no cost
    public MpqLibrary Library => MpqLibrary.Managed;
}
