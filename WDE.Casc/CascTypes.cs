using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace WDE.Casc;

/// <summary>The languages a file of the root can be for. A file with no language at all is for every language.</summary>
[Flags]
public enum CascLocale : uint
{
    /// <summary>No language given: when a storage is opened it means "the languages the storage was installed with".</summary>
    None = 0,
    EnUS = 0x2,
    KoKR = 0x4,
    FrFR = 0x10,
    DeDE = 0x20,
    ZhCN = 0x40,
    EsES = 0x80,
    ZhTW = 0x100,
    EnGB = 0x200,
    EnCN = 0x400,
    EnTW = 0x800,
    EsMX = 0x1000,
    RuRU = 0x2000,
    PtBR = 0x4000,
    ItIT = 0x8000,
    PtPT = 0x10000,
    /// <summary>Every language: the first entry of a file in the root is taken.</summary>
    All = 0xFFFFFFFF
}

/// <summary>The flags of a block of files in the root.</summary>
[Flags]
public enum CascContentFlags : uint
{
    None = 0,
    LoadOnWindows = 0x8,
    LoadOnMac = 0x10,
    LowViolence = 0x80,
    DoNotLoad = 0x100,
    Encrypted = 0x8000000,
    NoNameHash = 0x10000000,
    Bundle = 0x40000000,
    NoCompression = 0x80000000
}

/// <summary>The kind of the root file of a storage.</summary>
public enum CascRootFormat
{
    /// <summary>The root of the clients 6.0 - 8.1: every file has the hash of its name.</summary>
    Legacy,
    /// <summary>The root of the clients 8.2 - 10.1.5 ("MFST" with a short header).</summary>
    Manifest,
    /// <summary>The root of the clients 10.1.7 and later ("MFST" with the size of the header and a version), blocks of the first kind.</summary>
    ManifestV1,
    /// <summary>The root of the clients 11.1.0 and later: the flags of a block are in three parts.</summary>
    ManifestV2
}

/// <summary>An error in the data of a storage, or a storage of a kind which is not known.</summary>
public sealed class CascException : Exception
{
    public CascException(string message) : base(message) { }
    public CascException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>A key of 16 bytes: the hash of the content of a file (content key) or of its encoded form (encoded key).</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly struct CascKey : IEquatable<CascKey>
{
    // the 16 bytes as they are in a file, read as two little endian numbers
    internal readonly ulong Low;
    internal readonly ulong High;

    internal CascKey(ulong low, ulong high)
    {
        Low = low;
        High = high;
    }

    /// <summary>Makes a key from its 16 bytes.</summary>
    public CascKey(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 16)
            throw new ArgumentException("A key has 16 bytes", nameof(bytes));
        Low = BinaryPrimitives.ReadUInt64LittleEndian(bytes);
        High = BinaryPrimitives.ReadUInt64LittleEndian(bytes.Slice(8));
    }

    /// <summary>Reads a key from 32 hexadecimal digits.</summary>
    public static bool TryParse(ReadOnlySpan<char> hex, out CascKey key)
    {
        key = default;
        if (hex.Length != 32)
            return false;
        Span<byte> bytes = stackalloc byte[16];
        if (Convert.FromHexString(hex, bytes, out _, out var written) != OperationStatus.Done || written != 16)
            return false;
        key = new CascKey(bytes);
        return true;
    }

    /// <summary>Reads a key from 32 hexadecimal digits.</summary>
    public static CascKey Parse(ReadOnlySpan<char> hex)
    {
        if (!TryParse(hex, out var key))
            throw new FormatException("A key is 32 hexadecimal digits");
        return key;
    }

    /// <summary>Writes the 16 bytes of the key.</summary>
    public void CopyTo(Span<byte> destination)
    {
        BinaryPrimitives.WriteUInt64LittleEndian(destination, Low);
        BinaryPrimitives.WriteUInt64LittleEndian(destination.Slice(8), High);
    }

    public bool IsZero => (Low | High) == 0;
    public bool Equals(CascKey other) => Low == other.Low && High == other.High;
    public override bool Equals(object? obj) => obj is CascKey other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Low, High);
    public static bool operator ==(CascKey a, CascKey b) => a.Equals(b);
    public static bool operator !=(CascKey a, CascKey b) => !a.Equals(b);

    public override string ToString()
    {
        Span<byte> bytes = stackalloc byte[16];
        CopyTo(bytes);
        return Convert.ToHexStringLower(bytes);
    }
}

/// <summary>A buffer from the shared pool with the content of a file. Dispose it to give the buffer back.</summary>
public struct CascPooledBuffer : IDisposable
{
    private byte[]? array;

    internal CascPooledBuffer(byte[] array, int length)
    {
        this.array = array;
        Length = length;
    }

    /// <summary>How many bytes of the buffer are the file.</summary>
    public int Length { get; }

    /// <summary>The rented array: it can be longer than the file.</summary>
    public byte[] Array => array ?? throw new ObjectDisposedException(nameof(CascPooledBuffer));

    /// <summary>The bytes of the file.</summary>
    public Span<byte> Span => Array.AsSpan(0, Length);

    public void Dispose()
    {
        var rented = array;
        array = null;
        if (rented != null)
            ArrayPool<byte>.Shared.Return(rented);
    }
}

/// <summary>One line of the ".build.info" file: a product installed in a game folder.</summary>
public sealed class CascProductInfo
{
    /// <summary>The code of the product ("wow", "wow_classic", ...). Empty when the file has no such column (old clients).</summary>
    public string Product { get; init; } = "";
    public string Branch { get; init; } = "";
    public bool Active { get; init; }
    public string Version { get; init; } = "";
    public string BuildKey { get; init; } = "";
    public string CdnKey { get; init; } = "";
    public string KeyRing { get; init; } = "";
    public string Tags { get; init; } = "";
}

/// <summary>How a storage is to be opened.</summary>
public sealed class CascOpenOptions
{
    /// <summary>The product to open when the folder has several ("wow", "wow_classic"). Null: the first active one.</summary>
    public string? Product { get; set; }

    /// <summary>The languages to take files for. None: the languages in the tags of the product, and every language if there are none.</summary>
    public CascLocale Locale { get; set; } = CascLocale.None;

    /// <summary>Check the MD5 of each frame of a file when it is read. Off by default: it costs more than the read itself.</summary>
    public bool VerifyFrames { get; set; }

    /// <summary>The table of keys to use (and to add the keys of the storage to). Null: a new table with the
    /// keys which are known for every storage. One table can be given to several storages.</summary>
    public TactKeyTable? Keys { get; set; }

    /// <summary>Read the keys the client keeps in its own tables (TactKey.db2 and TactKeyLookup.db2), when the root has them.</summary>
    public bool LoadKeysFromClientTables { get; set; } = true;
}
